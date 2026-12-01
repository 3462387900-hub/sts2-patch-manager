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
    bool NeonRescanHeld => neonFixtureDataRoot != null && neonTestHoldRescan;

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
        if (selectedInstallRoot == null || neonWindowClosing) return;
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
        if (selectedInstallRoot == null || neonWindowClosing) return Task.CompletedTask;
        work = WithDependencies(work);
        var required = work & ~NeonScanWork.UserFeedback;
        if (activeNeonRequest is { } active && SameNeonSession(active.Stamp) &&
            active.Stamp.Generation == modFileWatcher.ChangeVersion && quiet == null && (active.Work & required) == required)
            return Task.CompletedTask;
        if (NeonRescanHeld && quiet == null && !busy && !transactionWriting && activeNeonRequest == null &&
            (work.HasFlag(NeonScanWork.UserFeedback) || work.HasFlag(NeonScanWork.Directory)))
        {
            // Keep the fixture's parked quiet request separate from a user's explicit scan.
            return DrainNeonWorkAsync(new(NeonCaptureScanStamp(selectedInstallRoot), work, null, false));
        }
        QueueNeonWork(work, quiet);
        return NeonRescanHeld ? Task.CompletedTask : DrainNeonWorkAsync();
    }

    void NeonSchedulePendingRescan()
    {
        if (pendingNeonRequest == null || busy || transactionWriting || activeNeonRequest != null || neonDrainPosted ||
            !UiThemes.IsNeon || neonWindowClosing || Dispatcher.HasShutdownStarted ||
            NeonRescanHeld) return;
        neonDrainPosted = true;
        _ = Dispatcher.BeginInvoke(new Action(() =>
        {
            neonDrainPosted = false;
            _ = DrainNeonWorkAsync();
        }), DispatcherPriority.Background);
    }

    ModInventory ReadNeonQueueInventory(string root, IModInventoryRefreshBackend? fixtureBackend) =>
        neonFixtureDataRoot != null && neonTestScanOverride is { } scan
            ? scan(root) : fixtureBackend?.Scan(root) ?? ModManager.Scan(root, NeonDataRoot);

    void NeonReportOrphanNotice(string notice, NeonTone tone)
    {
        orphanPatchNotice = notice;
        RecordNeonActivity("patch", notice);
        neonWorkbenchView?.ShowToast(notice, tone);
    }

    async Task<(bool Wrote, bool Notified)> NeonObserveOrphanPatchesAsync(NeonScanStamp stamp, ModInventory inventory,
        bool recoveryChecked, IModInventoryRefreshBackend? fixtureBackend)
    {
        if (inventory.Issues.Count != 0) return default;
        string root = stamp.Root, dataRoot = NeonDataRoot;
        bool Current() => !neonWindowClosing && UiThemes.IsNeon && NeonScanStampCurrent(stamp);
        OrphanPatchCandidate[] candidates;
        try
        {
            candidates = await Task.Run(() => GameEnvironment.WithLock(root, () =>
            {
                if (!Current()) return [];
                bool enabled = OrphanPatchAutoStop.Enabled(dataRoot);
                return fixtureBackend?.Observe(root, dataRoot, inventory, enabled)
                    ?? OrphanPatchAutoStop.Observe(root, dataRoot, inventory, enabled);
            }));
        }
        catch (Exception error) when (error is not (LocalGameRootLockException or ExternalGameRootLockException))
        {
            if (!Current()) return default;
            NeonReportOrphanNotice("孤立补丁自动检查未完成：" + error.Message, NeonTone.Amber);
            return (false, true);
        }

        if (candidates.Length == 0 || !Current()) return default;
        neonScanStageText = "发现可能失去对应 MOD 的独立修复补丁，等待文件操作结束并再次校验…";
        await Task.Delay((neonFixtureDataRoot != null ? neonTestOrphanDelay : null) ?? TimeSpan.FromMilliseconds(3500));
        if (!Current()) return default;
        // A covered quiet normally needs no IO recovery. Only a candidate may open
        // this boundary, and a scan that already recovered must never recover twice.
        if (!recoveryChecked) await NeonRecoverTransactionsAsync(root);
        if (!Current()) return default;
        if (!NeonCanWrite(root)) return (false, true);
        if (!OrphanPatchAutoStop.Enabled(dataRoot)) return default;

        OrphanPatchOutcome? outcome;
        transactionWriting = true;
        try
        {
            outcome = await Task.Run(() => GameEnvironment.WithLock(root, () =>
            {
                if (!Current() || !OrphanPatchAutoStop.Enabled(dataRoot)) return null;
                return fixtureBackend?.Reconcile(root, dataRoot) ?? OrphanPatchAutoStop.Reconcile(root, dataRoot);
            }));
        }
        catch
        {
            if (SameNeonSession(stamp)) NeonInvalidateOrphanWriteState();
            throw;
        }
        finally
        {
            transactionWriting = false;
            modFileWatcher.DeferQuietPeriod();
        }

        if (outcome == null || !SameNeonSession(stamp)) return default;
        bool changed = outcome.Disabled.Length > 0;
        if (changed)
        {
            NeonInvalidateOrphanWriteState();
            NeonReportOrphanNotice($"已自动停用 {outcome.Disabled.Length} 个失去目标 MOD 的修复补丁：" +
                string.Join("、", outcome.Disabled.Take(3)) + (outcome.Disabled.Length > 3 ? " 等" : "") +
                "。补丁文件完整保留，可在修复补丁中重新启用。", NeonTone.Sage);
        }
        if (outcome.Skipped.Length > 0)
            NeonReportOrphanNotice("部分修复补丁未能自动停用：" + string.Join("；", outcome.Skipped.Take(2)) +
                "。未改变这些补丁的文件，请退出游戏或检查 MOD 目录后再刷新。", NeonTone.Amber);
        return (changed, changed || outcome.Skipped.Length > 0);
    }

    void NeonInvalidateOrphanWriteState()
    {
        modInventoryDirty = true;
        githubDiscovery?.ClearCache();
        modSourceCheckWorkflow?.InvalidateAll();
        InvalidateNeonRecoveryCache();
        report = null; states = []; ClearCoop(); ClearSelection(); installPreview = null;
        modTogglePreview = null; lastInstallResult = null;
        InvalidateLifecycle("目标 MOD 已移除，相关修复补丁状态已变化，请重新扫描补丁健康。");
    }

    async Task DrainNeonWorkAsync(NeonScanRequest? manualRequest = null)
    {
        if (busy || transactionWriting || activeNeonRequest != null || !UiThemes.IsNeon || neonWindowClosing ||
            (manualRequest == null && NeonRescanHeld)) return;
        var request = manualRequest ?? pendingNeonRequest;
        if (request == null) return;
        if (manualRequest == null) pendingNeonRequest = null;
        if (!SameNeonSession(request.Stamp)) return;
        activeNeonRequest = request;
        try
        {
            bool observeQuiet = false;
            ModInventory? covered = null;
            if (request.Quiet is { } quiet && modFileWatcher.IsSession(quiet.Session) &&
                quiet.Version == modFileWatcher.ChangeVersion)
            {
                // A full scan may cover the contents without performing the native
                // quiet event's orphan observation.
                covered = !quiet.Overflow && quiet.Version <= modInventoryCleanVersion && !modInventoryDirty
                    ? modInventory : null;
                observeQuiet = PrepareModWatchQuiet(quiet, request.ObservationPending || covered != null);
                if (modInventoryDirty) covered = null;
            }

            if (observeQuiet || request.Work.HasFlag(NeonScanWork.Inventory))
                await RunNeonQueueScanAsync(request, observeQuiet, covered);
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
