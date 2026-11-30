using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpirePatch;

public partial class MainWindow
{
    sealed class PausePublication : SynchronizationContext
    {
        public TaskCompletionSource<Action> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override void Post(SendOrPostCallback callback, object? state) =>
            Ready.SetResult(() => callback(state));
    }

    // Run the normal observation/settings logic but stop at the file-write boundary.
    sealed class RecordingOrphanBackend(Action? afterRead = null, Action? beforeObservationReturns = null,
        bool realReconcile = false) : IModInventoryRefreshBackend
    {
        public int Scans, Observations, Reconciliations;
        public bool? LastObservedSetting;
        public ModInventory Scan(string root)
        {
            Interlocked.Increment(ref Scans);
            var inventory = ModManager.Scan(root);
            afterRead?.Invoke();
            return inventory;
        }
        public string? TakeRecoveryNotice() => null;
        public bool AutoStopEnabled(string dataRoot) => OrphanPatchAutoStop.Enabled(dataRoot);
        public OrphanPatchCandidate[] Observe(string root, string dataRoot, ModInventory inventory, bool enabled)
        {
            var result = OrphanPatchAutoStop.Observe(root, dataRoot, inventory, enabled);
            beforeObservationReturns?.Invoke();
            LastObservedSetting = enabled;
            Interlocked.Increment(ref Observations);
            return result;
        }
        public OrphanPatchOutcome Reconcile(string root, string dataRoot)
        {
            Interlocked.Increment(ref Reconciliations);
            return realReconcile ? OrphanPatchAutoStop.Reconcile(root, dataRoot, fixture: true) :
                OrphanPatchOutcome.Empty(new([], []));
        }
    }

    void SetNeonOrphanProbe(RecordingOrphanBackend? backend)
    {
        neonTestOrphanBackend = backend;
        neonTestOrphanDelay = backend == null ? null : TimeSpan.Zero;
    }

    internal async Task CheckNeonScanQueueAsync(string output, string? probe = null)
    {
        string parent = Directory.CreateTempSubdirectory("spire-root-session-").FullName;
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        var results = new List<string>();
        void Check(bool ok, string description)
        {
            results.Add((ok ? "PASS " : "FAIL ") + description);
            File.WriteAllLines(output, results);
            if (!ok) throw new InvalidOperationException(description);
        }

        static void AddMod(string root, string id)
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "mods", id)).FullName;
            File.WriteAllText(Path.Combine(folder, id + ".dll"), "fixture");
            File.WriteAllText(Path.Combine(folder, id + ".json"),
                JsonSerializer.Serialize(new { id, name = id, version = "1.0", has_dll = true }));
        }

        string CreateGame(string name)
        {
            string root = Directory.CreateDirectory(Path.Combine(parent, name)).FullName;
            File.WriteAllText(Path.Combine(root, "SlayTheSpire2.exe"), "");
            File.WriteAllText(Path.Combine(root, ".spirepatch-fixture"), "isolated");
            Directory.CreateDirectory(Path.Combine(root, "data_sts2_windows_x86_64"));
            File.WriteAllText(Path.Combine(root, "data_sts2_windows_x86_64", "sts2.dll"), "sts2-fixture-0.111.0");
            AddMod(root, name);
            return root;
        }

        async Task Until(Func<bool> condition, string name)
        {
            var timer = Stopwatch.StartNew();
            while (!condition())
            {
                if (timer.Elapsed > TimeSpan.FromSeconds(20)) throw new TimeoutException($"{name} root={selectedInstallRoot} epoch={neonRootEpoch} watch={modFileWatcher.CurrentRoot} generation={modFileWatcher.ChangeVersion} busy={busy} writing={transactionWriting} scanning={neonScanning} dirty={modInventoryDirty} lifecycle={lifecycleStatus} mod={modStatus}");
                await Task.Delay(20);
            }
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        static IEnumerable<Button> Buttons(DependencyObject node)
        {
            if (node is Button button) yield return button;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                foreach (var child in Buttons(VisualTreeHelper.GetChild(node, i))) yield return child;
        }

        void Click(string label)
        {
            UpdateLayout();
            var btn = Buttons(this).Single(b => b.IsVisible && Equals(b.Content, label));
            if (!btn.IsEnabled) throw new InvalidOperationException("Disabled fixture button " + label);
            btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, btn));
        }

        bool Displayed(string root, string id) =>
            neonWorkbenchView!.CurrentSnapshot is { } snap && snap.GameRoot == root && snap.AllRows.Any(row => row.Mod.Id == id);

        void Pick(string root)
        {
            ShowNeonGameRootPickerModal([new(root, "session fixture")]);
            Click("使用此目录");
        }

        bool Has(string id) => modInventory?.Mods.Any(m => m.Id == id) == true;
        async Task Select(string root)
        {
            Pick(root);
            string id = Path.GetFileName(root);
            await Until(() => !busy && Has(id) && !modInventoryDirty, "select " + id);
            await Until(() => Displayed(root, id), "picker projection " + id);
            Check(Displayed(root, id), "picker displayed " + id);
        }

        try
        {
            string a = CreateGame("Alpha"), b = CreateGame("Bravo");
            neonFixtureDataRoot = Directory.CreateDirectory(Path.Combine(parent, "manager")).FullName;
            neonOverrideLifecycleEvidence = LifecycleEvidenceSource.Empty;
            ChangeUiTheme(UiThemes.Neon);
            async Task CheckHeldWatch()
            {
                string game = CreateGame("HeldQuiet");
                await Select(game);
                var backend = new RecordingOrphanBackend();
                SetNeonOrphanProbe(backend);
                var arrived = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void RecordQuiet(object? sender, ModFileWatchQuietEventArgs quiet)
                {
                    if (quiet.Root == game) arrived.TrySetResult();
                }
                modFileWatcher.QuietPeriodElapsed += RecordQuiet;
                neonTestHoldRescan = true;
                try
                {
                    File.WriteAllText(Path.Combine(game, "mods", "external.txt"), "native change");
                    await arrived.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    Check(!busy && !transactionWriting && activeNeonRequest == null &&
                        pendingNeonRequest?.Quiet != null && backend.Scans == 0,
                        $"held native quiet only queued; busy={busy} writing={transactionWriting} active={activeNeonRequest} pending={pendingNeonRequest} scans={backend.Scans}");
                    await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true, userInitiated: true);
                    Check(pendingNeonRequest?.Quiet != null && backend.Scans == 0 && !modInventoryDirty,
                        "explicit manual scan ran while the fixture kept native quiet queued");
                }
                finally
                {
                    modFileWatcher.QuietPeriodElapsed -= RecordQuiet;
                    neonTestHoldRescan = false;
                    NeonSchedulePendingRescan();
                }
                await Until(() => activeNeonRequest == null && !neonRescanPending, "held quiet released");
            }

            async Task CheckCoveredQuiet(bool warn = false)
            {
                string game = CreateGame(warn ? "CoveredQuietNotice" : "CoveredQuiet");
                await Select(game);
                OrphanPatchAutoStop.SetEnabled(NeonDataRoot, true);
                OrphanPatchAutoStop.Observe(game, NeonDataRoot, modInventory!);
                bool observed = false;
                var backend = new RecordingOrphanBackend(beforeObservationReturns: () =>
                {
                    observed = true;
                    if (warn) throw new InvalidOperationException("covered fixture observation failure");
                });
                SetNeonOrphanProbe(backend);
                var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var publish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                neonTestHoldRescan = true;
                neonTestBeforeFullScanPublish = _ => { read.TrySetResult(); return publish.Task; };
                try
                {
                    File.WriteAllText(Path.Combine(game, "mods", "external.txt"), "native change");
                    await Until(() => modInventoryDirty, "covered quiet change observed");
                    var manual = RefreshNeonFullScanAndHealthAsync(includeLifecycle: true, userInitiated: true);
                    await Until(() => read.Task.IsCompleted && pendingNeonRequest?.Quiet != null, "covered quiet queued in full scan");
                    publish.SetResult();
                    await manual.WaitAsync(TimeSpan.FromSeconds(10));
                    long before = neonSnapshotRequest;

                    neonTestHoldRescan = false;
                    await DrainNeonWorkAsync();
                    await Until(() => !busy && activeNeonRequest == null && !neonRescanPending, "covered quiet drained");
                    Check(observed && backend.Scans == 0 && backend.Reconciliations == 0 &&
                        !transactionWriting && !modInventoryDirty && HasValidLifecycleReport,
                        $"manual scan covered quiet; observations={backend.Observations} scans={backend.Scans} health={HasValidLifecycleReport}");
                    long requests = neonSnapshotRequest - before;
                    if (warn)
                        Check(requests > 0 && orphanPatchNotice?.Contains("covered fixture observation failure") == true,
                            $"covered quiet with warning still requests a projection; requests={requests}, notice={orphanPatchNotice}");
                    else
                        Check(requests == 0, $"covered quiet with no changes requests zero projections; requests={requests}");
                }
                finally
                {
                    publish.TrySetResult();
                    neonTestBeforeFullScanPublish = null;
                    neonTestHoldRescan = false;
                    SetNeonOrphanProbe(null);
                    NeonSchedulePendingRescan();
                }
            }

            async Task CheckUnscopedRootOwner()
            {
                string game = CreateGame("UnscopedRootOwner");
                await Select(game);
                using var release = new ManualResetEventSlim();
                var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var holder = Task.Run(() => GameEnvironment.WithLock(game, () =>
                {
                    held.TrySetResult();
                    return release.Wait(TimeSpan.FromSeconds(30));
                }));
                try
                {
                    await held.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Exception? recoveryError = null;
                    var timer = Stopwatch.StartNew();
                    try { await NeonRecoverTransactionsAsync(game); }
                    catch (Exception error) { recoveryError = error; }
                    Check(!NeonRecoveryBlocked(game) && recoveryError is TimeoutException &&
                        timer.Elapsed >= TimeSpan.FromSeconds(11.5) && timer.Elapsed < TimeSpan.FromSeconds(15) &&
                        !release.IsSet && !holder.IsCompleted,
                        $"same-process unscoped owner: recovery retryable after bounded local wait; elapsedMs={timer.ElapsedMilliseconds} error={recoveryError?.Message} blocked={NeonRecoveryBlocked(game)} warning={NeonRecoveryWarning(game)}");

                    timer.Restart();
                    bool entered = false, rejected = false;
                    try { GameEnvironment.WithLock(game, () => entered = true); }
                    catch (TimeoutException) { rejected = true; }
                    Check(Dispatcher.CheckAccess() && rejected && !entered && timer.Elapsed < TimeSpan.FromSeconds(1),
                        $"unscoped Dispatcher promptly rejected while the local owner held the gate; elapsedMs={timer.ElapsedMilliseconds}");

                    var contended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var waiter = Task.Run(() => WithNeonRecoveryIo(game,
                        () => GameEnvironment.WithLock(game, () => true), () => contended.TrySetResult()));
                    await contended.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Check(!waiter.IsCompleted, "scoped worker actually waited behind the unscoped owner");
                    release.Set();
                    Check(await waiter.WaitAsync(TimeSpan.FromSeconds(3)),
                        "scoped worker entered reentrantly after the unscoped owner released");
                }
                finally
                {
                    release.Set();
                    await holder.WaitAsync(TimeSpan.FromSeconds(5));
                }
                await NeonRecoverTransactionsAsync(game);
                Check(NeonRecoveryChecked(game) && NeonCanWrite(game), "retry established both recovery checks after transient local contention");
            }

            async Task CheckSingleTrack(bool write)
            {
                string game = CreateGame(write ? "SingleTrackWrite" : "SingleTrackRead");
                AddMod(game, "HextechRunes");
                AddMod(game, "LargeHealDisplayFix");
                await Select(game);
                OrphanPatchAutoStop.SetEnabled(NeonDataRoot, write);
                OrphanPatchAutoStop.Observe(game, NeonDataRoot, modInventory!, write);
                var backend = new RecordingOrphanBackend(realReconcile: write);
                SetNeonOrphanProbe(backend);
                var oldHealth = lifecycleReport;
                int recoveries = 0, reads = 0, readsAfterWrite = 0;
                var view = neonWorkbenchView!;
                long oldCacheRevision = neonRecoveryRevision;
                neonTestRecoveryStarted = root => { if (root == game) recoveries++; };
                neonTestScanOverride = root =>
                {
                    var inventory = ModManager.Scan(root);
                    if (root == game)
                    {
                        Interlocked.Increment(ref reads);
                        if (inventory.Mods.Any(m => m.Id == "LargeHealDisplayFix" && !m.Enabled))
                            Interlocked.Increment(ref readsAfterWrite);
                    }
                    return inventory;
                };
                busy = true;
                try
                {
                    Directory.Move(Path.Combine(game, "mods", "HextechRunes"), Path.Combine(parent, "removed-" + Path.GetFileName(game)));
                    await Until(() => pendingNeonRequest?.Quiet != null, "native quiet behind busy owner");
                    await RequestNeonWork(NeonScanWork.Health);
                    Check(pendingNeonRequest?.Work.HasFlag(NeonScanWork.Catalog | NeonScanWork.Watch) == true,
                        "native Watch and catalog work merged before the queue drained");
                    busy = false;
                    await Until(() => !busy && activeNeonRequest == null && !neonRescanPending && !modInventoryDirty,
                        "merged scan published");
                    if (!write)
                    {
                        Check(recoveries == 1 && reads + backend.Scans == 1 && backend.Observations == 1 &&
                            backend.LastObservedSetting == false && backend.Reconciliations == 0 &&
                            !Has("HextechRunes") && HasValidLifecycleReport,
                            $"merged Watch + Health: recoveries={recoveries}, scans={reads + backend.Scans}, observations={backend.Observations}, writes={backend.Reconciliations}");
                    }
                    else
                    {
                        string vault = Path.Combine(game, ModManager.StorageName);
                        var snapshot = view.CurrentSnapshot!;
                        var patch = snapshot.AllCatalogPatches.Single(p => p.PatchId == "LargeHealDisplayFix");
                        Check(backend.Reconciliations == 1 && readsAfterWrite > 0 &&
                            modInventory!.Mods.Single(m => m.Id == "LargeHealDisplayFix").Enabled == false &&
                            patch.InstalledMod is { Enabled: false } && patch.ScanState?.Status == "已停用",
                            $"real reconcile published disabled patch: writes={backend.Reconciliations}, postwrite reads={readsAfterWrite}, projected={patch.ScanState?.Status}");
                        Check(!File.Exists(Path.Combine(game, "mods", "LargeHealDisplayFix", "LargeHealDisplayFix.json")) &&
                            Directory.EnumerateFiles(vault, "记录.json", SearchOption.AllDirectories).Any(receipt =>
                            {
                                using var record = JsonDocument.Parse(File.ReadAllText(receipt));
                                return record.RootElement.GetProperty("Status").GetString() == "disabled" &&
                                    record.RootElement.GetProperty("ModId").GetString() == "LargeHealDisplayFix" &&
                                    File.Exists(Path.Combine(Path.GetDirectoryName(receipt)!, "内容", "LargeHealDisplayFix.json"));
                            }), "real reconcile stored the disabled receipt and payload");
                        Check(oldHealth != null && lifecycleReport == null && lifecycleStale && !snapshot.IsLifecycleHealthValid &&
                            neonRecoveryRevision > oldCacheRevision,
                            "real reconcile invalidated pre-write health and recovery cache");
                        Check(orphanPatchNotice?.Contains("已自动停用") == true && neonActivityLog.Any(x => x.Text == orphanPatchNotice) &&
                            WorkbenchText(view.ToastRackControl).Contains("已自动停用"),
                            $"real reconcile published notice, activity and toast: {orphanPatchNotice}");
                    }
                }
                finally
                {
                    busy = false;
                    neonTestRecoveryStarted = null;
                    neonTestScanOverride = null;
                    SetNeonOrphanProbe(null);
                }
            }

            async Task CheckQuietDispatchGeneration()
            {
                string game = CreateGame("QuietDispatchGeneration");
                await Select(game);
                var backend = new RecordingOrphanBackend();
                SetNeonOrphanProbe(backend);
                neonTestScanDelayMs = 300;
                var read = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var publish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                neonTestBeforeFullScanPublish = _ => { read.TrySetResult(); return publish.Task; };
                busy = true;
                try
                {
                    File.WriteAllText(Path.Combine(game, "mods", "external.txt"), "native change");
                    await Until(() => pendingNeonRequest?.Quiet != null, "original quiet queued");
                    var quiet = pendingNeonRequest!.Quiet!;
                    await RequestNeonWork(NeonScanWork.Catalog);
                    // Invoke the posted drain synchronously up to its injected delay,
                    // then advance the watcher before that drain can read the tree.
                    busy = false;
                    var drain = DrainNeonWorkAsync();
                    Check(neonScanning, "merged work started before the generation advanced");
                    modFileWatcher.SimulateBufferOverflowForTests(game);
                    await read.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Check(modFileWatcher.ChangeVersion > quiet.Version && backend.Observations == 0,
                        $"queued quiet did not observe a newer generation: quiet={quiet.Version}, current={modFileWatcher.ChangeVersion}, observations={backend.Observations}");
                    publish.SetResult();
                    await drain.WaitAsync(TimeSpan.FromSeconds(10));
                }
                finally
                {
                    busy = false;
                    publish.TrySetResult();
                    neonTestScanDelayMs = 0;
                    neonTestBeforeFullScanPublish = null;
                    SetNeonOrphanProbe(null);
                }
            }

            static string WorkbenchText(DependencyObject root)
            {
                string text = root is TextBlock block ? block.Text : "";
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                    text += WorkbenchText(VisualTreeHelper.GetChild(root, i));
                return text;
            }

            async Task CheckPreviewWindow()
            {
                await Select(a);
                var original = modInventory!.Mods.Single(m => m.Id == "Alpha");
                var view = neonWorkbenchView!;
                foreach (bool writing in new[] { false, true })
                {
                    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    neonTestBeforePreviewGameCheck = () => { entered.TrySetResult(); return release.Task; };
                    var preview = NeonPreviewToggleModAsync(original);
                    try
                    {
                        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        busy = !writing;
                        transactionWriting = writing;
                        release.SetResult();
                        await preview.WaitAsync(TimeSpan.FromSeconds(10));
                        string message = WorkbenchText(view.ToastRackControl);
                        Check(!view.IsModalOpen && message.Contains("完成后请重新打开此 MOD 的启停预览") &&
                            message.Contains(writing ? "正在写入文件" : "正在处理其他操作"),
                            $"preview after game-check await refused occupied state: writing={writing}, modal={view.IsModalOpen}, toast={message}");
                    }
                    finally
                    {
                        release.TrySetResult();
                        busy = false;
                        transactionWriting = false;
                        neonTestBeforePreviewGameCheck = null;
                    }
                }
                var checkedGame = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                neonTestBeforePreviewGameCheck = () => { checkedGame.TrySetResult(); return resume.Task; };
                var oldPreview = NeonPreviewToggleModAsync(original);
                try
                {
                    await checkedGame.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await Select(b);
                    await Select(a);
                    resume.SetResult();
                    await oldPreview.WaitAsync(TimeSpan.FromSeconds(10));
                    Check(!view.IsModalOpen && !busy, "preview from the first A session was discarded after A -> B -> A");
                }
                finally
                {
                    resume.TrySetResult();
                    neonTestBeforePreviewGameCheck = null;
                }
            }

            async Task CheckCoopBusyFeedback()
            {
                await Select(a);
                string peerPath = WriteFixtureCoopPeerSnapshot(NeonDataRoot, report!, modInventory!);
                await NeonLoadCoopPeerPathAsync(peerPath, "fixture original peer");
                var savedRows = coopRows;
                string? savedLabel = neonCoopPeerLabel;
                Check(savedRows != null && savedLabel == "fixture original peer", "fixture loaded a valid coop comparison");
                var view = neonWorkbenchView!;

                static bool HasAmberDot(DependencyObject node)
                {
                    if (node is System.Windows.Shapes.Ellipse dot && ReferenceEquals(dot.Fill, NeonPalette.ToastWarnDot))
                        return true;
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                        if (HasAmberDot(VisualTreeHelper.GetChild(node, i))) return true;
                    return false;
                }

                foreach (bool writing in new[] { false, true })
                {
                    foreach (bool refresh in new[] { false, true })
                    {
                        view.ClearToasts();
                        busy = !writing;
                        transactionWriting = writing;
                        try
                        {
                            if (refresh) await NeonRefreshCoopComparisonAsync();
                            else await NeonLoadCoopPeerPathAsync(peerPath, "fixture replacement peer");
                            string toast = WorkbenchText(view.ToastRackControl);
                            string cause = writing ? "正在写入文件" : "正在处理其他操作";
                            string retry = refresh ? "重新刷新联机比对" : "重新导入队友清单";
                            Check(HasAmberDot(view.ToastRackControl) && toast.Contains(cause) &&
                                toast.Contains("完成后请" + retry) && ReferenceEquals(savedRows, coopRows) &&
                                neonCoopPeerLabel == savedLabel && busy == !writing && transactionWriting == writing,
                                $"coop occupied guard: refresh={refresh}, writing={writing}, amber={HasAmberDot(view.ToastRackControl)}, toast={toast}");
                        }
                        finally { transactionWriting = false; busy = false; }
                    }
                }
                await NeonLoadCoopPeerPathAsync(peerPath, "fixture replacement peer");
                Check(neonCoopPeerLabel == "fixture replacement peer" && !ReferenceEquals(savedRows, coopRows),
                    "coop import applies when the user retries after the owner releases");
                await NeonRefreshCoopComparisonAsync();
                Check(WorkbenchText(view.ToastRackControl).Contains("已重新扫描本机并刷新联机差异比对"),
                    "coop refresh completes after the owner releases");
            }

            if (probe is null or "--probe-single-track") await CheckSingleTrack(write: false);
            if (probe is null or "--probe-postwrite-read") await CheckSingleTrack(write: true);
            if (probe is null or "--probe-preview-window") await CheckPreviewWindow();
            if (probe is null or "--probe-quiet-generation") await CheckQuietDispatchGeneration();
            if (probe is null or "--probe-watch-hold") await CheckHeldWatch();
            if (probe is null or "--probe-covered-quiet") await CheckCoveredQuiet();
            if (probe is null or "--probe-covered-notice") await CheckCoveredQuiet(warn: true);
            if (probe is null or "--probe-coop-busy") await CheckCoopBusyFeedback();
            if (probe is null or "--probe-local-recovery-lock") await CheckUnscopedRootOwner();
            if (probe != null) return;

            async Task CheckWatcher(bool enabled)
            {
                string game = CreateGame(enabled ? "EnabledWatch" : "DisabledWatch");
                AddMod(game, "HextechRunes");
                AddMod(game, "LargeHealDisplayFix");
                var backend = new RecordingOrphanBackend();
                SetNeonOrphanProbe(backend);
                OrphanPatchAutoStop.SetEnabled(NeonDataRoot, enabled);
                await Select(game);
                Check(backend.Scans == 0 && backend.Observations == 0, "directory selection did not enter orphan workflow");
                OrphanPatchAutoStop.Observe(game, NeonDataRoot, modInventory!, enabled);
                string patch = Path.Combine(game, "mods", "LargeHealDisplayFix", "LargeHealDisplayFix.dll");
                string before = Catalog.Hash(patch);
                Directory.Move(Path.Combine(game, "mods", "HextechRunes"), Path.Combine(parent, "removed-" + enabled));
                await Until(() => !busy && backend.Observations > 0 && !Has("HextechRunes") && !modInventoryDirty,
                    "quiet watcher publishes after removal");
                Check(backend.LastObservedSetting == enabled && backend.Reconciliations == (enabled ? 1 : 0) && Has("LargeHealDisplayFix") &&
                    Catalog.Hash(patch) == before, $"native quiet watcher: enabled={enabled}, controlled reconciliations={backend.Reconciliations}");
                int scans = backend.Scans, observed = backend.Observations, reconciled = backend.Reconciliations;
                var previous = modInventory;
                Click("刷新扫描");
                await Until(() => !busy && !ReferenceEquals(previous, modInventory), "manual scan after removal");
                await RefreshModsAsync();
                Check(backend.Scans == scans && backend.Observations == observed && backend.Reconciliations == reconciled,
                    $"manual scan bypassed orphan workflow, enabled={enabled}");
            }

            async Task PickDuringFullScan(bool returnToA)
            {
                await Select(a);
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var origin = NeonCaptureScanStamp(a);
                var visits = new List<NeonScanStamp>();
                bool obsoleteResultVisible = false;
                neonTestBeforeFullScanPublish = stamp =>
                {
                    visits.Add(stamp);
                    if (stamp.RootEpoch != origin.RootEpoch)
                    {
                        obsoleteResultVisible |= report != null || lifecycleReport != null || Has("Alpha");
                        return Task.CompletedTask;
                    }
                    entered.TrySetResult();
                    return release.Task;
                };
                try
                {
                    Click("刷新扫描");
                    await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    Check(busy && neonScanning && !transactionWriting, "A full scan paused after physical read and before publication");
                    Pick(b);
                    if (returnToA) Pick(a);
                    string expected = returnToA ? a : b;
                    long epoch = Volatile.Read(ref neonRootEpoch);
                    Check(selectedInstallRoot == expected && epoch != origin.RootEpoch && report == null && lifecycleReport == null,
                        "picker cleared old reports and selected the new session while A was busy");
                    // Leave B completely alone in the primary A -> B acceptance case.
                    // Only ABA adds a competing lower-strength request.
                    if (returnToA) await RefreshNeonFullScanAndHealthAsync(includeLifecycle: false);
                    release.SetResult();
                    await Until(() => !busy && Has(Path.GetFileName(expected)) && !modInventoryDirty, "replacement inventory");
                    Check(NeonRecoveryChecked(expected) && !NeonRecoveryBlocked(expected) && modInventory!.Issues.Count == 0,
                        "replacement has no recovery or inventory gate blocking health");
                    var snapshot = neonWorkbenchView!.CurrentSnapshot;
                    Check(report is { InventoryComplete: true } && report.Directory == expected && report.Patches.Count > 0 &&
                        HasValidLifecycleReport && lifecycleReport!.Root == expected && !lifecycleStale &&
                        snapshot?.GameRoot == expected && snapshot.IsPatchScanValid && snapshot.IsLifecycleHealthValid,
                        $"picker completed catalog+health for {Path.GetFileName(expected)}: inventory={modInventory?.Mods.Count}, catalog={report?.Directory}, health={lifecycleReport?.Root}, stale={lifecycleStale}");
                    Check(!obsoleteResultVisible && visits.Count == 2 && visits[0] == origin &&
                        visits[1].Root == expected && visits[1].RootEpoch == epoch,
                        "only the newest selected session ran the replacement full scan; A did not publish");
                }
                finally { release.TrySetResult(); neonTestBeforeFullScanPublish = null; }
            }

            Check(OrphanPatchAutoStop.Enabled(NeonDataRoot), "isolated default auto-stop is enabled");
            async Task CheckObservationGate(bool recovery)
            {
                string game = CreateGame(recovery ? "RecoveryGate" : "GenerationGate");
                AddMod(game, "HextechRunes");
                AddMod(game, "LargeHealDisplayFix");
                await Select(game);
                OrphanPatchAutoStop.SetEnabled(NeonDataRoot, true);
                OrphanPatchAutoStop.Observe(game, NeonDataRoot, modInventory!, true);
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var backend = new RecordingOrphanBackend(beforeObservationReturns: () =>
                {
                    if (entered.TrySetResult())
                        release.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
                });
                SetNeonOrphanProbe(backend);
                Directory.Move(Path.Combine(game, "mods", "HextechRunes"), Path.Combine(parent, "removed-gate-" + recovery));
                try
                {
                    await Until(() => entered.Task.IsCompleted, "watch observed candidate before confirmation");
                    if (recovery)
                        NeonSetRecoveryFailure(game, NeonZipRecoveryKind, NeonZipLogDirectory, "injected unresolved recovery");
                    else
                    {
                        int observedGeneration = modFileWatcher.ChangeVersion;
                        AddMod(game, "NextGeneration");
                        await Until(() => modFileWatcher.ChangeVersion > observedGeneration,
                            "native generation advanced during candidate observation");
                    }
                }
                finally { release.TrySetResult(); }
                await Until(() => !busy && backend.Observations > 0, "guarded watch completed");
                Check(backend.Reconciliations == 0 && Has("LargeHealDisplayFix"),
                    recovery ? "unresolved recovery vetoed reconciliation" : "superseded watch generation did not reconcile");
            }

            // Enter through the picker. Force the projection to reacquire its recovery cache
            // at phase two, and hold the *real* snapshot List mutex until history either
            // queues behind it or reports the original fail-fast directory-lock error.
            string lockGame = CreateGame("HistoryOverlap");
            using (var releaseCache = new ManualResetEventSlim())
            {
                var cacheOwned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var contended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                neonTestHistoryContended = () => contended.TrySetResult();
                neonTestBeforeHistory = async () =>
                {
                    neonTestCacheLocked = () =>
                    {
                        cacheOwned.TrySetResult();
                        if (!releaseCache.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException("fixture cache release");
                    };
                    InvalidateNeonRecoveryCache();
                    RefreshNeonWorkbench(preserveViewport: true);
                    await cacheOwned.Task.WaitAsync(TimeSpan.FromSeconds(8));
                };
                try
                {
                    Pick(lockGame);
                    await cacheOwned.Task.WaitAsync(TimeSpan.FromSeconds(10));
                    await Until(() => contended.Task.IsCompleted || lifecycleStatus.Contains("另一个管理器"), "history versus snapshot List");
                    bool uiEntered = false, uiRejected = false;
                    try { WithNeonRecoveryIo(lockGame, () => uiEntered = true); }
                    catch (TimeoutException) { uiRejected = true; }
                    Check(Dispatcher.CheckAccess() && uiRejected && !uiEntered && !releaseCache.IsSet,
                        "the dispatcher rejected competing local IO while the worker still held the root");
                    var independent = await Task.Run(() => WithNeonRecoveryIo(b, () =>
                        WithNeonRecoveryIo(b, () => ModHistory.CompareAndStore(b, NeonDataRoot))))
                        .WaitAsync(TimeSpan.FromSeconds(4));
                    Check(independent != null, "a different root completed nested history while this root remained held");
                    Check(contended.Task.IsCompleted && !lifecycleStatus.Contains("另一个管理器"),
                        $"same-root history waited for real snapshot List; root={selectedInstallRoot} epoch={neonRootEpoch} generation={modFileWatcher.ChangeVersion} lifecycle={lifecycleStatus}");
                }
                finally
                {
                    neonTestCacheLocked = null;
                    neonTestBeforeHistory = null;
                    neonTestHistoryContended = null;
                    releaseCache.Set();
                }
            }
            await Until(() => !busy && Displayed(lockGame, "HistoryOverlap") && HasValidLifecycleReport && !lifecycleStale,
                "health after releasing projected List");
            Check(lifecycleReport!.Root == lockGame, "picker published this root's health after local lock release");
            // A separate process holds the unchanged public directory mutex. Only
            // same-process work should have been scheduled by our local gate.
            string foreignRoot = CreateGame("ForeignOwner");
            var start = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                RedirectStandardInput = true
            };
            start.Environment["SPIRE_FIXTURE_MUTEX"] = GameEnvironment.MutexName(foreignRoot);
            foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-Command",
                "$m=[Threading.Mutex]::new($false,$env:SPIRE_FIXTURE_MUTEX); " +
                "if(!$m.WaitOne(0)){exit 2}; try {[Console]::WriteLine('held'); [Console]::In.ReadLine() | Out-Null} finally {$m.ReleaseMutex(); $m.Dispose()}" })
                start.ArgumentList.Add(arg);
            using (var foreign = new Process { StartInfo = start })
            {
                bool started = false;
                neonTestBeforeHistory = async () =>
                {
                    started = foreign.Start();
                    if (await foreign.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(8)) != "held")
                        throw new InvalidOperationException("foreign fixture could not acquire mutex");
                };
                try
                {
                    Pick(foreignRoot);
                    await Until(() => !busy && modInventoryDirty && lifecycleStatus.Contains("另一个管理器"), "foreign directory lock feedback");
                    Check(started && !HasValidLifecycleReport && !foreign.HasExited,
                        "real external owner gets fail-fast feedback without valid health or delayed write");
                    Exception? recoveryError = null;
                    var recoveryTimer = Stopwatch.StartNew();
                    try { await NeonRecoverTransactionsAsync(foreignRoot); }
                    catch (Exception error) { recoveryError = error; }
                    Check(recoveryError?.Message == "另一个管理器正在处理此目录，请稍后重试。" &&
                        recoveryTimer.Elapsed < TimeSpan.FromSeconds(2) && !NeonRecoveryBlocked(foreignRoot) &&
                        !HasValidLifecycleReport && !foreign.HasExited,
                        $"foreign owner rejected recovery promptly without setting a recovery block; elapsedMs={recoveryTimer.ElapsedMilliseconds} error={recoveryError?.Message} blocked={NeonRecoveryBlocked(foreignRoot)}");
                }
                finally
                {
                    neonTestBeforeHistory = null;
                    if (started && !foreign.HasExited)
                    {
                        foreign.StandardInput.Close();
                        try { await foreign.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(3)); }
                        catch (TimeoutException) { foreign.Kill(); throw; }
                    }
                }
            }
            Click("刷新扫描");
            await Until(() => !busy && !modInventoryDirty && HasValidLifecycleReport && !lifecycleStale, "manual retry after external exit");
            Check(lifecycleReport!.Root == foreignRoot, "manual retry after the foreign owner exited restored health");
            ModWatchQuietChecks.Run(a, b, Check);
            await CheckWatcher(true);
            await CheckWatcher(false);
            await CheckObservationGate(true);
            await CheckObservationGate(false);
            SetNeonOrphanProbe(null);
            foreach (string root in new[] { a, b })
            {
                Check(ModManager.Scan(root).Issues.Count == 0 && Catalog.Scan(root).InventoryComplete,
                    "full-scan fixture passes health inventory gates: " + Path.GetFileName(root));
            }
            await PickDuringFullScan(false);
            await PickDuringFullScan(true);

            // A read-only catalog can certify the same generation after the quiet request was accepted.
            // Publishing that list must not consume the watcher's separate observation.
            string overlap = CreateGame("ReadWhileQuiet");
            AddMod(overlap, "HextechRunes");
            AddMod(overlap, "LargeHealDisplayFix");
            await Select(overlap);
            OrphanPatchAutoStop.SetEnabled(NeonDataRoot, true);
            OrphanPatchAutoStop.Observe(overlap, NeonDataRoot, modInventory!, true);
            var concurrentObserver = new RecordingOrphanBackend();
            SetNeonOrphanProbe(concurrentObserver);
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allowPublish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            neonTestBeforeFullScanPublish = _ => { ready.TrySetResult(); return allowPublish.Task; };
            try
            {
                Directory.Move(Path.Combine(overlap, "mods", "HextechRunes"), Path.Combine(parent, "removed-overlap"));
                await Until(() => modInventoryDirty && modFileWatcher.ChangeVersion > modInventoryCleanVersion, "native change before quiet");
                Click("刷新扫描");
                await Until(() => ready.Task.IsCompleted && pendingNeonRequest?.Quiet != null, "quiet accepted during read-only scan");
                Check(neonScanning && concurrentObserver.Observations == 0, "catalog reader owns busy; native observation pending");
            }
            finally { allowPublish.TrySetResult(); neonTestBeforeFullScanPublish = null; }
            await Until(() => !busy && activeNeonRequest == null && !neonRescanPending, "catalog and queued quiet released");
            Check(concurrentObserver.Observations == 1 && concurrentObserver.Reconciliations == 1,
                "publishing the same generation did not consume a queued native removal");

            // An unrelated busy owner releases without calling a scan or rendering another snapshot.
            string merged = CreateGame("MergedWatch");
            AddMod(merged, "HextechRunes");
            AddMod(merged, "LargeHealDisplayFix");
            await Select(merged);
            OrphanPatchAutoStop.SetEnabled(NeonDataRoot, true);
            OrphanPatchAutoStop.Observe(merged, NeonDataRoot, modInventory!, true);
            var combined = new RecordingOrphanBackend();
            SetNeonOrphanProbe(combined);
            busy = true;
            try
            {
                Directory.Move(Path.Combine(merged, "mods", "HextechRunes"), Path.Combine(parent, "removed-merged"));
                await Until(() => pendingNeonRequest?.Quiet != null, "native watch queued behind unrelated busy owner");
                Pick(merged);
                Check(pendingNeonRequest is { } queued && queued.Work.HasFlag(NeonScanWork.Directory | NeonScanWork.Watch) &&
                    combined.Scans == 0, "same session retains watcher reconciliation and full directory health");
            }
            finally { busy = false; }
            Check(neonDrainPosted, "busy release posted the queued dispatcher callback synchronously");
            await Until(() => !busy && !neonRescanPending && combined.Reconciliations == 1 &&
                !Has("HextechRunes") && HasValidLifecycleReport && lifecycleReport!.Root == merged &&
                neonWorkbenchView!.CurrentSnapshot?.IsLifecycleHealthValid == true, "merged observation then full health");

            // Hold the UI continuation after A's physical read has released the IO lock.
            // B can therefore finish using its actual picker before the old result tries to publish.
            await Select(a);
            var held = new PausePublication();
            var oldContext = SynchronizationContext.Current;
            var allowRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            neonTestScanOverride = root =>
            {
                allowRead.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
                return ModManager.Scan(root);
            };
            Task<bool> late;
            try
            {
                SynchronizationContext.SetSynchronizationContext(held);
                late = NeonScanAndPublishAsync(a);
            }
            finally { SynchronizationContext.SetSynchronizationContext(oldContext); allowRead.TrySetResult(); }
            var releasePublication = await held.Ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
            neonTestScanOverride = null;
            ModInventory? savedInventory;
            PatchLifecycleReport? savedHealth;
            try
            {
                await Select(b);
                savedInventory = modInventory;
                savedHealth = lifecycleReport;
            }
            finally { releasePublication(); }
            Check(!await late && ReferenceEquals(savedInventory, modInventory) && ReferenceEquals(savedHealth, lifecycleReport) &&
                HasValidLifecycleReport && !modInventoryDirty && !neonRescanPending && Displayed(b, "Bravo"),
                "A publication resumed after B displayed cannot replace B inventory or health or schedule a scan");

            // Hold a native watch refresh after its physical read and before Observe or Reconcile.
            string watched = CreateGame("BusyWatch");
            AddMod(watched, "HextechRunes");
            AddMod(watched, "LargeHealDisplayFix");
            OrphanPatchAutoStop.SetEnabled(NeonDataRoot, true);
            await Select(watched);
            OrphanPatchAutoStop.Observe(watched, NeonDataRoot, modInventory!, true);
            var enteredRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var oldQuiet = new TaskCompletionSource<ModFileWatchQuietEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            var oldChange = new TaskCompletionSource<ModFileChangeEventArgs>(TaskCreationOptions.RunContinuationsAsynchronously);
            void SaveQuiet(object? sender, ModFileWatchQuietEventArgs e) { if (e.Root == watched) oldQuiet.TrySetResult(e); }
            void SaveChange(object? sender, ModFileChangeEventArgs e) { if (e.Root == watched) oldChange.TrySetResult(e); }
            modFileWatcher.QuietPeriodElapsed += SaveQuiet;
            modFileWatcher.ChangeDetected += SaveChange;
            var observer = new RecordingOrphanBackend(() =>
            {
                enteredRead.TrySetResult();
                releaseRead.Task.WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
            });
            SetNeonOrphanProbe(observer);
            try
            {
                Directory.Move(Path.Combine(watched, "mods", "HextechRunes"), Path.Combine(parent, "removed-busy"));
                await Until(() => enteredRead.Task.IsCompleted && oldQuiet.Task.IsCompleted && oldChange.Task.IsCompleted,
                    "native quiet read before observation");
                Check(busy && activeNeonRequest?.Work.HasFlag(NeonScanWork.Watch) == true,
                    "active Watch request owns its physical inventory read");
                // Seed only the outgoing view's transient animation, independently of the A/B scan tests.
                var view = neonWorkbenchView!;
                view.BeginInFlightToggle("BusyWatch", "BusyWatch", true, false, "fixture pending");
                Check(view.IsModToggleInFlight("BusyWatch") && view.IsVisualSortHoldActive, "old view owns animation and sort hold");
                Pick(b);
                Check(!view.IsModToggleInFlight("BusyWatch") && !view.IsVisualSortHoldActive,
                    "picker synchronously clears old animation and sort hold before replacement snapshot");
            }
            finally
            {
                modFileWatcher.QuietPeriodElapsed -= SaveQuiet;
                modFileWatcher.ChangeDetected -= SaveChange;
                releaseRead.TrySetResult();
            }
            await Until(() => !busy && Displayed(b, "Bravo") && HasValidLifecycleReport && lifecycleReport!.Root == b,
                "watch cancelled then replacement catalog and health");
            Check(observer.Observations == 0 && observer.Reconciliations == 0,
                "displaced watcher did not observe or reconcile either directory");
            await Select(watched);
            var stableHealth = lifecycleReport;
            var stableInventory = modInventory;
            int reads = observer.Scans;
            OnModWatchChangeDetected(modFileWatcher, await oldChange.Task);
            OnModWatchQuiet(modFileWatcher, await oldQuiet.Task);
            OnModWatchMonitoringFailed(modFileWatcher, new(watched, "obsolete failure") { Session = oldQuiet.Task.Result.Session });
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Check(!busy && !modInventoryDirty && !neonRescanPending && reads == observer.Scans &&
                ReferenceEquals(stableInventory, modInventory) && ReferenceEquals(stableHealth, lifecycleReport),
                "same path revisited rejects previous native session change, quiet and failure");
        }
        catch (Exception ex)
        {
            results.Add("ERROR " + ex);
            File.WriteAllLines(output, results);
            throw;
        }
        finally
        {
            CloseModWatch();
            results.Add("INFO retained fixture " + parent);
            File.WriteAllLines(output, results);
        }
    }
}
