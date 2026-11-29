namespace SpirePatch;

internal static class ModWatchQuietChecks
{
    // Advance single-shot timers explicitly, including delivery of a callback already queued by the OS.
    sealed class ManualClock : TimeProvider
    {
        internal sealed class Alarm(TimerCallback callback, object? state) : ITimer
        {
            internal bool Armed { get; private set; }
            public bool Change(TimeSpan dueTime, TimeSpan period) { Armed = dueTime != Timeout.InfiniteTimeSpan; return true; }
            internal void Fire() { if (Armed) { Armed = false; callback(state); } }
            internal void DeliverQueued() => callback(state);
            public void Dispose() => Armed = false;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
        internal Alarm Current { get; private set; } = null!;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Current = new Alarm(callback, state);
            Current.Change(dueTime, period);
            return Current;
        }
    }

    internal static void Run(string a, string b, Action<bool, string> check)
    {
        var clock = new ManualClock();
        using var watcher = new ModFileWatcherService(TimeSpan.FromSeconds(1), clock);
        var quiet = new List<ModFileWatchQuietEventArgs>();
        var changes = new List<ModFileChangeEventArgs>();
        watcher.QuietPeriodElapsed += (_, e) => quiet.Add(e);
        watcher.ChangeDetected += (_, e) => changes.Add(e);
        watcher.Start(a);
        watcher.SimulateContentChangeForTests(a);
        clock.Current.Fire();
        var first = quiet.Single();
        watcher.CompleteQuietPeriod(first);
        check(!watcher.CompleteQuietPeriod(first).Accepted, "duplicate quiet delivery is rejected before observation");
        watcher.DeferQuietPeriod();
        bool scheduledAgain = clock.Current.Armed;
        clock.Current.Fire();
        clock.Current.DeliverQueued();
        check(!scheduledAgain && quiet.Count == 1,
            $"completed content quiet stays consumed: session={first.Session} version={first.Version} armed={scheduledAgain} callbacks={quiet.Count}");
        watcher.SimulateContentChangeForTests(a);
        check(changes[^1].FirstInBurst, "new file event starts a fresh burst after acknowledgement");
        check(!watcher.CompleteQuietPeriod(first).Accepted, "prior version cannot acknowledge the next event");
        clock.Current.Fire();
        check(quiet.Count == 2 && quiet[^1].Version > first.Version, "stale completion cannot consume newer dirty generation");
        watcher.SimulateBufferOverflowForTests(a);
        clock.Current.Fire();
        var overflow = quiet.Last();
        var rebuilt = watcher.CompleteQuietPeriod(overflow);
        watcher.DeferQuietPeriod();
        check(rebuilt.Recreated && !clock.Current.Armed, "successful overflow rebuild consumes exactly its quiet generation");
        var oldTimer = clock.Current;
        watcher.Start(b);
        watcher.SimulateContentChangeForTests(b);
        check(!watcher.CompleteQuietPeriod(first).Accepted, "old session cannot acknowledge a reused native version");
        oldTimer.DeliverQueued();
        clock.Current.Fire();
        check(quiet.Count == 4 && quiet[^1].Session != first.Session && quiet[^1].Version == first.Version,
            "new root owns reused version; displaced timer cannot deliver its notification");
    }
}
