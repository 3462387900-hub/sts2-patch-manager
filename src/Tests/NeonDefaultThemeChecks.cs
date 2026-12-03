using System.IO;
using System.Windows;
using System.Windows.Threading;

namespace SpirePatch;

public partial class MainWindow
{
    internal static async Task CheckDefaultThemeAsync(string report)
    {
        string parent = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!, "startup-" + Guid.NewGuid().ToString("N"));
        string game = Path.Combine(parent, "game");
        Directory.CreateDirectory(game);
        File.WriteAllBytes(Path.Combine(game, "SlayTheSpire2.exe"), []);
        File.WriteAllText(Path.Combine(game, ".spirepatch-fixture"), "isolated");
        using var log = File.CreateText(report);
        foreach (string scenario in new[] { "missing", "corrupt", "atlas-native", "classic", "workspace", UiThemes.Neon })
        {
            string data = Path.Combine(parent, scenario);
            GameEnvironment.SaveRoot(Path.Combine(data, "偏好.json"), game);
            string file = UiThemes.SettingsPath(data);
            if (scenario != "missing")
                File.WriteAllText(file, scenario == "corrupt" ? "{" : $$"""{"Schema":1,"Theme":"{{scenario}}"}""");
            string? Hash() => File.Exists(file) ? Catalog.Hash(file) : null;
            string? before = Hash();
            var window = new MainWindow(onlineStartup: true, updates: null, isolatedStartupDataRoot: data)
            {
                NeonOffscreenCheck = true, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                Top = -15000, Left = -15000
            };
            Application.Current.MainWindow = window;
            bool CorrectScreen() => window.neonWorkbenchView != null && window.Content == window.neonWorkbenchView &&
                window.neonGameMonitor?.IsEnabled == true && GameRootIoScope.CoordinateProcess;
            try
            {
                bool initial = CorrectScreen();
                window.Show();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                if (!initial || !CorrectScreen() || window.selectedInstallRoot != game || Hash() != before)
                    throw new InvalidOperationException($"首屏、隔离目录或主题文件校验失败：{scenario}");
            }
            finally
            {
                bool drained = await window.DrainNeonFixtureBeforeShutdownAsync();
                window.Close();
                if (!drained || window.IsVisible) throw new InvalidOperationException($"窗口未正常关闭：{scenario}");
            }
            string? after = Hash();
            if (after != before) throw new InvalidDataException($"关闭后主题文件变化：{scenario}");
            log.WriteLine($"PASS {scenario} => neon, before={before ?? "missing"}, after={after ?? "missing"}");
        }
    }
}
