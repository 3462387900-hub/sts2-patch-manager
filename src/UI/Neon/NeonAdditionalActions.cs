using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace SpirePatch;

internal sealed partial class NeonWorkbenchView
{
    internal event Action? RequestPatchPackageOptions, RequestPatchHistory, RequestManagerHistory;
    internal event Action<ManagedMod>? RequestCleanupModBackups;
}

public partial class MainWindow
{
    void NeonOpenDataRecords(string folder)
    {
        string path = Path.Combine(NeonDataRoot, folder);
        if (Directory.Exists(path)) OpenUrl(path);
        else neonWorkbenchView?.ShowToast("当前没有可查看的记录。");
    }

    void NeonOpenPatchPackageOptions()
    {
        if (neonWorkbenchView is not { } view || neonWindowClosing) return;
        var actions = new WrapPanel();

        void Add(string label, Action action, bool enabled = true)
        {
            var button = NeonWidgets.CreateStyledButton(view, label, "NeonSecondaryButton", action, "sm");
            button.Margin = new Thickness(0, 0, 8, 6);
            button.IsEnabled = enabled;
            actions.Children.Add(button);
        }

        bool available = !busy && !transactionWriting && !onlineBusy;
        Add("选择已下载的 ZIP", () =>
        {
            var dialog = new OpenFileDialog
            {
                Title = "选择本版支持的修复载荷 ZIP",
                Filter = "ZIP 修复包|*.zip"
            };
            if (dialog.ShowDialog(this) != true || !UiThemes.IsNeon || busy || transactionWriting) return;
            localPackage = Path.GetFullPath(dialog.FileName);
            preparedPackage = null;
            installPreview = null;
            lastInstallResult = null;
            NeonOpenPatchPackageOptions();
        }, available);
        if (localPackage != null)
            Add("使用默认载荷", () =>
            {
                localPackage = null;
                preparedPackage = null;
                installPreview = null;
                lastInstallResult = null;
                NeonOpenPatchPackageOptions();
            }, available);
        Add("下载整合包并校验", () =>
        {
            view.CloseTransactionModal();
            _ = NeonDownloadPatchBundleAsync();
        }, available);
        Add("检查补丁整理与中断恢复", () =>
        {
            view.CloseTransactionModal();
            _ = NeonPreviewOrganizePatchesAsync();
        }, available && selectedInstallRoot != null);
        if (onlineBusy)
            Add("取消网络操作", () => onlineCancellation?.Cancel());
        Add("打开发布说明", () => OpenUrl(BundleInstaller.SupportedBundle.ReleaseUrl));
        Add("打开 GitHub 仓库", () => OpenUrl(OnlineSource.RepositoryUrl));

        bool canPreview = available && selectedInstallRoot is { } root && !modInventoryDirty &&
            NeonCanWrite(root) && !NeonCachedGameRunning(root);
        view.OpenGameWriteModal(new NeonTransactionConfig(
            Title: "修复整合包",
            Subtitle: localPackage == null ? BundleInstaller.SupportedBundle.FileName : "已选择本地 ZIP · " + Path.GetFileName(localPackage),
            GameRunning: selectedInstallRoot is { } gameRoot && NeonCachedGameRunning(gameRoot),
            BlockedReason: null,
            AutoSnapshotNote: null,
            BoundaryNote: "安装器会核对本版允许的 ZIP 长度与 SHA-256。完整范围预览由安装器按实际盘面跳过不适用项。",
            Token: "PATCH-BUNDLE",
            Groups: [],
            ConfirmLabel: canPreview ? "预览完整整合包" : "",
            CancelLabel: "关闭",
            OnConfirmAsync: canPreview ? () => NeonPreviewPatchInstallAsync(null) : null,
            CustomContent: actions));
    }

    async Task NeonDownloadPatchBundleAsync()
    {
        if (neonWorkbenchView is not { } view || onlineBusy || neonWindowClosing || neonFixtureDataRoot != null) return;
        var bundle = BundleInstaller.SupportedBundle;
        var dialog = new SaveFileDialog { FileName = bundle.FileName, Filter = "ZIP 修复包|*.zip" };
        if (dialog.ShowDialog(this) != true || !UiThemes.IsNeon || onlineBusy || neonWindowClosing) return;
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        onlineCancellation = cancellation;
        onlineBusy = true;
        onlineStatus = "正在下载并校验修复整合包…";
        RefreshNeonWorkbench(preserveViewport: true);
        try
        {
            await onlineSource.DownloadAsync(bundle, dialog.FileName, ct: cancellation.Token);
            onlineStatus = "修复整合包已下载，长度与 SHA-256 校验一致。";
        }
        catch (Exception error) { onlineStatus = "下载未完成：" + error.Message; }
        finally
        {
            onlineBusy = false;
            onlineCancellation = null;
            if (!neonWindowClosing && UiThemes.IsNeon)
            {
                view.ShowToast(onlineStatus);
                RefreshNeonWorkbench(preserveViewport: true);
            }
        }
    }

    async Task NeonRecoverPatchOrganizationAsync(NeonScanStamp stamp)
    {
        using var scope = CoordinateNeonRootIo();
        if (busy || transactionWriting || !NeonPreviewRootCurrent(stamp.Root, stamp.RootEpoch) || !NeonCanWrite(stamp.Root))
            return;
        busy = true;
        transactionWriting = true;
        try
        {
            await Task.Run(() => PatchOrganizer.Recover(stamp.Root));
            await NeonCompleteCommittedWriteAsync(stamp.Root, "已核对并恢复未完成的补丁整理", () => { },
                "补丁整理已恢复，需重新核验补丁健康。", "恢复了未完成的补丁整理。");
        }
        catch (Exception error)
        {
            neonWorkbenchView?.ShowToast("整理恢复未完成，请保留现场：" + error.Message, NeonTone.Cinnabar);
        }
        finally
        {
            NeonDeferWriteQuietPeriod(stamp);
            await NeonFinishWriteAsync();
        }
    }

    async Task NeonPreviewCleanupModBackupsAsync(ManagedMod mod)
    {
        if (neonWorkbenchView is not { } view || busy || transactionWriting || selectedInstallRoot is not { } root ||
            !NeonCanWrite(root)) return;
        var stamp = NeonCaptureScanStamp(root);
        try
        {
            bool running = await CheckGameRunningOffUiAsync(root);
            string[] old = await Task.Run(() => GitHubModInstaller.CleanupCandidates(root, mod));
            if (busy || transactionWriting || !NeonPreviewRootCurrent(root, stamp.RootEpoch) || !NeonCanWrite(root)) return;
            if (old.Length == 0)
            {
                view.ShowToast("没有可清理的旧备份，最近一份备份会保留。");
                return;
            }
            var choices = new StackPanel();
            var boxes = old.Select(path => new CheckBox
            {
                Content = Path.GetFileName(path), Foreground = NeonPalette.InkPrimary, Margin = new Thickness(0, 4, 0, 4)
            }).ToArray();
            foreach (var box in boxes) choices.Children.Add(box);
            view.OpenGameWriteModal(new NeonTransactionConfig(
                Title: "清理单 MOD 旧备份",
                Subtitle: mod.Name,
                GameRunning: running,
                BlockedReason: null,
                AutoSnapshotNote: null,
                BoundaryNote: "仅删除勾选的旧备份，最近一份和当前 MOD 文件会保留。删除无法撤销。",
                Token: "MOD-BACKUP-CLEAN",
                Groups: [],
                ConfirmLabel: "清理选中的备份",
                Danger: true,
                OnConfirmAsync: () => NeonConfirmCleanupModBackupsAsync(stamp, mod, old.Where((_, i) => boxes[i].IsChecked == true).ToArray()),
                CustomContent: choices));
        }
        catch (Exception error)
        {
            if (NeonPreviewRootCurrent(root, stamp.RootEpoch))
                view.ShowToast("读取旧备份未完成：" + error.Message, NeonTone.Cinnabar);
        }
    }

    async Task NeonConfirmCleanupModBackupsAsync(NeonScanStamp stamp, ManagedMod mod, string[] chosen)
    {
        using var scope = CoordinateNeonRootIo();
        if (busy || transactionWriting || !NeonPreviewRootCurrent(stamp.Root, stamp.RootEpoch) ||
            !NeonCanWrite(stamp.Root)) return;
        if (chosen.Length == 0)
        {
            neonWorkbenchView?.ShowToast("未选择旧备份，未执行清理。");
            return;
        }

        busy = true;
        transactionWriting = true;
        try
        {
            int count = await Task.Run(() => GitHubModInstaller.CleanupBackups(stamp.Root, mod, chosen));
            RecordNeonActivity("restore", $"清理了「{mod.Name}」的 {count} 份旧备份。");
            neonWorkbenchView?.ShowToast($"已清理 {count} 份旧备份，最近一份保留。");
        }
        catch (Exception error) { neonWorkbenchView?.ShowToast("旧备份清理未完成：" + error.Message, NeonTone.Cinnabar); }
        finally
        {
            NeonDeferWriteQuietPeriod(stamp);
            await NeonFinishWriteAsync();
        }
    }
}
