using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SpirePatch;

internal sealed partial class NeonWorkbenchView
{
    // This partial gives the existing row, sort-hold and toast timers the same
    // dispatcher lifetime. It also tracks toasts evicted before their timers expire.
    sealed class DispatcherTimer : System.Windows.Threading.DispatcherTimer
    {
        sealed class TimerLifetime
        {
            internal bool Closing;
            internal readonly HashSet<DispatcherTimer> Active = [];
        }

        static readonly ConditionalWeakTable<Dispatcher, TimerLifetime> lifetimes = new();

        public new void Start()
        {
            var lifetime = lifetimes.GetOrCreateValue(Dispatcher);
            if (lifetime.Closing) return;
            lifetime.Active.Add(this);
            base.Start();
        }

        public new void Stop()
        {
            base.Stop();
            if (lifetimes.TryGetValue(Dispatcher, out var lifetime)) lifetime.Active.Remove(this);
        }

        internal static int Count(Dispatcher dispatcher) =>
            lifetimes.TryGetValue(dispatcher, out var lifetime) ? lifetime.Active.Count : 0;

        internal static void Enable(Dispatcher dispatcher) => lifetimes.GetOrCreateValue(dispatcher).Closing = false;

        internal static void StopAll(Dispatcher dispatcher)
        {
            var lifetime = lifetimes.GetOrCreateValue(dispatcher);
            lifetime.Closing = true;
            foreach (var timer in lifetime.Active.ToArray()) timer.Stop();
        }
    }

    bool trackingRunningLayout;

    internal int ActiveWorkbenchTimers => DispatcherTimer.Count(Dispatcher);

    internal void EnableWorkbenchTimers() => DispatcherTimer.Enable(Dispatcher);

    internal void ReleaseWorkbenchResources()
    {
        if (trackingRunningLayout) LayoutUpdated -= OnRunningLayout;
        trackingRunningLayout = false;
        CloseTransactionModal();
        ResetDirectoryVisuals(null);
        ClearToasts();
        DispatcherTimer.StopAll(Dispatcher);
    }

    internal void ApplyRunningControls()
    {
        bool running = currentSnapshot?.GameRunning == true;
        if (trackingRunningLayout != running)
        {
            if (running) LayoutUpdated += OnRunningLayout;
            else LayoutUpdated -= OnRunningLayout;
            trackingRunningLayout = running;
        }
        SetRowWriteControls(running);
        if (gameWriteModalConfirm is { } confirm)
            confirm.IsEnabled = !running;
    }

    void OnRunningLayout(object? sender, EventArgs e) => SetRowWriteControls(running: true);

    void SetRowWriteControls(bool running)
    {
        foreach (var row in visibleRowVisuals.Values)
            if (row.ToggleButton.IsEnabled == running)
                row.ToggleButton.IsEnabled = !running;
    }

    internal void SyncRunningState(bool running)
    {
        UpdateRunningStateOnly(running);
        if (selectedModId != null) RenderInspector(preserveScroll: true);
        if (activeTab != "workbench" && currentSnapshot is { } snapshot)
            RenderSecondaryPage(activeTab, snapshot, preserveScroll: true);
        ApplyRunningControls();
    }
}
