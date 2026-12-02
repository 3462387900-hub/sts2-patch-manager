using System.Diagnostics;
using System.Windows.Threading;

namespace SpirePatch;

public partial class MainWindow
{
    DispatcherTimer? neonGameMonitor;
    long neonGameMonitorEpoch, neonProbeSequence, neonLastPublishedProbe;
    (long Id, NeonScanStamp Stamp)? neonActivePoll;
    (NeonScanStamp Stamp, bool Running)? neonRunningObservation;
    Func<NeonScanStamp, Task<bool>>? neonFixtureProcessProbe;
    int neonDiscardedProcessProbes;

    void StartNeonGameMonitor()
    {
        StopLegacyControls();
        if (neonGameMonitor == null)
        {
            neonGameMonitor = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(500)
            };
            neonGameMonitor.Tick += (_, _) => PollNeonGame();
        }
        neonGameMonitor.Start();
        PollNeonGame();
    }

    void StopNeonGameMonitor()
    {
        neonGameMonitor?.Stop();
        ++neonGameMonitorEpoch;
        neonActivePoll = null;
        neonRunningObservation = null;
    }

    void PollNeonGame()
    {
        if (neonWindowClosing || !UiThemes.IsNeon || neonGameMonitor?.IsEnabled != true ||
            selectedInstallRoot is not { } root) return;

        // Allow a new directory to be observed while a displaced probe still runs.
        if (neonActivePoll is { } poll && SameNeonSession(poll.Stamp)) return;
        var stamp = NeonCaptureScanStamp(root);
        long id = ++neonProbeSequence;
        neonActivePoll = (id, stamp);
        _ = PollNeonGameAsync(stamp, id, neonGameMonitorEpoch);
    }

    async Task PollNeonGameAsync(NeonScanStamp stamp, long id, long monitorEpoch)
    {
        try
        {
            bool running = neonFixtureDataRoot != null && neonFixtureProcessProbe is { } probe
                ? await probe(stamp)
                : await Task.Run(() => GameEnvironment.Running(stamp.Root));
            PublishNeonGameObservation(stamp, running, id, monitorEpoch);
        }
        catch (Exception error)
        {
            Trace.TraceWarning($"Neon process probe failed: {error.Message}");
        }
        finally
        {
            if (neonActivePoll?.Id == id) neonActivePoll = null;
        }
    }

    bool NeonCachedGameRunning(string root) => neonRunningObservation is { Running: true } observation &&
        SameNeonSession(observation.Stamp) &&
        string.Equals(observation.Stamp.Root, root, StringComparison.OrdinalIgnoreCase);

    void PublishNeonGameObservation(NeonScanStamp stamp, bool running, long id, long monitorEpoch)
    {
        if (neonWindowClosing || !UiThemes.IsNeon || monitorEpoch != neonGameMonitorEpoch ||
            !SameNeonSession(stamp) || stamp.Generation != modFileWatcher.ChangeVersion || id <= neonLastPublishedProbe)
        {
            ++neonDiscardedProcessProbes;
            return;
        }
        neonLastPublishedProbe = id;
        neonRunningObservation = (stamp, running);
        if (neonWorkbenchView?.CurrentSnapshot is { } snapshot &&
            string.Equals(snapshot.GameRoot, stamp.Root, StringComparison.OrdinalIgnoreCase) &&
            snapshot.GameRunning != running)
            neonWorkbenchView.SyncRunningState(running);
    }

    async Task<bool> CheckGameRunningOffUiAsync(string root, Func<Task>? beforeRead = null)
    {
        var stamp = NeonCaptureScanStamp(root);
        long id = ++neonProbeSequence;
        long monitorEpoch = neonGameMonitorEpoch;
        if (beforeRead != null) await beforeRead();
        // These transaction checks always read the real OS, regardless of poll results or test probes.
        bool running = await Task.Run(() => GameEnvironment.Running(root));
        if (UiThemes.IsNeon) PublishNeonGameObservation(stamp, running, id, monitorEpoch);
        return running;
    }
}
