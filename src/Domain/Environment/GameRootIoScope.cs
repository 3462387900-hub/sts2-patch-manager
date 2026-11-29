namespace SpirePatch;

// Every in-process holder is visible at the same root gate. Neon scopes also carry
// the waiting policy through Task.Run after the initiating window changes theme.
// Mutex ownership belongs to a synchronous thread and never crosses an await.
internal sealed class GameRootIoScope : IDisposable
{
    static readonly AsyncLocal<GameRootIoScope?> current = new();
    internal static volatile bool CoordinateProcess;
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

    internal static IDisposable Acquire(string root)
    {
        var scope = current.Value;
        bool coordinate = CoordinateProcess || scope != null;
        // OS reentrancy makes nested snapshot/scan locks on one thread safe. Handles
        // disappear after the last user of a root, including displaced sessions.
        var mutex = new Mutex(false, GameEnvironment.MutexName(root) + "-Neon-" + Environment.ProcessId);
        try
        {
            try
            {
                if (!mutex.WaitOne(0))
                {
                    if (!coordinate) throw new ExternalGameRootLockException();
                    scope?.onContention?.Invoke();
                    if (!Thread.CurrentThread.IsThreadPoolThread || !mutex.WaitOne(TimeSpan.FromSeconds(12)))
                        throw new LocalGameRootLockException();
                }
            }
            catch (AbandonedMutexException) { /* Windows granted ownership. Domain recovery still applies. */ }
            return new Lease(mutex);
        }
        catch { mutex.Dispose(); throw; }
    }
}
