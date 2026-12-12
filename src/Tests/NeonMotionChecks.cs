using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SpirePatch;

public partial class MainWindow
{
    sealed record MotionFrame(byte[] Pixels, int Width, int Height, int Stride, double DurationSec);

    sealed class MotionFrameStats
    {
        long? previousFrame;
        public int Frames { get; private set; }
        public double MaxFrameGapMs { get; private set; }
        double observedWindowMs;

        public void Start() => previousFrame = Stopwatch.GetTimestamp();

        public void RecordFrame(bool inWindow = true)
        {
            if (previousFrame is not long previous) return;

            long now = Stopwatch.GetTimestamp();
            // Include the gap to the first terminal frame, which may have skipped the whole peak.
            double gapMs = Stopwatch.GetElapsedTime(previous, now).TotalMilliseconds;
            MaxFrameGapMs = Math.Max(MaxFrameGapMs, gapMs);
            observedWindowMs += gapMs;
            previousFrame = inWindow ? now : null;
            if (inWindow) Frames++;
        }

        // Four frames over a full short window indicate undersampling; four in a brief transition alone do not.
        public bool IsSparse => MaxFrameGapMs > 45.0 || (Frames <= 4 && observedWindowMs >= 100.0);
        public override string ToString() => $"采样 {Frames} 帧，maxFrameGapMs={MaxFrameGapMs:F1}";
    }

    sealed record JellyMotionSample(MotionFrameStats Frames, double PeakWidth, double MinX, double MaxX,
        int Flips);

    internal async Task CaptureNeonMotionAsync(string parent, string output, bool stretchTabForProbe = false,
        bool stallCloseForProbe = false, bool shortCloseForProbe = false, bool disableCloseForProbe = false)
    {
        parent = Path.GetFullPath(parent);
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);

        var checks = new List<string>();
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("动效验证失败：" + label);
            Record("PASS " + label);
        }

        void Record(string line)
        {
            checks.Add(line);
            File.WriteAllLines(Path.Combine(output, "动效验收报告.txt"), checks, new UTF8Encoding(false));
        }

        async Task Idle()
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            UpdateLayout();
        }

        double observationScale = 1.0;
        int ObservationMs(int ms) => (int)Math.Ceiling(ms * observationScale);

        async Task ObserveWindowAsync(int ms)
        {
            await Task.Delay(ObservationMs(ms));
            await Idle();
        }

        async Task WaitUntilSettledAsync(Func<bool> predicate, Func<string> state,
            int timeoutMs = 1500, int pollMs = 20)
        {
            var timer = Stopwatch.StartNew();
            int deadlineMs = ObservationMs(timeoutMs);
            while (!predicate())
            {
                if (timer.ElapsedMilliseconds >= deadlineMs)
                    throw new TimeoutException($"动效采样等待 {timer.ElapsedMilliseconds}ms 后仍未到达目标：{state()}");
                await Task.Delay(pollMs);
            }
        }

        Task WaitForOpacityAsync(FrameworkElement element, string label) =>
            WaitUntilSettledAsync(() => Math.Abs(element.Opacity - 1.0) < 0.01,
                () => $"{label} opacity={element.Opacity:F4}, visibility={element.Visibility}");

        static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var nested in Descendants<T>(child)) yield return nested;
            }
        }

        async Task WatchFramesAsync(Action sample, Func<Task> observe, Action? trigger = null)
        {
            TimeSpan? lastRenderTime = null;
            bool armed = trigger == null;
            void OnFrame(object? sender, EventArgs args)
            {
                if (!armed || args is not RenderingEventArgs frame || frame.RenderingTime == lastRenderTime) return;
                lastRenderTime = frame.RenderingTime;
                sample();
            }

            CompositionTarget.Rendering += OnFrame;
            try
            {
                if (trigger != null)
                {
                    await Idle();
                    armed = true;
                    trigger();
                }
                await observe();
            }
            finally { CompositionTarget.Rendering -= OnFrame; }
        }

        async Task<(double Min, double Max, MotionFrameStats Frames)> SampleOverAsync(Func<double> probe,
            int durationMs = 260, Func<Task>? waitForTerminal = null)
        {
            double min = probe(), max = min;
            var frames = new MotionFrameStats();
            frames.Start();
            await WatchFramesAsync(() =>
            {
                frames.RecordFrame();
                double v = probe();
                min = Math.Min(min, v);
                max = Math.Max(max, v);
            }, async () =>
            {
                await ObserveWindowAsync(durationMs);
                if (waitForTerminal != null) await waitForTerminal();
            });
            return (min, max, frames);
        }

        double? SparseRetryScale(bool started, MotionFrameStats frames, string label, string readings)
        {
            if (!started || !frames.IsSparse) return null;

            double retryScale = Math.Clamp(Math.Ceiling(frames.MaxFrameGapMs / 25.0), 1.0, 8.0);
            Record($"INFO {label}首轮发生渲染掉帧，按初始状态重采一次（scale=1.0x，started=true，{frames}，{readings}，retryScale={retryScale:F1}x）");
            return retryScale;
        }

        async Task<T> ObserveRetryAsync<T>(double retryScale, Func<Task<T>> sample)
        {
            double previousScale = NeonMotion.RecordingTimeScale;
            observationScale = NeonMotion.RecordingTimeScale = retryScale;
            try { return await sample(); }
            finally
            {
                NeonMotion.RecordingTimeScale = previousScale;
                observationScale = 1.0;
            }
        }

        // Setup clean isolated fixture at 1280x851 (client 1264x812, even dimensions for crisp H.264)
        Width = 1280;
        Height = 851;
        await SetupNeonIsolatedFixtureAsync(parent);
        await Idle();

        var view = neonWorkbenchView!;
        view.ClearToasts();
        var animPrefKey = SystemParameters.ClientAreaAnimationKey;

        try
        {
            // Force animations ON inside fixture so tests run deterministically regardless of host Windows setting
            view.Resources[animPrefKey] = true;
            await Idle();

            Task WaitForInspectorOpenAsync() => WaitUntilSettledAsync(
                () => view.IsInspectorOpen && Math.Abs(view.InspectorSlideTransform.X) < 0.05 &&
                    Math.Abs(view.InspectorPaneControl.Opacity - 1.0) < 0.01,
                () => $"详情入场 X={view.InspectorSlideTransform.X:F3}, opacity={view.InspectorPaneControl.Opacity:F4}, open={view.IsInspectorOpen}");
            Task WaitForInspectorClosedAsync() => WaitUntilSettledAsync(
                () => !view.IsInspectorVisuallyVisible && !view.IsInspectorClosing,
                () => $"详情退场 visible={view.IsInspectorVisuallyVisible}, closing={view.IsInspectorClosing}");

            // ----------------------------------------------------------------
            // TEST 1: Inspector First Open (short slide + fade, list stays put!)
            // ----------------------------------------------------------------
            Check(view.DeskScrollControl.ScrollableHeight > 180,
                $"工作台列表具备足够滚动高度（{view.DeskScrollControl.ScrollableHeight:F0}px）");
            view.DeskScrollControl.ScrollToVerticalOffset(140);
            await Idle();
            double scrollBaseline = view.DeskScrollControl.VerticalOffset;
            if (NeonMotion.CanAnimate(view))
            {
                var desk = view.DeskScrollControl;
                void Wheel(int delta) => desk.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta)
                {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent
                });
                Wheel(-120);
                Wheel(-120);
                Wheel(120);
                await WaitUntilSettledAsync(() => Math.Abs(desk.VerticalOffset - (scrollBaseline - 86.4)) < 1.5,
                    () => $"滚轮反向位置 {desk.VerticalOffset:F1}");
                Check(desk.VerticalOffset < scrollBaseline, "连续滚动中反向时立即丢弃同向余量");
                Wheel(-120);
                view.SwitchTab("patches");
                await ObserveWindowAsync(200);
                view.SwitchTab("workbench");
                await WaitForOpacityAsync(view.WorkbenchStageControl, "切回工作台");
                Check(Math.Abs(desk.VerticalOffset - (scrollBaseline - 86.4)) < 1.5,
                    "切页立即停止滚轮惯性，回到工作台后位置不漂移");
                desk.ScrollToVerticalOffset(scrollBaseline);
                await Idle();
                var sampleRow = new Border();
                NeonMotion.PlayCascadeReveal(view, sampleRow, 9);
                Check(sampleRow.Opacity >= 0.5 && ReadTransformY(sampleRow) <= 4.0,
                    "首屏末行等待入场时仍可读，位移不超过 4 DIP");
                await WaitForOpacityAsync(sampleRow, "末行入场");
                Check(Math.Abs(ReadTransformY(sampleRow)) < 0.1, "首屏末行落定后无位置残留");
            }

            view.SelectMod("Ray");
            if (!SystemParameters.HighContrast)
            {
                double minOp = view.InspectorPaneControl.Opacity;
                double maxX = view.InspectorSlideTransform.X;
                await SampleOverAsync(() =>
                {
                    if (view.InspectorPaneControl.Opacity < minOp) minOp = view.InspectorPaneControl.Opacity;
                    if (view.InspectorSlideTransform.X > maxX) maxX = view.InspectorSlideTransform.X;
                    return view.InspectorSlideTransform.X;
                }, 260, WaitForInspectorOpenAsync);
                Check(maxX > 8.0 && maxX <= NeonMotion.InspectorOpenOffsetX + 0.1 && minOp < 0.85,
                    $"详情首次打开呈现短距离侧移与淡入（位移峰值 {maxX:F1}px → 0，透明度谷值 {minOp:F2} → 1.00）");
            }
            await WaitForInspectorOpenAsync();
            Check(view.IsInspectorOpen && view.SelectedModId == "Ray" &&
                  Math.Abs(view.InspectorSlideTransform.X) < 0.05 &&
                  Math.Abs(view.InspectorPaneControl.Opacity - 1.0) < 0.01,
                "详情打开结束后完全就位（X=0, Opacity=1.0, Selected=Ray）");
            Check(Math.Abs(view.DeskScrollControl.VerticalOffset - scrollBaseline) < 1.0,
                $"详情首次打开未引起列表跳位（{scrollBaseline:F1}px → {view.DeskScrollControl.VerticalOffset:F1}px）");

            // ----------------------------------------------------------------
            // TEST 2: Switch MOD A -> MOD B -> MOD C while open (panel stays stationary!)
            // ----------------------------------------------------------------
            double switchMaxX = 0, switchMinOp = 1.0;
            void TrackStationary(object? sender, EventArgs args)
            {
                double ax = Math.Abs(view.InspectorSlideTransform.X);
                if (ax > switchMaxX) switchMaxX = ax;
                if (view.InspectorPaneControl.Opacity < switchMinOp) switchMinOp = view.InspectorPaneControl.Opacity;
            }
            CompositionTarget.Rendering += TrackStationary;
            try
            {
                view.SelectMod("Phrolova");
                await Task.Delay(50);
                view.SelectMod("BaseLib");
                await Task.Delay(50);
                view.SelectMod("HextechRunes");
                await ObserveWindowAsync(200);
            }
            finally { CompositionTarget.Rendering -= TrackStationary; }
            Check(switchMaxX < 0.05 && switchMinOp > 0.99 && view.SelectedModId == "HextechRunes",
                $"面板已打开时连续换选 A→B→C，面板停留在原处直接换内容（最大位移 {switchMaxX:F2}px，最小透明度 {switchMinOp:F2}）");
            Check(Math.Abs(view.DeskScrollControl.VerticalOffset - scrollBaseline) < 1.0,
                $"连续换选详情期间列表滚动位置保持不动（{view.DeskScrollControl.VerticalOffset:F1}px）");

            // ----------------------------------------------------------------
            // TEST 3: Close Inspector (short slide-out + fade-out, list stays put!)
            // ----------------------------------------------------------------
            const int closeStallMs = 200;
            bool closeStallPending = false;
            bool StartInspectorClose(bool injectStall)
            {
                closeStallPending = injectStall;
                if (disableCloseForProbe) view.Resources[animPrefKey] = false;
                bool startedCloseAnimation;
                try
                {
                    view.CloseInspector();
                    startedCloseAnimation = view.IsInspectorClosing && view.IsInspectorVisuallyVisible;
                }
                finally
                {
                    if (disableCloseForProbe) view.Resources[animPrefKey] = true;
                }

                if (shortCloseForProbe && startedCloseAnimation)
                {
                    // Keep the product fade and completion, but inject an undersized slide on every attempt.
                    view.InspectorSlideTransform.BeginAnimation(TranslateTransform.XProperty,
                        new DoubleAnimation(0.0, 3.0, NeonMotion.ScaledMs(NeonMotion.InspectorCloseMs)));
                }
                return startedCloseAnimation;
            }

            void InjectCloseStallAfterSample(double x, double opacity)
            {
                if (!closeStallPending) return;
                closeStallPending = false;
                Record($"INFO 详情关闭跨窗探针以 1.0x 采到首帧 X={x:F1}px，opacity={opacity:F2}，随后阻塞 UI {closeStallMs}ms");
                Thread.Sleep(closeStallMs);
            }

            const int probeFrameIntervalMs = 140;
            async Task<(MotionFrameStats Frames, double MaxX, double MinOpacity, bool Started)> SampleCloseAsync(
                bool injectStall, bool sparseProbeCadence = false)
            {
                var frames = new MotionFrameStats();
                double maxX = 0.0, minOpacity = 1.0;
                bool started = false;
                long? lastProbeFrame = null;
                await WatchFramesAsync(() =>
                {
                    // Keep the actual WPF clocks running while emulating a slow observation cadence.
                    if (sparseProbeCadence)
                    {
                        if (lastProbeFrame is long last && Stopwatch.GetElapsedTime(last).TotalMilliseconds < probeFrameIntervalMs)
                            return;
                        lastProbeFrame = Stopwatch.GetTimestamp();
                    }
                    bool visible = view.IsInspectorVisuallyVisible;
                    frames.RecordFrame(visible);
                    if (!visible) return;

                    double x = view.InspectorSlideTransform.X;
                    maxX = Math.Max(maxX, x);
                    minOpacity = Math.Min(minOpacity, view.InspectorPaneControl.Opacity);
                    InjectCloseStallAfterSample(x, view.InspectorPaneControl.Opacity);
                }, async () =>
                {
                    await ObserveWindowAsync(260);
                    await WaitForInspectorClosedAsync();
                }, () =>
                {
                    frames.Start();
                    started = StartInspectorClose(injectStall);
                    if (injectStall && disableCloseForProbe && !started)
                    {
                        closeStallPending = false;
                        Record($"INFO 详情关闭无动画探针在同步收起后阻塞 UI {closeStallMs}ms");
                        Thread.Sleep(closeStallMs);
                    }
                });
                return (frames, maxX, minOpacity, started);
            }

            bool InspectorClosedCleanly() => !view.IsInspectorOpen && !view.IsInspectorVisuallyVisible &&
                !view.IsInspectorClosing && view.SelectedModId == null;
            bool InspectorScrollUnchanged() => Math.Abs(view.DeskScrollControl.VerticalOffset - scrollBaseline) < 1.0;

            if (!SystemParameters.HighContrast)
            {
                static bool PassedClose(double x, double opacity) => x > 6.0 && opacity < 0.85;
                static string CloseReadings(double x, double opacity) => $"位移峰值 {x:F1}px，透明度降至 {opacity:F2}";

                var (closeFrames, closeMaxX, closeMinOp, startedCloseAnimation) = await SampleCloseAsync(stallCloseForProbe);
                string readings = CloseReadings(closeMaxX, closeMinOp);
                bool passedClose = PassedClose(closeMaxX, closeMinOp);
                if (stallCloseForProbe && (closeStallPending || !closeFrames.IsSparse || closeMaxX != 0.0 || closeMinOp != 1.0))
                    throw new InvalidOperationException($"卡顿探针未跨过首轮详情关闭整窗（{closeFrames}，{readings}）");

                double? closeRetryScale = !passedClose && InspectorClosedCleanly() && InspectorScrollUnchanged()
                    ? SparseRetryScale(startedCloseAnimation, closeFrames, "详情关闭", readings)
                    : null;
                int retries = 0;
                if (closeRetryScale is double scale)
                {
                    view.SelectMod("HextechRunes");
                    await WaitForInspectorOpenAsync();
                    if (view.SelectedModId != "HextechRunes" || !InspectorScrollUnchanged())
                        throw new InvalidOperationException("详情关闭重采前未恢复原选择和列表位置。");
                    if (stallCloseForProbe)
                        Record($"INFO 详情关闭重采探针使用至少 {probeFrameIntervalMs}ms 的观测帧间隔");
                    (closeFrames, closeMaxX, closeMinOp, startedCloseAnimation) = await ObserveRetryAsync(scale,
                        () => SampleCloseAsync(injectStall: false, sparseProbeCadence: stallCloseForProbe));
                    readings = CloseReadings(closeMaxX, closeMinOp);
                    Record($"INFO 详情关闭第 2 次实测（retryScale={scale:F1}x，{closeFrames}，{readings}）");
                    retries = 1;
                }
                Check(startedCloseAnimation && PassedClose(closeMaxX, closeMinOp),
                    $"详情关闭呈现短距离侧移淡出（{closeFrames}，{readings}，started={startedCloseAnimation}，retry={retries}）");
            }
            else
            {
                if (stallCloseForProbe || shortCloseForProbe || disableCloseForProbe)
                    throw new InvalidOperationException("详情关闭探针需要 Windows 高对比度关闭。");
                view.CloseInspector();
            }
            await WaitForInspectorClosedAsync();
            Check(InspectorClosedCleanly(), "详情关闭完成后彻底收起（Collapsed），无残留状态");
            Check(InspectorScrollUnchanged(),
                $"详情关闭后列表未跳位（{scrollBaseline:F1}px → {view.DeskScrollControl.VerticalOffset:F1}px）");

            // ----------------------------------------------------------------
            // TEST 4: Active Tab Switch (Topbar completely static, content subtle fade-in)
            // ----------------------------------------------------------------
            double topbarMinOp = 1.0;
            double tabMinOp = 1.0;
            void TrackTab(object? sender, EventArgs args)
            {
                if (view.TopbarControl.Opacity < topbarMinOp) topbarMinOp = view.TopbarControl.Opacity;
                if (view.SecondaryTabHostControl.Visibility == Visibility.Visible &&
                    view.SecondaryTabHostControl.Opacity < tabMinOp)
                    tabMinOp = view.SecondaryTabHostControl.Opacity;
            }
            // Reproduce delayed terminal sampling without depending on the host GPU.
            double originalTimeScale = NeonMotion.RecordingTimeScale;
            if (stretchTabForProbe) NeonMotion.RecordingTimeScale = 3.0;
            CompositionTarget.Rendering += TrackTab;
            try
            {
                view.SwitchTab("patches");
                TrackTab(null, EventArgs.Empty);
                await SampleOverAsync(() => view.SecondaryTabHostControl.Opacity, 260);
                await WaitForOpacityAsync(view.SecondaryTabHostControl, "补丁页入场");
            }
            finally
            {
                CompositionTarget.Rendering -= TrackTab;
                NeonMotion.RecordingTimeScale = originalTimeScale;
            }
            Check(topbarMinOp == 1.0 && view.TopbarControl.RenderTransform == Transform.Identity,
                "主动切页期间顶栏保持 100% 稳定静止");
            if (!SystemParameters.HighContrast)
            {
                Check(tabMinOp >= 0.65 && tabMinOp < 0.90 && Math.Abs(view.SecondaryTabHostControl.Opacity - 1.0) < 0.01,
                    $"切到「补丁」页时内容区轻微淡入并稳定就位（透明度 {tabMinOp:F2} → {view.SecondaryTabHostControl.Opacity:F2}）");
            }
            view.SwitchTab("workbench");
            await WaitForOpacityAsync(view.WorkbenchStageControl, "工作台入场");
            Check(view.ActiveTab == "workbench" && Math.Abs(view.WorkbenchStageControl.Opacity - 1.0) < 0.01,
                "切回「工作台」页后内容完整就位");

            // ----------------------------------------------------------------
            // TEST 5: USER'S EXACT STRESS COMBO
            // Open A -> Immediately click B -> Close Inspector -> Immediately switch to Patches!
            // ----------------------------------------------------------------
            view.DeskScrollControl.ScrollToVerticalOffset(140);
            await Idle();
            double comboScrollBefore = view.DeskScrollControl.VerticalOffset;

            view.SelectMod("Ray");
            await Task.Delay(25);
            view.SelectMod("Phrolova");
            await Task.Delay(25);
            view.CloseInspector();
            await Task.Delay(20);
            view.SwitchTab("patches");

            // Last click MUST take effect immediately!
            Check(view.ActiveTab == "patches" &&
                  view.SecondaryTabHostControl.Visibility == Visibility.Visible &&
                  view.WorkbenchStageControl.Visibility == Visibility.Collapsed &&
                  view.SelectedModId == null &&
                  !view.IsInspectorOpen &&
                  !view.IsInspectorVisuallyVisible,
                "连续操作「打开 A → 马上点 B → 关闭详情 → 立刻切到补丁页」后，最后一击立即生效且旧关闭状态即时收口");

            // Wait well past all old 155ms/135ms animation clocks to guarantee NO ghost reopen!
            await ObserveWindowAsync(380);
            await WaitForOpacityAsync(view.SecondaryTabHostControl, "连续操作后的补丁页");
            Check(view.ActiveTab == "patches" &&
                  view.SelectedModId == null &&
                  !view.IsInspectorOpen &&
                  !view.IsInspectorVisuallyVisible &&
                  !view.IsInspectorClosing &&
                  Math.Abs(view.SecondaryTabHostControl.Opacity - 1.0) < 0.01 &&
                  view.TopbarControl.Opacity == 1.0,
                "等待 380ms 超过所有旧动画时钟后，旧动画未把面板重新打开，停留在补丁页且状态干净");

            // Switch back to Workbench and verify list scroll did NOT jump!
            view.SwitchTab("workbench");
            await WaitForOpacityAsync(view.WorkbenchStageControl, "连续操作后返回工作台");
            await Idle();
            Check(!view.IsInspectorOpen && !view.IsInspectorVisuallyVisible &&
                  Math.Abs(view.DeskScrollControl.VerticalOffset - comboScrollBefore) < 1.0,
                $"切回工作台后详情保持关闭且列表未跳位（{comboScrollBefore:F1}px → {view.DeskScrollControl.VerticalOffset:F1}px）");

            // ----------------------------------------------------------------
            // TEST 6: Background Refresh While Inspector Open (Search Focus, Scroll & Stillness!)
            // ----------------------------------------------------------------
            view.SearchBoxControl.Text = "BaseLib";
            await Idle();
            double refreshTargetScroll = Math.Min(160, Math.Max(90, view.DeskScrollControl.ScrollableHeight - 20));
            view.DeskScrollControl.ScrollToVerticalOffset(refreshTargetScroll);
            await Idle();
            view.SelectMod("Ray");
            await WaitForInspectorOpenAsync();

            var scope = FocusManager.GetFocusScope(view.SearchBoxControl);
            FocusManager.SetFocusedElement(scope, view.SearchBoxControl);
            Keyboard.Focus(view.SearchBoxControl);
            view.SearchBoxControl.CaretIndex = view.SearchBoxControl.Text.Length;
            await Idle();

            double offsetBeforeBg = view.DeskScrollControl.VerticalOffset;
            double inspOffsetBeforeBg = view.InspectorScrollControl.VerticalOffset;
            int caretBeforeBg = view.SearchBoxControl.CaretIndex;

            double bgStageMinOp = 1.0, bgInspMinOp = 1.0, bgInspMaxX = 0.0;
            void TrackStillness(object? sender, EventArgs args)
            {
                if (view.WorkbenchStageControl.Opacity < bgStageMinOp) bgStageMinOp = view.WorkbenchStageControl.Opacity;
                if (view.InspectorPaneControl.Opacity < bgInspMinOp) bgInspMinOp = view.InspectorPaneControl.Opacity;
                double ax = Math.Abs(view.InspectorSlideTransform.X);
                if (ax > bgInspMaxX) bgInspMaxX = ax;
            }
            CompositionTarget.Rendering += TrackStillness;
            try
            {
                await RefreshModsAsync();
                await ObserveWindowAsync(220);
            }
            finally { CompositionTarget.Rendering -= TrackStillness; }

            bool searchStillFocused = view.SearchBoxControl.IsKeyboardFocused ||
                ReferenceEquals(FocusManager.GetFocusedElement(scope), view.SearchBoxControl);
            Check(bgStageMinOp == 1.0 && bgInspMinOp == 1.0 && bgInspMaxX < 0.01,
                $"详情打开期间发生后台刷新时，页面和面板全程保持静止（页面 Opacity={bgStageMinOp:F2}，面板 Opacity={bgInspMinOp:F2}，位移={bgInspMaxX:F2}px）");
            Check(view.SearchBoxControl.Text == "BaseLib" && searchStillFocused && view.SearchBoxControl.CaretIndex == caretBeforeBg,
                $"后台刷新后搜索词「BaseLib」、搜索框焦点与光标位置（{view.SearchBoxControl.CaretIndex}）完整保留");
            Check(Math.Abs(view.DeskScrollControl.VerticalOffset - offsetBeforeBg) < 1.0 &&
                  Math.Abs(view.InspectorScrollControl.VerticalOffset - inspOffsetBeforeBg) < 1.0 &&
                  view.IsInspectorOpen && view.SelectedModId == "Ray",
                $"后台刷新后列表滚动位置（{offsetBeforeBg:F1}→{view.DeskScrollControl.VerticalOffset:F1}px）与 Ray 详情完整保留");

            // ----------------------------------------------------------------
            // TEST 8: Shared Sliding Nav Indicator (FeelCurve nav-indicator)
            // ----------------------------------------------------------------
            static double ReadTransformX(FrameworkElement el)
            {
                if (el.RenderTransform is TranslateTransform t) return t.X;
                if (el.RenderTransform is TransformGroup g)
                    return g.Children.OfType<TranslateTransform>().FirstOrDefault()?.X ?? 0.0;
                return 0.0;
            }
            static double ReadTransformY(FrameworkElement el)
            {
                if (el.RenderTransform is TranslateTransform t) return t.Y;
                if (el.RenderTransform is TransformGroup g)
                    return g.Children.OfType<TranslateTransform>().FirstOrDefault()?.Y ?? 0.0;
                return 0.0;
            }
            static double ReadScaleX(FrameworkElement el)
            {
                if (el.RenderTransform is ScaleTransform s) return s.ScaleX;
                if (el.RenderTransform is TransformGroup g)
                    return g.Children.OfType<ScaleTransform>().FirstOrDefault()?.ScaleX ?? 1.0;
                return 1.0;
            }

            async Task<JellyMotionSample> SampleJellyAsync(Func<Border?> findKnob, Action toggle,
                int durationMs, Func<Task> waitForTerminal)
            {
                var frames = new MotionFrameStats();
                var originalKnob = findKnob();
                int flips = 0;
                bool triggered = false, trackedFlip = false;
                double peakWidth = NeonMotion.JellyKnobRestWidth;
                double minX = double.PositiveInfinity, maxX = double.NegativeInfinity;

                void OnJellyEvent(Border knob, string kind, bool from, bool to, double x)
                {
                    if (!triggered || kind != "flip") return;
                    flips++;
                    if (trackedFlip || !ReferenceEquals(knob, originalKnob)) return;

                    trackedFlip = true;
                    frames.Start();
                }

                NeonMotion.DebugJellyEvent += OnJellyEvent;
                try
                {
                    await WatchFramesAsync(() =>
                    {
                        if (!trackedFlip) return;
                        var knob = findKnob();
                        bool flipping = knob != null && NeonMotion.IsJellyFlipping(knob);
                        frames.RecordFrame(flipping);
                        if (!flipping || knob == null) return;

                        double width = double.IsNaN(knob.Width) ? NeonMotion.JellyKnobRestWidth : knob.Width;
                        double x = ReadTransformX(knob);
                        peakWidth = Math.Max(peakWidth, width);
                        minX = Math.Min(minX, x);
                        maxX = Math.Max(maxX, x);
                    }, async () =>
                    {
                        await ObserveWindowAsync(durationMs);
                        await waitForTerminal();
                    }, () =>
                    {
                        triggered = true;
                        toggle();
                    });
                }
                finally { NeonMotion.DebugJellyEvent -= OnJellyEvent; }

                return new JellyMotionSample(frames, peakWidth, minX, maxX, flips);
            }

            static string JellyReadings(JellyMotionSample sample, double finalWidth) =>
                $"峰值宽度 {sample.PeakWidth:F1}px → 稳定 {finalWidth:F1}px，滑移 X:{sample.MinX:F1}..{sample.MaxX:F1}px";

            static bool JellyAtRest(Border? knob) => knob != null && !NeonMotion.IsJellyFlipping(knob) &&
                Math.Abs(knob.Width - NeonMotion.JellyKnobRestWidth) < 0.25;

            static double TargetX(FrameworkElement indicator, FrameworkElement target)
            {
                var canvas = VisualTreeHelper.GetParent(indicator);
                var host = (UIElement)VisualTreeHelper.GetParent(canvas);
                return target.TranslatePoint(new Point(), host).X;
            }
            Task WaitForXAsync(FrameworkElement element, double target, string label) =>
                WaitUntilSettledAsync(() => Math.Abs(ReadTransformX(element) - target) < 1.5,
                    () => $"{label} X={ReadTransformX(element):F2}, target={target:F2}");

            view.SearchBoxControl.Text = "";
            view.CloseInspector();
            await WaitForInspectorClosedAsync();
            await Idle();

            double navXWorkbench = ReadTransformX(view.NavActiveIndicatorControl);
            var acquireTab = Descendants<Button>(view.TopbarControl)
                .Single(b => AutomationProperties.GetName(b) == "获取与更新");
            view.SwitchTab("acquire");
            var (_, navMaxX, _) = await SampleOverAsync(() => ReadTransformX(view.NavActiveIndicatorControl), 280,
                () => WaitForXAsync(view.NavActiveIndicatorControl, TargetX(view.NavActiveIndicatorControl, acquireTab) + 10.0, "获取与更新导航指示条"));
            double navXAcquire = ReadTransformX(view.NavActiveIndicatorControl);
            Check(navXAcquire > navXWorkbench + 60.0 && navMaxX > navXWorkbench + 60.0 && view.TopbarControl.RenderTransform == Transform.Identity,
                $"共享导航下划线平滑滑移至「获取与更新」（X: {navXWorkbench:F1}px → {navXAcquire:F1}px，顶栏本体保持静止）");
            view.SwitchTab("workbench");
            await WaitForXAsync(view.NavActiveIndicatorControl, navXWorkbench, "工作台导航指示条");
            double navXBack = ReadTransformX(view.NavActiveIndicatorControl);
            Check(Math.Abs(navXBack - navXWorkbench) < 1.5,
                $"共享导航下划线平滑滑回「工作台」（X={navXBack:F1}px）");

            // ----------------------------------------------------------------
            // TEST 9: Mode Segmented Pill Glide (清单 ↔ 依赖图谱)
            // ----------------------------------------------------------------
            double segListX = ReadTransformX(view.ModeSegThumbControl);
            var depsBtn = Descendants<Button>(view).Single(b => Equals(b.Content, "依赖图谱"));
            depsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, depsBtn));
            await SampleOverAsync(() => ReadTransformX(view.ModeSegThumbControl), 280);
            await WaitForXAsync(view.ModeSegThumbControl, TargetX(view.ModeSegThumbControl, depsBtn), "依赖图谱分段滑块");
            double segDepsX = ReadTransformX(view.ModeSegThumbControl);
            Check(view.WorkbenchMode == "deps" && segDepsX > segListX + 20.0,
                $"模式分段滑块平滑滑向「依赖图谱」（X: {segListX:F1}px → {segDepsX:F1}px）");
            var listBtn = Descendants<Button>(view).Single(b => Equals(b.Content, "清单"));
            listBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, listBtn));
            await WaitForXAsync(view.ModeSegThumbControl, segListX, "清单分段滑块");
            Check(view.WorkbenchMode == "list" && Math.Abs(ReadTransformX(view.ModeSegThumbControl) - segListX) < 1.5,
                $"模式分段滑块平滑滑回「清单」（X={ReadTransformX(view.ModeSegThumbControl):F1}px）");

            // ----------------------------------------------------------------
            // TEST 10: Jelly Toggle Switch Physics (果冻开关 squash-and-stretch!)
            // ----------------------------------------------------------------
            view.SwitchTab("patches");
            await WaitForOpacityAsync(view.SecondaryTabHostControl, "孤立补丁开关所在页");
            bool initialOrphan = OrphanPatchAutoStop.Enabled(NeonDataRoot);
            var orphanSwitch = Descendants<CheckBox>(view.SecondaryTabHostControl)
                .Single(c => (AutomationProperties.GetName(c) ?? "").Contains("自动停用孤立补丁"));
            Border? FindOrphanKnob()
            {
                var cb = Descendants<CheckBox>(view.SecondaryTabHostControl)
                    .FirstOrDefault(c => (AutomationProperties.GetName(c) ?? "").Contains("自动停用孤立补丁"));
                if (cb == null) return null;
                return Descendants<Canvas>(cb).SelectMany(c => c.Children.OfType<Border>()).FirstOrDefault();
            }
            var toggleProvider = (System.Windows.Automation.Provider.IToggleProvider)
                new System.Windows.Automation.Peers.CheckBoxAutomationPeer(orphanSwitch);
            var originalKnob = FindOrphanKnob();

            bool OrphanStateMatches(bool expected) => orphanSwitch.IsChecked == expected &&
                view.CurrentSnapshot?.OrphanAutoStopEnabled == expected && OrphanPatchAutoStop.Enabled(NeonDataRoot) == expected;
            bool SameOrphanKnob() => originalKnob != null && ReferenceEquals(originalKnob, FindOrphanKnob()) && orphanSwitch.IsLoaded;
            Task WaitForOrphanKnobAsync() => WaitUntilSettledAsync(() => JellyAtRest(FindOrphanKnob()),
                () => $"孤立补丁开关 width={FindOrphanKnob()?.Width:F3}");
            async Task RestoreOrphanAsync()
            {
                orphanSwitch.IsChecked = initialOrphan;
                await WaitUntilSettledAsync(() => OrphanStateMatches(initialOrphan) && JellyAtRest(FindOrphanKnob()),
                    () => $"恢复孤立补丁开关 enabled={view.CurrentSnapshot?.OrphanAutoStopEnabled}, width={FindOrphanKnob()?.Width:F3}");
            }

            var orphanSample = await SampleJellyAsync(FindOrphanKnob, toggleProvider.Toggle, 430, WaitForOrphanKnobAsync);
            double? orphanRetryScale = !SystemParameters.HighContrast && orphanSample.PeakWidth <= 17.5 &&
                SameOrphanKnob() && OrphanStateMatches(!initialOrphan)
                ? SparseRetryScale(orphanSample.Flips == 1, orphanSample.Frames, "孤立补丁开关",
                    JellyReadings(orphanSample, FindOrphanKnob()!.Width))
                : null;
            if (orphanRetryScale is double orphanScale)
            {
                await RestoreOrphanAsync();
                orphanSample = await ObserveRetryAsync(orphanScale,
                    () => SampleJellyAsync(FindOrphanKnob, toggleProvider.Toggle, 430, WaitForOrphanKnobAsync));
                Record($"INFO 孤立补丁开关第 2 次实测（retryScale={orphanScale:F1}x，{orphanSample.Frames}，{JellyReadings(orphanSample, FindOrphanKnob()!.Width)}）");
            }

            Check(SameOrphanKnob(), "保存孤立补丁设置后仍为原 CheckBox 和滑块");
            Check(OrphanStateMatches(!initialOrphan), "保存后界面与持久设置同步");
            if (!SystemParameters.HighContrast) Check(orphanSample.Flips == 1, $"保存只启动一次翻转（{orphanSample.Flips}）");
            using (var locked = File.Open(Path.Combine(NeonDataRoot, "自动停用补丁设置.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                toggleProvider.Toggle();
                Check(orphanSwitch.IsChecked == !initialOrphan && view.CurrentSnapshot?.OrphanAutoStopEnabled == !initialOrphan &&
                      OrphanPatchAutoStop.Enabled(NeonDataRoot) == !initialOrphan && ReferenceEquals(originalKnob, FindOrphanKnob()),
                    "原子保存失败时开关、快照、磁盘保持上次成功状态");
                Check(Descendants<TextBlock>(view.ToastRackControl).Any(x => x.Text.Contains("保存自动停用设置失败")),
                    "原子保存失败时显示原因");
            }
            double finalKnobW = FindOrphanKnob()?.Width ?? 0.0;
            if (!SystemParameters.HighContrast)
            {
                Check(orphanSample.PeakWidth > 17.5 && Math.Abs(finalKnobW - NeonMotion.JellyKnobRestWidth) < 0.25,
                    $"果冻开关切换呈现中段拉长与回弹就位（{orphanSample.Frames}，{JellyReadings(orphanSample, finalKnobW)}）");
            }
            await RestoreOrphanAsync();
            view.SwitchTab("workbench");
            await WaitForOpacityAsync(view.WorkbenchStageControl, "抽屉测试前返回工作台");

            // ----------------------------------------------------------------
            // TEST 11: Tools Drawer & Transaction Modal Entrance/Exit + Immediate Logical Close
            // ----------------------------------------------------------------
            view.OpenToolsDrawer();
            double drawerMaxX = ReadTransformX(view.DrawerSheetHostControl);
            await SampleOverAsync(() =>
            {
                double x = ReadTransformX(view.DrawerSheetHostControl);
                if (x > drawerMaxX) drawerMaxX = x;
                return x;
            }, 300, () => WaitUntilSettledAsync(() => view.IsDrawerOpen && Math.Abs(ReadTransformX(view.DrawerSheetHostControl)) < 0.1,
                () => $"设置抽屉入场 X={ReadTransformX(view.DrawerSheetHostControl):F3}, open={view.IsDrawerOpen}"));
            if (!SystemParameters.HighContrast)
            {
                Check(drawerMaxX > 10.0 && Math.Abs(ReadTransformX(view.DrawerSheetHostControl)) < 0.1 && view.IsDrawerOpen,
                    $"设置抽屉平滑侧滑展开并就位（位移峰值 {drawerMaxX:F1}px → 0）");
            }
            view.CloseToolsDrawer();
            Check(!view.IsDrawerOpen, "关闭设置抽屉时逻辑状态立即收口");
            await WaitUntilSettledAsync(() => !view.IsDrawerVisuallyVisible,
                () => $"设置抽屉退场 visible={view.IsDrawerVisuallyVisible}");
            Check(!view.IsDrawerVisuallyVisible, "设置抽屉退场结束后彻底收起");

            view.OpenTransactionModal(new NeonTransactionConfig(
                Title: "动效验收预览窗",
                Subtitle: "仅验证弹窗入场缩放与退场收口，不改动任何文件",
                GameRunning: false,
                BlockedReason: null,
                AutoSnapshotNote: null,
                BoundaryNote: null,
                Token: "MOTIONTEST",
                Groups: Array.Empty<NeonDiffGroup>(),
                ConfirmLabel: "",
                CancelLabel: "关闭"));
            double modalMinScale = ReadScaleX(view.ModalSheetHostControl);
            double modalMinOp = view.ModalSheetHostControl.Opacity;
            await SampleOverAsync(() =>
            {
                double s = ReadScaleX(view.ModalSheetHostControl);
                if (s < modalMinScale) modalMinScale = s;
                if (view.ModalSheetHostControl.Opacity < modalMinOp) modalMinOp = view.ModalSheetHostControl.Opacity;
                return s;
            }, 250, () => WaitUntilSettledAsync(() => Math.Abs(ReadScaleX(view.ModalSheetHostControl) - 1.0) < 0.01 &&
                Math.Abs(view.ModalSheetHostControl.Opacity - 1.0) < 0.01,
                () => $"交易弹窗入场 scale={ReadScaleX(view.ModalSheetHostControl):F4}, opacity={view.ModalSheetHostControl.Opacity:F4}"));
            if (!SystemParameters.HighContrast)
            {
                Check(modalMinScale < 0.99 && modalMinOp < 0.85 &&
                      Math.Abs(ReadScaleX(view.ModalSheetHostControl) - 1.0) < 0.01 &&
                      Math.Abs(view.ModalSheetHostControl.Opacity - 1.0) < 0.01,
                    $"交易弹窗呈现轻缩放与淡入就位（缩放 {modalMinScale:F3} → 1.000，透明度 {modalMinOp:F2} → 1.00）");
            }
            view.CloseTransactionModal();
            Check(!view.IsModalOpen, "关闭交易弹窗时 IsModalOpen 立即变为 false");
            await WaitUntilSettledAsync(() => !view.IsModalVisuallyVisible && !view.IsModalClosing,
                () => $"交易弹窗退场 visible={view.IsModalVisuallyVisible}, closing={view.IsModalClosing}");
            Check(!view.IsModalVisuallyVisible && !view.IsModalClosing, "交易弹窗退场结束后彻底 Collapsed");

            // ----------------------------------------------------------------
            // TEST 12: BatchDock Rise & Toast Anti-Collision Offset
            // ----------------------------------------------------------------
            var firstModCb = Descendants<CheckBox>(view.DeskContentControl).First();
            firstModCb.IsChecked = true;
            firstModCb.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, firstModCb));
            view.ShowToast("已验证批量栏与提示浮层避让");
            await WaitUntilSettledAsync(() => view.IsBatchDockOpen && view.BatchDockControl.Visibility == Visibility.Visible &&
                ReadTransformY(view.ToastRackControl) < -40.0,
                () => $"批量栏入场 dock={view.BatchDockControl.Visibility}, toastY={ReadTransformY(view.ToastRackControl):F2}");
            double liftedToastY = ReadTransformY(view.ToastRackControl);
            Check(view.IsBatchDockOpen && view.BatchDockControl.Visibility == Visibility.Visible && liftedToastY < -40.0,
                $"批量操作栏浮出时 Toast 队列自动上移避让（Toast Y={liftedToastY:F1}px）");
            firstModCb = Descendants<CheckBox>(view.DeskContentControl).First();
            firstModCb.IsChecked = false;
            firstModCb.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, firstModCb));
            await WaitUntilSettledAsync(() => view.BatchDockControl.Visibility == Visibility.Collapsed &&
                Math.Abs(ReadTransformY(view.ToastRackControl)) < 1.0,
                () => $"批量栏退场 dock={view.BatchDockControl.Visibility}, toastY={ReadTransformY(view.ToastRackControl):F2}");
            double restToastY = ReadTransformY(view.ToastRackControl);
            Check(!view.IsBatchDockOpen && view.BatchDockControl.Visibility == Visibility.Collapsed && Math.Abs(restToastY) < 1.0,
                $"取消勾选后批量栏平滑收起且 Toast 队列归位（Toast Y={restToastY:F1}px）");
            view.ClearToasts();

            // ----------------------------------------------------------------
            // TEST 12B: Post-Scan Load Reveal Pill & Filter Settle Transition
            // ----------------------------------------------------------------
            var savedInvForReveal = modInventory;
            var savedRepForReveal = report;
            modInventory = null;
            report = null;
            await RefreshNeonWorkbenchAsync(preserveViewport: false);
            await Idle();

            modInventory = savedInvForReveal;
            report = savedRepForReveal;
            await RefreshNeonWorkbenchAsync(preserveViewport: false);
            var (_, revealMaxOp, _) = await SampleOverAsync(() => view.LoadRevealPillControl.Opacity, 280,
                () => WaitUntilSettledAsync(() => view.IsLoadRevealVisible && view.LoadRevealPillControl.Opacity >= 0.98,
                    () => $"加载胶囊入场 visible={view.IsLoadRevealVisible}, opacity={view.LoadRevealPillControl.Opacity:F4}"));
            string revealText = string.Join(" ", Descendants<TextBlock>(view.LoadRevealPillControl).Select(t => t.Text));
            Check(view.IsLoadRevealVisible && revealText.Contains("已加载") && revealMaxOp >= 0.98,
                $"模组加载完成弹出「已加载」浮动确认胶囊并稳定就位（Opacity={revealMaxOp:F2}）");
            await WaitUntilSettledAsync(() => !view.IsLoadRevealVisible,
                () => $"加载胶囊退场 visible={view.IsLoadRevealVisible}, opacity={view.LoadRevealPillControl.Opacity:F4}", timeoutMs: 3000);
            Check(!view.IsLoadRevealVisible,
                "「已加载」浮动确认胶囊停留后平滑退场并彻底收起");

            var issuePillBtn = Descendants<Button>(view)
                .First(b => (AutomationProperties.GetName(b) ?? "").StartsWith("需处理", StringComparison.Ordinal));
            issuePillBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, issuePillBtn));
            await SampleOverAsync(() => view.DeskContentControl.Opacity, 200);
            await WaitForOpacityAsync(view.DeskContentControl, "需处理筛选");
            Check(view.ActiveFilter == "issues" &&
                  view.WorkbenchStageControl.Opacity == 1.0 &&
                  view.TopbarControl.RenderTransform == Transform.Identity &&
                  Math.Abs(view.DeskContentControl.Opacity - 1.0) < 0.01,
                "切换筛选分类时列表轻快落定就位，顶栏与页面本体保持静止");
            var allPillBtn = Descendants<Button>(view)
                .First(b => (AutomationProperties.GetName(b) ?? "").StartsWith("全部", StringComparison.Ordinal));
            allPillBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, allPillBtn));
            await WaitForOpacityAsync(view.DeskContentControl, "返回全部筛选");
            await WaitForXAsync(view.FilterActivePillControl, TargetX(view.FilterActivePillControl, allPillBtn), "全部筛选胶囊");
            view.ClearToasts();

            // ----------------------------------------------------------------
            // TEST 13: MOD Row Live Jelly Toggle (no rebuild interruption!)
            // ----------------------------------------------------------------
            var rayToggleBtn = view.TryGetModRowToggleButton("Ray");
            var rayKnob = view.TryGetModRowToggleKnob("Ray");
            Check(rayToggleBtn != null && rayKnob != null, "可定位 Ray 列表行开关按钮与滑块实例");
            Border? FindRayKnob() => view.TryGetModRowToggleKnob("Ray");
            ManagedMod RayMod() => view.CurrentSnapshot!.AllRows.Single(r => r.Mod.Id == "Ray").Mod;
            var initialRay = RayMod();

            void ToggleRay()
            {
                var button = view.TryGetModRowToggleButton("Ray") ?? throw new InvalidOperationException("Ray 开关按钮缺失。");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
            }
            async Task WaitForRayAsync()
            {
                await WaitUntilSettledAsync(() => ToggleSettled("Ray"), () => ToggleWaitState("Ray"), timeoutMs: 20000, pollMs: 12);
                await WaitUntilSettledAsync(() => JellyAtRest(FindRayKnob()),
                    () => $"Ray 开关 width={FindRayKnob()?.Width:F3}");
            }
            async Task ResetRayFixtureAsync()
            {
                var disabledRay = RayMod();
                if (!IsolatedNeonCapture || !initialRay.Enabled || disabledRay.Enabled || disabledRay.Storage is not { } slot)
                    throw new InvalidOperationException("Ray 重采前没有可复原的隔离样本停用记录。");

                // The fixture starts with Ray enabled despite a disabled dependency. Recreate that
                // fixture state directly, then let the real watcher publish it before the next click.
                await AwaitFixtureWriteAndWatchAsync(neonFixtureRoot!, () =>
                {
                    string payload = Path.GetRelativePath(slot, disabledRay.Folder);
                    string receipt = Path.Combine(neonFixtureDataRoot!, $"motion-ray-{Guid.NewGuid():N}");
                    Directory.Move(slot, receipt);
                    try { Directory.Move(Path.Combine(receipt, payload), initialRay.Folder); }
                    catch
                    {
                        Directory.Move(receipt, slot);
                        throw;
                    }
                    return Task.CompletedTask;
                });
                await WaitForRayAsync();
                if (!RayMod().Enabled || !ReferenceEquals(FindRayKnob(), rayKnob))
                    throw new InvalidOperationException("Ray 重采前未恢复原启用状态和滑块。");
            }

            var raySample = await SampleJellyAsync(FindRayKnob, ToggleRay, 390, WaitForRayAsync);
            double? rayRetryScale = !SystemParameters.HighContrast && raySample.PeakWidth <= 17.5 &&
                initialRay.Enabled && !RayMod().Enabled && ReferenceEquals(FindRayKnob(), rayKnob) &&
                view.TryGetModRowSlowBadge("Ray")?.Visibility != Visibility.Visible
                ? SparseRetryScale(raySample.Flips == 1, raySample.Frames, "Ray 开关",
                    JellyReadings(raySample, FindRayKnob()!.Width))
                : null;
            if (rayRetryScale is double rayScale)
            {
                await ResetRayFixtureAsync();
                raySample = await ObserveRetryAsync(rayScale,
                    () => SampleJellyAsync(FindRayKnob, ToggleRay, 390, WaitForRayAsync));
                Record($"INFO Ray 开关第 2 次实测（retryScale={rayScale:F1}x，{raySample.Frames}，{JellyReadings(raySample, FindRayKnob()!.Width)}）");
            }

            var settledRayKnob = FindRayKnob();
            Check(ReferenceEquals(settledRayKnob, rayKnob), "Ray 停用后仍为同一滑块");
            if (!SystemParameters.HighContrast)
            {
                Check(raySample.PeakWidth > 17.5, $"Ray 中段拉伸（{raySample.Frames}，峰值宽 {raySample.PeakWidth:F1}px）");
                Check(Math.Abs((settledRayKnob?.Width ?? 0.0) - NeonMotion.JellyKnobRestWidth) < 0.25, "Ray 动画完成后宽度回稳");
            }
            Check(view.TryGetModRowSlowBadge("Ray")?.Visibility != Visibility.Visible, "Ray 完成后慢提示收起");
            ToggleRay();
            await WaitForRayAsync();
            await Idle();

            // ----------------------------------------------------------------
            // TEST 14: Shared Sliding Filter Capsule (glide, rapid redirect, count-only zero replay)
            // ----------------------------------------------------------------
            Button FindFilterBtn(string prefix) => Descendants<Button>(view)
                .First(b => (AutomationProperties.GetName(b) ?? "").StartsWith(prefix, StringComparison.Ordinal));

            double pillStartX = ReadTransformX(view.FilterActivePillControl);
            double pillStartWidth = view.FilterActivePillControl.ActualWidth;
            var charPillBtn = FindFilterBtn("角色与内容");
            var libPillBtn = FindFilterBtn("前置库");

            // 1) Click "角色与内容" then mid-flight redirect to "前置库"
            async Task<(MotionFrameStats Frames, bool Started, double MidX, double LastX, double TargetX, bool Redirected)>
                SamplePillRedirectAsync()
            {
                var frames = new MotionFrameStats();
                var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                double midX = double.NaN, lastX = pillStartX, targetX = 0.0;
                bool started = false, redirected = false;

                await WatchFramesAsync(() =>
                {
                    if (finished.Task.IsCompleted) return;
                    double x = ReadTransformX(view.FilterActivePillControl);
                    lastX = x;
                    bool atTarget = Math.Abs(x - targetX) < 1.5;
                    frames.RecordFrame(!atTarget);
                    if (x > pillStartX + 5.0 && x < targetX - 1.5)
                    {
                        midX = x;
                        try
                        {
                            libPillBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, libPillBtn));
                            redirected = view.ActiveFilter == "lib";
                        }
                        catch (Exception ex)
                        {
                            finished.SetException(ex);
                            return;
                        }
                        finished.SetResult();
                    }
                    else if (atTarget) finished.SetResult();
                }, async () =>
                {
                    Task observed = await Task.WhenAny(finished.Task, Task.Delay(ObservationMs(600)));
                    await observed;
                }, () =>
                {
                    frames.Start();
                    charPillBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, charPillBtn));
                    // Read the attached clock before WPF has evaluated the first animated value.
                    started = view.FilterActivePillControl.RenderTransform is TranslateTransform { HasAnimatedProperties: true };
                    targetX = TargetX(view.FilterActivePillControl, charPillBtn);
                });
                if (redirected)
                {
                    await SampleOverAsync(() => ReadTransformX(view.FilterActivePillControl), 280);
                    double libTargetX = TargetX(view.FilterActivePillControl, libPillBtn);
                    await WaitUntilSettledAsync(() => Math.Abs(ReadTransformX(view.FilterActivePillControl) - libTargetX) < 1.5 &&
                        Math.Abs(view.FilterActivePillControl.ActualWidth - libPillBtn.ActualWidth) < 1.5,
                        () => $"前置库胶囊 X={ReadTransformX(view.FilterActivePillControl):F2}, target={libTargetX:F2}, width={view.FilterActivePillControl.ActualWidth:F2}, targetWidth={libPillBtn.ActualWidth:F2}");
                }
                return (frames, started, midX, lastX, targetX, redirected);
            }

            static string PillReadings(double x, double targetX) => $"X={x:F2}px，首项目标={targetX:F2}px";
            var pillSample = await SamplePillRedirectAsync();
            bool startedPill = pillSample.Started && view.ActiveFilter == "char-content" &&
                Math.Abs(pillSample.LastX - pillStartX) > 5.0;
            double? pillRetryScale = double.IsNaN(pillSample.MidX)
                ? SparseRetryScale(startedPill, pillSample.Frames, "胶囊半路转向",
                    PillReadings(pillSample.LastX, pillSample.TargetX))
                : null;
            if (pillRetryScale is double pillScale)
            {
                allPillBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, allPillBtn));
                await WaitForOpacityAsync(view.DeskContentControl, "重采前返回全部筛选");
                await WaitUntilSettledAsync(() => Math.Abs(ReadTransformX(view.FilterActivePillControl) - pillStartX) < 0.05 &&
                    Math.Abs(view.FilterActivePillControl.ActualWidth - pillStartWidth) < 0.05,
                    () => $"重采前全部筛选胶囊 X={ReadTransformX(view.FilterActivePillControl):F2}, width={view.FilterActivePillControl.ActualWidth:F2}");
                if (view.ActiveFilter != "all")
                    throw new InvalidOperationException("胶囊重采前未恢复全部筛选。");

                pillSample = await ObserveRetryAsync(pillScale, SamplePillRedirectAsync);
                Record($"INFO 胶囊半路转向第 2 次实测（retryScale={pillScale:F1}x，{pillSample.Frames}，{PillReadings(pillSample.LastX, pillSample.TargetX)}）");
            }

            double midRedirectX = pillSample.MidX;
            if (double.IsNaN(midRedirectX))
                throw new InvalidOperationException($"动效验证失败：胶囊未命中半路转向窗口（{pillSample.Frames}，" +
                    $"{PillReadings(pillSample.LastX, pillSample.TargetX)}，起点={pillStartX:F2}px，retry={(pillRetryScale.HasValue ? 1 : 0)}）");
            Check(pillSample.Redirected, "连点分类筛选立即生效（ActiveFilter=lib），无需等动画结束");
            double pillLibX = ReadTransformX(view.FilterActivePillControl);
            double pillLibW = view.FilterActivePillControl.ActualWidth;
            double libTargetW = libPillBtn.ActualWidth;
            Check(midRedirectX > pillStartX + 5.0 &&
                  pillLibX > midRedirectX + 5.0 &&
                  Math.Abs(pillLibW - libTargetW) < 1.5,
                $"共用胶囊从旧项半路平滑转向最新目标并自适应宽（{pillStartX:F1}px → 半路 {midRedirectX:F1}px → {pillLibX:F1}px，W={pillLibW:F1}px）");

            // 2) Count-only refresh while on "lib": capsule stays put, does not jump/replay
            await RefreshNeonWorkbenchAsync(preserveViewport: true);
            var (minDuringRefreshX, maxDuringRefreshX, _) = await SampleOverAsync(() => ReadTransformX(view.FilterActivePillControl), 180);
            Check(Math.Abs(minDuringRefreshX - pillLibX) < 1.0 && Math.Abs(maxDuringRefreshX - pillLibX) < 1.0,
                $"仅计数/列表刷新时分类胶囊保持原地稳定不重播（X={minDuringRefreshX:F1}..{maxDuringRefreshX:F1}px）");

            // Return cleanly to "全部"
            allPillBtn = FindFilterBtn("全部");
            allPillBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, allPillBtn));
            await WaitForXAsync(view.FilterActivePillControl, TargetX(view.FilterActivePillControl, allPillBtn), "返回全部筛选胶囊");
            view.ClearToasts();

            // ----------------------------------------------------------------
            // TEST 7: System Animations Disabled (ClientAreaAnimationKey = false -> instant switch!)
            // ----------------------------------------------------------------
            view.Resources[animPrefKey] = false;
            await Idle();
            var still = new Border();
            NeonMotion.PlayCascadeReveal(view, still, 2);
            NeonMotion.PlayFilterSettle(view, still);
            NeonMotion.EnterInlineCard(view, still);
            Check(still.Opacity == 1 && ReadTransformY(still) == 0 && !still.HasAnimatedProperties,
                "系统关闭动画时，首屏列表、筛选与行内提示直接就位");

            view.SwitchTab("patches");
            Check(view.ActiveTab == "patches" && view.SecondaryTabHostControl.Opacity == 1.0,
                "系统关闭动画时，切到「补丁」页直接切换就位（无淡入）");
            view.SwitchTab("workbench");
            Check(view.ActiveTab == "workbench" && view.WorkbenchStageControl.Opacity == 1.0,
                "系统关闭动画时，切回「工作台」页直接切换就位");
            view.SelectMod("Ray");
            Check(view.IsInspectorOpen && view.InspectorPaneControl.Opacity == 1.0 &&
                  Math.Abs(view.InspectorSlideTransform.X) < 0.001,
                "系统关闭动画时，打开详情面板直接就位（Opacity=1.0, X=0）");
            view.CloseInspector();
            Check(!view.IsInspectorOpen && !view.IsInspectorVisuallyVisible && !view.IsInspectorClosing,
                "系统关闭动画时，关闭详情面板直接收起（无退场延迟）");
            view.OpenToolsDrawer();
            view.CloseToolsDrawer();
            Check(!view.IsDrawerOpen && !view.IsDrawerVisuallyVisible,
                "系统关闭动画时，设置抽屉直接收起（无退场延迟）");
            view.OpenTransactionModal(new NeonTransactionConfig(
                Title: "瞬关测试", Subtitle: "", GameRunning: false, BlockedReason: null,
                AutoSnapshotNote: null, BoundaryNote: null, Token: "INSTANT",
                Groups: Array.Empty<NeonDiffGroup>(), ConfirmLabel: "", CancelLabel: "关闭"));
            view.CloseTransactionModal();
            Check(!view.IsModalOpen && !view.IsModalVisuallyVisible,
                "系统关闭动画时，交易弹窗直接收起（无退场延迟）");

            // ----------------------------------------------------------------
            // PART B: Record with a fresh inventory, independent of the preceding failure paths.
            // ----------------------------------------------------------------
            await SetupNeonIsolatedFixtureAsync(parent);
            view.Resources[animPrefKey] = true;
            await ObserveWindowAsync(300);
            view.ClearToasts();
            view.DeskScrollControl.ScrollToTop();
            await Idle();

            await RecordMotionClipFramesAsync(view, Path.Combine(output, "frames"));
            Check(File.Exists(Path.Combine(output, "frames", "concat.txt")),
                "已按真实时间戳录制打开、换选、收起详情与切页的实时帧序列");
        }
        finally
        {
            view.Resources.Remove(animPrefKey);
            CloseModWatch();
        }
    }

    async Task RecordMotionClipFramesAsync(NeonWorkbenchView view, string framesDir)
    {
        if (Directory.Exists(framesDir)) Directory.Delete(framesDir, true);
        Directory.CreateDirectory(framesDir);

        const double captureScale = 6.0; // Software RenderTargetBitmap takes ~50ms/frame -> 50/6 ≈ 8.3ms real time (>100fps effective!)
        var captured = new List<MotionFrame>();

        (byte[] Pixels, int Width, int Height, int Stride) SnapshotView()
        {
            UpdateLayout();
            int w = Math.Max(1, (int)Math.Round(view.ActualWidth));
            int h = Math.Max(1, (int)Math.Round(view.ActualHeight));
            var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(view);
            int stride = w * 4;
            byte[] pixels = new byte[stride * h];
            rtb.CopyPixels(pixels, stride, 0);
            return (pixels, w, h, stride);
        }

        async Task AppendHoldAsync(double realHoldSec)
        {
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var snap = SnapshotView();
            captured.Add(new MotionFrame(snap.Pixels, snap.Width, snap.Height, snap.Stride, realHoldSec));
        }

        async Task CaptureTransitionAsync(Action trigger, int realWindowMs)
        {
            var localFrames = new List<((byte[] Pixels, int Width, int Height, int Stride) Snap, double WallMs)>();
            var localSw = Stopwatch.StartNew();
            trigger();
            localFrames.Add((SnapshotView(), 0.0));

            double wallTargetMs = realWindowMs * captureScale;
            while (localSw.Elapsed.TotalMilliseconds < wallTargetMs)
            {
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
                await Task.Delay(12);
                double t = localSw.Elapsed.TotalMilliseconds;
                localFrames.Add((SnapshotView(), t));
            }
            // Allow any final completion callback to finish cleanly
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            localFrames.Add((SnapshotView(), Math.Max(wallTargetMs, localSw.Elapsed.TotalMilliseconds)));

            for (int i = 0; i < localFrames.Count; i++)
            {
                double nextWall = i + 1 < localFrames.Count
                    ? localFrames[i + 1].WallMs
                    : localFrames[i].WallMs + 16.67 * captureScale;
                double realDurSec = Math.Clamp((nextWall - localFrames[i].WallMs) / (1000.0 * captureScale), 0.004, 0.05);
                var s = localFrames[i].Snap;
                captured.Add(new MotionFrame(s.Pixels, s.Width, s.Height, s.Stride, realDurSec));
            }
        }

        NeonMotion.RecordingTimeScale = captureScale;
        try
        {
            Button FindClipFilterBtn(string prefix)
            {
                var q = new Queue<DependencyObject>();
                q.Enqueue(view);
                while (q.Count > 0)
                {
                    var cur = q.Dequeue();
                    if (cur is Button b && (AutomationProperties.GetName(b) ?? "").StartsWith(prefix, StringComparison.Ordinal))
                        return b;
                    int count = VisualTreeHelper.GetChildrenCount(cur);
                    for (int i = 0; i < count; i++)
                        q.Enqueue(VisualTreeHelper.GetChild(cur, i));
                }
                throw new InvalidOperationException("Filter pill not found: " + prefix);
            }

            // 1. Calm Workbench landing (0.45s)
            await AppendHoldAsync(0.85);
            void ClickGate(string action)
            {
                var btn = FindClipFilterBtn(action);
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, btn));
            }
            await CaptureTransitionAsync(() => ClickGate("展开开局提示详情"), 230);
            await AppendHoldAsync(0.8);
            await CaptureTransitionAsync(() => ClickGate("收起开局提示详情"), 150);
            await AppendHoldAsync(0.45);

            // 2. Shared Filter Capsule glide + width morph + mid-flight rapid redirect
            await CaptureTransitionAsync(() =>
            {
                var btn = FindClipFilterBtn("需处理");
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, btn));
            }, 260);
            await AppendHoldAsync(0.40);

            await CaptureTransitionAsync(() =>
            {
                var btn = FindClipFilterBtn("角色与内容");
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, btn));
            }, 85);
            await CaptureTransitionAsync(() =>
            {
                var btn = FindClipFilterBtn("前置库");
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, btn));
            }, 260);
            await AppendHoldAsync(0.45);

            await CaptureTransitionAsync(() =>
            {
                var btn = FindClipFilterBtn("全部");
                btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, btn));
            }, 260);
            await AppendHoldAsync(0.50);

            // Open Ray, then change the selected MOD without moving the panel.
            await CaptureTransitionAsync(() => view.SelectMod("Ray"), 190);
            await AppendHoldAsync(1.05);

            // Switch to Phrolova.
            view.SelectMod("Phrolova");
            await AppendHoldAsync(0.9);

            // Close the inspector.
            await CaptureTransitionAsync(() => view.CloseInspector(), 175);
            await AppendHoldAsync(0.55);

            // Switch tabs with the topbar stationary.
            await CaptureTransitionAsync(() => view.SwitchTab("patches"), 185);
            await AppendHoldAsync(1.05);

            await CaptureTransitionAsync(() => view.SwitchTab("workbench"), 185);
            await AppendHoldAsync(0.55);

            // Use a leaf without blocked prerequisites so both directions commit.
            await CaptureTransitionAsync(() =>
            {
                var t = view.TryGetModRowToggleButton("intentgraph2");
                t?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, t));
            }, 340);
            for (int i = 0; i < 100 && (busy || transactionWriting || modInventoryRefreshRunning || view.IsModToggleInFlight("intentgraph2")); i++)
                await Task.Delay(20);
            await AppendHoldAsync(0.55);

            await CaptureTransitionAsync(() =>
            {
                var t = view.TryGetModRowToggleButton("intentgraph2");
                t?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, t));
            }, 340);
            for (int i = 0; i < 100 && (busy || transactionWriting || modInventoryRefreshRunning || view.IsModToggleInFlight("intentgraph2")); i++)
                await Task.Delay(20);
            await AppendHoldAsync(0.55);
        }
        finally
        {
            NeonMotion.RecordingTimeScale = 1.0;
        }

        // Persist captured frames as lossless PNG + ffmpeg concat manifest with exact real-time durations
        var concat = new StringBuilder();
        for (int i = 0; i < captured.Count; i++)
        {
            var f = captured[i];
            string fileName = $"f{i:D4}.png";
            string fullPath = Path.Combine(framesDir, fileName);
            var bs = BitmapSource.Create(f.Width, f.Height, 96, 96, PixelFormats.Bgra32, null, f.Pixels, f.Stride);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bs));
            using (var fs = File.Create(fullPath)) enc.Save(fs);

            concat.AppendLine($"file '{fileName}'");
            concat.AppendLine($"duration {f.DurationSec.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)}");
        }
        // ffmpeg concat demuxer requires repeating the last file without duration
        if (captured.Count > 0)
            concat.AppendLine($"file 'f{captured.Count - 1:D4}.png'");

        File.WriteAllText(Path.Combine(framesDir, "concat.txt"), concat.ToString(), new UTF8Encoding(false));
    }
}
