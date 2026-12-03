using System.Windows;
using System.Windows.Media.Imaging;

namespace SpirePatch;

public partial class MainWindow : Window
{
    public MainWindow(bool onlineStartup = true, ManagerUpdates? updates = null)
        : this(onlineStartup, updates, null) { }

    internal MainWindow(bool onlineStartup, ManagerUpdates? updates, string? isolatedStartupDataRoot)
    {
        neonFixtureDataRoot = isolatedStartupDataRoot;
        if (isolatedStartupDataRoot != null) neonOverrideLifecycleEvidence = LifecycleEvidenceSource.Empty;
        rememberEnvironment = onlineStartup;
        if (updates != null)
        {
            managerUpdates.Dispose();
            managerUpdates = updates;
        }
        managerUpdateChannel = onlineStartup ? ManagerUpdates.LoadChannel(NeonDataRoot) : ManagerUpdateChannel.Stable;
        Width = 1280;
        Height = 850;
        MinWidth = 1020;
        MinHeight = 720;
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/assets/SpirePatch.ico", UriKind.Absolute)); }
        catch { }
        Closing += GuardWindowClosing;
        Closed += (_, _) => ReleaseWindowResources();
        FontFamily = new("Microsoft YaHei UI, Segoe UI");
        FontSize = 14;
        UseLayoutRounding = true;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowNeonWorkbench();
        if (onlineStartup) Loaded += async (_, _) =>
        {
            if (isolatedStartupDataRoot == null) _ = CheckManagerUpdatesAsync(false);
            await LocateGameAsync(true);
            if (neonWindowClosing) return;
            if (selectedInstallRoot != null && (modInventory == null || report == null || modInventoryDirty))
                await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
            RefreshNeonWorkbench(preserveViewport: true);
        };
    }
}
