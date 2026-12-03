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
        bool Ready(string root) => selectedInstallRoot == root && NeonRecoveryChecked(root) &&
            !busy && !transactionWriting && !modInventoryDirty && !ToggleWorkPending() &&
            view.CurrentSnapshot?.GameRoot == root && Ray()?.IsEnabled == true;
        async Task Select(string root)
        {
            string oldRoot = selectedInstallRoot!;
            installPreview = new(true, "Preview", oldRoot, "test", "old-token", "", "", [], 0);
            UseGameRoot(root);
            Check(installPreview == null && report == null && lifecycleReport == null && retirePreview == null,
                "切换目录清除旧安装确认、扫描和补丁健康结论");
            await RequestNeonWork(NeonScanWork.Directory);
            await Wait(() => Ready(root), $"当前目录 {Path.GetFileName(root)} 的真实扫描及按钮就绪");
        }

        await Wait(() => Ready(a) && observations >= 2, "Neon 闲置定时探测与冷启动扫描就绪");
        Check(Content == view && neonGameMonitor?.IsEnabled == true,
            "冷启动直接显示 Neon 并启用独立进程监测");
        Check(view.LaunchButtonControl.IsEnabled && view.CurrentSnapshot?.GameRoot == a,
            "有效已扫描目录与启动控件同步，无需实际启动游戏");
        long scans = NeonDependencyBuildCount;
        int watch = modFileWatcher.ChangeVersion;
        running = true;
        await Wait(() => view.CurrentSnapshot?.GameRunning == true && Ray()?.IsEnabled == false, "闲置外部启动同步");
        Check(view.CurrentSnapshot?.GameRunning == true && Ray()?.IsEnabled == false,
            "闲置探测感知外部游戏启动，GameRunning 为真并锁定 Ray 写按钮");
        running = false;
        await Wait(() => view.CurrentSnapshot?.GameRunning == false && Ray()?.IsEnabled == true, "闲置外部退出同步");
        Check(view.CurrentSnapshot?.GameRunning == false && Ray()?.IsEnabled == true &&
            modFileWatcher.ChangeVersion == watch && NeonDependencyBuildCount == scans,
            "闲置探测感知外部退出并恢复 Ray 写按钮，期间无清单重扫");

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
        var checkedState = new Dictionary<string, NeonRecoveryStatus>(neonRecoveryStates[a]);
        neonRecoveryStates.Remove(a);
        Check(!NeonCanWrite(a), "事务恢复尚未检查时拒绝写入");
        foreach (string operation in new[] { NeonZipRecoveryKind, NeonUpdateRecoveryKind, NeonSnapshotRecoveryKind })
        {
            neonRecoveryStates[a] = new(checkedState);
            NeonSetRecoveryFailure(a, operation, Path.Combine(NeonDataRoot, "guard"), "隔离阻断");
            Check(!NeonCanWrite(a), $"{operation} 阻断拒绝写入");
        }
        neonRecoveryStates[a] = checkedState;
        Check(NeonCanWrite(a), "恢复状态通过后允许写入");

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
        Check(!IsVisible && neonGameMonitor?.IsEnabled == false &&
            view.ActiveWorkbenchTimers == 0 && modWatcherClosed && modFileWatcher.CurrentRoot == null &&
            observations == probesBeforeClose, "关闭停止 Neon 定时器与原生监测，迟到探测未重新激活");
        Check(updateProbe.Disposed && discoveryProbe.Disposed && githubModUpdates == null && githubDiscovery == null,
            "关闭释放 GitHub 更新与发现 HTTP 服务");
    }
}
