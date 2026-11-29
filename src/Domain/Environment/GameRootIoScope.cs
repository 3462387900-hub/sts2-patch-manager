namespace SpirePatch;

// Opt in only for Neon workflows that can overlap its background recovery projection.
// The scope flows through Task.Run. Ownership belongs to a synchronous worker thread
// and is never held across an await. Classic and external tools keep fail-fast locking.
internal sealed class GameRootIoScope : IDisposable
{
    static readonly AsyncLocal<GameRootIoScope?> current = new();
    readonly GameRootIoScope? previous = current.Value;
    readonly Action? onContention;

    internal GameRootIoScope(Action? onContention = null)
    {
        this.onContention = onContention;
        current.Value = this;
    }

    public void Dispose() => current.Value = previous;

    sealed class Lease(Mutex mutex) : IDisposable
    {
        public void Dispose() { mutex.ReleaseMutex(); mutex.Dispose(); }
    }

    internal static IDisposable? Acquire(string root)
    {
        if (current.Value is not { } scope) return null;
        // OS reentrancy makes nested snapshot/scan locks on one thread safe. Handles
        // disappear after the last user of a root, including displaced sessions.
        var mutex = new Mutex(false, GameEnvironment.MutexName(root) + "-Neon-" + Environment.ProcessId);
        try
        {
            try
            {
                if (!mutex.WaitOne(0))
                {
                    scope.onContention?.Invoke();
                    if (!Thread.CurrentThread.IsThreadPoolThread || !mutex.WaitOne(TimeSpan.FromSeconds(12)))
                        throw new TimeoutException("本程序仍在处理此目录，请等待当前操作完成后重试。");
                }
            }
            catch (AbandonedMutexException) { /* Windows granted ownership. Domain recovery still applies. */ }
            return new Lease(mutex);
        }
        catch { mutex.Dispose(); throw; }
    }
}
