using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SpirePatch;

public partial class MainWindow
{
    sealed record ToggleTraceEvent(double Ms, string Kind, string Detail);
    sealed record ToggleSample(double Ms, double X, double Width, int RowIndex, bool WatcherVisible, bool HealthValid);

    internal async Task CaptureNeonToggleReproAsync(string parent, string output, bool recordOnlyTrace = false)
    {
        parent = Path.GetFullPath(parent);
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);

        var checks = new List<string>();
        var traceLog = new StringBuilder();
        void LogTrace(string line) => traceLog.AppendLine(line);
        void Check(bool ok, string label)
        {
            string line = (ok ? "PASS " : "FAIL ") + label;
            checks.Add(line);
            LogTrace(line);
            if (!ok && !recordOnlyTrace)
                throw new InvalidOperationException("复测验证失败：" + label);
        }

        async Task Idle()
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            UpdateLayout();
        }

        double ReadKnobX(Border knob)
        {
            if (knob.RenderTransform is TransformGroup tg &&
                tg.Children.Count >= 2 &&
                tg.Children[1] is TranslateTransform tr)
                return tr.X;
            if (knob.RenderTransform is TranslateTransform t)
                return t.X;
            return double.NaN;
        }

        static int ReadRowIndex(NeonWorkbenchView view, string modId)
        {
            var stack = view.DeskContentControl;
            for (int i = 0; i < stack.Children.Count; i++)
            {
                if (stack.Children[i] is Border b && string.Equals(b.Tag as string, modId, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        Width = 1280;
        Height = 851;
        string root = await Setup64ModPage2FixtureAsync(parent);
        await Idle();

        var view = neonWorkbenchView!;
        var animPrefKey = SystemParameters.ClientAreaAnimationKey;
        view.Resources[animPrefKey] = true;
        view.ClearToasts();
        await Idle();

        var tracePath = Path.Combine(output, "toggle-repro-trace.txt");
        var reportPath = Path.Combine(output, "复测验收报告.txt");

        async Task<(List<ToggleTraceEvent> Events, List<ToggleSample> Samples)> RunTracedClickAsync(
            string scenarioName,
            string modId,
            int observeMs,
            bool simulateMouseLeaveOnShift,
            List<MotionFrame>? frameSink = null,
            double captureScale = 3.0,
            Action? observe = null)
        {
            var events = new List<ToggleTraceEvent>();
            var samples = new List<ToggleSample>();
            var sw = Stopwatch.StartNew();

            Border? trackedKnob = view.TryGetModRowToggleKnob(modId);
            void OnJelly(Border knob, string kind, bool fromOn, bool toOn, double x)
            {
                if (trackedKnob != null && !ReferenceEquals(knob, trackedKnob))
                {
                    var latestKnob = view.TryGetModRowToggleKnob(modId);
                    if (!ReferenceEquals(knob, latestKnob)) return;
                    trackedKnob = latestKnob;
                }
                events.Add(new(sw.Elapsed.TotalMilliseconds, "jelly:" + kind,
                    $"from={fromOn} to={toOn} x={x:F2}"));
            }
            void OnRow(string id, string kind)
            {
                if (!id.Equals(modId, StringComparison.OrdinalIgnoreCase)) return;
                events.Add(new(sw.Elapsed.TotalMilliseconds, "row:" + kind,
                    $"page={view.NeonCurrentModPage} idx={ReadRowIndex(view, modId)}"));
            }

            NeonMotion.DebugJellyEvent += OnJelly;
            view.DebugRowLifecycleEvent += OnRow;

            var capturedSnaps = frameSink != null
                ? new List<((byte[] Pixels, int Width, int Height, int Stride) Snap, double WallMs)>()
                : null;

            (byte[] Pixels, int Width, int Height, int Stride) SnapshotClient()
            {
                if (Content is not FrameworkElement rootEl)
                    throw new InvalidOperationException("Window Content is not FrameworkElement.");
                int w = Math.Max(2, (int)Math.Round(rootEl.ActualWidth));
                int h = Math.Max(2, (int)Math.Round(rootEl.ActualHeight));
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(rootEl);
                int stride = w * 4;
                var pixels = new byte[stride * h];
                rtb.CopyPixels(pixels, stride, 0);
                return (pixels, w, h, stride);
            }

            void RecordSample()
            {
                var k = view.TryGetModRowToggleKnob(modId);
                double x = k != null ? ReadKnobX(k) : double.NaN;
                double w = k != null ? (double.IsNaN(k.Width) ? NeonMotion.JellyKnobRestWidth : k.Width) : double.NaN;
                bool bannerVis = view.WatcherBannerControl.Visibility == Visibility.Visible;
                bool healthOk = view.CurrentSnapshot?.IsLifecycleHealthValid == true;
                samples.Add(new(sw.Elapsed.TotalMilliseconds, x, w, ReadRowIndex(view, modId), bannerVis, healthOk));
                if (capturedSnaps != null && sw.Elapsed.TotalMilliseconds <= observeMs * captureScale)
                    capturedSnaps.Add((SnapshotClient(), sw.Elapsed.TotalMilliseconds));
            }

            try
            {
                var btn = view.TryGetModRowToggleButton(modId)
                    ?? throw new InvalidOperationException("Missing toggle button for " + modId);
                RecordSample();

                // Realistic mouse press -> short hold -> release -> click
                var down = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                    Source = btn
                };
                btn.RaiseEvent(down);
                RecordSample();

                int pressHoldMs = (int)Math.Round(50 * captureScale);
                while (sw.Elapsed.TotalMilliseconds < pressHoldMs)
                {
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
                    await Task.Delay(12);
                    RecordSample();
                }

                var up = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = UIElement.PreviewMouseLeftButtonUpEvent,
                    Source = btn
                };
                btn.RaiseEvent(up);
                events.Add(new(sw.Elapsed.TotalMilliseconds, "button:click",
                    $"enabled={btn.IsEnabled} {ToggleWaitState(modId)} dirty={modInventoryDirty} generation={modFileWatcher.ChangeVersion} clean={modInventoryCleanVersion} active={activeNeonRequest?.Work}"));
                btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, btn));
                RecordSample();

                bool sentLeave = false;
                double targetMs = observeMs * captureScale;
                while (sw.Elapsed.TotalMilliseconds < targetMs || !ToggleSettled(modId))
                {
                    if (sw.Elapsed.TotalSeconds > 20)
                        throw new TimeoutException(scenarioName + " " + ToggleWaitState(modId));
                    observe?.Invoke();
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
                    await Task.Delay(12);
                    if (simulateMouseLeaveOnShift && !sentLeave && view.WatcherBannerControl.Visibility == Visibility.Visible)
                    {
                        sentLeave = true;
                        btn.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
                        {
                            RoutedEvent = Mouse.MouseLeaveEvent,
                            Source = btn
                        });
                    }
                    RecordSample();
                }
                await Idle();
                RecordSample();
            }
            finally
            {
                NeonMotion.DebugJellyEvent -= OnJelly;
                view.DebugRowLifecycleEvent -= OnRow;
            }

            if (frameSink != null && capturedSnaps != null)
            {
                for (int i = 0; i < capturedSnaps.Count; i++)
                {
                    double nextWall = i + 1 < capturedSnaps.Count
                        ? capturedSnaps[i + 1].WallMs
                        : capturedSnaps[i].WallMs + 16.67 * captureScale;
                    double durSec = Math.Clamp((nextWall - capturedSnaps[i].WallMs) / (1000.0 * captureScale), 0.004, 0.05);
                    var s = capturedSnaps[i].Snap;
                    frameSink.Add(new MotionFrame(s.Pixels, s.Width, s.Height, s.Stride, durSec));
                }
            }

            LogTrace($"\n=== SCENARIO: {scenarioName} ({modId}) ===");
            foreach (var ev in events)
                LogTrace($"  EV {ev.Ms / captureScale,6:F1}ms | {ev.Kind,-22} | {ev.Detail}");
            LogTrace($"  Samples ({samples.Count}):");
            foreach (var s in samples.Where((_, idx) => idx % 2 == 0 || idx == samples.Count - 1))
                LogTrace($"    t={s.Ms / captureScale,6:F1}ms x={s.X,6:F2} w={s.Width,5:F2} rowIdx={s.RowIndex,2} watcher={s.WatcherVisible} health={s.HealthValid}");

            return (events, samples);
        }

        // Check the real disk after capturing the UI samples. Native quiet may still
        // own the root gate; this verification uses the worker policy, like production scans.
        Task<bool> IsEnabledOnDiskAsync(string id) => Task.Run(() =>
            ModManager.Scan(root).Mods.Single(m => m.Id == id).Enabled);

        double traceScale = recordOnlyTrace ? 1.0 : 3.0;
        var recordedFrames = recordOnlyTrace ? null : new List<MotionFrame>();
        NeonMotion.RecordingTimeScale = traceScale;
        try
        {
            Check(true, $"CultureInfo={System.Globalization.CultureInfo.CurrentCulture.Name}; UICulture={System.Globalization.CultureInfo.CurrentUICulture.Name}");
            Check(view.CurrentSnapshot?.AllRows.Length == 64,
                $"已构建 64 项独立 MOD 隔离样本（实际 {view.CurrentSnapshot?.AllRows.Length} 项）");
            Check(view.CurrentSnapshot?.IsLifecycleHealthValid == true &&
                  view.WatcherBannerControl.Visibility == Visibility.Collapsed,
                "基线初始状态下补丁健康有效且顶部过期提示横幅收起");

            view.SetModPageSizeLimit(50, notifyHost: false);
            view.SetNeonPrioritySort();
            // Navigate to Page 2 under "问题优先" sort
            view.ChangeNeonModPage(2);
            await Idle();
            Check(view.NeonCurrentModPage == 2 && view.DeskContentControl.Children.Count > 10,
                $"已切换到「问题优先」第 2 页（当前第 {view.NeonCurrentModPage} 页，可见元素 {view.DeskContentControl.Children.Count}）");

            if (recordedFrames != null && Content is FrameworkElement rootElHold)
            {
                int w = Math.Max(2, (int)Math.Round(rootElHold.ActualWidth));
                int h = Math.Max(2, (int)Math.Round(rootElHold.ActualHeight));
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(rootElHold);
                int stride = w * 4;
                var px = new byte[stride * h];
                rtb.CopyPixels(px, stride, 0);
                recordedFrames.Add(new MotionFrame(px, w, h, stride, 0.50));
            }

            // ----------------------------------------------------------------
            // SCENARIO 1: Page 2 Disable -> Health invalidation banner + PriorityScore drops 0 -> -30 (moves to bottom of Page 2!)
            // ----------------------------------------------------------------
            const string disableModId = "Z01_Page2Disable";
            view.DeskScrollControl.ScrollToTop();
            await Idle();
            int s1StartIdx = ReadRowIndex(view, disableModId);
            Check(s1StartIdx >= 0 && s1StartIdx <= 9,
                $"第 2 页待停用 MOD {disableModId} 位于第 2 页启用区前排（idx={s1StartIdx}）");

            List<ToggleTraceEvent> s1Events;
            List<ToggleSample> s1Samples;
            using (var fast = new FastFixtureDisable(this, disableModId))
            {
                (s1Events, s1Samples) = await RunTracedClickAsync(
                    "S1_Page2_Disable_Reorder_HealthBanner", disableModId, 920, true, recordedFrames, traceScale);
            }
            int s1Flips = s1Events.Count(e => e.Kind == "jelly:flip");
            double s1FirstFlipMs = s1Events.FirstOrDefault(e => e.Kind == "jelly:flip")?.Ms / traceScale ?? -1;
            double s1FlipEndMs = s1Events.FirstOrDefault(e => e.Kind == "jelly:flip-completed")?.Ms / traceScale ?? -1;
            int s1MidBuildOrDetach = s1Events.Count(e =>
                e.Kind is "row:build" or "row:detach" or "row:move-detach" &&
                e.Ms / traceScale >= s1FirstFlipMs &&
                e.Ms / traceScale < s1FlipEndMs - 5.0);
            int s1PrematureRest = s1Events.Count(e =>
                (e.Kind == "jelly:set-rest" || e.Kind == "jelly:release-completed") &&
                e.Ms / traceScale > s1FirstFlipMs + 1.0 &&
                (s1FlipEndMs < 0 || e.Ms / traceScale < s1FlipEndMs - 1.0));
            bool s1CrossedLeftNoSnapBack = false;
            {
                bool sawBelowHalf = false;
                bool snappedBackRight = false;
                foreach (var sp in s1Samples.Where(s => s.Ms / traceScale >= s1FirstFlipMs && !double.IsNaN(s.X)))
                {
                    if (sp.X < 9.5) sawBelowHalf = true;
                    else if (sawBelowHalf && sp.X > 11.0) { snappedBackRight = true; break; }
                }
                s1CrossedLeftNoSnapBack = sawBelowHalf && !snappedBackRight;
            }
            bool s1HealthInvalidImmediate = s1Samples.Any(s =>
                s.Ms / traceScale - s1FirstFlipMs < 320 && s.WatcherVisible && !s.HealthValid);
            int s1FinalIdx = ReadRowIndex(view, disableModId);
            bool s1DiskDisabled = !await IsEnabledOnDiskAsync(disableModId);

            Check(s1Flips == 1, $"场景1（第2页停用+重排+健康失效）仅播放 1 次果冻翻转（实际 {s1Flips} 次）");
            Check(s1MidBuildOrDetach == 0, $"场景1 动画期间未重建或摘除该行控件（中段 build/detach={s1MidBuildOrDetach}）");
            Check(s1PrematureRest == 0, $"场景1 动画期间无 release-completed/set-rest 写回滑块（实际 {s1PrematureRest} 次）");
            Check(s1CrossedLeftNoSnapBack, "场景1 滑块向左流畅到达停用位，全过程无回跳闪回");
            Check(s1HealthInvalidImmediate, "场景1 真实状态与补丁健康失效横幅在点击后立即生效（未等重排延后）");
            Check(s1DiskDisabled && s1FinalIdx > s1StartIdx,
                $"场景1 动画完成后列表才按排序延后移至第 2 页末尾（idx {s1StartIdx} -> {s1FinalIdx}，磁盘已停用）");

            // ----------------------------------------------------------------
            // SCENARIO 2: Page 2 Enable (Unselected) -> PriorityScore -30 -> 0 (moves Page 2 -> Page 1!)
            // ----------------------------------------------------------------
            const string enableCrossId = "A00_Page2EnableCross";
            await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
            view.ChangeNeonModPage(2);
            view.DeskScrollControl.ScrollToBottom();
            view.ClearToasts();
            await Idle();
            Check(ReadRowIndex(view, enableCrossId) >= 0 && view.CurrentSnapshot!.IsLifecycleHealthValid,
                $"场景2 前置：{enableCrossId} 位于第 2 页停用区且健康状态有效");

            var releaseWrite = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var scanningAfterApply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var releaseScan = new ManualResetEventSlim();
            bool sawPending = false, sawCommittedBeforeReorder = false;
            neonTestBeforeToggleApply = () => releaseWrite.Task;
            neonTestScanOverride = scanRoot =>
            {
                scanningAfterApply.TrySetResult();
                if (!releaseScan.Wait(TimeSpan.FromSeconds(15))) throw new TimeoutException("held post-apply scan");
                return ModManager.Scan(scanRoot);
            };
            List<ToggleTraceEvent> s2Events;
            List<ToggleSample> s2Samples;
            try
            {
                (s2Events, s2Samples) = await RunTracedClickAsync(
                    "S2_Page2_Enable_CrossPage_Unselected", enableCrossId, 920, true, recordedFrames, traceScale,
                    observe: () =>
                    {
                        if (!sawPending && view.IsInlineToggleSlowPending(enableCrossId))
                        {
                            Check(transactionWriting && view.CurrentSnapshot!.IsLifecycleHealthValid &&
                                ReadRowIndex(view, enableCrossId) >= 0, "慢写挂起时健康仍有效，第二页显示处理中");
                            sawPending = true;
                            releaseWrite.TrySetResult();
                        }
                        if (!sawCommittedBeforeReorder && scanningAfterApply.Task.IsCompleted)
                        {
                            Check(view.WatcherBannerControl.Visibility == Visibility.Visible &&
                                !view.CurrentSnapshot!.IsLifecycleHealthValid && ReadRowIndex(view, enableCrossId) >= 0 &&
                                File.Exists(Path.Combine(root, "mods", enableCrossId, enableCrossId + ".dll")),
                                "真实 Apply 已启用文件，健康横幅先于跨页重排");
                            sawCommittedBeforeReorder = true;
                            releaseScan.Set();
                        }
                    });
            }
            finally
            {
                releaseWrite.TrySetResult();
                releaseScan.Set();
                neonTestBeforeToggleApply = null;
                neonTestScanOverride = null;
            }
            Check(sawPending && sawCommittedBeforeReorder, "观察到挂起、提交、横幅与释放后的重排序列");

            int s2Flips = s2Events.Count(e => e.Kind == "jelly:flip");
            double s2FirstFlipMs = s2Events.FirstOrDefault(e => e.Kind == "jelly:flip")?.Ms / traceScale ?? -1;
            double s2FlipEndMs = s2Events.FirstOrDefault(e => e.Kind == "jelly:flip-completed")?.Ms / traceScale ?? -1;
            int s2MidBuildOrDetach = s2Events.Count(e =>
                e.Kind is "row:build" or "row:detach" or "row:move-detach" &&
                e.Ms / traceScale >= s2FirstFlipMs &&
                e.Ms / traceScale < s2FlipEndMs - 5.0);
            int s2PrematureRest = s2Events.Count(e =>
                (e.Kind == "jelly:set-rest" || e.Kind == "jelly:release-completed") &&
                e.Ms / traceScale > s2FirstFlipMs + 1.0 &&
                (s2FlipEndMs < 0 || e.Ms / traceScale < s2FlipEndMs - 1.0));
            bool s2CrossedRightNoSnapBack = false;
            {
                bool sawAboveHalf = false;
                bool snappedBackLeft = false;
                foreach (var sp in s2Samples.Where(s => s.Ms / traceScale >= s2FirstFlipMs && !double.IsNaN(s.X)))
                {
                    if (sp.X > 11.5) sawAboveHalf = true;
                    else if (sawAboveHalf && sp.X < 9.5) { snappedBackLeft = true; break; }
                }
                s2CrossedRightNoSnapBack = sawAboveHalf && !snappedBackLeft;
            }
            bool s2RemainedOnPageDuringFlip = s2Samples
                .Where(s => s.Ms / traceScale >= s2FirstFlipMs && s.Ms / traceScale <= s2FirstFlipMs + 280)
                .All(s => s.RowIndex >= 0);
            bool s2MovedToPage1AfterHold = ReadRowIndex(view, enableCrossId) == -1 &&
                await IsEnabledOnDiskAsync(enableCrossId);

            Check(s2Flips == 1, $"场景2（第2页启用后跨页至第1页）仅播放 1 次果冻翻转（实际 {s2Flips} 次）");
            Check(s2MidBuildOrDetach == 0 && s2RemainedOnPageDuringFlip,
                "场景2 动画播完前该行保留在第 2 页且未中途消失或重建");
            Check(s2PrematureRest == 0, $"场景2 无 release-completed/set-rest 写回滑块（实际 {s2PrematureRest} 次）");
            Check(s2CrossedRightNoSnapBack, "场景2 滑块向右流畅到达启用位，全过程无闪回");
            Check(s2MovedToPage1AfterHold, "场景2 动画完成后延后重排至第 1 页并已在磁盘启用");

            // ----------------------------------------------------------------
            // SCENARIO 3: Page 2 Enable WHILE Selected -> Cross-page Page 2 -> Page 1 without replaying flip!
            // ----------------------------------------------------------------
            const string enableSelectedId = "A00_Page2EnableSelected";
            await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
            view.ChangeNeonModPage(2);
            view.DeskScrollControl.ScrollToBottom();
            await Idle();
            view.SelectMod(enableSelectedId);
            await Idle();

            // Reproduce a delayed native notification between reading the files and
            // publishing the new inventory. Only the fixture file timestamp changes.
            int postWriteScans = 0;
            bool queuedRescan = false;
            string payload = Path.Combine(root, "mods", enableSelectedId, enableSelectedId + ".dll");
            var notified = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void OnPayloadChange(object? sender, ModFileChangeEventArgs e)
            {
                if (string.Equals(e.ChangedPath, payload, StringComparison.OrdinalIgnoreCase))
                    notified.TrySetResult();
            }
            neonTestScanOverride = scanRoot =>
            {
                var inventory = ModManager.Scan(scanRoot);
                if (scanRoot != root) return inventory;
                if (Interlocked.Increment(ref postWriteScans) == 1)
                {
                    modFileWatcher.ChangeDetected += OnPayloadChange;
                    try
                    {
                        File.SetLastWriteTimeUtc(payload, File.GetLastWriteTimeUtc(payload).AddMinutes(-1));
                        if (!notified.Task.Wait(TimeSpan.FromSeconds(5)))
                            throw new TimeoutException("Missing fixture timestamp notification.");
                    }
                    finally { modFileWatcher.ChangeDetected -= OnPayloadChange; }
                }
                else if (activeNeonRequest != null && modInventoryDirty)
                    queuedRescan = true;
                return inventory;
            };
            List<ToggleTraceEvent> s3Events;
            try
            {
                (s3Events, _) = await RunTracedClickAsync(
                    "S3_Page2_Enable_Selected_CrossPage", enableSelectedId, 920, false, captureScale: traceScale);
            }
            finally { neonTestScanOverride = null; }

            int s3Flips = s3Events.Count(e => e.Kind == "jelly:flip");
            double s3FirstFlipMs = s3Events.FirstOrDefault(e => e.Kind == "jelly:flip")?.Ms / traceScale ?? -1;
            double s3FlipEndMs = s3Events.FirstOrDefault(e => e.Kind == "jelly:flip-completed")?.Ms / traceScale ?? -1;
            int s3MidDetach = s3Events.Count(e =>
                e.Kind is "row:detach" or "row:move-detach" &&
                e.Ms / traceScale >= s3FirstFlipMs &&
                e.Ms / traceScale < s3FlipEndMs - 5.0);
            Check(s3Flips == 1 && s3MidDetach == 0 && view.NeonCurrentModPage == 1 &&
                  string.Equals(view.SelectedModId, enableSelectedId, StringComparison.OrdinalIgnoreCase),
                $"场景3（选中第2页项启用跨页至第1页）仅播放 1 次果冻动画（实际 {s3Flips} 次）且延后安全跟进到第 1 页");

            Check(notified.Task.IsCompletedSuccessfully && queuedRescan && postWriteScans >= 2 &&
                  view.CurrentSnapshot is { ModInventoryDirty: false } refreshed &&
                  refreshed.AllRows.Single(r => r.Mod.Id == enableSelectedId).Mod.Enabled &&
                  await IsEnabledOnDiskAsync(enableSelectedId),
                $"场景3 扫描期间收到文件通知，丢弃旧结果并重新核对磁盘与界面（写入后扫描 {postWriteScans} 次）");

            view.CloseInspector();
            await Task.Delay((int)Math.Round(180 * traceScale));
            await Idle();

            // ----------------------------------------------------------------
            // SCENARIO 4: Page 2 Tampered Disabled Slot -> Failure Rollback + Shake + Error Reason
            // ----------------------------------------------------------------
            const string failModId = "Z99_Page2Tampered";
            var failMod = modInventory!.Mods.Single(m => m.Id == failModId);
            string tamperedDll = Path.Combine(failMod.Folder, failModId + ".dll");
            await AwaitFixtureWriteAndWatchAsync(root, () => File.WriteAllTextAsync(tamperedDll, "tampered-during-disable-repro"));
            await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
            view.ChangeNeonModPage(2);
            view.DeskScrollControl.ScrollToBottom();
            view.ClearToasts();
            await Idle();

            var (s4Events, s4Samples) = await RunTracedClickAsync(
                "S4_Page2_Failure_Rollback",
                failModId,
                observeMs: 780,
                simulateMouseLeaveOnShift: false,
                frameSink: recordedFrames,
                captureScale: traceScale);

            int s4Flips = s4Events.Count(e => e.Kind == "jelly:flip");
            double s4FinalX = s4Samples.Last(s => !double.IsNaN(s.X)).X;
            bool s4StatusFailed = view.GetInlineToggleStatus(failModId)?.Phase == NeonInlineTogglePhase.Failed;
            bool s4DiskStillDisabled = !await IsEnabledOnDiskAsync(failModId);
            Check(s4Flips == 2 && Math.Abs(s4FinalX - NeonMotion.JellyKnobLeftX) < 0.5 && s4StatusFailed && s4DiskStillDisabled,
                $"场景4（第2页失败回滚）先尝试切换后真实回弹至停用位（flip={s4Flips}，终位 X={s4FinalX:F1}px）并给出失败提示");
        }
        finally
        {
            NeonMotion.RecordingTimeScale = 1.0;
            view.Resources.Remove(animPrefKey);
            File.WriteAllText(tracePath, traceLog.ToString(), new UTF8Encoding(false));
            File.WriteAllLines(reportPath, checks, new UTF8Encoding(false));
            CloseModWatch();
        }

        if (recordOnlyTrace && checks.Any(line => line.StartsWith("FAIL ")))
            throw new InvalidOperationException(checks.First(line => line.StartsWith("FAIL ")));
        if (recordedFrames != null && recordedFrames.Count > 0)
        {
            string framesDir = Path.Combine(output, "frames");
            Directory.CreateDirectory(framesDir);
            var concat = new StringBuilder();
            for (int i = 0; i < recordedFrames.Count; i++)
            {
                var f = recordedFrames[i];
                string fileName = $"f{i:D4}.png";
                var bs = BitmapSource.Create(f.Width, f.Height, 96, 96, PixelFormats.Bgra32, null, f.Pixels, f.Stride);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(bs));
                using (var fs = File.Create(Path.Combine(framesDir, fileName))) enc.Save(fs);
                concat.AppendLine($"file '{fileName}'");
                concat.AppendLine($"duration {f.DurationSec.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)}");
            }
            concat.AppendLine($"file 'f{recordedFrames.Count - 1:D4}.png'");
            File.WriteAllText(Path.Combine(framesDir, "concat.txt"), concat.ToString(), new UTF8Encoding(false));
        }
    }

    async Task<string> Setup64ModPage2FixtureAsync(string parent)
    {
        string root = await SetupNeonIsolatedFixtureAsync(parent);

        // Give seed names the same sort band under en-US and zh-CN before adding the A/Z rows.
        var patchFolders = ModManager.Scan(root).Mods.Where(ModPresentation.IsIndependentPatch)
            .Select(mod => mod.Folder).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string dir in Directory.EnumerateDirectories(Path.Combine(root, "mods")))
        {
            string id = Path.GetFileName(dir);
            if (id.Equals(PatchOrganizer.CollectionName, StringComparison.OrdinalIgnoreCase) || patchFolders.Contains(dir))
                continue;

            string manifestPath = Path.Combine(dir, id + ".json");
            if (!File.Exists(manifestPath))
                continue;

            var manifest = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifestPath))!.AsObject();
            string? name = manifest["name"]?.GetValue<string>();
            if (string.IsNullOrEmpty(name) || char.IsAsciiLetter(name[0]))
                continue;

            manifest["name"] = "M_" + name;
            File.WriteAllText(manifestPath,
                manifest.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }

        void WriteExtraLeafMod(string id, string name, string version)
        {
            string dir = Path.Combine(root, "mods", id);
            Directory.CreateDirectory(dir);
            var manifest = new
            {
                id,
                name,
                version,
                author = "ToggleFixtureLab",
                description = "用于第 2 页单项启停与重排复测的隔离样本。",
                has_dll = true,
                dependencies = new[] { new { id = "BaseLib", min_version = "3.4.0" } }
            };
            File.WriteAllText(Path.Combine(dir, id + ".json"),
                System.Text.Json.JsonSerializer.Serialize(manifest, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(dir, id + ".dll"), $"{id}@{version} fixture payload");
        }

        // Add 38 healthy leaf MODs sort ahead of the page-two Z rows
        for (int i = 1; i <= 38; i++)
            WriteExtraLeafMod($"P1_Leaf{i:D2}", $"A{9 + i:D2}_Page1Mod{i:D2}", "1.0.0");

        // Add 2 Page-2 enabled leaf MODs + 3 Page-2 disabled leaf MODs (21 + 43 = 64 normal MODs -> 50 on Page 1, 14 on Page 2)
        WriteExtraLeafMod("Z01_Page2Disable", "Z01_第2页停用重排测试", "1.0.0");
        WriteExtraLeafMod("Z02_Page2Peer", "Z02_第2页对照模组", "1.0.0");
        WriteExtraLeafMod("A00_Page2EnableCross", "A00_第2页启用跨页测试", "1.0.0");
        WriteExtraLeafMod("A00_Page2EnableSelected", "A00_第2页选中跨页测试", "1.0.0");
        WriteExtraLeafMod("Z99_Page2Tampered", "Z99_第2页篡改回滚测试", "1.0.0");

        await AwaitFixtureWriteAndWatchAsync(root, async () =>
        {
            foreach (string disableId in new[] { "A00_Page2EnableCross", "A00_Page2EnableSelected", "Z99_Page2Tampered" })
            {
                var plan = await ModToggleWorkflow.PreviewAsync(root, Path.Combine(root, "mods", disableId), enable: false);
                var res = await ModToggleWorkflow.ConfirmAndApplyAsync(plan, (_, _) => Task.FromResult(true));
                if (!res.Success)
                    throw new InvalidOperationException("禁用测试样本失败：" + disableId);
            }
        });

        await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
        if (neonWorkbenchView?.CurrentSnapshot == null || neonWorkbenchView.CurrentSnapshot.AllRows.Length != 64)
            throw new InvalidOperationException("64 项样本创建数量不符：" + neonWorkbenchView?.CurrentSnapshot?.AllRows.Length);
        return root;
    }
}
