using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SpirePatch;

public partial class MainWindow
{
    internal async Task CheckNeonCoreBusinessAsync(string output)
    {
        output = Path.GetFullPath(output);
        string parent = Path.Combine(Path.GetDirectoryName(output)!, "core-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(parent);
        var lines = new List<string>();
        void Log(string line)
        {
            lines.Add(line);
            File.WriteAllLines(output, lines);
        }
        void Check(bool passed, string label)
        {
            Log((passed ? "PASS " : "FAIL ") + label);
            if (!passed) throw new InvalidOperationException(label);
        }

        try
        {
            var quietSignal = new object();
            ModFileWatchQuietEventArgs? lastQuiet = null;
            void NoteQuiet(object? sender, ModFileWatchQuietEventArgs quiet)
            {
                lock (quietSignal)
                {
                    if (lastQuiet == null || quiet.Session > lastQuiet.Session ||
                        (quiet.Session == lastQuiet.Session && quiet.Version >= lastQuiet.Version))
                        lastQuiet = quiet;
                }
            }

            async Task RunFixtureAsync(string name, Func<string, string, NeonWorkbenchView, Func<Task>, Task> run)
            {
                string evidence = Path.Combine(parent, name);
                string root = await SetupNeonIsolatedFixtureAsync(evidence);
                bool SawNativeQuiet(int generation)
                {
                    if (generation == 0) return true;
                    ModFileWatchQuietEventArgs? quiet;
                    lock (quietSignal) quiet = lastQuiet;
                    return quiet != null && quiet.Root == root && quiet.Version == generation &&
                        modFileWatcher.IsSession(quiet.Session);
                }

                Log($"INFO {name} game={root} data={NeonDataRoot} pid={Environment.ProcessId}");
                Check(IsolatedNeonCapture && NeonRecoveryChecked(root), $"{name} 隔离游戏已挂载并通过三类事务恢复检查");
                await run(root, evidence, neonWorkbenchView!, () => SettleCoreBusinessWatchAsync(root, SawNativeQuiet));
                await SettleToggleWorkAsync();
            }

            modFileWatcher.QuietPeriodElapsed += NoteQuiet;
            try
            {
                await RunFixtureAsync("snapshot", (root, evidence, view, settle) => CheckCoreSnapshotRestoreAsync(root, evidence, view, Check, settle));
                await RunFixtureAsync("retirement", (root, evidence, view, settle) => CheckCorePatchRetirementAsync(root, evidence, view, Check, settle));
                await RunFixtureAsync("patch", (root, evidence, view, settle) => CheckCorePatchBatchAsync(root, evidence, view, Check, settle));
                await RunFixtureAsync("cleanup", (_, evidence, view, _) => CheckCoreManagerCleanupAsync(evidence, view, Check));
            }
            finally { modFileWatcher.QuietPeriodElapsed -= NoteQuiet; }
        }
        catch (Exception ex)
        {
            Log("INFO " + ex);
            throw;
        }
        finally { CloseModWatch(); }
    }

    async Task SettleCoreBusinessWatchAsync(string root, Func<int, bool> sawNativeQuiet)
    {
        // Wait through a full 850 ms native debounce window, with headroom for events
        // delivered after the write or after an inventory scan has already published.
        var stable = Stopwatch.StartNew();
        var deadline = Stopwatch.StartNew();
        int observedGeneration = modFileWatcher.ChangeVersion;
        int refreshedGeneration = -1;
        while (deadline.Elapsed < TimeSpan.FromSeconds(25))
        {
            await NeonWorkbenchIdleAsync();
            if (!NeonRootMatches(root) || !string.Equals(modFileWatcher.CurrentRoot, root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"等待静默时隔离监测目录已切换：{root}");

            int generation = modFileWatcher.ChangeVersion;
            if (generation != observedGeneration || !sawNativeQuiet(generation) || ToggleWorkPending() || neonDrainPosted)
                stable.Restart();
            observedGeneration = generation;

            if (stable.ElapsedMilliseconds >= 1000)
            {
                if (!modInventoryDirty && modInventoryCleanVersion == generation &&
                    modFileWatcher.ChangeVersion == generation) return;

                // An earlier scan may have failed. Only request a real refresh after
                // native quiet and queue drain, and at most once for this generation.
                if (refreshedGeneration != generation)
                {
                    refreshedGeneration = generation;
                    await RefreshModsAsync();
                    stable.Restart();
                }
            }
            await Task.Delay(40);
        }

        throw new TimeoutException($"隔离写入后监测未归静：{CoreBusinessPreviewState()}，" +
            $"原生静默={sawNativeQuiet(observedGeneration)}，已扫描世代={modInventoryCleanVersion}，根={root}");
    }

    bool CoreBusinessPreviewReady(NeonWorkbenchView view) => view.IsModalOpen &&
        !busy && !transactionWriting && !modInventoryDirty && !ToggleWorkPending() && !neonDrainPosted &&
        modInventoryCleanVersion == modFileWatcher.ChangeVersion;

    string CoreBusinessPreviewState() =>
        $"busy={busy}, dirty={modInventoryDirty}, writing={transactionWriting}, pending={ToggleWorkPending() || neonDrainPosted}, " +
        $"generation={modFileWatcher.ChangeVersion}";

    void RequireCoreBusinessPreviewReady(NeonWorkbenchView view)
    {
        if (!CoreBusinessPreviewReady(view))
            throw new InvalidOperationException($"确认前预览或监测状态已变化：{CoreBusinessPreviewState()}");
    }

    static void CoreBusinessJson(string path, object value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));

    static string[] CoreBusinessTree(string root, params string[] trees) =>
        trees.Where(tree => Directory.Exists(Path.Combine(root, tree))).SelectMany(tree =>
        {
            string directory = Path.Combine(root, tree);
            return new[] { "D " + tree }.Concat(Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories)
                .Select(path => "D " + Path.GetRelativePath(root, path)))
                .Concat(Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                    .Select(path => $"F {Path.GetRelativePath(root, path)} {Catalog.Hash(path)}"));
        }).Order(StringComparer.Ordinal).ToArray();

    static string CoreBusinessText(DependencyObject root)
    {
        var text = root is TextBlock block ? block.Text : "";
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            text += " " + CoreBusinessText(VisualTreeHelper.GetChild(root, i));
        return text;
    }

    static string CoreBusinessAddMod(string root, string id)
    {
        string folder = Path.Combine(root, "mods", id);
        Directory.CreateDirectory(folder);
        CoreBusinessJson(Path.Combine(folder, id + ".json"), new { id, version = "1.0.0", has_dll = true });
        string payload = Path.Combine(folder, id + ".dll");
        File.WriteAllText(payload, "original isolated MOD " + id);
        return payload;
    }

    async Task CheckCoreSnapshotRestoreAsync(string root, string evidence, NeonWorkbenchView view,
        Action<bool, string> check, Func<Task> settleWatch)
    {
        string[] Disk() => CoreBusinessTree(root, "mods", ModManager.StorageName);
        var original = Disk();
        var initial = ModEnvironmentSnapshots.List(root, NeonDataRoot).Single(entry => entry.Purpose == "初始隔离环境自动保护");
        var unchanged = ModEnvironmentSnapshots.PreviewRestore(root, NeonDataRoot, initial.Id);
        check(unchanged.ModChanges.Count == 0 && unchanged.FileChanges.Count == 0 && unchanged.DirectoryChanges.Count == 0,
            "相同环境不产生虚假的 MOD、文件或目录变化");
        string outside = Path.Combine(root, "independent-save.txt");
        File.WriteAllText(outside, "outside either MOD tree");
        var outsideHash = Catalog.Hash(outside);
        string marker = Path.Combine(root, "mods", "current-only.txt");
        await AwaitFixtureWriteAndWatchAsync(root, () => Task.Run(() =>
        {
            File.AppendAllText(Path.Combine(root, "mods", "CznCore", "CznCore.dll"), " modified after snapshot");
            string statsManifest = Path.Combine(root, "mods", "CombatStats", "CombatStats.json");
            File.WriteAllText(statsManifest, File.ReadAllText(statsManifest).Replace("0.8.2", "0.9.1"));
            File.WriteAllText(marker, "current standalone file");
            string leaf = CoreBusinessAddMod(root, "CoreSnapshotLeaf");
            ModManager.Apply(ModManager.Preview(root, Path.GetDirectoryName(leaf)!, false));
        }));
        var current = Disk();
        CoreBusinessJson(Path.Combine(evidence, "snapshot-images.json"), new { original, current, outsideHash });
        check(!current.SequenceEqual(original) && current.Any(row => row.Contains("CoreSnapshotLeaf.dll")),
            "快照夹具包含多 MOD、已变化停用槽与独立文件");

        async Task Preview(string id)
        {
            await settleWatch();
            await NeonPreviewEnvironmentRestoreAsync(id);
            await settleWatch();
        }

        neonTestBeforePreviewGameCheck = () =>
        {
            transactionWriting = true;
            return Task.CompletedTask;
        };
        try
        {
            await NeonPreviewEnvironmentRestoreAsync(initial.Id);
            check(transactionWriting && !view.IsModalOpen && Disk().SequenceEqual(current),
                "环境恢复预览跨游戏运行查询复检写锁并退出");
        }
        finally { neonTestBeforePreviewGameCheck = null; transactionWriting = false; }

        await Preview(initial.Id);
        string previewText = CoreBusinessText(view.ModalBackdropControl);
        check(CoreBusinessPreviewReady(view) && previewText.Contains("当前移除") && previewText.Contains("确认并恢复此环境"),
            "环境快照实际预览打开差异与恢复确认");
        view.ClearToasts();
        transactionWriting = true;
        try
        {
            await view.ConfirmTransactionModalAsync();
            check(transactionWriting && Disk().SequenceEqual(current) &&
                CoreBusinessText(view.ToastRackControl).Contains("环境恢复未执行"),
                "环境恢复忙锁拒绝确认并显示原因");
        }
        finally { transactionWriting = false; }

        var hex = modInventory!.Mods.Single(mod => mod.Id == "HextechRunes");
        var github = githubModUpdates!;
        var sources = WorkshopSources();
        var updates = WorkshopUpdates();
        sources.RecordBaseline(hex.Id, 3748937859, "6601928374651120001", hex.Version, ModManager.FileSnapshot(hex.Folder));
        await updates.CheckAsync(hex, 3748937859, sources, force: true);
        await github.CheckAsync(modInventory.Mods.Single(mod => mod.Id == "BaseLib"), force: true);
        check(sources.GetBaseline(hex.Id) != null && updates.Cached(hex.Id) != null && github.Cached("BaseLib") != null,
            "恢复前真实存在 Workshop 版本基线与 Workshop、GitHub 更新缓存");

        var before = ModEnvironmentSnapshots.List(root, NeonDataRoot).Select(entry => entry.Id).ToHashSet();
        var diff = ModEnvironmentSnapshots.PreviewRestore(root, NeonDataRoot, initial.Id);
        CoreBusinessJson(Path.Combine(evidence, "snapshot-preview.json"), diff);
        check(diff.ChangedFiles > 0 && diff.RemovedFiles > 0, "恢复预览记录真实替换与移除计数");
        check(previewText.Contains("版本回退") && previewText.Contains("0.9.1 → 0.8.2") &&
              diff.ModChanges.Any(c => c.Before is { Id: "CombatStats", Version: "0.9.1" } && c.After?.Version == "0.8.2"),
            "版本回退以当前版本到快照版本的顺序显示");
        check(diff.FileChanges.Count == diff.AddedFiles + diff.RemovedFiles + diff.ChangedFiles &&
              diff.DirectoryChanges.Count == diff.AddedDirectories + diff.RemovedDirectories &&
              diff.FileChanges.Any(c => c.ModId == null && c.DisplayPath == "mods/current-only.txt" &&
                  c.Kind == SnapshotChangeKind.Remove) &&
              diff.FileChanges.Any(c => c.ModId == "CznCore" && c.Kind == SnapshotChangeKind.Replace) &&
              diff.ModChanges.Any(c => c.Before is { Id: "CoreSnapshotLeaf", Enabled: false } && c.After == null) &&
              previewText.Contains("CoreSnapshotLeaf") && previewText.Contains("无法归属"),
            "文件和目录分别精确计数，识别内容变化与停用区移除，单列未归属文件");
        await Preview(initial.Id);
        check(CoreBusinessPreviewReady(view), $"恢复确认模态可重新打开（{CoreBusinessPreviewState()}）");
        await view.ConfirmTransactionModalAsync();
        var safety = ModEnvironmentSnapshots.List(root, NeonDataRoot).Single(entry => !before.Contains(entry.Id));
        CoreBusinessJson(Path.Combine(evidence, "snapshot-protection.json"), safety);
        check(safety.IsValid && safety.Purpose.Contains("恢复前自动保护") && Disk().SequenceEqual(original) &&
            Catalog.Hash(outside) == outsideHash,
            "确认恢复精确还原两棵 MOD 目录、生成保护快照并保留外部文件");
        check(sources.GetBaseline(hex.Id) == null && updates.Cached(hex.Id) == null && github.Cached("BaseLib") == null,
            "恢复清除原 Workshop 基线与 Workshop、GitHub 缓存");

        await settleWatch();
        await Preview(safety.Id);
        check(CoreBusinessPreviewReady(view), $"保护快照通过相同恢复模态生成预览（{CoreBusinessPreviewState()}, checked={NeonRecoveryChecked(root)}）");
        await view.ConfirmTransactionModalAsync();
        check(Disk().SequenceEqual(current) && Catalog.Hash(outside) == outsideHash,
            "二次恢复到保护快照精确返回原盘面");

        await Preview(initial.Id);
        check(CoreBusinessPreviewReady(view), $"恢复 Token 反例取得可确认预览（{CoreBusinessPreviewState()}）");
        await File.AppendAllTextAsync(marker, " changed after preview");
        await settleWatch();
        RequireCoreBusinessPreviewReady(view);
        var tampered = Disk();
        int count = ModEnvironmentSnapshots.List(root, NeonDataRoot).Length;
        view.ClearToasts();
        await view.ConfirmTransactionModalAsync();
        check(Disk().SequenceEqual(tampered) && ModEnvironmentSnapshots.List(root, NeonDataRoot).Length == count &&
            CoreBusinessText(view.ToastRackControl).Contains("当前 MOD 文件在预览后发生变化"),
            "恢复 Token 拒绝预览后篡改，盘面和快照数量均未变化");
    }

    async Task CheckCorePatchRetirementAsync(string root, string evidence, NeonWorkbenchView view,
        Action<bool, string> check, Func<Task> settleWatch)
    {
        const string id = "LargeHealDisplayFix";
        string auditRoot = Path.Combine(NeonDataRoot, "补丁退役记录");
        string[] Audits() => Directory.Exists(auditRoot) ? Directory.GetFiles(auditRoot, "*.json") : [];
        string[] Disk() => CoreBusinessTree(root, "mods", ModManager.StorageName);

        async Task<NeonRelatedPatch> VerifyHealthAsync()
        {
            await settleWatch();
            await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
            await NeonWorkbenchIdleAsync();
            var patch = view.CurrentSnapshot!.AllCatalogPatches.Single(p => p.PatchId == id);
            check(HasValidLifecycleReport && patch.CanRetire &&
                patch.LifecycleItem?.Evidence is { ReviewStatus: "approved", Decision: "fixed_upstream" },
                "真实健康核验匹配隔离盘面上已批准的原 MOD 指纹");
            return patch;
        }

        var patch = await VerifyHealthAsync();
        var before = ModManager.Scan(root, NeonDataRoot).Mods.Single(m => m.Id == id && m.Enabled);
        var files = ModManager.FileSnapshot(before.Folder);
        await NeonPreviewRetirePatchAsync(patch);
        await settleWatch();
        check(CoreBusinessPreviewReady(view) && retirePreview is { Enable: false } && Audits().Length == 0,
            $"真实退役预览生成可确认移动计划（{CoreBusinessPreviewState()}）");
        CoreBusinessJson(Path.Combine(evidence, "retire-preview.json"), retirePreview!);

        // The move and audit are real. Force only the post-commit scan to fail.
        neonTestScanOverride = _ => throw new IOException("fixture retirement refresh interrupted");
        try { await view.ConfirmTransactionModalAsync(); }
        finally { neonTestScanOverride = null; }
        var stored = ModManager.Scan(root, NeonDataRoot).Mods.Single(m => m.Id == id && !m.Enabled);
        string audit = Audits().Single();
        using (var json = JsonDocument.Parse(File.ReadAllText(audit)))
        {
            var item = json.RootElement;
            check(!Directory.Exists(before.Folder) && files.OrderBy(x => x.Key).SequenceEqual(
                ModManager.FileSnapshot(stored.Folder).OrderBy(x => x.Key)) &&
                item.GetProperty("action").GetString() == "mod-disabled-reversible" &&
                item.GetProperty("gameRoot").GetString() == root &&
                item.GetProperty("oldDirectory").GetString() == before.Folder &&
                item.GetProperty("evidence").GetProperty("Sha256").GetString() == patch.LifecycleItem!.Evidence!.Sha256,
                "真实退役原样移入停用槽并写入含已批准文件哈希的审计");
        }
        check(neonLastWriteReceipt is { State: NeonWriteState.Committed, ScanFailed: true } &&
            lifecycleStatus.Contains("fixture retirement refresh interrupted"),
            "退役后扫描异常保留落盘事实和清单失败原因");
        CoreBusinessJson(Path.Combine(evidence, "retire-receipt.json"), neonLastWriteReceipt!);

        await settleWatch();
        await Task.Run(() => ModManager.Apply(ModManager.Preview(root, stored.Folder, true)));
        patch = await VerifyHealthAsync();
        await NeonPreviewRetirePatchAsync(patch);
        await settleWatch();
        check(CoreBusinessPreviewReady(view) && retirePreview != null,
            $"指纹反例已生成真实退役预览（{CoreBusinessPreviewState()}）");
        var proof = patch.LifecycleItem!.Evidence!;
        string associated = Path.Combine(root, "mods", proof.TargetModId, proof.RelativePath);
        await File.AppendAllTextAsync(associated, " modified after retirement preview");
        await settleWatch();
        RequireCoreBusinessPreviewReady(view);
        var tampered = Disk();
        await view.ConfirmTransactionModalAsync();
        check(Disk().SequenceEqual(tampered) && Directory.Exists(before.Folder) && Audits().Length == 1 &&
            neonLastWriteReceipt is { State: NeonWriteState.NotCommitted } rejected &&
            rejected.Message.Contains("原 MOD 的文件指纹在预览后发生变化"),
            "按关联 MOD 的 SHA-256 精确拒退，原补丁与退役审计保持不变");
        CoreBusinessJson(Path.Combine(evidence, "retire-rejected.json"), neonLastWriteReceipt!);
    }

    static PreparedPackage CoreBusinessPatchPackage(string packageRoot, string originalDll)
    {
        const string component = "CoreBatchFixture";
        Directory.CreateDirectory(packageRoot);
        using (var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(
            "SpirePatch.NeonInstallerFixture.Common.ps1")!)
        using (var target = File.Create(Path.Combine(packageRoot, "Common.ps1")))
            resource.CopyTo(target);

        // Common.ps1 is byte-for-byte from the SHA-256-pinned 20261102-v3 release payload.
        if (Catalog.Hash(Path.Combine(packageRoot, "Common.ps1")) !=
            "C6FFECC709BD1C0BE0596E2FD7021907A308A3890CAB4C61D38544B16C2DD990")
            throw new InvalidDataException("隔离样本的原版安装事务脚本指纹不一致。");

        string dllName = component + ".dll";
        File.WriteAllText(Path.Combine(packageRoot, dllName), "fixture replacement");
        File.WriteAllText(Path.Combine(packageRoot, "note.txt"), "fixture new documentation");
        string Hash(string file) => Catalog.Hash(Path.Combine(packageRoot, file));
        string patched = Hash(dllName);
        CoreBusinessJson(Path.Combine(packageRoot, "plan.json"), new
        {
            version = "20261102.3",
            components = new[] { new { id = component, required = true, files = new[]
            {
                new { name = dllName, source = dllName, isManifest = false, allowMissing = false,
                      sha256 = patched, allowedExisting = new[] { Catalog.Hash(originalDll), patched } },
                new { name = "patch-info/note.txt", source = "note.txt", isManifest = false, allowMissing = true,
                      sha256 = Hash("note.txt"), allowedExisting = new[] { Hash("note.txt") } }
            } } },
            dependencies = Array.Empty<object>(),
            retired = Array.Empty<object>()
        });
        var files = Directory.GetFiles(packageRoot).ToDictionary(path => Path.GetFileName(path), Catalog.Hash);
        CoreBusinessJson(Path.Combine(packageRoot, "checksums.json"), files.Select(pair => new { path = pair.Key, sha256 = pair.Value }));
        files.Add("checksums.json", Hash("checksums.json"));
        var package = new PreparedPackage(packageRoot, files);
        BundleInstaller.VerifyStage(package);
        return package;
    }

    async Task CheckCorePatchBatchAsync(string root, string evidence, NeonWorkbenchView view,
        Action<bool, string> check, Func<Task> settleWatch)
    {
        const string id = "CoreBatchFixture";
        string marker = Path.Combine(root, "mods", "post-write-watch.dll");
        string demo = Path.Combine(root, "mod_fix_backups", "STS2-AllFixes-20261102-demo");
        Directory.Move(demo, Path.Combine(NeonDataRoot, "preview-only-demo-journal"));
        string dll = "";
        await AwaitFixtureWriteAndWatchAsync(root, () => Task.Run(() => dll = CoreBusinessAddMod(root, id)));
        string original = Catalog.Hash(dll);
        string note = Path.Combine(Path.GetDirectoryName(dll)!, "patch-info", "note.txt");
        preparedPackage = CoreBusinessPatchPackage(Path.Combine(NeonDataRoot, "prepared-core-patch"), dll);
        var backend = NeonPatchInstaller();
        var preview = await backend.RunAsync(preparedPackage, root, "Preview");
        CoreBusinessJson(Path.Combine(evidence, "patch-preview.json"), preview);
        check(preview.Changed == 2 && preview.Files.Any(file => file.Existed) && preview.Files.Any(file => !file.Existed),
            "正式 InstallerBridge 预览确认覆盖旧文件与新增文件");
        await settleWatch();
        var scan = report ?? Catalog.Scan(root);
        NeonOpenPatchInstallModal(preview, new PatchSelection([id], [id], [], scan), NeonCaptureScanStamp(root));
        await settleWatch();
        check(CoreBusinessPreviewReady(view) && ReferenceEquals(preview, installPreview),
            $"正式 Neon 安装确认模态已绑定真实预览 Token（{CoreBusinessPreviewState()}）");

        neonTestScanOverride = path =>
        {
            var inventory = ModManager.Scan(path, NeonDataRoot);
            int version = modFileWatcher.ChangeVersion;
            File.WriteAllText(marker, "native event between scan and publish");
            if (!SpinWait.SpinUntil(() => modFileWatcher.ChangeVersion != version, TimeSpan.FromSeconds(5)))
                throw new TimeoutException("Native watcher generation did not advance.");
            return inventory;
        };
        try { await view.ConfirmTransactionModalAsync(); }
        finally { neonTestScanOverride = null; }
        var installed = lastInstallResult!;
        string journal = Path.Combine(installed.Backup, "restore.json");
        string backupFile;
        using (var json = JsonDocument.Parse(File.ReadAllText(journal)))
        {
            var record = json.RootElement;
            var backup = record.GetProperty("files").EnumerateArray().Single(file => file.GetProperty("existed").GetBoolean());
            backupFile = Path.Combine(installed.Backup, backup.GetProperty("backup").GetString()!);
            check(record.GetProperty("status").GetString() == "installed" &&
                Catalog.Hash(backupFile) == original && Catalog.Hash(dll) != original && File.Exists(note),
                "原生安装替换 DLL、写入新文件并生成真实批次备份");
        }
        check(neonLastWriteReceipt is { State: NeonWriteState.Committed, ScanFailed: true, RefreshWarning: null },
            "安装后原生监测世代变化拒收旧扫描，已落盘与待刷新同时报告");
        CoreBusinessJson(Path.Combine(evidence, "patch-install-receipt.json"), neonLastWriteReceipt!);
        await settleWatch();

        neonTestBeforePreviewGameCheck = () =>
        {
            transactionWriting = true;
            return Task.CompletedTask;
        };
        try
        {
            await NeonPreviewPatchBatchRollbackAsync();
            check(!view.IsModalOpen && transactionWriting, "回滚预览跨游戏运行查询复检写锁");
        }
        finally { neonTestBeforePreviewGameCheck = null; transactionWriting = false; }

        async Task PreviewRollback()
        {
            await settleWatch();
            await NeonPreviewPatchBatchRollbackAsync();
            await settleWatch();
            check(CoreBusinessPreviewReady(view) && installPreview is { Mode: "RollbackPreview", Changed: 2 },
                $"正式 Neon 回滚预览持有真实批次 Token（{CoreBusinessPreviewState()}）");
        }

        async Task RejectTamper(string path, string expected)
        {
            await PreviewRollback();
            byte[] originalBytes = File.ReadAllBytes(path);
            File.AppendAllText(path, "tampered after rollback preview");
            await settleWatch();
            RequireCoreBusinessPreviewReady(view);
            var tampered = CoreBusinessTree(root, "mods", "mod_fix_backups");
            await view.ConfirmTransactionModalAsync();
            check(CoreBusinessTree(root, "mods", "mod_fix_backups").SequenceEqual(tampered) &&
                neonLastWriteReceipt is { State: NeonWriteState.NotCommitted } denied && denied.Message.Contains(expected),
                "回滚拒绝预览后篡改并保持全部文件：" + expected);
            CoreBusinessJson(Path.Combine(evidence, path == dll ? "rollback-game-rejected.json" : "rollback-backup-rejected.json"),
                neonLastWriteReceipt!);
            File.WriteAllBytes(path, originalBytes);
        }

        await RejectTamper(dll, "File changed since installation");
        await RejectTamper(backupFile, "Original backup checksum failed");
        await PreviewRollback();
        CoreBusinessJson(Path.Combine(evidence, "rollback-preview.json"), installPreview!);
        await view.ConfirmTransactionModalAsync();
        using var final = JsonDocument.Parse(File.ReadAllText(journal));
        check(lastInstallResult is { Mode: "Rollback", Changed: 2 } &&
            final.RootElement.GetProperty("status").GetString() == "rolled-back" &&
            Catalog.Hash(dll) == original && !File.Exists(note) && Catalog.Hash(backupFile) == original,
            "真实批次回滚还原旧 DLL、删除新增文件并保留已核验备份");
        CoreBusinessJson(Path.Combine(evidence, "rollback-receipt.json"), neonLastWriteReceipt!);
    }

    async Task CheckCoreManagerCleanupAsync(string evidence, NeonWorkbenchView view, Action<bool, string> check)
    {
        string app = Path.Combine(NeonDataRoot, "manager-cleanup");
        string jobs = Path.Combine(app, "数据", "管理器更新");
        string downloads = Path.Combine(app, "数据", "管理器下载");
        Directory.CreateDirectory(downloads);
        var now = DateTime.UtcNow;

        string Job(DateTime date, string status = "complete")
        {
            string job = Path.Combine(jobs, Guid.NewGuid().ToString("N"));
            string backup = Path.Combine(job, "backup", "SpirePatch.dll");
            string payload = Path.Combine(job, "payload", "SpirePatch.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            Directory.CreateDirectory(Path.GetDirectoryName(payload)!);
            File.WriteAllText(backup, "fixture old program");
            File.WriteAllText(payload, "fixture new program");
            const string version = "0.13.1";
            CoreBusinessJson(Path.Combine(job, "request.json"), new
            {
                Root = app, FromVersion = "0.13.0", ToVersion = version,
                Files = new[] { new { Path = "SpirePatch.dll", OldHash = Catalog.Hash(backup), NewHash = Catalog.Hash(payload) } }
            });
            CoreBusinessJson(Path.Combine(job, "restart-proof.json"), new { version, pid = 42 });
            string result = Path.Combine(job, "result.json");
            CoreBusinessJson(result, new { status, job, version });
            File.WriteAllText(Path.Combine(job, "UpdateWorker.ps1"), "fixture worker");
            File.WriteAllText(Path.Combine(job, "恢复上一版.cmd"), "fixture launcher");
            File.SetLastWriteTimeUtc(result, date);
            return job;
        }

        string Zip(string version, DateTime date)
        {
            string path = Path.Combine(downloads, $"SpirePatch-v{version}-win-x64.zip");
            File.WriteAllText(path, "isolated artifact");
            File.SetLastWriteTimeUtc(path, date);
            return path;
        }

        string expired = Job(now.AddDays(-6));
        string latest = Job(now.AddDays(-3));
        string recent = Job(now.AddHours(-2), "applying");
        string oldZip = Zip("0.12.1", now.AddDays(-5));
        string recentZip = Zip("0.12.2", now.AddHours(-2));
        string preferences = Path.Combine(app, "数据", "user-preferences.json");
        File.WriteAllText(preferences, "fixture preferences");

        var preview = ManagerUpdateCleanup.Preview(app);
        CoreBusinessJson(Path.Combine(evidence, "manager-cleanup-preview.json"), preview);
        check(preview.Items.Select(item => item.Path).ToHashSet().SetEquals([expired, oldZip]),
            "清理预览精确识别超过 24 小时的历史任务和旧 ZIP");

        bool rejectedOutsideRoot = false;
        try { await CleanupOldManagerFilesAsync(evidence); }
        catch (InvalidDataException) { rejectedOutsideRoot = true; }
        check(rejectedOutsideRoot && !managerCleanupBusy && Directory.Exists(expired),
            "隔离清理拒绝越出本次数据根的替代目录");

        await SettleToggleWorkAsync();
        await CleanupOldManagerFilesAsync(app);
        check(view.IsModalOpen && CoreBusinessText(view.ModalBackdropControl).Contains("清理旧版本"),
            "Neon 工具清理打开实际确认模态");
        managerCleanupBusy = true;
        try
        {
            await view.ConfirmTransactionModalAsync();
            check(managerCleanupBusy && Directory.Exists(expired) && File.Exists(oldZip) &&
                CoreBusinessText(view.ToastRackControl).Contains("旧版本清理未执行"),
                "确认模态打开后的并发清理守卫保留原所有者与文件");
        }
        finally { managerCleanupBusy = false; }

        await CleanupOldManagerFilesAsync(app);
        check(view.IsModalOpen, "清理可重新生成确认模态");
        await view.ConfirmTransactionModalAsync();
        check(!Directory.Exists(expired) && !File.Exists(oldZip) && Directory.Exists(latest) &&
            Directory.Exists(recent) && File.Exists(recentZip) && File.Exists(preferences),
            "确认真实删除旧任务和旧包，保留最近回滚、24 小时内任务及设置");

        // Use a fresh manager directory so the age exemption and the latest successful rollback
        // are two distinct, positively checked jobs in the startup scenario.
        app = Path.Combine(NeonDataRoot, "manager-startup");
        jobs = Path.Combine(app, "数据", "管理器更新");
        downloads = Path.Combine(app, "数据", "管理器下载");
        Directory.CreateDirectory(downloads);
        string startupLatest = Job(now.AddMinutes(-10));
        string startupRecent = Job(now.AddHours(-2));
        string staleAtLaunch = Job(now.AddDays(-8));
        string launchZip = Zip("0.12.3", now.AddDays(-7));
        view.ClearToasts();
        managerCleanupBusy = true;
        try
        {
            var startup = CleanupOnNormalLaunchAsync(app);
            await Task.Delay(1700);
            check(!startup.IsCompleted && managerCleanupBusy && Directory.Exists(staleAtLaunch) && File.Exists(launchZip),
                "启动清理让路且不会清除他人持有的清理状态");
            transactionWriting = true;
            managerCleanupBusy = false;
            await Task.Delay(600);
            check(!startup.IsCompleted && transactionWriting && Directory.Exists(staleAtLaunch),
                "启动清理在管理器清理锁释放后仍让路给文件事务");
            transactionWriting = false;
            await startup.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally { managerCleanupBusy = false; transactionWriting = false; }
        await NeonWorkbenchIdleAsync();
        check(!Directory.Exists(staleAtLaunch) && !File.Exists(launchZip) && Directory.Exists(startupLatest) &&
            Directory.Exists(startupRecent) && !managerCleanupBusy &&
            view.CurrentSnapshot?.ManagerUpdate?.CleanupStatus == managerCleanupStatus &&
            managerCleanupStatus.StartsWith("自动清理了 2 项") &&
            !CoreBusinessText(view.ToastRackControl).Contains("自动清理了"),
            "启动清理真实落盘且无 Toast 刷新 Neon 最新状态");
        CoreBusinessJson(Path.Combine(evidence, "manager-cleanup-finish.json"), new
        {
            latest, recent, recentZip, preferences, startupLatest, startupRecent, managerCleanupStatus,
            projectedStatus = view.CurrentSnapshot?.ManagerUpdate?.CleanupStatus
        });
    }
}
