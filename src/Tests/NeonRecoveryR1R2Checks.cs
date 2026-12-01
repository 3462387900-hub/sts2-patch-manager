using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace SpirePatch;

internal static class NeonRecoveryR1R2Checks
{
    const string StageFolder = "尖塔修补站_环境恢复暂存";
    internal sealed record Fixture(string Kind, int StagePid, string Home, string A, string B,
        string DataRoot, string Transaction, string OriginalDllHash, string SafetyId, string TargetId,
        ManagedMod Mod, ModTogglePlan Toggle, ModEnvironmentSnapshotPreview Restore);
    static string FixturePath(string home) => Path.Combine(home, "fixture.json");
    internal static Fixture Load(string home) =>
        JsonSerializer.Deserialize<Fixture>(File.ReadAllText(FixturePath(home)))!;

    internal static void Stage(string home, string kind)
    {
        if (kind is not ("r1-a" or "r1-b" or "r2-a" or "r2-b"))
            throw new ArgumentException("Unknown cold recovery fixture.");
        // The parent allocates a fresh directory. Never stage into a supplied existing tree.
        if (!Directory.Exists(home) || Directory.EnumerateFileSystemEntries(home).Any())
            throw new InvalidOperationException("Recovery fixture requires an empty case directory.");
        home = Path.GetFullPath(home);
        string a = MakeGame("A"), b = MakeGame("B");
        string data = Directory.CreateDirectory(Path.Combine(home, "data")).FullName;
        GameEnvironment.SaveRoot(Path.Combine(data, "偏好.json"), a);
        UiThemes.Save(data, UiThemes.Neon);

        var mod = ModManager.Scan(a).Mods.Single();
        var toggle = ModManager.Preview(a, mod.Folder, false);
        var target = ModEnvironmentSnapshots.Create(a, data, "目标快照");
        File.WriteAllText(Path.Combine(mod.Folder, "Writer.dll"), "original payload");
        var safety = ModEnvironmentSnapshots.Create(a, data, "恢复前自动保护");
        var restore = ModEnvironmentSnapshots.PreviewRestore(a, data, target.Id);
        string originalHash = Catalog.Hash(Path.Combine(mod.Folder, "Writer.dll"));
        string id = Guid.NewGuid().ToString("N");
        string transaction;
        if (kind.StartsWith("r1", StringComparison.Ordinal))
        {
            transaction = Directory.CreateDirectory(Path.Combine(data, "MOD更新事务", id)).FullName;
            string backup = Directory.CreateDirectory(Path.Combine(transaction, "backup")).FullName;
            string stage = Path.Combine(home, "stage-" + id);
            string payload = Directory.CreateDirectory(Path.Combine(stage, "payload")).FullName;
            foreach (string file in Directory.GetFiles(mod.Folder))
            {
                File.Copy(file, Path.Combine(backup, Path.GetFileName(file)));
                File.Copy(file, Path.Combine(payload, Path.GetFileName(file)));
            }
            File.WriteAllText(Path.Combine(payload, "Writer.dll"), "next payload");
            string prefix = Path.Combine(a, "mods", ".spirepatch-update-" + id);
            var journal = new ModUpdateApplyTransactionJournal(1, id, a, mod.Id, mod.Folder,
                transaction, backup, stage, payload, prefix + ".prepared", prefix + ".previous",
                "Committing", "1.0", "2.0", ModManager.FileSnapshot(mod.Folder),
                ModManager.FileSnapshot(payload), DateTimeOffset.UtcNow);
            File.WriteAllText(Path.Combine(transaction, "transaction.json"), JsonSerializer.Serialize(journal));
            Directory.Move(mod.Folder, journal.PreviousDirectory);
            Directory.CreateDirectory(mod.Folder);
            File.WriteAllText(Path.Combine(mod.Folder, "partial.txt"), "partially installed");
            if (kind == "r1-b")
            {
                File.WriteAllText(Path.Combine(home, "original.dll"), "original payload");
                File.WriteAllText(Path.Combine(backup, "Writer.dll"), "damaged backup");
                File.WriteAllText(Path.Combine(journal.PreviousDirectory, "Writer.dll"), "damaged previous");
            }
        }
        else
        {
            transaction = Directory.CreateDirectory(Path.Combine(a, StageFolder, id)).FullName;
            string previous = Directory.CreateDirectory(Path.Combine(transaction, "previous")).FullName;
            ModEnvironmentSnapshots.WriteRestoreJournal(transaction, new(1, a, id,
                target.Id, safety.Id, true, false, true, false, "old-moved-mods", DateTimeOffset.UtcNow));
            Directory.Move(Path.Combine(a, "mods"), Path.Combine(previous, "mods"));
            if (kind == "r2-b") File.WriteAllText(Path.Combine(a, "mods"), "conflicting file");
        }
        File.WriteAllText(FixturePath(home), JsonSerializer.Serialize(new Fixture(kind, Environment.ProcessId,
            home, a, b, data, transaction, originalHash, safety.Id, target.Id, mod, toggle, restore)));
        File.WriteAllText(Path.Combine(home, "stage.txt"), $"pid={Environment.ProcessId}; {kind}; {transaction}");

        string MakeGame(string name)
        {
            string root = Path.Combine(home, name);
            string folder = Directory.CreateDirectory(Path.Combine(root, "mods", "Writer")).FullName;
            File.WriteAllText(Path.Combine(root, "SlayTheSpire2.exe"), "");
            File.WriteAllText(Path.Combine(root, ".spirepatch-fixture"), "isolated");
            File.WriteAllText(Path.Combine(folder, "Writer.json"),
                JsonSerializer.Serialize(new { id = "Writer", name = "Writer", version = "1.0", has_dll = true }));
            File.WriteAllText(Path.Combine(folder, "Writer.dll"), "target payload");
            return root;
        }
    }

    internal static async Task RunAsync(string output, string? probe)
    {
        output = Path.GetFullPath(output);
        var home = Directory.CreateTempSubdirectory("r1r2-").FullName;
        string[] cases = probe == null ? ["r1-a", "r1-b", "r2-a", "r2-b"] : ["r2-b"];
        var all = new List<string> { $"INFO evidence={home}; supervisor={Environment.ProcessId}" };
        File.WriteAllLines(output, all);
        foreach (string kind in cases)
        {
            string item = Directory.CreateDirectory(Path.Combine(home, kind)).FullName;
            await Start("--neon-recovery-r1-r2-stage", item, kind);
            await Start("--neon-recovery-r1-r2-cold", item, probe ?? "all");
            all.AddRange(File.ReadAllLines(Path.Combine(item, "result.txt")));
            File.WriteAllLines(output, all);
        }

        async Task Start(string command, string item, string arg)
        {
            var start = new ProcessStartInfo(Environment.ProcessPath!) {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = home };
            if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
                start.ArgumentList.Add(typeof(App).Assembly.Location);
            foreach (string value in new[] { command, item, arg }) start.ArgumentList.Add(value);
            using var process = Process.Start(start)!;
            try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(45)); }
            catch (TimeoutException)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
                throw;
            }
            if (process.ExitCode != 0)
            {
                string file = Path.Combine(item, "result.txt");
                if (File.Exists(file)) all.AddRange(File.ReadAllLines(file));
                string startup = Path.Combine(AppContext.BaseDirectory, "startup-error.txt");
                if (File.Exists(startup))
                    File.Copy(startup, Path.Combine(item, "first-error.txt"), overwrite: true);
                File.WriteAllLines(output, all);
                throw new InvalidOperationException($"{command} {item} exited {process.ExitCode}");
            }
        }
    }
}

public partial class MainWindow
{
    internal async Task CheckColdRecoveryAsync(NeonRecoveryR1R2Checks.Fixture fixture, string probe)
    {
        var results = new List<string>();
        string root = fixture.A;
        bool blocked = fixture.Kind.EndsWith("-b", StringComparison.Ordinal);
        bool snapshot = fixture.Kind.StartsWith("r2", StringComparison.Ordinal);
        void Check(bool ok, string label)
        {
            results.Add((ok ? "PASS " : "FAIL ") + fixture.Kind + " " + label);
            File.WriteAllLines(Path.Combine(fixture.Home, "result.txt"), results);
            if (!ok) throw new InvalidOperationException(label);
        }
        async Task WaitForQueue()
        {
            var timer = Stopwatch.StartNew();
            do
            {
                await Task.Delay(20);
                await Dispatcher.InvokeAsync(() => {}, DispatcherPriority.ApplicationIdle);
                if (timer.Elapsed > TimeSpan.FromSeconds(15))
                    throw new TimeoutException($"Cold recovery queue did not settle: busy={busy}, pending={pendingNeonRequest}, active={activeNeonRequest}");
            } while (busy || transactionWriting || activeNeonRequest != null || neonRescanPending);
        }
        Check(EnvironmentSession.LoadRememberedRoot() == root && UiThemes.IsNeon &&
            Environment.ProcessId != fixture.StagePid && NeonDataRoot == fixture.DataRoot,
            $"cold process {Environment.ProcessId} loaded persisted preferences from stage process {fixture.StagePid}");
        await WaitForQueue();
        Check(selectedInstallRoot == root, "normal Loaded startup selected A");

        if (probe is "all" or "--probe-r2-state")
        {
            if (blocked)
            {
                string expectedLogs = snapshot ? Path.GetDirectoryName(fixture.Transaction)! : NeonUpdateLogDirectory;
                Check(NeonRecoveryChecked(root) && NeonRecoveryBlocked(root) &&
                    NeonRecoveryWarning(root)?.Contains(expectedLogs, StringComparison.Ordinal) == true &&
                    neonWorkbenchView!.RecoveryWarningVisible && !NeonCanWrite(root),
                    $"cold failure persists with exact log directory; checked={NeonRecoveryChecked(root)}, blocked={NeonRecoveryBlocked(root)}, warning={NeonRecoveryWarning(root)}");
            }
            else
            {
                Check(Catalog.Hash(Path.Combine(fixture.Mod.Folder, "Writer.dll")) == fixture.OriginalDllHash &&
                    !Directory.Exists(fixture.Transaction) && NeonCanWrite(root),
                    "cold rollback restored the original SHA-256, removed the transaction and authorized writes");
                if (snapshot)
                    Check(neonActivityLog.Any(x => x.Text.Contains("已自动回滚")) &&
                        VisualText(neonWorkbenchView!.ToastRackControl).Contains("已自动回滚"),
                        "snapshot rollback emitted a toast and an activity entry");
                else
                    Check(neonActivityLog.Any(x => x.Text.Contains("在线 MOD 更新中断已自动回滚") &&
                        x.Text.Contains("健康结论已失效")), "update rollback explicitly invalidated pre-recovery health");
                return;
            }
            if (probe != "all") return;
        }

        if (probe is "all" or "--probe-delete")
        {
            await NeonDeleteEnvironmentSnapshotAsync(fixture.SafetyId);
            Check(ModEnvironmentSnapshots.List(root, NeonDataRoot).Any(entry => entry.Id == fixture.SafetyId),
                "delete refused to remove the protected safety snapshot");
            if (probe != "all") return;
        }

        if (probe == "all")
        {
            await CheckWriteEntries();
            ChangeUiTheme(UiThemes.Classic);
            Check(UiThemes.IsNeon, "blocked A cannot switch to Classic");
        }
        UseGameRoot(fixture.B);
        await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
        await WaitForQueue();
        Check(NeonCanWrite(fixture.B), "clean B passed independent recovery checks");
        if (probe == "all")
        {
            await NeonCreateEnvironmentSnapshotAsync("B scoped snapshot");
            Check(ModEnvironmentSnapshots.List(fixture.B, NeonDataRoot).Any(entry => entry.Purpose == "B scoped snapshot"),
                "B allowed an actual isolated snapshot write");
        }
        UseGameRoot(root);
        Check(!NeonRecoveryChecked(root) && !NeonCanWrite(root), "A requires a fresh recovery check on return");
        ChangeUiTheme(UiThemes.Workspace);
        Check(UiThemes.IsNeon, $"unchecked A refused a switch to Workspace; theme={uiTheme}");
        if (probe != "all") return;
        await NeonDeleteEnvironmentSnapshotAsync(fixture.SafetyId);
        await NeonCreateEnvironmentSnapshotAsync("unchecked fixture");
        Check(ModEnvironmentSnapshots.List(root, NeonDataRoot).Any(entry => entry.Id == fixture.SafetyId) &&
            !ModEnvironmentSnapshots.List(root, NeonDataRoot).Any(entry => entry.Purpose == "unchecked fixture"),
            "unchecked A refused protection deletion and snapshot creation");

        await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
        await WaitForQueue();
        Check(NeonRecoveryChecked(root) && NeonRecoveryBlocked(root) && !NeonCanWrite(root) &&
            neonWorkbenchView!.RecoveryWarningVisible, "A repeated recovery checks and restored its persistent block");
        if (snapshot)
            File.Delete(Path.Combine(root, "mods"));
        else
            File.Copy(Path.Combine(fixture.Home, "original.dll"), Path.Combine(fixture.Transaction, "backup", "Writer.dll"), true);
        await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true, userInitiated: true);
        await WaitForQueue();
        Check(NeonCanWrite(root) && !neonWorkbenchView!.RecoveryWarningVisible &&
            !Directory.Exists(fixture.Transaction) && Catalog.Hash(Path.Combine(fixture.Mod.Folder, "Writer.dll")) == fixture.OriginalDllHash,
            "manual scan repaired the block, withdrew the warning and restored the original SHA-256");

        async Task CheckWriteEntries()
        {
            string AllBytes() => string.Join("\n", new[] {root, fixture.DataRoot}.SelectMany(dir =>
                Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)).OrderBy(p => p, StringComparer.Ordinal)
                .Select(path => path + ":" + Catalog.Hash(path)));
            string before = AllBytes();
            var view = neonWorkbenchView!;
            var batch = new ModToggleBatchPreview(root, false, 1, [], [new(fixture.Mod, false)], false, "");
            var entries = new (string Label, Func<Task> Invoke)[]
            {
                ("单项直切", () => NeonDirectToggleModAsync(fixture.Mod, null)),
                ("单项确认", () => NeonApplyTogglePlanAsync(fixture.Toggle, fixture.Mod.Name)),
                ("批量确认", () => NeonConfirmBatchToggleAsync(batch)),
                ("整理补丁", () => NeonConfirmOrganizePatchesAsync(new(root, [], [], "fixture"))),
                ("退役补丁", () => NeonConfirmRetirePatchAsync(fixture.Toggle, null!)),
                ("ZIP 导入", () => NeonPreviewLocalZipImportAsync(Path.Combine(fixture.Home, "unused.zip"))),
                ("ZIP 确认", () => NeonConfirmLocalZipImportAsync(root, NeonLocalZipSession(), null!, () => throw new InvalidOperationException("gate bypass"))),
                ("在线更新", () => NeonStageAndPreviewModUpdateAsync(root, fixture.Mod, null!, null)),
                ("快照恢复", () => NeonConfirmEnvironmentRestoreAsync(root, fixture.Restore)),
                ("快照创建", () => NeonCreateEnvironmentSnapshotAsync("blocked fixture")),
                ("快照删除", () => NeonDeleteEnvironmentSnapshotAsync(fixture.SafetyId)),
            };
            // Retain the same input a previously prepared screen would submit,
            // even if cold recovery rejected publication of the damaged inventory.
            var savedInventory = modInventory;
            bool savedDirty = modInventoryDirty;
            modInventory = new([fixture.Mod], []);
            modInventoryDirty = false;
            try
            {
                foreach (var entry in entries)
                {
                    view.ClearToasts();
                    await entry.Invoke();
                    Check(VisualText(view.ToastRackControl).Contains("已阻断文件改动") &&
                        !busy && !transactionWriting && AllBytes() == before, entry.Label + " refused at recovery gate; SHA-256 unchanged");
                }
            }
            finally { modInventory = savedInventory; modInventoryDirty = savedDirty; }
        }

        static string VisualText(DependencyObject node)
        {
            string text = node is System.Windows.Controls.TextBlock block ? block.Text : "";
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                text += VisualText(VisualTreeHelper.GetChild(node, i));
            return text;
        }
    }
}
