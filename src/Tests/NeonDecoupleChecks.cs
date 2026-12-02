using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;

namespace SpirePatch;

public partial class MainWindow
{
    sealed class DecoupleDisposalProbe : HttpMessageHandler
    {
        internal bool Disposed { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(new InvalidOperationException("此夹具不访问网络。"));
        protected override void Dispose(bool disposing)
        {
            Disposed |= disposing;
            base.Dispose(disposing);
        }
    }

    internal static async Task RunNeonDecoupleCheckAsync(string output)
    {
        output = Path.GetFullPath(output);
        string parent = Path.Combine(Path.GetDirectoryName(output)!, "decouple-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(parent);
        string MakeFixture(string name)
        {
            string game = Path.Combine(parent, name);
            string mod = Path.Combine(game, "mods", "Ray");
            Directory.CreateDirectory(mod);
            File.WriteAllBytes(Path.Combine(game, "SlayTheSpire2.exe"), []);
            File.WriteAllText(Path.Combine(game, ".spirepatch-fixture"), "isolated");
            File.WriteAllText(Path.Combine(mod, "Ray.json"), """{"id":"Ray","name":"Ray","version":"1.0.0","has_dll":true}""");
            File.WriteAllText(Path.Combine(mod, "Ray.dll"), "decouple fixture");
            return game;
        }

        string a = MakeFixture("A"), b = MakeFixture("B");
        string data = Path.Combine(parent, "data");
        Directory.CreateDirectory(data);
        UiThemes.Save(data, UiThemes.Neon);
        GameEnvironment.SaveRoot(Path.Combine(data, "偏好.json"), a);
        var window = new MainWindow(onlineStartup: true, updates: null, isolatedStartupDataRoot: data)
        {
            NeonOffscreenCheck = true, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -15000, Top = -15000, ShowActivated = false
        };
        Application.Current.MainWindow = window;
        try
        {
            window.Show();
            await window.CheckNeonDecoupleAsync(output, a, b);
        }
        finally
        {
            if (window.IsVisible && !window.transactionWriting) window.Close();
        }
    }

    async Task CheckNeonDecoupleAsync(string output, string a, string b)
    {
        var lines = new List<string>();
        void Log(string line)
        {
            lines.Add(line);
            File.WriteAllLines(output, lines);
        }
        void Check(bool condition, string message)
        {
            Log((condition ? "PASS " : "FAIL ") + message);
            if (!condition) throw new InvalidOperationException(message);
        }

        async Task Wait(Func<bool> ready, string description)
        {
            var elapsed = Stopwatch.StartNew();
            while (!ready())
            {
                if (elapsed.Elapsed > TimeSpan.FromSeconds(12))
                {
                    Check(false, description);
                    return;
                }
                await Task.Delay(25);
            }
        }

        var view = neonWorkbenchView!;
        bool running = false;
        int observations = 0;
        TaskCompletionSource<bool>? hold = null;
        NeonScanStamp? held = null;
        NeonScanStamp? latest = null;
        string? holdRoot = null;
        neonFixtureProcessProbe = stamp =>
        {
            observations++;
            latest = stamp;
            if (holdRoot != null && stamp.Root == holdRoot)
            {
                holdRoot = null;
                held = stamp;
                return hold!.Task;
            }
            return Task.FromResult(running);
        };
        Button? Ray() => view.TryGetModRowToggleButton("Ray");
        bool OldShellAbsent() => shell is null && navigation is null && content is null && pageScroll is null &&
            toast is null && backButton is null && launchButton is null && backHistory is null &&
            controlsTimer is null && currentVisit is null && glassAmbientSurface is null && glassSidebarSurface is null &&
            legacyNavigationVisits == 0 && legacyControlUpdates == 0;
        bool Ready(string root) => selectedInstallRoot == root && NeonRecoveryChecked(root) &&
            !busy && !transactionWriting && !modInventoryDirty && !ToggleWorkPending() &&
            view.CurrentSnapshot?.GameRoot == root && Ray()?.IsEnabled == true;
        async Task Select(string root)
        {
            UseGameRoot(root);
            await RequestNeonWork(NeonScanWork.Directory);
            await Wait(() => Ready(root), $"当前目录 {Path.GetFileName(root)} 的真实扫描及按钮就绪");
        }

        await Wait(() => Ready(a) && observations >= 2, "Neon 闲置定时探测与冷启动扫描就绪");
        Check(Content == view && OldShellAbsent() && neonGameMonitor?.IsEnabled == true,
            "持久化 Neon 冷启动不创建旧控件、旧导航或旧刷新定时器");
        Log($"INFO cold shell={shell != null} legacyVisits={legacyNavigationVisits} legacyUpdates={legacyControlUpdates}");
        long scans = NeonDependencyBuildCount;
        int watch = modFileWatcher.ChangeVersion;
        running = true;
        await Wait(() => view.CurrentSnapshot?.GameRunning == true && Ray()?.IsEnabled == false, "闲置外部启动同步");
        Check(view.CurrentSnapshot?.GameRunning == true && Ray()?.IsEnabled == false,
            "闲置探测感知外部游戏启动，GameRunning 为真并锁定 Ray 写按钮");
        running = false;
        await Wait(() => view.CurrentSnapshot?.GameRunning == false && Ray()?.IsEnabled == true, "闲置外部退出同步");
        Check(view.CurrentSnapshot?.GameRunning == false && Ray()?.IsEnabled == true && OldShellAbsent() &&
            modFileWatcher.ChangeVersion == watch && NeonDependencyBuildCount == scans,
            "闲置探测感知外部退出并恢复 Ray 写按钮，期间无扫描或旧壳回调");

        async Task Arm(string root)
        {
            held = null;
            hold = new(TaskCreationOptions.RunContinuationsAsynchronously);
            holdRoot = root;
            await Wait(() => held != null, "待放行的探测已由独立定时器发起");
        }

        async Task RejectDelayed(string newRoot, bool samePath)
        {
            var old = held!.Value;
            await Wait(() => latest is { } probe && probe.Root == newRoot && probe.RootEpoch != old.RootEpoch,
                "新目录观测先于旧探测返回");
            int discarded = neonDiscardedProcessProbes;
            hold!.SetResult(true);
            await Wait(() => neonDiscardedProcessProbes > discarded, "迟到探测由产品守卫丢弃");
            Check(view.CurrentSnapshot is { GameRunning: false } snapshot && snapshot.GameRoot == newRoot &&
                !NeonCachedGameRunning(newRoot) && Ray()?.IsEnabled == true && (old.Root == newRoot) == samePath,
                samePath ? "A→B→A 同路径迟到探测由 RootEpoch 拒绝" : "A→B 切目录后拒绝旧路径迟到探测");
            Log($"INFO delayed old={old.RootEpoch}/{old.Generation} current={neonRootEpoch}/{modFileWatcher.ChangeVersion}");
        }

        await Arm(a);
        await Select(b);
        await RejectDelayed(b, samePath: false);
        await Select(a);
        await Arm(a);
        await Select(b);
        await Select(a);
        await RejectDelayed(a, samePath: true);
        Check(OldShellAbsent(), "切目录和后台 Watch 归静仍未触发旧导航或旧全局控件更新");

        var checkedState = new Dictionary<string, NeonRecoveryStatus>(neonRecoveryStates[a]);
        neonRecoveryStates.Remove(a);
        ChangeUiTheme(UiThemes.Workspace);
        Check(UiThemes.IsNeon && OldShellAbsent(), "事务恢复尚未检查时拒绝切换到 Workspace");
        foreach (string operation in new[] { NeonZipRecoveryKind, NeonUpdateRecoveryKind, NeonSnapshotRecoveryKind })
        {
            neonRecoveryStates[a] = new(checkedState);
            NeonSetRecoveryFailure(a, operation, Path.Combine(NeonDataRoot, "guard"), "隔离阻断");
            foreach (string theme in new[] { UiThemes.Classic, UiThemes.Workspace })
            {
                ChangeUiTheme(theme);
                Check(UiThemes.IsNeon && OldShellAbsent(), $"{operation} 阻断不能通过 {theme} 绕开");
            }
        }
        neonRecoveryStates[a] = checkedState;
        ChangeUiTheme(UiThemes.Workspace);
        Check(UiThemes.Active == UiThemes.Workspace && Content == shell && shell is not null &&
            currentVisit?.Key == "总览" && controlsTimer?.IsEnabled == true && neonGameMonitor?.IsEnabled == false,
            "切至 Workspace 才建立侧栏与顶栏并启用旧控件定时器");
        var legacyShell = shell;
        classicThemeButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, classicThemeButton));
        Check(UiThemes.Active == UiThemes.Classic && ReferenceEquals(Content, legacyShell),
            "Workspace 侧栏仍能切换到 Classic 并复用旧壳");
        neonThemeButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, neonThemeButton));
        Check(UiThemes.IsNeon && Content == view && neonGameMonitor?.IsEnabled == true && controlsTimer?.IsEnabled == false,
            "Classic 侧栏仍能切回原 Neon 视图并停掉旧控件回调");
        int visits = legacyNavigationVisits, updates = legacyControlUpdates;
        await Task.Delay(950);
        Check(visits > 0 && updates > 0 && visits == legacyNavigationVisits && updates == legacyControlUpdates,
            "回到 Neon 后旧导航与旧刷新计数保持不变");
        Log($"INFO after-legacy shell={shell != null} legacyVisits={visits} legacyUpdates={updates}");

        var updateProbe = new DecoupleDisposalProbe();
        var discoveryProbe = new DecoupleDisposalProbe();
        githubModUpdates?.Dispose();
        githubDiscovery?.Dispose();
        githubRoot = a;
        githubModUpdates = new GitHubModUpdates(NeonDataRoot, a, updateProbe);
        githubDiscovery = new GitHubModDiscovery(discoveryProbe);
        await Arm(a);
        // More than the visible toast limit to prove the evicted timers are stopped too.
        for (int i = 0; i < 5; i++) view.ShowToast("关闭清理验证 " + i);
        Check(view.ActiveWorkbenchTimers >= 5 && modFileWatcher.CurrentRoot == a, "关闭前本机监听器与 Neon 视图定时器均存活");
        transactionWriting = true;
        Close();
        Check(IsVisible && !modWatcherClosed && neonGameMonitor?.IsEnabled == true, "写锁有效时 Closing 拒绝提前清理");
        transactionWriting = false;
        var canceledPreview = new CancellationTokenSource();
        neonPreviewPreparationCancellation = canceledPreview;
        Close();
        Check(IsVisible && canceledPreview.IsCancellationRequested && !modWatcherClosed, "预览清理未完成时 Closing 只发出取消请求");
        neonPreviewPreparationCancellation = null;
        canceledPreview.Dispose();

        int discardedBeforeClose = neonDiscardedProcessProbes;
        int probesBeforeClose = observations;
        Close();
        hold!.SetResult(true);
        await Wait(() => neonDiscardedProcessProbes > discardedBeforeClose, "窗口关闭后迟到探测已丢弃");
        await Task.Delay(600);
        Check(!IsVisible && neonGameMonitor?.IsEnabled == false && controlsTimer?.IsEnabled == false &&
            view.ActiveWorkbenchTimers == 0 && modWatcherClosed && modFileWatcher.CurrentRoot == null &&
            observations == probesBeforeClose, "关闭停止 Neon/旧壳定时器与原生监测，迟到探测未重新激活");
        Check(updateProbe.Disposed && discoveryProbe.Disposed && githubModUpdates == null && githubDiscovery == null,
            "关闭释放 GitHub 更新与发现 HTTP 服务");
    }
}
