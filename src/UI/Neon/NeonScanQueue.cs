using System.Windows.Threading;

namespace SpirePatch;

public partial class MainWindow
{
    [Flags]
    enum NeonScanWork { Inventory = 1, Catalog = 2, Health = 4, Directory = 8, Watch = 16, UserFeedback = 32 }
    sealed record NeonScanRequest(NeonScanStamp Stamp, NeonScanWork Work,
        ModFileWatchQuietEventArgs? Quiet, bool ObservationPending);
    NeonScanRequest? pendingNeonRequest, activeNeonRequest;
    bool neonDrainPosted, windowBusy;
    bool busy
    {
        get => windowBusy;
        set { windowBusy = value; if (!value) NeonSchedulePendingRescan(); }
    }

    bool neonRescanPending => pendingNeonRequest != null;

    bool SameNeonSession(NeonScanStamp stamp) => NeonRootMatches(stamp.Root) &&
        stamp.RootEpoch == Volatile.Read(ref neonRootEpoch);

    static NeonScanWork WithDependencies(NeonScanWork work)
    {
        if (work.HasFlag(NeonScanWork.Directory)) work |= NeonScanWork.Health;
        if (work.HasFlag(NeonScanWork.Health)) work |= NeonScanWork.Catalog;
        if (work.HasFlag(NeonScanWork.Catalog)) work |= NeonScanWork.Inventory;
        return work;
    }

    void QueueNeonWork(NeonScanWork work, ModFileWatchQuietEventArgs? quiet = null)
    {
        if (selectedInstallRoot == null) return;
        var stamp = NeonCaptureScanStamp(selectedInstallRoot);
        // A read-only scan may acknowledge the inventory generation before the queue runs.
        // It did not perform the orphan observation requested by this native quiet event.
        bool observe = quiet != null && !transactionWriting && modInventoryDirty &&
            (quiet.Overflow || quiet.Version > modInventoryCleanVersion);
        if (pendingNeonRequest is { } pending && SameNeonSession(pending.Stamp))
        {
            work |= pending.Work;
            observe |= pending.ObservationPending;
            if (pending.Quiet != null && (quiet == null || pending.Quiet.Version > quiet.Version))
                quiet = pending.Quiet;
        }
        pendingNeonRequest = new(stamp, WithDependencies(work), quiet, observe);
        NeonSchedulePendingRescan();
    }

    Task RequestNeonWork(NeonScanWork work, ModFileWatchQuietEventArgs? quiet = null)
    {
        if (selectedInstallRoot == null) return Task.CompletedTask;
        work = WithDependencies(work);
        var required = work & ~NeonScanWork.UserFeedback;
        if (activeNeonRequest is { } active && SameNeonSession(active.Stamp) &&
            active.Stamp.Generation == modFileWatcher.ChangeVersion && quiet == null && (active.Work & required) == required)
            return Task.CompletedTask;
        QueueNeonWork(work, quiet);
        return DrainNeonWorkAsync();
    }

    void NeonSchedulePendingRescan()
    {
        if (pendingNeonRequest == null || busy || transactionWriting || activeNeonRequest != null || neonDrainPosted ||
            !UiThemes.IsNeon || neonWindowClosing || Dispatcher.HasShutdownStarted ||
            (neonFixtureDataRoot != null && neonTestHoldRescan)) return;
        neonDrainPosted = true;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            neonDrainPosted = false;
            _ = DrainNeonWorkAsync();
        }), DispatcherPriority.Background);
    }

    async Task DrainNeonWorkAsync()
    {
        if (busy || transactionWriting || activeNeonRequest != null || pendingNeonRequest is not { } request ||
            !UiThemes.IsNeon || neonWindowClosing) return;
        pendingNeonRequest = null;
        if (!SameNeonSession(request.Stamp)) return;
        activeNeonRequest = request;
        try
        {
            bool observed = request.Quiet is { } quiet && modFileWatcher.IsSession(quiet.Session) &&
                quiet.Version == modFileWatcher.ChangeVersion && PrepareModWatchQuiet(quiet, request.ObservationPending);
            if (observed) await RefreshModInventoryWorkflowAsync();
            if (!SameNeonSession(request.Stamp)) return;
            if (request.Work.HasFlag(NeonScanWork.Catalog))
                await RunNeonFullScanAsync(request.Stamp, request.Work.HasFlag(NeonScanWork.Health),
                    request.Work.HasFlag(NeonScanWork.UserFeedback));
            else if (request.Work.HasFlag(NeonScanWork.Inventory) && !observed)
            {
                busy = true;
                try
                {
                    await NeonRecoverTransactionsAsync(request.Stamp.Root);
                    if (SameNeonSession(request.Stamp) && await NeonScanAndPublishAsync(request.Stamp.Root))
                        await RefreshNeonWorkbenchAsync();
                }
                finally { busy = false; }
            }
        }
        catch (Exception ex)
        {
            if (SameNeonSession(request.Stamp))
            {
                modInventoryDirty = true;
                InvalidateLifecycle("扫描未完成：" + ex.Message);
                neonWorkbenchView?.ShowToast(lifecycleStatus, NeonTone.Cinnabar);
            }
        }
        finally
        {
            activeNeonRequest = null;
            NeonSchedulePendingRescan();
        }
    }
}
