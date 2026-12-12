using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SpirePatch;

public partial class MainWindow
{
    /// <summary>
    /// Creates an isolated real-filesystem game fixture with real manifests, DLLs,
    /// disabled slots via ModManager, reviewed patch fingerprints, and mock update caches.
    /// Every UI judgment runs through official C# production logic.
    /// </summary>
    internal async Task<string> SetupNeonIsolatedFixtureAsync(string parent)
    {
        parent = Path.GetFullPath(parent);
        Directory.CreateDirectory(parent);
        string root = Path.Combine(parent, "Neon测试游戏_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Path.Combine(root, "mods"));
        Directory.CreateDirectory(Path.Combine(root, "data_sts2_windows_x86_64"));
        File.WriteAllBytes(Path.Combine(root, "SlayTheSpire2.exe"), []);
        File.WriteAllText(Path.Combine(root, ".spirepatch-fixture"), "isolated");
        File.WriteAllText(Path.Combine(root, "data_sts2_windows_x86_64", "sts2.dll"), "sts2-fixture-0.111.0");

        void WriteMod(string id, string name, string version, string author, string desc, params (string Id, string Min)[] deps)
        {
            string dir = Path.Combine(root, "mods", id);
            Directory.CreateDirectory(dir);
            var manifest = new
            {
                id,
                name,
                version,
                author,
                description = desc,
                has_dll = true,
                dependencies = deps.Select(d => string.IsNullOrEmpty(d.Min)
                    ? (object)new { id = d.Id }
                    : new { id = d.Id, min_version = d.Min }).ToArray()
            };
            File.WriteAllText(Path.Combine(dir, id + ".json"),
                JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(Path.Combine(dir, id + ".dll"), $"{id}@{version} fixture payload");
        }

        // Core libraries
        WriteMod("BaseLib", "BaseLib · 杀戮尖塔 2 模组基础库", "3.4.5", "Alchyr",
            "多数角色、遗物与联机补丁依赖的核心底层 Hook 与扩展接口库。");
        WriteMod("STS2-RitsuLib", "STS2-RitsuLib · 律律通用角色前置库", "0.6.7", "RitsuDev",
            "提供额外能量条、角色语音事件与自定义奖励克隆工具，为莱伊与妮芙扩展前置。",
            ("BaseLib", "3.4.0"));
        WriteMod("CznCore", "CznCore · 角色框架核心库", "1.0.2", "CznStudio",
            "Czn 系列角色共用状态机、动画帧管理与本地化加载器。",
            ("BaseLib", "3.4.0"));

        // Characters & Content (exact realistic scenario matching design/neon-exploration)
        WriteMod("Ray", "莱伊 · 沙原猎手", "0.1.0", "SandHunterLab",
            "以装填弹药与沙兽协同为核心的远程狙击角色，含专属 75 张卡牌与 8 件遗物。",
            ("BaseLib", "3.4.5"), ("STS2-RitsuLib", "0.6.5"));
        WriteMod("Phrolova", "弗洛洛 · 声骸共鸣角色", "1.1.0", "ResonanceWorkshop",
            "围绕定音顺序、彩乐保护与满音符替换机制设计的原创共鸣角色。",
            ("BaseLib", "3.4.7"));
        WriteMod("CyanrainNymphBeta", "妮芙 · 蓝雨测试版", "0.0.0-beta+exhaustfix.20261029", "Cyanrain",
            "以印花染色、消耗回响与卡兹戴尔事件为核心机制的角色模组。",
            ("BaseLib", "3.4.5"));
        WriteMod("Act4FinalAscent", "第四幕：最终登塔 · 建筑家终战扩展", "0.1.3", "SpireTeam",
            "新增第四幕地图路线、双精英试炼与最终首领「建筑家」完整阶段战。",
            ("BaseLib", "3.4.5"));
        WriteMod("HextechRunes", "海克斯大乱斗 / ARAM: Mayhem", "0.9.9", "MayhemForge",
            "引入阶梯强化符文、联机随机增益与高倍率数值流派的玩法扩展。",
            ("BaseLib", "3.4.5"));
        // Also place HextechRunes nested DLL matching patch evidence path
        string hexLibDir = Path.Combine(root, "mods", "HextechRunes", "lib", "0.111.0");
        Directory.CreateDirectory(hexLibDir);
        string hexDllPath = Path.Combine(hexLibDir, "HextechRunes.dll");
        File.WriteAllText(hexDllPath, "HextechRunes@0.9.9-upstream-fixed-heal-display");
        string hexDllSha = Catalog.Hash(hexDllPath);

        WriteMod("HextechRunesSponsorPack", "海克斯大乱斗 · 赞助符文扩展包", "0.9.2", "MayhemForge",
            "为海克斯大乱斗追加 26 枚彩阶符文与联动事件。",
            ("HextechRunes", "0.9.8"), ("BaseLib", "3.4.5"));
        WriteMod("YuWanCard", "鱼丸卡牌与博士猪猪联动扩展包（含焰魔回合机制）", "0.5.12", "YuWanWorkshop",
            "包含大量社区联动事件、博士猪猪三选一牌池及焰魔延迟结算牌组。",
            ("BaseLib", "3.4.5"));
        WriteMod("CznTipheraCharacter", "提菲拉 · Czn 角色扩展", "2.0.1-beta", "CznStudio",
            "依赖 CznCore 的原创角色，具备形态切换与专属奖励池。",
            ("CznCore", "1.0.0"), ("BaseLib", "3.4.5"));
        WriteMod("Sts2ModTranslator", "杀戮尖塔 2 模组通用自动翻译框架（含词库热加载）", "1.20.0", "SpireCN-Group",
            "为英文社区 MOD 提供词库覆盖与本地化热加载，不修改原 MOD 文件。");
        WriteMod("RemoveMultiplayerPlayerLimit", "解除多人联机四人人数上限与观战视角扩展", "0.0.15", "CoopModder",
            "允许 5–8 人联机建房，并在队员阵亡后保持战局同步观战。");
        WriteMod("Kakarot", "卡卡罗特 · 赛亚人战斗模组", "6.1.1", "ZFighterMod",
            "气力蓄能、变身阶段与十倍龟派气功爆发机制角色。",
            ("BaseLib", "3.4.5"));
        WriteMod("AK_Exusiai", "能天使 · 企鹅物流", "1.1.0", "RhodesSpire",
            "高频连射与过载节奏角色，适配联机队友增益交互。",
            ("BaseLib", "3.4.5"));
        WriteMod("STS2_WineFox", "酒狐 · 东方风格角色与事件扩展", "1.2.18", "KitsuneBrew",
            "以醉意层数与回合末选牌调整为核心的特色角色。",
            ("BaseLib", "3.4.5"));
        WriteMod("Noctis", "诺克提斯 · 路西斯王储", "1.0.2", "LucisForge",
            "幻影剑切换与位移突袭机制角色。",
            ("BaseLib", "3.4.0"));
        WriteMod("Noctis_Translation", "诺克提斯简体中文汉化补丁", "1.0.0", "SpireCN-Group",
            "为诺克提斯角色补齐完整简体中文卡牌、遗物与关键字说明。",
            ("Noctis", "1.0.0"));
        WriteMod("intentgraph2", "敌人意图预测图谱 2", "1.6.0", "IntentLab",
            "在敌方意图图标悬停时展示下一回合出招概率分支与伤害范围。");
        WriteMod("CombatStats", "战斗数据统计面板", "0.8.2", "SpireMetrics",
            "记录单场与整局伤害、格挡、抽牌效率和联机队友贡献分布。");
        WriteMod("EndlessMod", "无尽爬塔模式（Endless）", "1.24.1", "LoopMaster",
            "通关第三幕/第四幕后开启递增难度的无限循环爬塔与荒疫词条。",
            ("BaseLib", "3.4.5"));

        // Independent patches: 3 inside mods/_SpirePatch_Fixes/, plus 1 loose in mods/ root so PatchOrganizer detects it!
        void WritePatchMod(string id, string name, string version, bool loose = false)
        {
            string dir = loose
                ? Path.Combine(root, "mods", id)
                : Path.Combine(root, "mods", "_SpirePatch_Fixes", id);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, id + ".json"), JsonSerializer.Serialize(new
            {
                id,
                name,
                version,
                author = "SpirePatch",
                description = "已收录独立修复补丁",
                has_dll = true
            }));
            File.WriteAllText(Path.Combine(dir, id + ".dll"), $"{id}@{version} patch binary");
        }
        WritePatchMod("LargeHealDisplayFix", "超大回血数字溢出修复", "1.0.0");
        WritePatchMod("PhrolovaNoteSyncFix", "弗洛洛音符同步修复", "1.0.0");
        WritePatchMod("NymphKazdelRewardFix", "妮芙卡兹戴尔奖励克隆修复", "1.0.0", loose: true);
        WritePatchMod("IgnisTurnSyncFix", "焰魔回合结算同步修复", "1.0.0");

        // Disable EndlessMod via official ModManager transaction
        ModManager.Apply(ModManager.Preview(root, Path.Combine(root, "mods", "EndlessMod"), false));

        // Disable STS2-RitsuLib temporarily BEFORE Ray/NymphKazdelRewardFix block it — actually create disabled slot cleanly
        // by moving Ray & NymphKazdelRewardFix aside while running real ModManager.Apply(Preview(STS2-RitsuLib, false)),
        // mirroring a player who disabled a prerequisite externally or before installing Ray!
        string tempHold = Path.Combine(parent, "hold-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(tempHold);
        Directory.Move(Path.Combine(root, "mods", "Ray"), Path.Combine(tempHold, "Ray"));
        Directory.Move(Path.Combine(root, "mods", "NymphKazdelRewardFix"), Path.Combine(tempHold, "NymphKazdelRewardFix"));
        ModManager.Apply(ModManager.Preview(root, Path.Combine(root, "mods", "STS2-RitsuLib"), false));
        Directory.Move(Path.Combine(tempHold, "Ray"), Path.Combine(root, "mods", "Ray"));
        Directory.Move(Path.Combine(tempHold, "NymphKazdelRewardFix"), Path.Combine(root, "mods", "NymphKazdelRewardFix"));
        Directory.Delete(tempHold, true);

        // Configure isolated game root and real update/source stores (never touches user's real game or AppData!)
        string dataRoot = Path.Combine(parent, "neon-data-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dataRoot);
        neonFixtureRoot = root;
        neonFixtureDataRoot = dataRoot;
        neonLastUpdateCheckTimeLabel = DateTime.Now.ToString("HH:mm:ss");
        neonActivityLog.Clear();
        UseGameRoot(root);

        // Wire mock HTTP GitHubModUpdates so BaseLib & Sts2ModTranslator have genuine cached updates ("有更新")
        githubRoot = root;
        githubModUpdates?.Dispose();
        githubModUpdates = new GitHubModUpdates(dataRoot, root, new UpdateChecks.Handler(req =>
        {
            string uri = req.RequestUri?.AbsoluteUri ?? "";
            if (uri.Contains("Alchyr/BaseLib-StS2", StringComparison.OrdinalIgnoreCase))
                return UpdateChecks.Reply("""{"tag_name":"v3.4.7","html_url":"https://github.com/Alchyr/BaseLib-StS2/releases/tag/v3.4.7","body":"适配游戏 0.111.0；补齐联机牌池同步钩子。"}""");
            if (uri.Contains("SpireCN-Group/Sts2ModTranslator", StringComparison.OrdinalIgnoreCase))
                return UpdateChecks.Reply("""{"tag_name":"v1.21.0","html_url":"https://github.com/SpireCN-Group/Sts2ModTranslator/releases/tag/v1.21.0","body":"新增第四幕事件词条。"}""");
            if (uri.Contains("CznStudio/CznCore-STS2", StringComparison.OrdinalIgnoreCase))
                return UpdateChecks.Reply("""{"tag_name":"v1.0.2","html_url":"https://github.com/CznStudio/CznCore-STS2/releases/tag/v1.0.2"}""");
            if (uri.Contains("IntentLab/intentgraph2", StringComparison.OrdinalIgnoreCase))
                return UpdateChecks.Reply("""{"tag_name":"v1.6.0","html_url":"https://github.com/IntentLab/intentgraph2/releases/tag/v1.6.0"}""");
            if (uri.Contains("LoopMaster/STS2-EndlessMod", StringComparison.OrdinalIgnoreCase))
                return UpdateChecks.Reply("""{"tag_name":"v1.24.1","html_url":"https://github.com/LoopMaster/STS2-EndlessMod/releases/tag/v1.24.1"}""");
            return UpdateChecks.Reply("""{"tag_name":"v1.0.0","html_url":"https://github.com/example/repo/releases/tag/v1.0.0"}""");
        }));

        githubModUpdates.Bind("BaseLib", "Alchyr/BaseLib-StS2");
        githubModUpdates.Bind("CznCore", "CznStudio/CznCore-STS2");
        githubModUpdates.Bind("Sts2ModTranslator", "SpireCN-Group/Sts2ModTranslator");
        githubModUpdates.Bind("intentgraph2", "IntentLab/intentgraph2");
        githubModUpdates.Bind("EndlessMod", "LoopMaster/STS2-EndlessMod");

        // Workshop bindings for Workshop-sourced MODs
        workshopSourceRoot = root;
        workshopModSources = new WorkshopModSources(dataRoot, root);
        workshopModSources.Bind("STS2-RitsuLib", 3748102911);
        workshopModSources.Bind("Ray", 3751029483);
        workshopModSources.Bind("Phrolova", 3749821045);
        workshopModSources.Bind("HextechRunes", 3748937859);
        workshopModSources.Bind("HextechRunesSponsorPack", 3749001124);
        workshopModSources.Bind("YuWanCard", 3746552190);
        workshopModSources.Bind("Kakarot", 3745902211);
        workshopModSources.Bind("AK_Exusiai", 3747120983);
        workshopModSources.Bind("STS2_WineFox", 3748332910);
        workshopModSources.Bind("Noctis", 3749312208);
        workshopModSources.Bind("CombatStats", 3744019284);
        workshopUpdatesRoot = root;
        string depotKey = Convert.ToBase64String(Enumerable.Range(0, 32).Select(v => (byte)v).ToArray());
        workshopModUpdates = new WorkshopModUpdates(() => new SpireSupplyStationClient(new UpdateChecks.Handler(req =>
        {
            var resp = UpdateChecks.Reply(JsonSerializer.Serialize(new
            {
                mode = "UGC",
                appId = SpireSupplyStationClient.SupportedAppId,
                publishedFileId = "3748937859",
                title = "海克斯大乱斗 / ARAM: Mayhem",
                fileName = "HextechRunes.zip",
                fileSizeBytes = 1024L,
                contentVersion = "0.9.10",
                directUrl = (string?)null,
                manifestId = "6601928374651984412",
                depotId = 2868840u,
                requestCode = "123456789",
                endpoints = new[] { new { origin = "http://cdn.example", query = "fixture=1" } },
                depotKeyBase64 = depotKey,
                expiresAt = "2099-01-01T00:00:00Z"
            }));
            resp.RequestMessage = req;
            return resp;
        })));

        // Build approved LifecycleEvidence matching the REAL HextechRunes.dll SHA-256 on disk
        // so PatchLifecycle.Evaluate & PatchLifecycle.PreviewRetire execute 100% real verification!
        string largeHealPatchId = Catalog.Bundled.Single(p => p.ComponentId == "LargeHealDisplayFix").Id;
        neonOverrideLifecycleEvidence = new LifecycleRegistry(1,
        [
            new LifecycleEvidence(
                PatchId: largeHealPatchId,
                TargetModId: "HextechRunes",
                RelativePath: @"lib\0.111.0\HextechRunes.dll",
                Sha256: hexDllSha,
                Version: "0.9.9",
                Decision: "fixed_upstream",
                ReviewStatus: "approved",
                Note: "当前本地 HextechRunes 0.9.9 主程序集精确匹配已审核上游修复指纹（fixed_upstream），该独立补丁可安全停用退役。",
                Sources: ["https://github.com/3462387900-hub/sts2-patches"])
        ]);

        // Wait for initial watcher events from fixture creation to settle
        await Task.Delay(1100);
        await SettleToggleWorkAsync(attempts: 80);

        // Run real ModManager.Scan, GitHub update checks, and Workshop update check (HextechRunes)
        await NeonRecoverTransactionsAsync(root);
        if (!await NeonScanAndPublishAsync(root))
            throw new InvalidOperationException("隔离样本初始扫描失效。");
        var inventory = modInventory ?? throw new InvalidOperationException("隔离样本初始扫描未生成 MOD 清单。");
        foreach (string id in new[] { "BaseLib", "CznCore", "Sts2ModTranslator", "intentgraph2", "EndlessMod" })
        {
            var m = inventory.Mods.Single(x => x.Id == id);
            await githubModUpdates.CheckAsync(m, force: true);
        }
        var hexMod = inventory.Mods.Single(x => x.Id == "HextechRunes");
        workshopModSources.RecordBaseline("HextechRunes", 3748937859, "6601928374651120001", hexMod.Version, ModManager.FileSnapshot(hexMod.Folder));
        await workshopModUpdates.CheckAsync(hexMod, 3748937859, workshopModSources, force: true);

        // Run real Catalog.Scan + real PatchLifecycle.Evaluate!
        // Also craft a real approved patch definition matching IgnisTurnSyncFix's real fixture files
        // so RecommendationScanner genuinely evaluates Status == "已安装" -> "校验通过"!
        var fixtureCatalog = BuildFixtureVerifiedCatalog(root);
        onlineCatalog = new OnlineCatalog(
            Catalog.Revision,
            fixtureCatalog,
            new OnlineBundle("v0.0.0-fixture", "fixture.zip", 0, new string('0', 64), "https://example.invalid/fixture.zip", "https://example.invalid", "fixture"),
            DateTimeOffset.Now);
        sourceCurrent = true;

        var scan = Catalog.Scan(root, fixtureCatalog, Catalog.Revision);
        var history = ModHistory.CompareAndStore(root, dataRoot);
        var evaluated = PatchLifecycle.Evaluate(root, history, neonOverrideLifecycleEvidence,
            "已加载 1 条已审核上游修复证据记录。", scan, inventory);

        // Create one real initial MOD environment snapshot for Recovery page
        var initialSnap = ModEnvironmentSnapshots.Create(root, dataRoot, "初始隔离环境自动保护");
        // Seed one realistic mod_fix_backups batch journal (installed) for Recovery batch card
        string demoBackupDir = Path.Combine(root, "mod_fix_backups", "STS2-AllFixes-20261102-demo");
        Directory.CreateDirectory(demoBackupDir);
        File.WriteAllText(Path.Combine(demoBackupDir, "restore.json"), JsonSerializer.Serialize(new
        {
            status = "installed",
            version = "20261102.3",
            files = new[]
            {
                new { relative = @"mods\_SpirePatch_Fixes\IgnisTurnSyncFix\IgnisTurnSyncFix.dll", existed = false, backup = "", oldHash = "" },
                new { relative = @"mods\NymphKazdelRewardFix\NymphKazdelRewardFix.dll", existed = false, backup = "", oldHash = "" }
            }
        }, new JsonSerializerOptions { WriteIndented = true }));

        report = scan;
        scannedCatalog = fixtureCatalog;
        states = scan.Patches;
        lifecycleEvidence = neonOverrideLifecycleEvidence;
        lifecycleReport = evaluated;
        lifecycleStale = false;
        lifecycleStatus = "已完成本地指纹与健康基线核验；适配结论仅覆盖已收录条件。";
        demo = false;

        // Seed a realistic schema 2 Co-op peer snapshot in dataRoot and analyze against current local scan
        string peerPath = WriteFixtureCoopPeerSnapshot(dataRoot, scan, modInventory);
        var peerDoc = CoopReports.Read(peerPath);
        var localSnap = CoopReports.Create(scan, scan.Patches, false, modInventory);
        coopPeer = peerDoc;
        coopLocal = localSnap;
        coopComparison = CoopReports.Compare(localSnap, peerDoc);
        coopRows = CoopPlanner.Analyze(localSnap, peerDoc, scan, modInventory);
        neonCoopPeerLabel = "队友「阿哲」（示例快照）";

        RecordNeonActivity("snapshot", $"自动创建初始环境快照（{initialSnap.Files.Length} 文件 · {ModEnvironmentSnapshots.FormatBytes(initialSnap.TotalBytes)}）。");
        RecordNeonActivity("scan", "完成隔离目录只读扫描与补丁健康核验（21 项普通 MOD · 4 项已装独立补丁）。");

        if (neonWorkbenchView != null)
            neonWorkbenchView.DemoUtilityControlsVisible = true;
        if (!await RefreshNeonWorkbenchAsync(preserveViewport: false))
            throw new InvalidOperationException("隔离样本界面快照未能提交。");
        return root;
    }

    static string WriteFixtureCoopPeerSnapshot(string dataRoot, ScanReport localScan, ModInventory localInventory)
    {
        var baseLocal = CoopReports.Create(localScan, localScan.Patches, false, localInventory);
        var node = JsonNode.Parse(baseLocal.GetRawText())!.AsObject();
        if (node["patches"] is JsonArray arr)
        {
            foreach (var item in arr)
            {
                if (item is not JsonObject obj) continue;
                string id = obj["id"]?.GetValue<string>() ?? "";
                if (id.Equals("IgnisTurnSyncFix", StringComparison.OrdinalIgnoreCase))
                {
                    // Peer doesn't have IgnisTurnSyncFix -> Local has "本机多出" (CoopAction.Disable, selectable!)
                    obj["status"] = "不适用";
                    obj["presence"] = "absent";
                    obj["filesMatch"] = false;
                }
                else if (id.Equals("Act4FinalAscent", StringComparison.OrdinalIgnoreCase))
                {
                    // Peer has Act4FinalAscent installed -> Local needs manual review (unselectable!)
                    obj["status"] = "已安装";
                    obj["presence"] = "active";
                    obj["filesMatch"] = true;
                }
                else if (id.Equals("LargeHealDisplayFix", StringComparison.OrdinalIgnoreCase))
                {
                    obj["status"] = "已停用";
                    obj["presence"] = "disabled";
                    obj["filesMatch"] = false;
                }
            }
        }
        string peerPath = Path.Combine(dataRoot, "coop-peer-azhe.json");
        File.WriteAllText(peerPath, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return peerPath;
    }

    static OnlinePatch[] BuildFixtureVerifiedCatalog(string root)
    {
        string sts2Sha = Catalog.Hash(Path.Combine(root, "data_sts2_windows_x86_64", "sts2.dll"));
        string yuwanSha = Catalog.Hash(Path.Combine(root, "mods", "YuWanCard", "YuWanCard.dll"));
        string ignisDllSha = Catalog.Hash(Path.Combine(root, "mods", "_SpirePatch_Fixes", "IgnisTurnSyncFix", "IgnisTurnSyncFix.dll"));
        string ignisJsonSha = Catalog.Hash(Path.Combine(root, "mods", "_SpirePatch_Fixes", "IgnisTurnSyncFix", "IgnisTurnSyncFix.json"));

        var list = new List<OnlinePatch>();
        foreach (var bundled in Catalog.Bundled)
        {
            if (bundled.ComponentId.Equals("IgnisTurnSyncFix", StringComparison.OrdinalIgnoreCase))
            {
                string json = JsonSerializer.Serialize(new
                {
                    schema_version = "1.0",
                    id = bundled.Id,
                    version = "1.0.0",
                    publication_status = "published",
                    review_status = "approved",
                    title = "焰魔回合结算同步修复",
                    summary = "在结束回合前等待已开始的选牌动作完成，减少主客机结算时序偏差。",
                    issue = new { diagnosis = new { conclusion = "校验本地文件指纹通过。" } },
                    components = new[] { new { mod_id = "YuWanCard", role = "affected" } },
                    compatibility = new
                    {
                        profiles = new[]
                        {
                            new
                            {
                                profile_id = "fixture-0.111.0",
                                game_files = new[] { new { relative_path = "data_sts2_windows_x86_64/sts2.dll", sha256 = sts2Sha } },
                                required_mods = new[]
                                {
                                    new
                                    {
                                        mod_id = "YuWanCard",
                                        version_display = "v0.5.12",
                                        files = new[] { new { relative_path = "YuWanCard.dll", sha256 = yuwanSha } }
                                    }
                                },
                                excluded_mod_ids = Array.Empty<string>()
                            }
                        }
                    },
                    detection = new
                    {
                        installed_fingerprints = new[]
                        {
                            new { mod_id = "IgnisTurnSyncFix", relative_path = "IgnisTurnSyncFix.dll", sha256 = ignisDllSha },
                            new { mod_id = "IgnisTurnSyncFix", relative_path = "IgnisTurnSyncFix.json", sha256 = ignisJsonSha }
                        }
                    },
                    relationships = new
                    {
                        requires_patches = Array.Empty<object>(),
                        requires_when_mod_present = Array.Empty<object>(),
                        conflicts_patch_ids = Array.Empty<string>()
                    },
                    limitations = new[] { "文件扫描仅核对已收录构建指纹。" }
                });
                using var doc = JsonDocument.Parse(json);
                list.Add(Catalog.FromMetadata("IgnisTurnSyncFix", doc.RootElement));
            }
            else
            {
                list.Add(bundled);
            }
        }
        return list.ToArray();
    }

    bool ToggleWorkPending(bool includeQueued = true) => busy || transactionWriting || modInventoryRefreshRunning ||
        activeNeonRequest != null || (includeQueued && neonRescanPending);

    async Task NeonWorkbenchIdleAsync()
    {
        if (neonSnapshotPump is { } pending) await pending;
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        UpdateLayout();
    }

    async Task SettleToggleWorkAsync(int attempts = 120, int delayMs = 40,
        Func<bool>? alsoPending = null, bool includeQueued = true)
    {
        bool Pending() => ToggleWorkPending(includeQueued) || alsoPending?.Invoke() == true;
        for (int i = 0; i < attempts; i++)
        {
            if (!Pending())
            {
                await NeonWorkbenchIdleAsync();
                if (!Pending()) return;
            }
            await Task.Delay(delayMs);
        }
        await NeonWorkbenchIdleAsync();
    }

    internal async Task CaptureNeonWorkbenchAsync(string parent, string output, bool busyToggleOnly = false)
    {
        parent = Path.GetFullPath(parent);
        output = Path.GetFullPath(output);
        Directory.CreateDirectory(output);

        var checks = new List<string>();
        void Check(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException("验证失败：" + label);
            checks.Add("PASS " + label);
            File.WriteAllLines(Path.Combine(output, "工作台验证报告.txt"), checks);
        }

        Task Idle() => NeonWorkbenchIdleAsync();

        static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var nested in Descendants<T>(child)) yield return nested;
            }
        }

        static string AllText(DependencyObject root) => string.Join(" ", Descendants<TextBlock>(root).Select(t =>
        {
            if (t.Inlines.Count == 0) return t.Text;
            return string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text));
        }));

        static void Click(Button btn)
        {
            if (!btn.IsEnabled || !btn.IsVisible)
                throw new InvalidOperationException("目标按钮不可用或不可见：" + (AutomationProperties.GetName(btn) ?? btn.Content?.ToString()));
            btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, btn));
        }

        async Task ShotAtScaleAsync(string name, double scale, double logicalWidth = 1280, double logicalHeight = 850)
        {
            Width = logicalWidth;
            Height = logicalHeight;
            await Task.Delay(240);
            await Idle();
            var target = neonWorkbenchView!;
            double w = target.ActualWidth > 0 ? target.ActualWidth : logicalWidth;
            double h = target.ActualHeight > 0 ? target.ActualHeight : logicalHeight;

            if (Math.Abs(scale - 1.0) > 0.01)
                VisualTreeHelper.SetRootDpi(this, new DpiScale(scale, scale));
            InvalidateMeasure();
            InvalidateArrange();
            await Idle();

            int pxW = Math.Max(1, (int)Math.Round(w * scale));
            int pxH = Math.Max(1, (int)Math.Round(h * scale));
            double dpi = 96.0 * scale;
            var bitmap = new RenderTargetBitmap(pxW, pxH, dpi, dpi, PixelFormats.Pbgra32);
            bitmap.Render(target);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(output, name + ".png"));
            encoder.Save(stream);

            if (Math.Abs(scale - 1.0) > 0.01)
            {
                VisualTreeHelper.SetRootDpi(this, new DpiScale(1.0, 1.0));
                InvalidateMeasure();
                InvalidateArrange();
                await Idle();
            }
        }

        // --------------------------------------------------------------------
        // STEP 1: Setup isolated fixture & verify initial state + 100%/125% captures
        // --------------------------------------------------------------------
        string fixture = await SetupNeonIsolatedFixtureAsync(parent);
        await Idle();
        var view = neonWorkbenchView!;
        var snap = view.CurrentSnapshot!;

        if (!busyToggleOnly)
        {
            var sort = Descendants<ComboBox>(view).Single(c => AutomationProperties.GetName(c) == "排序方式");
            IEnumerable<string> RenderedIds() => view.DeskContentControl.Children.OfType<Border>()
                .Select(b => b.Tag).OfType<string>();
            void AssertSort(string mode)
            {
                var expected = NeonWorkbenchBuilder.FilterAndSort(snap.AllRows, "all", "", mode);
                Check(RenderedIds().SequenceEqual(expected.Take(view.NeonRealizedModRows).Select(r => r.Mod.Id)),
                    $"排序 {sort.SelectedItem} 与工作台实际行序一致");
            }
            Check(Equals(sort.SelectedItem, "名称 A–Z"), "启动默认显示名称 A–Z");
            AssertSort("name");
            sort.SelectedIndex = 1;
            await Idle();
            AssertSort("priority");
            sort.SelectedIndex = 2;
            await Idle();
            AssertSort("enabled");
            sort.SelectedIndex = 0;
            await Idle();
            AssertSort("name");

            var row = view.DeskContentControl.Children.OfType<Border>().First(b => b.Tag is string);
            var item = snap.AllRows.Single(r => r.Mod.Id == (string)row.Tag);
            var name = Descendants<TextBox>(row).Single();
            Check(name.Text == item.Mod.Name && name.IsReadOnly && name.MaxWidth == 340 &&
                  Equals(name.ToolTip, item.Mod.Name) && name.Cursor == Cursors.IBeam &&
                  name.FontSize == 13.5 && name.FontWeight == FontWeights.SemiBold &&
                  name.BorderThickness == new Thickness(0) && name.Padding == new Thickness(0) &&
                  name.Template.FindName("PART_ContentHost", name) is ScrollViewer,
                "名称使用独立只读可选模板、尺寸与完整名称提示");
            var menu = row.ContextMenu;
            Check(menu != null && ReferenceEquals(name.ContextMenu, menu), "模组行与名称共用 Neon 菜单");
            Check(view.DeskContentControl.Margin.Bottom == 0, "未勾选时列表底部留白为 0");

            // Windows clipboard listeners can briefly lock the clipboard after a copy.
            // Retry contention only, without suppressing any of the content assertions.
            static async Task<T> WithClipboardRetry<T>(Func<T> action)
            {
                for (int retry = 0; ; retry++)
                {
                    try { return action(); }
                    catch (System.Runtime.InteropServices.COMException ex)
                        when (ex.HResult == unchecked((int)0x800401D0) && retry < 5)
                    {
                        await Task.Delay(100);
                    }
                }
            }
            var previousClipboard = await WithClipboardRetry(Clipboard.GetDataObject);
            try
            {
                name.Select(0, Math.Min(4, name.Text.Length));
                name.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                {
                    RoutedEvent = Mouse.MouseUpEvent
                });
                Check(name.SelectionLength > 0 && !view.IsInspectorOpen && view.SelectedModId == null,
                    "名称选择区域左键松开保持选区且不打开详情");
                ApplicationCommands.Copy.Execute(null, name);
                Check(await WithClipboardRetry(() => Clipboard.GetText()) == name.SelectedText, "名称选区支持 Ctrl+C 对应的 WPF Copy 命令");

                async Task OpenAndCopy(FrameworkElement owner, string label, string expected)
                {
                    owner.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                    {
                        RoutedEvent = Mouse.PreviewMouseUpEvent
                    });
                    await Idle();
                    Check(menu!.IsOpen && PresentationSource.FromVisual(menu) != null &&
                          ReferenceEquals(menu.PlacementTarget, owner),
                        $"右键路由实际打开独立 WPF Popup，来源 {owner.GetType().Name}");
                    Check(!IsActive, $"菜单点击前宿主窗口未激活，来源 {owner.GetType().Name}");
                    var separator = menu.Items.OfType<Separator>().Single();
                    Check(separator.ActualHeight > 0 && VisualTreeHelper.GetChild(separator, 0) is Border line &&
                          (line.Background as SolidColorBrush)?.Color == NeonPalette.BorderSubtle.Color &&
                          PresentationSource.FromVisual(separator) != null,
                        "弹出菜单内 Neon 分隔线实际布局和渲染");
                    var entries = menu.Items.OfType<MenuItem>().ToArray();
                    var headers = entries.Select(x => (string)x.Header).ToArray();
                    string toggleHeader = item.Mod.Enabled ? "停用并保留" : "恢复启用";
                    Check(headers.Contains("查看因果详情") && headers.Any(x => x.StartsWith(toggleHeader, StringComparison.Ordinal)) &&
                          headers.Contains("打开所在目录") && headers.Contains("复制模组名称") && headers.Contains("复制 MOD ID") &&
                          (item.HasUpdate ? headers.Contains("预览更新") : item.IsUnbound || headers.Contains("检查更新")) &&
                          headers.Contains("复制选中文本") == ReferenceEquals(owner, name) &&
                          entries.All(entry => entry.ActualHeight > 0 && PresentationSource.FromVisual(entry) != null),
                        "真实弹出菜单包含全部适用动作，名称选区提供复制选中文本");
                    var copy = entries.Single(x => Equals(x.Header, label));
                    var peer = new System.Windows.Automation.Peers.MenuItemAutomationPeer(copy);
                    ((System.Windows.Automation.Provider.IInvokeProvider)peer).Invoke();
                    await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    if (menu.IsOpen) throw new InvalidOperationException($"执行{label}后 Popup 仍处于打开状态");
                    string successMessage = $"已复制{label["复制".Length..].TrimStart()}：{expected}";
                    const string clipboardBusy = "剪贴板暂时不可用";
                    var deadline = System.Diagnostics.Stopwatch.StartNew();
                    string toastText = AllText(view.ToastRackControl);
                    while (!toastText.Contains(successMessage) && !toastText.Contains(clipboardBusy) &&
                           deadline.Elapsed < TimeSpan.FromSeconds(10))
                    {
                        await Task.Delay(40);
                        toastText = AllText(view.ToastRackControl);
                    }
                    bool clipboardMatches = await WithClipboardRetry(() => Clipboard.GetText()) == expected;
                    bool toastMatches = toastText.Contains(successMessage);
                    Check(!menu.IsOpen && clipboardMatches && toastMatches,
                        $"{label}写入剪贴板，显示 Toast 并关闭 Popup " +
                        $"（Popup.IsOpen={menu.IsOpen}，剪贴板匹配={clipboardMatches}，Toast 匹配={toastMatches}，" +
                        $"剪贴板暂时不可用={toastText.Contains(clipboardBusy)}）");
                }

                await OpenAndCopy(row, "复制模组名称", item.Mod.Name);
                await OpenAndCopy(name, "复制 MOD ID", item.Mod.Id);
                await OpenAndCopy(name, "复制选中文本", name.SelectedText);
            }
            finally
            {
                if (menu != null) menu.IsOpen = false;
                await WithClipboardRetry(() =>
                {
                    if (previousClipboard != null) Clipboard.SetDataObject(previousClipboard, true);
                    else Clipboard.Clear();
                    return true;
                });
                view.ClearToasts();
            }
        }

        string ToggleState() => $"busy={busy} writing={transactionWriting} dirty={modInventoryDirty} " +
            $"activeNeonRequest={activeNeonRequest} pending={neonRescanPending} toast={AllText(view.ToastRackControl)}";

        Button IntentToggle() => view.TryGetModRowToggleButton("intentgraph2")
            ?? throw new InvalidOperationException("未找到意图预测图谱的行内开关；" + ToggleState());

        async Task CheckBusySingleToggleAsync(string root)
        {
            var folder = modInventory!.Mods.Single(m => m.Id == "intentgraph2").Folder;
            var files = ModManager.FileSnapshot(folder);
            string vault = Path.Combine(root, ModManager.StorageName);
            int slots = Directory.GetDirectories(vault).Length;
            bool Intact() => Directory.Exists(folder) &&
                files.OrderBy(pair => pair.Key).SequenceEqual(ModManager.FileSnapshot(folder).OrderBy(pair => pair.Key)) &&
                slots == Directory.GetDirectories(vault).Length;
            bool Warned(string cause) => AllText(view.ToastRackControl).Contains(cause) &&
                AllText(view.ToastRackControl).Contains("完成后请重新点击") &&
                Descendants<System.Windows.Shapes.Ellipse>(view.ToastRackControl)
                    .Any(dot => ReferenceEquals(dot.Fill, NeonPalette.ToastWarnDot));

            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            neonTestBeforeFullScanPublish = _ =>
            {
                entered.TrySetResult();
                return release.Task.WaitAsync(TimeSpan.FromSeconds(12));
            };
            var scan = RefreshNeonFullScanAndHealthAsync(includeLifecycle: false);
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(8));
                view.ClearToasts();
                Click(IntentToggle());
                await Idle();
                Check(busy && neonScanning && Intact(), "扫描期间真实单开关点击，目标目录、指纹和停用槽均未变化");
                Check(Warned("正在扫描目录"), "真实单开关点击收到扫描忙时琥珀提示和手动重试指引；" + ToggleState());
            }
            finally
            {
                neonTestBeforeFullScanPublish = null;
                release.TrySetResult();
                await scan.WaitAsync(TimeSpan.FromSeconds(12));
            }
            await SettleToggleWorkAsync();
            Check(!ToggleWorkPending() && Intact(), "扫描释放后没有自动补写；" + ToggleState());

            view.ClearToasts();
            transactionWriting = true;
            try
            {
                Click(IntentToggle());
                await Idle();
                Check(Intact() && Warned("正在写入文件"), "写入占位时真实单开关点击保留文件并提示重试；" + ToggleState());
            }
            finally { transactionWriting = false; }
            await SettleToggleWorkAsync();
            Check(!ToggleWorkPending() && Intact(), "写入占位释放后没有自动补写；" + ToggleState());
        }

        if (busyToggleOnly)
        {
            if (view.WorkbenchMode != "list")
                Click(Descendants<Button>(view).Single(b => Equals(b.Content, "清单")));
            view.SearchBoxControl.Text = "敌人意图预测图谱 2";
            await Idle();
            await CheckBusySingleToggleAsync(fixture);
            Click(IntentToggle());
            await SettleToggleWorkAsync();
            Check(!ToggleWorkPending() && !view.IsModalOpen &&
                !ModManager.Scan(fixture).Mods.Single(m => m.Id == "intentgraph2").Enabled,
                "忙时释放后再次手动点击真实停用；" + ToggleState());
            return;
        }

        Check(snap.AllRows.Length == 21, $"真实清单读取 21 个普通 MOD（实际 {snap.AllRows.Length}）");
        Check(snap.HardBlockCount == 2, $"真实依赖图检测到 2 类阻断（停用前置 STS2-RitsuLib + 版本差 BaseLib，实际 {snap.HardBlockCount}）");
        Check(view.NavWorkbenchDotControl.Visibility == Visibility.Visible, "导航「工作台」旁小红点在有阻断时显示");
        Check(view.NavPatchesPillControl.Visibility == Visibility.Visible && int.Parse(view.NavPatchesCountControl.Text) == snap.PendingPatchesCount,
            $"导航「补丁」旁计数来自真实扫描（{snap.PendingPatchesCount}）");
        Check(view.NavAcquirePillControl.Visibility == Visibility.Visible && view.NavAcquireCountControl.Text == "3",
            "导航「获取与更新」旁计数来自真实更新缓存（3：BaseLib + HextechRunes + Sts2ModTranslator）");
        Check(snap.FilterCounts["issues"] == 6 && snap.FilterCounts["disabled"] == 2 &&
              snap.FilterCounts["lib"] == 3 && snap.FilterCounts["unbound"] == 5,
            $"筛选标签计数来自真实清单与筛选（需处理 {snap.FilterCounts["issues"]}、前置库 {snap.FilterCounts["lib"]}、已停用 {snap.FilterCounts["disabled"]}、未绑来源 {snap.FilterCounts["unbound"]}）");

        var baseLibRow = snap.AllRows.Single(r => r.Mod.Id == "BaseLib");
        var phrolovaRow = snap.AllRows.Single(r => r.Mod.Id == "Phrolova");
        var diffParts = NeonVersionDiff.Compute(baseLibRow.Mod.Version, phrolovaRow.OwnVersionMismatch!.RequiredVersion);
        Check(diffParts.FirstDiffIndex == 2 && diffParts.ActualSegments[2] == "5" && diffParts.ExpectedSegments[2] == "7",
            "版本号差异算法仅突出差异位（3.4.[5] vs 3.4.[7]，前缀 3.4. 不高亮）");

        string GateText() => AllText(view.LaunchGateControl);
        Button GateButton(string name) => Descendants<Button>(view.LaunchGateControl)
            .Single(b => Equals(b.Content, name));
        Check(view.LaunchGateControl.ActualHeight <= 50 && GateText().Contains("2 项启动阻断") &&
            GateText().Contains("STS2-RitsuLib") && !GateText().Contains("版本差影响适配"),
            $"启动提示默认单行，仅突出第一项阻断，高 {view.LaunchGateControl.ActualHeight:F0} DIP");
        await ShotAtScaleAsync("01-wpf-workbench-100", 1.0, 1280, 850);
        await ShotAtScaleAsync("02-wpf-workbench-125", 1.25, 1280, 850);
        await ShotAtScaleAsync("03-wpf-workbench-125-compact", 1.25, 1220, 740);
        await ShotAtScaleAsync("03a-narrow", 1, 1020, 720);
        int visibleRows = view.DeskContentControl.Children.OfType<Border>().Count(b => b.Tag is string &&
            b.TranslatePoint(new Point(0, 0), view.DeskScrollControl).Y >= 0 &&
            b.TranslatePoint(new Point(0, b.ActualHeight), view.DeskScrollControl).Y <= view.DeskScrollControl.ActualHeight);
        Check(visibleRows >= 7, $"1020 × 720 窗口首屏完整展示 {visibleRows} 行 MOD");
        Click(GateButton("全部问题 ▾"));
        await Idle();
        Check(GateText().Contains("前置已停用") && GateText().Contains("版本差影响适配") &&
            GateText().Contains("补丁待核对") && view.LaunchGateControl.ActualHeight <= 210,
            "展开可查看全部阻断和补丁提醒，提示区高度受限");
        await ShotAtScaleAsync("03b-expanded", 1, 1020, 720);
        Click(GateButton("收起 ▴"));
        await Idle();
        Click(GateButton("定位处理"));
        await Idle();
        Check(view.IsInspectorOpen && view.SelectedModId == "Ray" && !view.IsModalOpen &&
            view.LaunchGateControl.ActualHeight <= 50 && !busy,
            "单击定位先打开受阻 MOD，不展开全栏或启动下载");
        view.CloseInspector();
        await Task.Delay(180);
        view.DeskScrollControl.ScrollToTop();
        Width = 1280; Height = 850; await Idle();

        view.ApplySnapshot(snap with { AllRows = [] });
        await Idle();
        Check(AllText(view.DeskContentControl).Contains("清单中暂无普通 MOD"), "空清单提供导入入口");
        Click(Descendants<Button>(view.DeskContentControl).Single(b => Equals(b.Content, "前往获取与更新")));
        Check(view.ActiveTab == "acquire", "空清单入口打开获取与更新页");
        view.SwitchTab("workbench");
        view.ApplySnapshot(snap);
        await Idle();

        // --------------------------------------------------------------------
        // STEP 2: Search MOD with dependency anomaly -> Inspect -> Preview -> Cancel preserves position -> Confirm updates all!
        // --------------------------------------------------------------------
        view.SearchBoxControl.Focus();
        view.SearchBoxControl.Text = "莱伊";
        await Idle();
        var visibleAfterSearch = view.DeskContentControl.Children.OfType<Border>().ToArray();
        var rayRowVisual = visibleAfterSearch.SingleOrDefault(r => Equals(r.Tag, "Ray"));
        var ritsuRowVisual = visibleAfterSearch.SingleOrDefault(r => Equals(r.Tag, "STS2-RitsuLib"));
        Check(rayRowVisual != null && ritsuRowVisual != null && visibleAfterSearch.Length == 2,
            "搜索「莱伊」精准定位到有依赖异常的 MOD（Ray）及其停用前置（STS2-RitsuLib）");

        // Open Ray's Causal Inspector
        var detailBtn = Descendants<Button>(rayRowVisual!)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("查看详情"));
        Click(detailBtn);
        await Idle();
        Check(view.IsInspectorOpen && view.SelectedModId == "Ray", "点击详情展开右侧因果检视面板，定位 Ray");

        string inspectorTextBefore = string.Join(" ", Descendants<TextBlock>(view.InspectorBodyControl).Select(t => t.Text));
        Check(inspectorTextBefore.Contains("STS2-RitsuLib") && inspectorTextBefore.Contains("已停用"),
            "因果检视面板清晰指出缺失/停用前置 STS2-RitsuLib");

        await ShotAtScaleAsync("04-wpf-search-inspector-100", 1.0, 1280, 850);
        await ShotAtScaleAsync("05-wpf-search-inspector-125", 1.25, 1280, 850);

        // STEP 2.1: Direct inline restore pilot — Failure Boundary #1 (Real SHA-256 tamper -> NO modal, disk untouched, switch stays OFF!)
        var ritsuBefore = ModManager.Scan(fixture).Mods.Single(m => m.Id == "STS2-RitsuLib");
        Check(!ritsuBefore.Enabled, "恢复前 STS2-RitsuLib 在磁盘上确实处于停用区");
        Check(AllText(view.InspectorBodyControl).Contains("预计解除莱伊的前置阻断"),
            "操作前右侧红卡用人话说明预期结果（恢复 STS2-RitsuLib 后预计解除莱伊的前置阻断）");

        string ritsuDllInSlot = Path.Combine(ritsuBefore.Folder, "STS2-RitsuLib.dll");
        byte[] originalDllBytes = File.ReadAllBytes(ritsuDllInSlot);
        try
        {
            // Simulate offline tamper in the disabled slot (Scan succeeds since manifest is intact; real Preview SHA-256 check must catch it!)
            File.AppendAllText(ritsuDllInSlot, " TAMPER");
            await Task.Delay(250);
            await SettleToggleWorkAsync(attempts: 60);
            await RefreshModsAsync();
            await Idle();

            var restoreBtnTamper = Descendants<Button>(view.InspectorBodyControl)
                .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("恢复启用 STS2-RitsuLib"));
            Click(restoreBtnTamper);
            await SettleToggleWorkAsync(attempts: 80, delayMs: 30);

            Check(!view.IsModalOpen, "直启停样板不弹出重型事务弹窗");
            Check(!ModManager.Scan(fixture).Mods.Single(m => m.Id == "STS2-RitsuLib").Enabled,
                "文件指纹被篡改时拒绝恢复，磁盘保持原状且 STS2-RitsuLib 仍在停用区");
            string tamperInspector = AllText(view.InspectorBodyControl);
            Check(view.GetInlineToggleStatus("STS2-RitsuLib")?.Phase == NeonInlineTogglePhase.Failed &&
                  !view.CurrentSnapshot!.AllRows.Single(r => r.Mod.Id == "STS2-RitsuLib").Mod.Enabled &&
                  tamperInspector.Contains("停用期间文件被修改"),
                "恢复失败时开关保持停用不假切换，并在原位给出真实指纹篡改原因");
        }
        finally
        {
            File.WriteAllBytes(ritsuDllInSlot, originalDllBytes);
            await Task.Delay(250);
            await SettleToggleWorkAsync(attempts: 60);
            await RefreshModsAsync();
            await Idle();
        }

        // STEP 2.2: Direct inline restore pilot — <300ms quiet Jelly Flip + duplicate guard -> >300ms lightweight slow badge -> in-place Sage receipt!
        int issuesBefore = view.CurrentSnapshot!.FilterCounts["issues"];
        int disabledBefore = view.CurrentSnapshot!.FilterCounts["disabled"];
        neonTestRestoreStageDelayMs = 600;
        try
        {
            var ritsuRowBefore = Descendants<Border>(view.DeskContentControl)
                .First(b => string.Equals(b.Tag as string, "STS2-RitsuLib", StringComparison.OrdinalIgnoreCase));
            double ritsuHeightBefore = ritsuRowBefore.ActualHeight;
            var ritsuToggleBtnBefore = view.TryGetModRowToggleButton("STS2-RitsuLib");

            var restoreBtn = Descendants<Button>(view.InspectorBodyControl)
                .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("恢复启用 STS2-RitsuLib"));
            Click(restoreBtn);
            await Task.Delay(70);
            await Idle();

            string earlyInspector = AllText(view.InspectorBodyControl);
            string earlyDesk = AllText(view.DeskContentControl);
            var earlySlowBadge = view.TryGetModRowSlowBadge("STS2-RitsuLib");
            var earlyRow = Descendants<Border>(view.DeskContentControl)
                .First(b => string.Equals(b.Tag as string, "STS2-RitsuLib", StringComparison.OrdinalIgnoreCase));
            Check(!view.IsModalOpen &&
                  view.IsModToggleInFlight("STS2-RitsuLib") &&
                  !view.IsInlineToggleSlowPending("STS2-RitsuLib") &&
                  !earlyInspector.Contains("正在启用") &&
                  !earlyDesk.Contains("正在启用") &&
                  !earlyDesk.Contains("启用中") &&
                  (earlySlowBadge == null || earlySlowBadge.Visibility != Visibility.Visible) &&
                  Math.Abs(earlyRow.ActualHeight - ritsuHeightBefore) < 0.8 &&
                  !view.CurrentSnapshot!.AllRows.Single(r => r.Mod.Id == "STS2-RitsuLib").Mod.Enabled,
                "启停前 300ms 内保持静默，不闪出「正在启用／停用」且不改变行高，立即播完果冻动画");

            // Duplicate click while in flight must be ignored cleanly
            if (ritsuToggleBtnBefore != null)
                Click(ritsuToggleBtnBefore);
            Click(restoreBtn);
            await Idle();
            Check(view.IsModToggleInFlight("STS2-RitsuLib"),
                "同一 MOD 处理中再次点击滑块或按钮会被防重入拦截");

            // Wait past the 300ms slow-feedback threshold (70ms + 280ms = 350ms < 520ms stage delay)
            await Task.Delay(280);
            await Idle();

            string midInspector = AllText(view.InspectorBodyControl);
            string midDesk = AllText(view.DeskContentControl);
            var slowBadge = view.TryGetModRowSlowBadge("STS2-RitsuLib");
            var slowToggleBtn = view.TryGetModRowToggleButton("STS2-RitsuLib");
            var slowRow = Descendants<Border>(view.DeskContentControl)
                .First(b => string.Equals(b.Tag as string, "STS2-RitsuLib", StringComparison.OrdinalIgnoreCase));
            bool slowBadgeNotOverToggle = slowBadge != null && slowToggleBtn != null &&
                slowBadge.TranslatePoint(new Point(slowBadge.ActualWidth, 0), slowRow).X <=
                slowToggleBtn.TranslatePoint(new Point(0, 0), slowRow).X + 1.0;
            Check(view.IsInlineToggleSlowPending("STS2-RitsuLib") &&
                  view.GetInlineToggleStatus("STS2-RitsuLib")?.Phase == NeonInlineTogglePhase.Applying &&
                  midInspector.Contains("正在启用 STS2-RitsuLib") &&
                  midDesk.Contains("启用中…") &&
                  slowBadge?.Visibility == Visibility.Visible &&
                  slowBadgeNotOverToggle &&
                  Math.Abs(slowRow.ActualHeight - ritsuHeightBefore) < 0.8,
                "超过 300ms 后原位显示轻量「启用中…」徽章，不遮挡滑块、不改变行高");

            // Capture live slow-pending frame while in flight
            {
                var rtb = new RenderTargetBitmap((int)Math.Round(view.ActualWidth), (int)Math.Round(view.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                rtb.Render(view);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(Path.Combine(output, "06-wpf-inline-restoring-100.png"));
                enc.Save(fs);
            }

            await SettleToggleWorkAsync(attempts: 160);
        }
        finally
        {
            neonTestRestoreStageDelayMs = 0;
        }

        Check(ModManager.Scan(fixture).Mods.Single(m => m.Id == "STS2-RitsuLib").Enabled,
            "直接恢复通过正式 ModManager.Preview 与 Apply 在隔离磁盘目录恢复启用了 STS2-RitsuLib");
        var snapAfter = view.CurrentSnapshot!;
        var rayAfter = snapAfter.AllRows.Single(r => r.Mod.Id == "Ray");
        var ritsuAfter = snapAfter.AllRows.Single(r => r.Mod.Id == "STS2-RitsuLib");
        Check(!rayAfter.HasDanger && ritsuAfter.Mod.Enabled && !ritsuAfter.HasDanger,
            "恢复完成后 Ray 与 STS2-RitsuLib 相关行同步更新，异常状态清除");
        Check(snapAfter.FilterCounts["issues"] == issuesBefore - 2 && snapAfter.FilterCounts["disabled"] == disabledBefore - 1,
            $"筛选计数同步更新（需处理 {issuesBefore}→{snapAfter.FilterCounts["issues"]}，已停用 {disabledBefore}→{snapAfter.FilterCounts["disabled"]}）");
        Check(view.SearchBoxControl.Text == "莱伊" && view.SelectedModId == "Ray" && view.IsInspectorOpen,
            "恢复完成后保持当前搜索和 Ray 详情打开状态");

        // Moment 3: Even after Toasts are cleared/dismissed, the in-place Sage receipt stays where the red warning was!
        view.ClearToasts();
        await Idle();
        string inspectorTextAfter = AllText(view.InspectorBodyControl);
        Check(!inspectorTextAfter.Contains("依赖阻断：") &&
              inspectorTextAfter.Contains("STS2-RitsuLib 已启用，莱伊的前置阻断已解除。") &&
              !inspectorTextAfter.Contains("同时修好") &&
              inspectorTextAfter.Contains("v0.6.7 ✓"),
            "Toast 消失后原红卡位置留驻松绿确认回执「STS2-RitsuLib 已启用，莱伊的前置阻断已解除。」且前置链更新为 v0.6.7 ✓，不超前承诺补丁结论");
        Check(Descendants<Button>(view).Count(b => b.IsVisible && b.Content is "刷新扫描" or "重新扫描" or "重新扫描并核验") == 1
              && AllText(view).Contains("上次扫描 " + snap.LastScanTime?.ToString("HH:mm:ss")),
            "过期时只保留一次刷新扫描入口，并保留本目录上次扫描时间");
        Check(view.WatcherBannerControl.Visibility == Visibility.Visible &&
              AllText(view.WatcherBannerControl).Contains("补丁健康结论已过期"),
            "底部提示补丁健康结论过期，和前置依赖解除分别显示");

        await ShotAtScaleAsync("07-wpf-after-confirm-100", 1.0, 1280, 850);

        // --------------------------------------------------------------------
        // STEP 3: Health verification -> Verified "校验通过" + Side-by-Side Patch Status & Type -> Stale Health Immediately Withdraws "校验通过"!
        // --------------------------------------------------------------------
        await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
        await Idle();

        // Reproduce the three review paths after enabling RitsuLib, before any other file change.
        Button ModalAction(string label) => Descendants<Button>(view.ModalBackdropControl)
            .Single(b => Equals(b.Content, label));
        Button ToggleDetails() => Descendants<Button>(view.ModalBackdropControl)
            .Single(b => AutomationProperties.GetName(b) == "展开或收起技术细节");
        bool Readable(string text) => Descendants<TextBlock>(view.ModalBackdropControl)
            .Any(t => t.IsVisible && t.ActualWidth > 15 && t.ActualHeight > 10 && t.Text.Contains(text));
        var diskBeforePreviews = CoreBusinessTree(fixture, "mods", ModManager.StorageName);
        view.ClearToasts();
        view.SwitchTab("recovery");
        await Idle();
        var initialSnapshot = ModEnvironmentSnapshots.List(fixture, NeonDataRoot).Single(e => e.Purpose == "初始隔离环境自动保护");
        await NeonPreviewEnvironmentRestoreAsync(initialSnapshot.Id);
        await Idle();
        Check(view.IsModalOpen && Readable("STS2-RitsuLib") && Readable("启用 → 停用") &&
              Readable("5 个文件变化") && !Readable("路径/文件记录"),
            "恢复启用 RitsuLib 后，快照默认说明将停用该 MOD，文件数为 2 新增 + 1 替换 + 2 移除");
        await ShotAtScaleAsync("07a-restore-impact", 1.0);
        Click(ToggleDetails());
        await Idle();
        Check(Readable("mods/STS2-RitsuLib/STS2-RitsuLib.dll") && Readable("/内容/STS2-RitsuLib.json") &&
              Readable("/记录.json"), "展开恢复详情显示启用区、停用区与记录文件的实际路径");
        Descendants<ScrollViewer>(view.ModalBackdropControl).First().ScrollToEnd();
        await ShotAtScaleAsync("07b-restore-files", 1.0);
        Click(ModalAction("取消"));
        await Idle();

        int launchRequests = 0;
        void CountLaunch() => launchRequests++;
        view.RequestLaunchGame -= LaunchNeonGame;
        view.RequestLaunchGame += CountLaunch;
        try
        {
            Click(view.LaunchButtonControl);
            await Idle();
            Check(view.CurrentSnapshot!.HardBlockCount == 1 && Readable("1 项阻断") && Readable("版本差影响适配") &&
                  Descendants<Expander>(view.ModalBackdropControl).Single() is { IsExpanded: false } &&
                  !Readable("已通过安全预检"), "启动时版本阻断单列，补丁提醒默认折叠，不显示写入预检");
            await ShotAtScaleAsync("07c-launch-blocker", 1.0);
            view.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(view),
                Environment.TickCount, Key.Escape) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            await Idle();
            Check(!view.IsModalOpen && launchRequests == 0 && view.ActiveTab == "recovery", "Esc 仅关闭启动提示，保持在恢复页");
            Click(view.LaunchButtonControl);
            await Idle();
            Click(ModalAction("去处理 BaseLib"));
            await Idle();
            Check(!view.IsModalOpen && view.ActiveTab == "workbench" && view.IsInspectorOpen &&
                  view.SelectedModId == "BaseLib" && launchRequests == 0, "从恢复页一键定位 BaseLib 详情，不启动游戏或打开更新预览");
            await ShotAtScaleAsync("07d-launch-focus", 1.0);
            Check(Descendants<Button>(view.InspectorBodyControl).Any(b => b.Content is string label && label.StartsWith("展开其余")) &&
                AllText(view.InspectorBodyControl).Contains("受阻"), "依赖较多时只显示前三项，受阻项优先");
            Click(Descendants<Button>(view).Single(b => b.IsVisible && Equals(b.Content, "查看依赖")));
            await Idle();
            Check(Descendants<Button>(view.InspectorBodyControl).Any(b => Equals(b.Content, "收起依赖列表 ▴")) &&
                view.InspectorScrollControl.VerticalOffset > 0, "详情底部查看依赖可展开并定位完整列表");
            await ShotAtScaleAsync("07d-dependents", 1.0);
            Click(view.LaunchButtonControl);
            await Idle();
            Click(ModalAction("仍要启动"));
            await Idle();
            Check(!view.IsModalOpen && launchRequests == 1, "只有显式点击仍要启动才发送一次启动请求，测试已替换启动处理器");
        }
        finally
        {
            view.RequestLaunchGame -= CountLaunch;
            view.RequestLaunchGame += LaunchNeonGame;
        }

        view.SearchBoxControl.Text = "酒狐";
        await Idle();
        var wineRow = view.DeskContentControl.Children.OfType<Border>().Single(b => Equals(b.Tag, "STS2_WineFox"));
        var wineCheck = Descendants<CheckBox>(wineRow).First();
        wineCheck.IsChecked = true;
        wineCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(Descendants<Button>(view.WorkbenchStageControl).Single(b => AutomationProperties.GetName(b).StartsWith("已停用 ", StringComparison.Ordinal)));
        view.SearchBoxControl.Text = "";
        await Idle();
        Check(!view.IsInspectorOpen && view.IsBatchDockOpen && AllText(view.BatchDockControl).Contains("当前被筛选隐藏"),
            "筛选排除 BaseLib 时收起过期详情，并保留已勾选的酒狐");
        await ShotAtScaleAsync("07e-hidden-selection", 1.0);
        Click(Descendants<Button>(view.BatchDockControl).Single(b => AutomationProperties.GetName(b) == "查看已选"));
        await Idle();
        Check(Readable("酒狐") && Readable("当前被筛选隐藏") &&
              Descendants<TextBox>(view.ModalBackdropControl).Any(t => t.IsVisible && t.IsReadOnly && t.Text == "STS2_WineFox"),
            "查看已选直接显示筛选外目标名称，并可选中复制 ID");
        await ShotAtScaleAsync("07e-selection-review", 1.0);
        Click(ModalAction("返回列表"));
        Click(Descendants<Button>(view.BatchDockControl).Single(b => Equals(b.Content, "批量停用")));
        await SettleToggleWorkAsync(alsoPending: () => !view.IsModalOpen);
        Check(Readable("酒狐") && Readable("当前被筛选隐藏") && Readable("1 · 停用") && !Readable("依赖顺序与逐项检查"),
            "技术详情收起时仍能核对隐藏的实际停用目标、动作和位置");
        await ShotAtScaleAsync("07f-hidden-batch", 1.25, 1040, 760);
        Click(ToggleDetails());
        await Idle();
        Check(Descendants<TextBlock>(view.ModalBackdropControl).Count(t => t.IsVisible && t.Text.Contains("酒狐") &&
              t.ActualWidth >= 120 && t.ActualHeight < 70) >= 2 && Readable(Path.Combine("mods", "STS2_WineFox")),
            "长说明换行后两处酒狐名称均有可读宽度，并有相对路径");
        await ShotAtScaleAsync("07g-expanded-batch", 1.0);
        Click(ModalAction("取消"));
        view.ClearCheckedMods();
        Click(Descendants<Button>(view.WorkbenchStageControl).Single(b => AutomationProperties.GetName(b).StartsWith("全部 ", StringComparison.Ordinal)));
        await Idle();
        string[] fourIds = ["BaseLib", "CznCore", "EndlessMod", "Sts2ModTranslator"];
        await NeonPreviewBatchToggleAsync(modInventory!.Mods.Where(m => fourIds.Contains(m.Id)).Select(m => m.Folder).ToArray(), false);
        await Idle();
        Check(Readable("将按以下顺序停用 · 1 项") && Readable("自动翻译框架") && Readable("跳过 3 项") &&
              fourIds.All(id => Readable(modInventory.Mods.Single(m => m.Id == id).Name)),
            "批量四选一时默认展示唯一执行目标的完整长名称和三项跳过原因");
        await ShotAtScaleAsync("07h-batch-skipped", 1.0);
        Click(ModalAction("取消"));
        await Idle();
        await NeonPreviewBatchToggleAsync(modInventory.Mods.Where(m => m.Id is "CznCore" or "CznTipheraCharacter")
            .Select(m => m.Folder).ToArray(), false);
        await Idle();
        Check(Descendants<TextBox>(view.ModalBackdropControl).Where(t => t.IsVisible).Select(t => t.Text)
                  .SequenceEqual(new[] { "CznTipheraCharacter", "CznCore" }) && Readable("前序操作完成后需再复核"),
            "批量预览按实际执行顺序先列下游 MOD，后列需复核的前置库");
        Click(ModalAction("取消"));
        await Idle();
        Check(CoreBusinessTree(fixture, "mods", ModManager.StorageName).SequenceEqual(diskBeforePreviews),
            "取消批量和快照预览后两棵 MOD 目录与文件哈希不变");

        var longDiff = Enumerable.Range(1, 33).Select(i => new NeonDiffLine("add", "新增", $"mods/sample/{i}.dll")).ToArray();
        view.OpenTransactionModal(new NeonTransactionConfig("大清单", "", false, null, null, null, "", [], "",
            ImpactGroups: [new NeonDiffGroup("文件", longDiff)]));
        await Idle();
        Check(Readable("mods/sample/1.dll") && !Readable("mods/sample/17.dll"),
            "长清单只构造当页行");
        Click(ModalAction("下一页"));
        await Idle();
        Click(ModalAction("下一页"));
        await Idle();
        Check(Readable("mods/sample/33.dll") && !ModalAction("下一页").IsEnabled &&
              !Readable("mods/sample/16.dll"), "长清单可翻到最后一个文件并正确限制页码");
        Click(ModalAction("取消"));
        await Idle();

        // Inspect YuWanCard (has IgnisTurnSyncFix genuinely verified as "校验通过" + "独立补丁")
        view.SearchBoxControl.Text = "";
        await Idle();
        view.ClearToasts();
        view.FocusMod("YuWanCard");
        await Idle();
        view.InspectorScrollControl.ScrollToVerticalOffset(220);
        await Idle();
        string yuwanInspectorText = string.Join(" ", Descendants<TextBlock>(view.InspectorBodyControl).Select(t => t.Text));
        Check(yuwanInspectorText.Contains("校验通过") && yuwanInspectorText.Contains("独立补丁"),
            "有效健康核验下，YuWanCard 详情并排显示补丁状态「校验通过」与类型「独立补丁」");
        await ShotAtScaleAsync("08-wpf-verified-patch-badges-100", 1.0, 1280, 850);

        // Trigger external file edit -> MUST withdraw old "校验通过" ON THE SPOT!
        string extMarker = Path.Combine(fixture, "mods", "external-touch.txt");
        File.WriteAllText(extMarker, "external edit");
        modInventoryDirty = true;
        InvalidateLifecycle("检测到 MOD 文件变化，请重新检查健康状态。");
        await Idle();
        view.InspectorScrollControl.ScrollToVerticalOffset(220);
        await Idle();
        string allVisibleTextWhenStale = string.Join(" ",
            Descendants<TextBlock>(view.LaunchGateControl).Concat(Descendants<TextBlock>(view.InspectorBodyControl)).Select(t => t.Text));
        Check(view.WatcherBannerControl.Visibility == Visibility.Visible,
            "外部文件变动后立刻弹出失效提示带");
        Check(!allVisibleTextWhenStale.Contains("校验通过") && allVisibleTextWhenStale.Contains("需重新检查"),
            "健康结论过期时当场撤下旧的「校验通过」标记并改为「需重新检查」");
        await ShotAtScaleAsync("09-wpf-stale-health-withdrawn-100", 1.0, 1280, 850);

        // Clean marker & re-verify health for patch retirement check
        await AwaitFixtureWriteAndWatchAsync(fixture, () =>
        {
            File.Delete(extMarker);
            return Task.CompletedTask;
        });
        await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
        await Idle();
        view.ClearToasts();

        // --------------------------------------------------------------------
        // STEP 4: Patch Retirement Preflight using Real PatchLifecycle Evidence
        // --------------------------------------------------------------------
        view.FocusMod("HextechRunes");
        await Idle();
        view.InspectorScrollControl.ScrollToVerticalOffset(240);
        await Idle();
        string hexInspectorText = string.Join(" ", Descendants<TextBlock>(view.InspectorBodyControl).Select(t => t.Text));
        Check(hexInspectorText.Contains("可安全退役") && hexInspectorText.Contains("独立补丁"),
            $"HextechRunes 精确匹配已审核上游修复 SHA-256 时，并排显示「可安全退役」与「独立补丁」 " +
            $"(health={HasValidLifecycleReport}, root={lifecycleReport?.Root}, epoch={neonRootEpoch}, generation={modFileWatcher.ChangeVersion}, " +
            $"clean={modInventoryCleanVersion}, busy={busy}, active={activeNeonRequest?.Work}, pending={pendingNeonRequest?.Work})");
        await ShotAtScaleAsync("09b-wpf-retirable-patch-badges-100", 1.0, 1280, 850);
        var retireBtn = Descendants<Button>(view.InspectorBodyControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("预览安全退役 LargeHealDisplayFix"));
        Click(retireBtn);
        await SettleToggleWorkAsync(attempts: 100, delayMs: 30, alsoPending: () => !view.IsModalOpen);
        Check(view.IsModalOpen && retirePreview != null,
            "补丁退役通过正式 PatchLifecycle.PreviewRetire 生成可逆退役预览");
        var techToggleBtn = Descendants<Button>(view.ModalBackdropControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("展开或收起技术细节"));
        Check(AllText(view.ModalBackdropControl).Contains("原模组已确认修复此问题") &&
              AllText(techToggleBtn).Contains("查看路径与校验细节"),
            "保留重弹窗默认采用「人话摘要优先 + 路径/指纹/令牌折叠收纳」");
        await ShotAtScaleAsync("10-wpf-patch-retire-preview-100", 1.0, 1280, 850);
        Click(techToggleBtn);
        await Idle();
        Check(AllText(techToggleBtn).Contains("收起技术细节"),
            "点击「查看路径与校验细节」可按需展开完整 SHA-256、路径与令牌记录");
        await ShotAtScaleAsync("10b-wpf-patch-retire-expanded-100", 1.0, 1280, 850);
        Click(techToggleBtn);
        await Idle();
        // Cancel retirement preview cleanly
        Click(Descendants<Button>(view.ModalBackdropControl).Single(b => Equals(b.Content, "取消")));
        await Idle();

        // Also check Act4FinalAscent shows built-in fix type ("原 MOD 内置修复") side-by-side
        view.FocusMod("Act4FinalAscent");
        await Idle();
        string act4InspectorText = string.Join(" ", Descendants<TextBlock>(view.InspectorBodyControl).Select(t => t.Text));
        Check(act4InspectorText.Contains("原 MOD 内置修复"),
            "内置修复补丁并排显示状态与「原 MOD 内置修复」类型标签");

        // --------------------------------------------------------------------
        // STEP 5: Background Refresh Preserves Search, Focus, Caret & Scroll Position!
        // --------------------------------------------------------------------
        view.CloseInspector();
        await Idle();
        // Type a query that still leaves a tall scrollable list ("BaseLib" matches 15+ mods via dependency search!)
        view.SearchBoxControl.Text = "BaseLib";
        await Idle();
        var scope = FocusManager.GetFocusScope(view.SearchBoxControl);
        FocusManager.SetFocusedElement(scope, view.SearchBoxControl);
        Keyboard.Focus(view.SearchBoxControl);
        view.SearchBoxControl.CaretIndex = view.SearchBoxControl.Text.Length;
        await Idle();
        bool SearchFocused() => view.SearchBoxControl.IsKeyboardFocused ||
            ReferenceEquals(FocusManager.GetFocusedElement(scope), view.SearchBoxControl);
        Check(view.DeskScrollControl.ScrollableHeight > 120,
            $"搜索「BaseLib」后列表具备足够滚动高度（{view.DeskScrollControl.ScrollableHeight:F0}px）");
        double targetScroll = Math.Min(180, view.DeskScrollControl.ScrollableHeight - 20);
        view.DeskScrollControl.ScrollToVerticalOffset(targetScroll);
        await Idle();
        double offsetBeforeRefresh = view.DeskScrollControl.VerticalOffset;
        int caretBeforeRefresh = view.SearchBoxControl.CaretIndex;
        Check(SearchFocused() && offsetBeforeRefresh > 80,
            $"后台刷新前状态就绪：焦点在搜索框、光标位置 {caretBeforeRefresh}、滚动位置 {offsetBeforeRefresh:F1}px");

        // Run a real background inventory refresh!
        await RefreshModsAsync();
        await Idle();
        Check(view.SearchBoxControl.Text == "BaseLib", "后台刷新后搜索词「BaseLib」完整保留");
        Check(SearchFocused() && view.SearchBoxControl.CaretIndex == caretBeforeRefresh,
            $"后台刷新后搜索框焦点与光标位置（{view.SearchBoxControl.CaretIndex}）完整保留");
        Check(Math.Abs(view.DeskScrollControl.VerticalOffset - offsetBeforeRefresh) < 1.5,
            $"后台刷新后滚动位置完整保留（刷新前 {offsetBeforeRefresh:F1}px → 刷新后 {view.DeskScrollControl.VerticalOffset:F1}px）");

        // --------------------------------------------------------------------
        // STEP 6: Dependency Lens Visual Capture at 100% and 125%
        // --------------------------------------------------------------------
        view.SearchBoxControl.Text = "";
        await Idle();
        var depBtn = Descendants<Button>(view)
            .Single(b => Equals(b.Content, "依赖图谱"));
        Click(depBtn);
        await Idle();
        await ShotAtScaleAsync("11-wpf-dep-lens-100", 1.0, 1280, 850);
        await ShotAtScaleAsync("12-wpf-dep-lens-125", 1.25, 1280, 850);

        var depSnapshot = view.CurrentSnapshot!;
        var graph = depSnapshot.DependencyGraph!;
        view.SearchBoxControl.Text = "无匹配关系-测试";
        await Idle();
        Check(AllText(view.DeskContentControl).Contains("没有匹配的依赖关系") &&
              !AllText(view.DeskContentControl).Contains("当前没有依赖异常关系"), "搜索无匹配时不会误报依赖正常");
        await ShotAtScaleAsync("依赖搜索无结果", 1.0);
        Click(Descendants<Button>(view.DeskContentControl).Single(b => Equals(b.Content, "清空搜索")));
        Check(view.SearchBoxControl.Text.Length == 0 && !AllText(view.DeskContentControl).Contains("没有匹配的依赖关系"),
            "清空搜索恢复当前异常关系列表");
        view.ApplySnapshot(depSnapshot with { DependencyGraph = graph with { Edges = graph.Edges.Where(e => !e.IsIssue).ToArray(), ActiveIssueCount = 0 } });
        await Idle();
        Check(AllText(view.DeskContentControl).Contains("当前没有依赖异常关系"), "仅有正常依赖时提供查看全部关系入口");
        Click(Descendants<Button>(view.DeskContentControl).Single(b => Equals(b.Content, "查看全部关系")));
        Check(!AllText(view.DeskContentControl).Contains("当前没有依赖异常关系"), "查看全部关系显示正常依赖");
        view.ApplySnapshot(depSnapshot with { DependencyGraph = graph with { Edges = [], ActiveIssueCount = 0 } });
        await Idle();
        Check(AllText(view.DeskContentControl).Contains("清单中暂无依赖关系"), "空图谱区分未声明依赖与搜索无匹配");
        view.ApplySnapshot(depSnapshot);

        // --------------------------------------------------------------------
        // STEP 7: Patches Page (补丁) — Tiers, Side-by-Side Badges, Organize, Orphan Auto-Stop & Stale Health Withdrawal
        // --------------------------------------------------------------------
        await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
        await Idle();
        view.ClearToasts();
        view.SwitchTab("patches");
        await Idle();
        Check(view.ActiveTab == "patches", "成功切换到「补丁」页面");

        string patchesText = string.Join(" ", Descendants<TextBlock>(view.SecondaryTabHostControl).Select(t => t.Text));
        Check(patchesText.Contains("修复补丁") && patchesText.Contains("需要你处理") &&
              patchesText.Contains("可安全退役") && patchesText.Contains("SHA-256 精确匹配上游修复") &&
              patchesText.Contains("独立补丁") && patchesText.Contains("原 MOD 内置修复"),
            "补丁页按优先级分层展示：需要你处理 + 可安全退役（SHA-256 匹配）+ 补丁状态与类型并排");

        // Expand Tier 3 to verify IgnisTurnSyncFix shows "校验通过" + "独立补丁"
        var expandReadyBtn = Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("展开查看已就绪"));
        Click(expandReadyBtn);
        await Idle();
        string patchesExpandedText = string.Join(" ", Descendants<TextBlock>(view.SecondaryTabHostControl).Select(t => t.Text));
        Check(patchesExpandedText.Contains("校验通过") && patchesExpandedText.Contains("散落 mods/ 根目录"),
            "补丁页展开已就绪层后显示「校验通过」与「散落 mods/ 根目录」标注");
        // Collapse back to default calm state for comparison shot against HTML original
        Click(Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("收起已就绪")));
        await Idle();

        await ShotAtScaleAsync("13-wpf-patches-100", 1.0, 1280, 850);
        await ShotAtScaleAsync("14-wpf-patches-125", 1.25, 1280, 850);

        Button ReviewGroup(string prefix) => Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => AutomationProperties.GetName(b).StartsWith(prefix + " BaseLib 版本不足"));
        var groupButton = ReviewGroup("展开核对");
        Click(groupButton);
        await Idle();
        string patchId = view.CurrentSnapshot!.AllCatalogPatches.First(p => p.StatusLabel == "需核对" &&
            p.ReviewedRequiredModId == "BaseLib" && p.PendingModChange == null && !p.IsLooseInModsRoot).PatchId;
        var inspect = Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => b.IsVisible && AutomationProperties.GetName(b) == "查看判断依据 " + patchId);
        Check(!view.IsModalOpen && !busy && inspect.IsEnabled,
            "展开同一版本要求的补丁后，逐项保留判断依据且未启动更新");
        await ShotAtScaleAsync("13a-review-list", 1);
        Click(inspect);
        await Idle();
        await ShotAtScaleAsync("13b-review-verdict", 1);
        Check(Readable("需核对") && Readable("3.4.7") && !Readable("核验状态") &&
            !Readable("最近一次扫描与证据记录") && !Readable("清单与文件指纹复核"),
            "补丁诊断首页说明前置版本要求，默认收起扫描详情");
        Click(ToggleDetails());
        await Idle();
        Check(Readable("只读诊断") && Readable("最近一次扫描与证据记录") && !Readable("VERIFIED") &&
            !Readable("当前有效") && !Readable("游戏已退出") && !Readable("清单与文件指纹复核"),
            "补丁诊断不会把整次扫描的有效性显示成单个补丁已通过");
        Click(ModalAction("关闭"));
        await Idle();
        Click(ReviewGroup("收起"));
        var patchSearch = Descendants<TextBox>(view.SecondaryTabHostControl)
            .Single(b => AutomationProperties.GetName(b) == "搜索修复补丁");
        patchSearch.Text = patchId;
        await Idle();
        Check(Descendants<Button>(view.SecondaryTabHostControl).Any(b =>
            b.IsVisible && AutomationProperties.GetName(b) == "查看判断依据 " + patchId),
            "按 ID 搜索时直接显示折叠分组内的补丁");
        patchSearch.Clear();
        await Idle();

        // Verify Organize Loose Standalone Patch uses real PatchOrganizer.PreviewFixture + cancel leaves disk untouched + confirm moves it!
        var orgBtn = Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("整理散落独立补丁 (1)"));
        Click(orgBtn);
        await SettleToggleWorkAsync(attempts: 100, delayMs: 30, alsoPending: () => !view.IsModalOpen);
        Check(view.IsModalOpen, "点击「整理散落独立补丁」通过真实 PatchOrganizer.Preview 弹出预览弹窗");
        Click(Descendants<Button>(view.ModalBackdropControl).Single(b => Equals(b.Content, "取消")));
        await Idle();
        Check(Directory.Exists(Path.Combine(fixture, "mods", "NymphKazdelRewardFix")),
            "取消整理后散落补丁仍在原位，未修改磁盘");

        // Toggle OrphanPatchAutoStop checkbox and verify persistence via OrphanPatchAutoStop.Enabled
        bool beforeOrphan = OrphanPatchAutoStop.Enabled(NeonDataRoot);
        var orphanCb = Descendants<CheckBox>(view.SecondaryTabHostControl)
            .Single(c => (AutomationProperties.GetName(c) ?? "").Contains("自动停用孤立补丁"));
        orphanCb.IsChecked = !beforeOrphan;
        await Idle();
        Check(OrphanPatchAutoStop.Enabled(NeonDataRoot) == !beforeOrphan,
            "孤立补丁自动停用开关走真实 OrphanPatchAutoStop 持久化逻辑");
        orphanCb = Descendants<CheckBox>(view.SecondaryTabHostControl)
            .Single(c => (AutomationProperties.GetName(c) ?? "").Contains("自动停用孤立补丁"));
        orphanCb.IsChecked = beforeOrphan;
        await Idle();

        // Confirm organizing loose patch actually moves NymphKazdelRewardFix into mods/_SpirePatch_Fixes/
        orgBtn = Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("整理散落独立补丁 (1)"));
        Click(orgBtn);
        await SettleToggleWorkAsync(attempts: 100, delayMs: 30, alsoPending: () => !view.IsModalOpen);
        // The organizer moves a watched directory. Its native quiet callback can
        // still start a scan after Apply finishes and block the next preview click.
        await AwaitFixtureWriteAndWatchAsync(fixture, async () =>
        {
            Click(Descendants<Button>(view.ModalBackdropControl).Single(b => (b.Content?.ToString() ?? "").Contains("确认整理这 1 项")));
            await SettleToggleWorkAsync(attempts: 160, delayMs: 50, alsoPending: () => view.IsModalOpen);
            Check(Directory.Exists(Path.Combine(fixture, "mods", "_SpirePatch_Fixes", "NymphKazdelRewardFix")) &&
                  !Directory.Exists(Path.Combine(fixture, "mods", "NymphKazdelRewardFix")),
                "确认整理后通过正式 PatchOrganizer.Apply 将散落独立补丁原子移入 mods/_SpirePatch_Fixes 并迁移历史回滚记录");

            // Verify stale health on Patches page immediately withdraws Tier 2 ("可安全退役") & "校验通过"
            string patchesStaleText = string.Join(" ", Descendants<TextBlock>(view.SecondaryTabHostControl).Select(t => t.Text));
            Check(!patchesStaleText.Contains("校验通过") && !patchesStaleText.Contains("可安全退役"),
                "整理导致健康结论过期后，补丁页当场撤下「校验通过」与「可安全退役」分层");
        });

        // Re-verify health cleanly
        await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
        await Idle();

        // --------------------------------------------------------------------
        // STEP 8: Acquire & Updates Page (获取与更新) — Version Diff, Workshop Validation, Safe Local ZIP Import
        // --------------------------------------------------------------------
        view.ClearToasts();
        string beforePassiveView = neonLastUpdateCheckTimeLabel;
        view.SwitchTab("acquire");
        await Idle();
        Check(view.ActiveTab == "acquire" && !modUpdateCheckRunning && !busy &&
              neonLastUpdateCheckTimeLabel == beforePassiveView,
            "进入获取与更新页沿用缓存，不自动联网检查或锁住导航");

        string acqText = string.Join(" ", Descendants<TextBlock>(view.SecondaryTabHostControl).Select(t => t.Text));
        Check(acqText.Contains("获取到") || acqText.Contains("检测到可用更新") &&
              acqText.Contains("BaseLib") && acqText.Contains("海克斯大乱斗") &&
              acqText.Contains("来源待确认 / 未绑定来源"),
            "获取与更新页完整呈现 GitHub/工坊可用更新与未绑来源列表");

        await ShotAtScaleAsync("15-wpf-acquire-100", 1.0, 1280, 850);
        await ShotAtScaleAsync("16-wpf-acquire-125", 1.25, 1280, 850);

        int packageCalls = 0;
        var diskBeforeFailure = CoreBusinessTree(fixture, "mods", ModManager.StorageName);
        neonFixturePackageHandler = () => new UpdateChecks.Handler(request =>
        {
            packageCalls++;
            return new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
        });
        try
        {
            Button PreviewButton(string prefix) => Descendants<Button>(view.SecondaryTabHostControl)
                .Single(b => b.IsVisible && AutomationProperties.GetName(b).StartsWith(prefix) &&
                    AutomationProperties.GetName(b).EndsWith(" BaseLib"));
            await SettleToggleWorkAsync(alsoPending: () => modInventoryDirty);
            Check(!ToggleWorkPending() && !modInventoryDirty && !view.IsModalOpen,
                "整理后的目录监听和扫描已完成，可独立验证更新预览；" + ToggleState());
            Click(PreviewButton("预览更新"));
            await SettleToggleWorkAsync();
            Check(packageCalls == 1 && !view.IsModalOpen,
                $"BaseLib 预览仅请求一次模拟安装包，未弹出对话框（请求 {packageCalls} 次）；" + ToggleState());
            var retryButtons = Descendants<Button>(view.SecondaryTabHostControl)
                .Where(b => b.IsVisible && Equals(b.Content, "重试预览")).ToArray();
            bool showsLimit = Descendants<TextBlock>(view.SecondaryTabHostControl)
                .Any(t => t.IsVisible && t.Text.Contains("GitHub API 当前受限"));
            Check(showsLimit && retryButtons.Length == 1 && AutomationProperties.GetName(retryButtons[0]) == "重试预览 BaseLib",
                $"隔离 GitHub 429 后仅对应 MOD 常驻失败说明与重试入口（说明={showsLimit}，按钮数={retryButtons.Length}）");
            await ShotAtScaleAsync("15a-update-retry", 1);
            view.FocusMod("BaseLib");
            await Idle();
            Check(AllText(view.InspectorBodyControl).Contains("GitHub API 当前受限"),
                "从更新页定位到工作台，失败原因仍在相应 MOD 详情中");
            view.CloseInspector();
            view.SwitchTab("acquire");
            await Idle();
            Click(PreviewButton("重试预览"));
            await SettleToggleWorkAsync();
            Check(packageCalls == 2 && diskBeforeFailure.SequenceEqual(CoreBusinessTree(fixture, "mods", ModManager.StorageName)),
                "切回页面可重试一次，未写入安装目录或停用区");
            var saved = view.CurrentSnapshot!;
            var changed = saved.AllRows.Select(r => r.Mod.Id == "BaseLib" ? r with { GitHubRepo = "test/new" } : r).ToArray();
            view.ApplySnapshot(saved with { AllRows = changed });
            view.ApplySnapshot(saved);
            await Idle();
            Check(!AllText(view.SecondaryTabHostControl).Contains("GitHub API 当前受限"),
                "切换更新来源后清除旧失败，不会在切回时误报");
        }
        finally { neonFixturePackageHandler = null; }

        // Verify invalid Workshop link rejected inline by real WorkshopModInstaller.TryParseWorkshopId
        Check(view.WorkshopUrlBoxControl != null, "创意工坊链接输入框已创建并持久化");
        view.WorkshopUrlBoxControl!.Text = "https://example.com/bad-link";
        await Idle();
        var fetchWsBtn = Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("获取创意工坊预览"));
        Click(fetchWsBtn);
        await Idle();
        string acqAfterBadWs = string.Join(" ", Descendants<TextBlock>(view.SecondaryTabHostControl).Select(t => t.Text));
        Check(acqAfterBadWs.Contains("ID 或链接无效"),
            "非法创意工坊链接通过正式 WorkshopModInstaller.TryParseWorkshopId 当场拦截提示");

        // Verify background refresh preserves WorkshopUrlBox text without wiping user input!
        view.WorkshopUrlBoxControl!.Text = "3748937859";
        await RefreshModsAsync();
        await Idle();
        Check(view.WorkshopUrlBoxControl!.Text == "3748937859",
            "后台刷新时「获取与更新」页的输入框内容保持不动");

        // Verify dangerous local ZIP (contains .bat script) is blocked by real WorkshopZipImport.Preview
        string badZip = Path.Combine(NeonDataRoot, "UnsafeScriptTest.zip");
        using (var z = ZipFile.Open(badZip, ZipArchiveMode.Create))
        {
            var e1 = z.CreateEntry("EvilMod/EvilMod.json");
            using (var w = new StreamWriter(e1.Open())) w.Write("""{"id":"EvilMod","name":"Evil","version":"1.0.0","has_dll":true}""");
            var e2 = z.CreateEntry("EvilMod/EvilMod.dll");
            using (var w = new StreamWriter(e2.Open())) w.Write("dll");
            var e3 = z.CreateEntry("EvilMod/run.bat");
            using (var w = new StreamWriter(e3.Open())) w.Write("echo bad");
        }
        await SettleToggleWorkAsync();
        await NeonPreviewLocalZipImportAsync(badZip);
        await Idle();
        string badZipModalText = AllText(view.ModalBackdropControl);
        Check(view.IsModalOpen && (badZipModalText.Contains("禁止的可执行文件") || badZipModalText.Contains("脚本")),
            "危险本地 ZIP（含 .bat 脚本）通过正式 LocalModZipImportWorkflowService 拦截并弹出原因");
        Click(Descendants<Button>(view.ModalBackdropControl).Single(b => Equals(b.Content, "关闭")));
        await Idle();

        // Verify valid single-MOD ZIP passes real LocalZipUiWorkflowSession preview + OnCancel cleanup + Apply (+ auto-creates protection snapshot!)
        int snapsBeforeZip = ModEnvironmentSnapshots.List(fixture, NeonDataRoot).Length;
        string goodZip = Path.Combine(NeonDataRoot, "RemiliaFixture-v1.0.3.zip");
        using (var z = ZipFile.Open(goodZip, ZipArchiveMode.Create))
        {
            var e1 = z.CreateEntry("RemiliaFixture/mod_manifest.json");
            using (var w = new StreamWriter(e1.Open())) w.Write("""{"id":"RemiliaFixture","name":"蕾米莉亚 · 红魔馆主","version":"1.0.3","author":"ScarletDev","has_dll":true,"dependencies":[{"id":"BaseLib","min_version":"3.4.0"}]}""");
            var e2 = z.CreateEntry("RemiliaFixture/RemiliaFixture.dll");
            using (var w = new StreamWriter(e2.Open())) w.Write("RemiliaFixture@1.0.3 payload");
        }
        await NeonPreviewLocalZipImportAsync(goodZip);
        await Idle();
        Check(view.IsModalOpen && NeonCurrentLocalZipPreview != null && NeonCurrentLocalZipPreview.Package.ModId == "RemiliaFixture",
            "合规本地 ZIP 通过正式 LocalZipUiWorkflowSession 生成隔离暂存预览与 SHA-256 弹窗");

        // Cancel first to verify OnCancel cleans up staging cleanly, then re-preview and confirm!
        Click(Descendants<Button>(view.ModalBackdropControl).Single(b => Equals(b.Content, "取消")));
        await Task.Delay(260);
        await Idle();
        Check(!view.IsModalOpen && NeonCurrentLocalZipPreview == null && !Directory.Exists(Path.Combine(fixture, "mods", "RemiliaFixture")),
            "取消本地 ZIP 预览弹窗时通过 OnCancel 自动清理隔离暂存且不修改 mods 目录");

        await NeonPreviewLocalZipImportAsync(goodZip);
        await Idle();
        Click(Descendants<Button>(view.ModalBackdropControl).Single(b => (b.Content?.ToString() ?? "").Contains("确认导入")));
        await SettleToggleWorkAsync(attempts: 160, delayMs: 50, alsoPending: () => view.IsModalOpen);
        Check(Directory.Exists(Path.Combine(fixture, "mods", "RemiliaFixture")),
            "确认导入后通过正式 LocalModZipApplyWorkflowService 将合规 ZIP 事务安装到 mods/");
        Check(ModEnvironmentSnapshots.List(fixture, NeonDataRoot).Length == snapsBeforeZip + 1,
            "导入外部 ZIP 前自动通过 ModEnvironmentSnapshotWorkflowService 生成完整保护快照");

        // --------------------------------------------------------------------
        // STEP 9: Co-op Page (联机) — Honest Scope, Diff Table, Export & Selectable Preview
        // --------------------------------------------------------------------
        await Task.Delay(350);
        await SettleToggleWorkAsync();
        await RefreshNeonFullScanAndHealthAsync(includeLifecycle: true);
        await SettleToggleWorkAsync();
        Check(!ToggleWorkPending(), "导入联机夹具前已完成扫描和 Watch；" + ToggleState());
        // Reload fixture peer snapshot after ZIP import cleared coop state
        string peerPath = WriteFixtureCoopPeerSnapshot(NeonDataRoot, report!, modInventory!);
        await NeonLoadCoopPeerPathAsync(peerPath, "队友「阿哲」（示例快照）");
        await Idle();
        view.ClearToasts();
        view.SwitchTab("coop");
        await Idle();
        Check(view.ActiveTab == "coop", "成功切换到「联机」页面；" + ToggleState());

        string coopText = AllText(view.SecondaryTabHostControl);
        Check(coopText.Contains("联机补丁核对") && coopText.Contains("核对边界声明") &&
              coopText.Contains("队友「阿哲」") && coopText.Contains("本机多出"),
            "联机页呈现真实边界声明、双机快照卡片与差异对照表（含可勾选与不可勾选行）；" + ToggleState());
        Check(coopText.Contains(Path.GetFileName(fixture)),
            "联机页本机目录使用中间省略并保留末尾游戏目录名；" + ToggleState());

        await ShotAtScaleAsync("17-wpf-coop-100", 1.0, 1280, 850);
        await ShotAtScaleAsync("18-wpf-coop-125", 1.25, 1280, 850);

        // Verify selecting a selectable row updates "预览一键处理 (1)" button cleanly (default unchecked!)
        var previewCoopBtn = Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("预览一键处理"));
        Check(!previewCoopBtn.IsEnabled, "联机差异表默认不勾选任何项，一键处理按钮初始禁用；" + ToggleState());
        var coopCbs = Descendants<CheckBox>(view.SecondaryTabHostControl).ToArray();
        Check(coopCbs.Length >= 1, $"联机差异表识别出 {coopCbs.Length} 项可勾选处理差异；" + ToggleState());
        coopCbs[0].IsChecked = true;
        await Idle();
        previewCoopBtn = Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("预览一键处理 (1)"));
        Check(previewCoopBtn.IsEnabled, "勾选可处理差异后「预览一键处理 (1)」变为可用；" + ToggleState());

        Click(Descendants<Button>(view.SecondaryTabHostControl).Single(b => Equals(b.Content, "逐项核对")));
        await Idle();
        Check(!Descendants<CheckBox>(view.SecondaryTabHostControl).Any() &&
            !Descendants<Button>(view.SecondaryTabHostControl).Any(b => AutomationProperties.GetName(b).Contains("预览一键处理")) &&
            Descendants<Button>(view.SecondaryTabHostControl).Any(b => Equals(b.Content, "查看判断依据")),
            "联机人工核对页只呈现只读差异与依据，不会处理筛选外的已选项");
        await ShotAtScaleAsync("18a-manual", 1);
        Click(Descendants<Button>(view.SecondaryTabHostControl).Single(b => Equals(b.Content, "查看已选的 1 项")));
        await Idle();
        Check(Descendants<CheckBox>(view.SecondaryTabHostControl).Single().IsChecked == true,
            "返回已选项保留勾选状态，不执行联机对齐");
        // Test live export manifest modal (real FreshReportAsync -> schema 2 JSON)
        var exportBtn = Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("导出我的清单"));
        Click(exportBtn);
        await SettleToggleWorkAsync(attempts: 120, delayMs: 40, alsoPending: () => !view.IsModalOpen);
        var exportBoxes = Descendants<TextBox>(view.ModalBackdropControl).ToArray();
        Check(view.IsModalOpen && exportBoxes.Any(t => t.Text.Contains("\"schema\": 2") && t.Text.Contains("\"presenceEvidenceVersion\": 1")),
            "点击「导出我的清单」通过实时扫描生成 schema 2 联机 JSON 清单；" + ToggleState());
        Click(Descendants<Button>(view.ModalBackdropControl).Single(b => Equals(b.Content, "关闭")));
        await Idle();

        // --------------------------------------------------------------------
        // STEP 10: Recovery Page (恢复) — Real Snapshots Vault, Manual Snapshot Create, Restore Preview & Delete
        // --------------------------------------------------------------------
        view.ClearToasts();
        view.SwitchTab("recovery");
        await Idle();
        Check(view.ActiveTab == "recovery", "成功切换到「恢复」页面");

        string recText = string.Join(" ", Descendants<TextBlock>(view.SecondaryTabHostControl).Select(t => t.Text));
        Check(recText.Contains("快照与恢复") && recText.Contains("完整 MOD 环境快照") &&
              recText.Contains("补丁批次回滚（mod_fix_backups）") && recText.Contains("本次改动与操作轨迹") &&
              recText.Contains("停用保留区"),
            "恢复页完整呈现环境快照时间轴、补丁批次回滚、本次改动轨迹与停用保留区");

        await ShotAtScaleAsync("19-wpf-recovery-100", 1.0, 1280, 850);
        await ShotAtScaleAsync("20-wpf-recovery-125", 1.25, 1280, 850);

        // Create a real manual snapshot via modal -> verify count increments -> preview restore -> cancel -> delete -> verify count decrements!
        int snapCountBefore = ModEnvironmentSnapshots.List(fixture, NeonDataRoot).Length;
        var createSnapBtn = Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("创建手动环境快照"));
        Click(createSnapBtn);
        await Idle();
        Check(view.IsModalOpen, "点击「创建手动环境快照」打开备注确认弹窗");
        var purposeBox = Descendants<TextBox>(view.ModalBackdropControl)
            .Single(t => (AutomationProperties.GetName(t) ?? "").Contains("快照备注"));
        purposeBox.Text = "验收测试手动快照";
        Click(Descendants<Button>(view.ModalBackdropControl).Single(b => Equals(b.Content, "创建快照")));
        await SettleToggleWorkAsync(attempts: 160, delayMs: 40, alsoPending: () => view.IsModalOpen);
        Check(ModEnvironmentSnapshots.List(fixture, NeonDataRoot).Length == snapCountBefore + 1,
            "确认创建后通过正式 ModEnvironmentSnapshots.Create 生成真实完整环境快照");

        // Preview restore of initial snapshot (before RemiliaFixture was imported -> should show RemovedFiles > 0!)
        var previewRestoreBtn = Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("预览差异并恢复 初始隔离环境自动保护"));
        Click(previewRestoreBtn);
        await SettleToggleWorkAsync(attempts: 120, delayMs: 40, alsoPending: () => !view.IsModalOpen);
        string restoreModalText = AllText(view.ModalBackdropControl);
        Check(view.IsModalOpen && restoreModalText.Contains("恢复前自动保护") && restoreModalText.Contains("当前移除"),
            "点击「预览差异并恢复」通过正式 ModEnvironmentSnapshots.PreviewRestore 展示真实文件差异与自动保护承诺");
        Click(Descendants<Button>(view.ModalBackdropControl).Single(b => Equals(b.Content, "取消")));
        await Idle();
        Check(Directory.Exists(Path.Combine(fixture, "mods", "RemiliaFixture")),
            "取消恢复预览后当前 mods 目录保持原状");

        // Delete the manual snapshot via real confirmation modal
        var delSnapBtn = Descendants<Button>(view.SecondaryTabHostControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("删除此快照 验收测试手动快照"));
        Click(delSnapBtn);
        await Idle();
        Click(Descendants<Button>(view.ModalBackdropControl).Single(b => Equals(b.Content, "确认删除此快照")));
        await SettleToggleWorkAsync(attempts: 120, delayMs: 40, alsoPending: () => view.IsModalOpen);
        Check(ModEnvironmentSnapshots.List(fixture, NeonDataRoot).Length == snapCountBefore,
            "删除快照通过正式 ModEnvironmentSnapshots.Delete 完成并同步刷新快照计数");

        // --------------------------------------------------------------------
        // STEP 11: Failure Boundary #2 — Apply Succeeds + Post-Scan Throws -> Half-Success ("已恢复启用，依赖状态待核验") + Rescan Recovery!
        // --------------------------------------------------------------------
        string halfParent = Path.Combine(parent, "half-success-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(halfParent);
        string halfFixture = await SetupNeonIsolatedFixtureAsync(halfParent);
        await Idle();
        view.SwitchTab("workbench");
        view.SearchBoxControl.Text = "莱伊";
        await Idle();
        view.SelectMod("Ray");
        await Idle();

        neonTestHoldRescan = true;
        neonTestScanOverride = _ => throw new IOException("模拟恢复后清单重扫读取受阻");
        try
        {
            var halfRestoreBtn = Descendants<Button>(view.InspectorBodyControl)
                .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("恢复启用 STS2-RitsuLib"));
            Click(halfRestoreBtn);
            // STEP 11 deliberately parks quiet until the inline retry.
            await SettleToggleWorkAsync(includeQueued: false);
        }
        finally
        {
            neonTestScanOverride = null;
        }

        Check(ModManager.Scan(halfFixture).Mods.Single(m => m.Id == "STS2-RitsuLib").Enabled,
            "半成功边界：Apply 已将 STS2-RitsuLib 真实移回 mods/ 目录");
        string halfInspectorText = AllText(view.InspectorBodyControl);
        Check(view.GetInlineToggleStatus("STS2-RitsuLib")?.Phase == NeonInlineTogglePhase.AppliedScanFailed &&
              halfInspectorText.Contains("已恢复启用，依赖状态待核验"),
            "半成功边界：文件已移回但重扫失败时，明确显示「已恢复启用，依赖状态待核验」而非谎报失败");
        await ShotAtScaleAsync("21-wpf-half-success-rescan-100", 1.0, 1280, 850);

        // Clicking inline "重新扫描" recovers cleanly!
        var inlineRescanBtn = Descendants<Button>(view.InspectorBodyControl)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("重新扫描核验依赖"));
        var quietBackend = new RecordingOrphanBackend();
        SetNeonOrphanProbe(quietBackend);
        var readBeforeQuiet = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseInlineScan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        neonTestBeforeFullScanPublish = _ =>
        {
            readBeforeQuiet.TrySetResult();
            return releaseInlineScan.Task.WaitAsync(TimeSpan.FromSeconds(12));
        };
        try
        {
            Click(inlineRescanBtn);
            for (int i = 0; i < 120 && (!readBeforeQuiet.Task.IsCompleted || pendingNeonRequest?.Quiet == null); i++)
                await Task.Delay(40);
            Check(neonScanning && readBeforeQuiet.Task.IsCompleted && pendingNeonRequest?.Quiet != null,
                "原位重新扫描发布前已有真实 quiet 排队；" + ToggleState());
        }
        finally
        {
            neonTestHoldRescan = false;
            neonTestBeforeFullScanPublish = null;
            releaseInlineScan.TrySetResult();
            NeonSchedulePendingRescan();
        }
        await SettleToggleWorkAsync();
        Check(!ToggleWorkPending() && quietBackend.Scans == 0,
            $"原位重新扫描覆盖同代变化后，同代 Watch 额外读取次数={quietBackend.Scans}；" + ToggleState());
        SetNeonOrphanProbe(null);
        Check(view.GetInlineToggleStatus("STS2-RitsuLib") == null &&
              view.CurrentSnapshot!.AllRows.Single(r => r.Mod.Id == "STS2-RitsuLib").Mod.Enabled &&
              !view.CurrentSnapshot!.AllRows.Single(r => r.Mod.Id == "Ray").HasDanger,
            "半成功边界：点击原位「重新扫描」后自动补全核验并解除莱伊阻断");

        // --------------------------------------------------------------------
        // STEP 12: Step 2 Rollout — Inline Dependent Lock Pill (Zero-Modal Jump) + General Single-MOD Direct Disable/Enable
        // --------------------------------------------------------------------
        if (view.WorkbenchMode != "list")
        {
            Click(Descendants<Button>(view).Single(b => Equals(b.Content, "清单")));
            await Idle();
        }
        view.SearchBoxControl.Text = "";
        view.CloseInspector();
        await Task.Delay(180);
        await Idle();

        var baseLibRowVisual = view.DeskContentControl.Children.OfType<Border>()
            .Single(b => Equals(b.Tag, "BaseLib"));
        var baseLibLockPill = Descendants<Button>(baseLibRowVisual)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("正在使用"));
        Click(baseLibLockPill);
        await Idle();
        Check(!view.IsModalOpen && view.IsInspectorOpen && view.SelectedModId == "BaseLib",
            "被下游依赖锁定的 MOD 在行内直说「正在使用」，点击直接看依赖列表不弹无意义「知道了」弹窗");

        // Direct disable & re-enable on an independent normal MOD (intentgraph2)
        view.SearchBoxControl.Text = "敌人意图预测图谱 2";
        await Idle();
        await CheckBusySingleToggleAsync(halfFixture);
        var intentRow = view.DeskContentControl.Children.OfType<Border>()
            .Single(b => Equals(b.Tag, "intentgraph2"));
        var intentToggleDisable = Descendants<Button>(intentRow)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("停用 敌人意图预测图谱 2"));
        Click(intentToggleDisable);
        await SettleToggleWorkAsync();

        Check(!ToggleWorkPending() && !view.IsModalOpen && !ModManager.Scan(halfFixture).Mods.Single(m => m.Id == "intentgraph2").Enabled,
            "普通单 MOD 行内果冻开关直接停用生效（真实移入保留区且无重弹窗打断）；" + ToggleState());
        view.SelectMod("intentgraph2");
        await Idle();
        Check(AllText(view.InspectorBodyControl).Contains("已停用，文件完整保留在停用区"),
            "停用普通单 MOD 后右侧原位保留松绿结果回执");

        intentRow = view.DeskContentControl.Children.OfType<Border>()
            .Single(b => Equals(b.Tag, "intentgraph2"));
        var intentToggleEnable = Descendants<Button>(intentRow)
            .Single(b => (AutomationProperties.GetName(b) ?? "").Contains("启用 敌人意图预测图谱 2"));
        Click(intentToggleEnable);
        await SettleToggleWorkAsync();

        Check(!ToggleWorkPending() && !view.IsModalOpen && ModManager.Scan(halfFixture).Mods.Single(m => m.Id == "intentgraph2").Enabled &&
              AllText(view.InspectorBodyControl).Contains("已恢复启用"),
            "普通单 MOD 行内果冻开关再次点击直接恢复启用并更新原位回执；" + ToggleState());

        // --------------------------------------------------------------------
        // STEP 13: Native Neon Batch Toggle via ModToggleWorkflowService (Zero Legacy ModBatchDialogs!)
        // --------------------------------------------------------------------
        view.SearchBoxControl.Text = "";
        view.CloseInspector();
        await Task.Delay(180);
        await Idle();

        var batchTargetIds = new[] { "intentgraph2", "Act4FinalAscent" };
        foreach (string targetId in batchTargetIds)
        {
            var rowVisual = view.DeskContentControl.Children.OfType<Border>()
                .Single(b => Equals(b.Tag, targetId));
            var cb = Descendants<CheckBox>(rowVisual).First();
            cb.IsChecked = true;
            cb.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
        }
        Check(view.IsBatchDockOpen, "勾选 2 个普通 MOD 后浮动批量操作栏弹出");
        var selectedFileHashes = modInventory!.Mods.Where(m => batchTargetIds.Contains(m.Id))
            .SelectMany(m => Directory.EnumerateFiles(m.Folder)).ToDictionary(path => path, Catalog.Hash);
        view.SearchBoxControl.Text = batchTargetIds[0];
        await Idle();
        Check(AllText(view.BatchDockControl).Contains("已选 2 项") &&
              AllText(view.BatchDockControl).Contains("1 项当前被筛选隐藏"),
            "切换筛选后保留其余勾选，并明确计数筛选隐藏项");
        Click(Descendants<Button>(view.BatchDockControl).Single(b => Equals(b.Content, "取消")));
        await Idle();
        Check(!view.IsBatchDockOpen && selectedFileHashes.All(f => File.Exists(f.Key) && Catalog.Hash(f.Key) == f.Value),
            "清空勾选收起批量栏并保持盘面字节不变");
        view.SearchBoxControl.Text = "intentgraph";
        await Idle();
        var firstBatchRow = view.DeskContentControl.Children.OfType<Border>().Single(b => Equals(b.Tag, batchTargetIds[0]));
        var firstBatchCheck = Descendants<CheckBox>(firstBatchRow).First();
        firstBatchCheck.IsChecked = true;
        firstBatchCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Click(Descendants<Button>(view.BatchDockControl).Single(b => Equals(b.Content, "全选当前筛选")));
        Check(AllText(view.BatchDockControl).Contains("已选 1 项"), "全选只纳入当前过滤结果");
        view.SearchBoxControl.Text = "";
        await Idle();
        var otherBatchRow = view.DeskContentControl.Children.OfType<Border>().Single(b => Equals(b.Tag, batchTargetIds[1]));
        var otherBatchCheck = Descendants<CheckBox>(otherBatchRow).First();
        otherBatchCheck.IsChecked = true;
        otherBatchCheck.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await Idle();

        var batchDisableBtn = Descendants<Button>(view.BatchDockControl)
            .Single(b => (b.Content?.ToString() ?? "") == "批量停用");
        Click(batchDisableBtn);
        await SettleToggleWorkAsync(attempts: 120, delayMs: 40, alsoPending: () => !view.IsModalOpen);

        string batchModalText = AllText(view.ModalBackdropControl);
        Check(view.IsModalOpen && batchModalText.Contains("批量停用") && batchModalText.Contains("查看路径与校验细节"),
            "批量停用改为通过 ModToggleWorkflowService 打开原生 Neon 精简预览弹窗（不再弹旧版 ModBatchDialogs）");
        await ShotAtScaleAsync("22-wpf-native-batch-modal-100", 1.0, 1280, 850);

        Button ConfirmBatch() => Descendants<Button>(view.ModalBackdropControl)
            .Single(b => (b.Content?.ToString() ?? "").Contains("确认批量停用"));
        async Task ReopenBatchAsync()
        {
            await SettleToggleWorkAsync(alsoPending: () => modInventoryDirty);
            Check(!ToggleWorkPending() && !modInventoryDirty && !view.IsModalOpen,
                "重新打开批量停用前，同根扫描与 Watch 已结束；" + ToggleState());
            Click(Descendants<Button>(view.BatchDockControl).Single(b => Equals(b.Content, "批量停用")));
            await SettleToggleWorkAsync(attempts: 120, delayMs: 40, alsoPending: () => !view.IsModalOpen);
            Check(view.IsModalOpen && !busy && ConfirmBatch() is { IsVisible: true, IsEnabled: true },
                "重新打开的是可确认的批量停用预览；" + ToggleState());
        }
        var batchFolders = modInventory!.Mods.Where(m => batchTargetIds.Contains(m.Id)).Select(m => m.Folder).ToArray();
        var originals = batchFolders.ToDictionary(folder => folder, ModManager.FileSnapshot);
        int slotsBefore = Directory.GetDirectories(Path.Combine(halfFixture, ModManager.StorageName)).Length;
        bool BatchFilesIntact() => originals.Count == 2 && originals.All(p => Directory.Exists(p.Key) &&
            ModManager.FileSnapshot(p.Key).OrderBy(x => x.Key).SequenceEqual(p.Value.OrderBy(x => x.Key))) &&
            Directory.GetDirectories(Path.Combine(halfFixture, ModManager.StorageName)).Length == slotsBefore;

        var scanEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseScan = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        neonTestBeforeFullScanPublish = stamp =>
        {
            scanEntered.TrySetResult();
            return releaseScan.Task.WaitAsync(TimeSpan.FromSeconds(12));
        };
        var occupiedScan = RefreshNeonFullScanAndHealthAsync(includeLifecycle: false);
        try
        {
            await scanEntered.Task.WaitAsync(TimeSpan.FromSeconds(8));
            view.ClearToasts();
            Click(ConfirmBatch());
            await Idle();
            string feedback = AllText(view.ToastRackControl);
            Check(busy && neonScanning && BatchFilesIntact(), "扫描占用时确认批量停用未移动或改写目标，停用槽数不变");
            Check(feedback.Contains("扫描") && feedback.Contains("批量停用") && feedback.Contains("重新"),
                "真实批量确认在扫描占用时说明原因及手动重试方式；Toast=" + feedback);
        }
        finally
        {
            neonTestBeforeFullScanPublish = null;
            releaseScan.TrySetResult();
            await occupiedScan.WaitAsync(TimeSpan.FromSeconds(12));
        }
        await Idle();
        Check(BatchFilesIntact() && view.IsBatchDockOpen, "释放扫描后没有自动补执行批量写入，保留两项选择");
        await ReopenBatchAsync();
        view.ClearToasts();
        transactionWriting = true;
        try
        {
            Click(ConfirmBatch());
            await Idle();
            string feedback = AllText(view.ToastRackControl);
            Check(BatchFilesIntact() && feedback.Contains("写入") && feedback.Contains("重新"),
                "写事务门禁给出重新确认提示，两项目录及保留槽未变；Toast=" + feedback);
        }
        finally { transactionWriting = false; }
        await Idle();
        Check(BatchFilesIntact(), "写入占位解除后未自动执行待办");
        await ReopenBatchAsync();
        Click(ConfirmBatch());
        await SettleToggleWorkAsync(attempts: 160, delayMs: 50, alsoPending: () => view.IsModalOpen);

        var postBatchMods = await Task.Run(() => ModManager.Scan(halfFixture).Mods);
        Check(!postBatchMods.Single(m => m.Id == "intentgraph2").Enabled &&
              !postBatchMods.Single(m => m.Id == "Act4FinalAscent").Enabled &&
              !view.IsBatchDockOpen,
            "原生 Neon 批量停用通过 ModToggleWorkflowService 真实移入停用保留区并自动收起批量栏");

        // --- 14. Milestone 3 production drawer controls & native dialogs (Update / Network / Log Diagnosis) ---
        view.OpenToolsDrawer();
        await Task.Delay(300);
        await Idle();
        string drawerText = AllText(view.DrawerSheetHostControl);
        Check(view.IsDrawerOpen &&
              drawerText.Contains("管理器更新") &&
              drawerText.Contains("稳定版") &&
              drawerText.Contains("测试版 Beta") &&
              drawerText.Contains("检查更新") &&
              drawerText.Contains("清理旧版更新文件") &&
              drawerText.Contains("GitHub 网络与代理") &&
              drawerText.Contains("配置代理") &&
              drawerText.Contains("诊断 GitHub 连接"),
            "设置抽屉包含管理器更新（频道切换/检查/清理旧版）与 GitHub 网络代理及连接诊断入口");
        await ShotAtScaleAsync("23-wpf-tools-drawer-100", 1.0, 1280, 850);

        var cfgProxyBtn = Descendants<Button>(view.DrawerSheetHostControl)
            .Single(b => (b.Content?.ToString() ?? "") == "配置代理");
        Click(cfgProxyBtn);
        await Task.Delay(260);
        await Idle();
        string netModalText = AllText(view.ModalBackdropControl);
        Check(view.IsModalOpen &&
              netModalText.Contains("跟随 Windows 系统代理") &&
              netModalText.Contains("127.0.0.1"),
            "点击“配置代理”后在原生 Neon 弹窗中展示系统代理/本机 HTTP 代理设置");
        var cancelNetBtn = Descendants<Button>(view.ModalBackdropControl)
            .Single(b => (b.Content?.ToString() ?? "") == "取消");
        Click(cancelNetBtn);
        await Task.Delay(260);
        await Idle();
        Check(!view.IsModalOpen, "关闭 GitHub 代理设置弹窗未改动宿主机代理配置");

        string sampleLogPath = Path.Combine(NeonDataRoot, "sample-godot-diag.log");
        File.WriteAllText(sampleLogPath, "INFO Booting SlayTheSpire2\nSystem.OverflowException: Arithmetic operation resulted in an overflow.\n   at NHealNumVfx.Render()\n");
        string logHash = Catalog.Hash(sampleLogPath);
        await NeonDiagnoseLogFileAsync(sampleLogPath);
        await Idle();
        string diagModalText = AllText(view.ModalBackdropControl);
        Check(view.IsModalOpen && diagModalText.Contains("超大回血飘字溢出"),
            "godot.log 故障特征诊断改为通过原生 Neon 详情弹窗展示命中规则");
        Check(Catalog.Hash(sampleLogPath) == logHash, "读取日志诊断不会改写源日志字节");
        Check(!diagModalText.Contains("令牌") && diagModalText.Contains("只读诊断") && diagModalText.Contains("前往补丁页查看"),
            "只读日志诊断弹窗隐藏写事务令牌并提供跳转补丁页按钮");
        await ShotAtScaleAsync("24-wpf-log-diagnosis-modal-100", 1.0, 1280, 850);
        var closeDiagBtn = Descendants<Button>(view.ModalBackdropControl)
            .Single(b => (b.Content?.ToString() ?? "") == "关闭");
        Click(closeDiagBtn);
        await Task.Delay(260);
        await Idle();

        // --- 15. Explicit scanning progress feedback & anti-silent-swallow guard ---
        modInventory = null;
        report = null;
        await RefreshNeonWorkbenchAsync(preserveViewport: false);
        await Idle();

        string emptyDeskText = AllText(view.DeskContentControl);
        string emptyGateText = AllText(view.LaunchGateControl);
        Check(emptyDeskText.Contains("尚未读取本地 MOD 清单") &&
              emptyDeskText.Contains("立即扫描") &&
              !emptyGateText.Contains("声明依赖已满足"),
            "未读取本地 MOD 清单时提示立即扫描，且顶部不误报「声明依赖已满足」");

        neonTestScanDelayMs = 800;
        view.ClearToasts();
        var scanNowBtn = Descendants<Button>(view.DeskContentControl)
            .Single(b => (b.Content?.ToString() ?? "") == "立即扫描");
        Click(scanNowBtn);
        await Task.Delay(120);
        await Idle();

        string scanningDeskText = AllText(view.DeskContentControl);
        bool hasProgressBar = Descendants<ProgressBar>(view.DeskContentControl).Any();
        await RefreshNeonFullScanAndHealthAsync(includeLifecycle: false, userInitiated: true);
        await Idle();
        string scanningToastText = AllText(view.ToastRackControl);

        Check(view.CurrentSnapshot!.IsScanning &&
              scanningDeskText.Contains("正在扫描本地 MOD 清单…") &&
              scanningDeskText.Contains("正在扫描…") &&
              hasProgressBar,
            "点击「立即扫描」后立刻渲染正在扫描标题、进度条与禁用态「正在扫描…」按钮");
        Check(!view.LaunchButtonControl.IsEnabled && AllText(view.LaunchButtonControl).Contains("扫描中…"),
            "扫描期间右上角主按钮显示禁用态「扫描中…」而非可启动状态");
        Check(scanningToastText.Contains("正在扫描当前目录"),
            "扫描进行中再次点击扫描给出明确 Toast 反馈而非静默无响应");
        await ShotAtScaleAsync("25-wpf-scanning-feedback-100", 1.0, 1280, 850);

        await SettleToggleWorkAsync(alsoPending: () => neonScanning);
        neonTestScanDelayMs = 0;
        await Task.Delay(260);
        await Idle();
        string revealPillText = AllText(view.LoadRevealPillControl);
        Check(view.CurrentSnapshot!.HasInventory &&
              !view.CurrentSnapshot.IsScanning &&
              view.CurrentSnapshot.AllRows.Length > 0,
            "扫描完成后恢复真实 MOD 清单并清除扫描态");
        Check(view.IsLoadRevealVisible &&
              revealPillText.Contains("已加载") &&
              revealPillText.Contains("个模组"),
            "扫描完成后顶部弹出「✓ 已加载 X 个模组」过渡确认胶囊而非生硬跳出");
        await ShotAtScaleAsync("26-wpf-load-reveal-pill-100", 1.0, 1280, 850);

        // --- 16. Window icon, overlay anti-collision & paging reset guards ---
        Check(Icon != null, "主窗口已设置应用图标头像");

        var probeCb = Descendants<CheckBox>(view.DeskContentControl).First();
        probeCb.IsChecked = true;
        probeCb.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, probeCb));
        await Idle();
        Check(view.IsBatchDockOpen && view.LoadRevealPillControl.Margin.Bottom > 50.0 &&
              view.DeskContentControl.Margin.Bottom == 68,
            "批量操作栏浮出时预留 68px，并抬高底部加载确认胶囊");
        view.ClearCheckedMods();
        await Task.Delay(250);
        await Idle();
        Check(view.DeskContentControl.Margin.Bottom == 0, "取消勾选并收起操作栏后恢复 0px");

        view.SelectMod("BaseLib");
        await Idle();
        Check(view.IsInspectorOpen && view.ToastRackControl.Margin.Right > 300.0,
            "右侧分栏详情展开时自动左移 Toast 队列，避免挡住底部操作按钮");
        view.CloseInspector();
        await Task.Delay(200);
        await Idle();
        Check(!view.IsInspectorOpen && view.ToastRackControl.Margin.Right < 40.0,
            "关闭右侧详情面板后 Toast 队列边距恢复正常");

        view.ChangeNeonModPage(2);
        await Idle();
        var issuePill = Descendants<Button>(view)
            .First(b => (AutomationProperties.GetName(b) ?? "").StartsWith("需处理", StringComparison.Ordinal));
        Click(issuePill);
        await Idle();
        Check(view.NeonCurrentModPage == 1,
            "从第 2 页切换筛选条件时列表页码自动重置回第 1 页");

        var allPillReset = Descendants<Button>(view)
            .First(b => (AutomationProperties.GetName(b) ?? "").StartsWith("全部", StringComparison.Ordinal));
        Click(allPillReset);
        await Task.Delay(250);
        await Idle();

        // --- 17. Workbench polish: rounded card, controlled shadows, fast <300ms toggle & narrow inspector non-occlusion ---
        Check(view.WorkbenchMainCardControl.CornerRadius == new CornerRadius(10) &&
              view.WorkbenchMainCardControl.Clip != null &&
              view.WorkbenchMainShadowControl.Effect is System.Windows.Media.Effects.DropShadowEffect mainFx &&
              mainFx.Opacity <= 0.14 &&
              view.LaunchGateShadowControl.Effect == null &&
              view.ModeSegThumbControl.Effect == null,
            "工作台面板保持上下四角 10px 圆角裁剪与单层浅柔影，模式滑块与提示条不各自加投影");

        // Fast (<300ms) single MOD row toggle OFF -> ON directly via row ToggleButton (leaf MOD Ray on page 1)
        var fastToggleBtn = view.TryGetModRowToggleButton("Ray");
        var fastRowBorder = Descendants<Border>(view.DeskContentControl)
            .First(b => string.Equals(b.Tag as string, "Ray", StringComparison.OrdinalIgnoreCase));
        double fastRowHeightBefore = fastRowBorder.ActualHeight;
        Check(fastToggleBtn != null, "列表行可获取独立叶节点 Ray 启停滑块");
        bool slowBadgeEverShown = false;
        using (var fast = new FastFixtureDisable(this, "Ray"))
        {
            Click(fastToggleBtn!);
            await WaitForToggleAsync("Ray", () =>
                slowBadgeEverShown |= view.TryGetModRowSlowBadge("Ray")?.Visibility == Visibility.Visible);
        }
        await Idle();
        Check(!slowBadgeEverShown, "受控快速停用不显示慢操作徽章");
        Check(!ModManager.Scan(selectedInstallRoot!).Mods.Single(m => m.Id == "Ray").Enabled, "快速停用后磁盘状态正确");
        Check(Math.Abs(fastRowBorder.ActualHeight - fastRowHeightBefore) < 0.8, "快速停用不改变行高");
        Check(ReferenceEquals(view.TryGetModRowToggleButton("Ray"), fastToggleBtn), "快速停用保留同一开关");

        Click(fastToggleBtn!);
        await WaitForToggleAsync("Ray");
        await Idle();
        Check(ModManager.Scan(selectedInstallRoot!).Mods.Single(m => m.Id == "Ray").Enabled,
            "快速恢复启用 Ray 后状态与磁盘一致");
        Check(AllText(view.ToastRackControl).Contains("已恢复启用 莱伊") && !AllText(view.ToastRackControl).Contains("已停用 莱伊"),
            "快速停用再恢复同一 MOD 时仅显示最新结果");

        // Narrow-window (1040x760) overlay inspector: floating shadow active & footer action buttons visible/unoccluded
        double savedWinW = Width, savedWinH = Height;
        try
        {
            Width = 1040;
            Height = 760;
            await Idle();
            view.SelectMod("Ray");
            await Task.Delay(220);
            await Idle();

            var inspectorFoot = view.InspectorFootControl;
            var footButtons = Descendants<Button>(inspectorFoot).Where(b => b.IsVisible && b.ActualHeight >= 22 && b.ActualWidth >= 48).ToArray();
            var toastBounds = view.ToastRackControl.TransformToAncestor(view).TransformBounds(
                new Rect(0, 0, view.ToastRackControl.ActualWidth, view.ToastRackControl.ActualHeight));
            var footBounds = inspectorFoot.TransformToAncestor(view).TransformBounds(
                new Rect(0, 0, inspectorFoot.ActualWidth, inspectorFoot.ActualHeight));
            var inspectorBounds = view.InspectorPaneControl.TransformToAncestor(view).TransformBounds(
                new Rect(0, 0, view.InspectorPaneControl.ActualWidth, view.InspectorPaneControl.ActualHeight));
            bool footInsideInspector = footBounds.Left >= inspectorBounds.Left - 1.0 &&
                                       footBounds.Right <= inspectorBounds.Right + 1.0 &&
                                       footBounds.Bottom <= inspectorBounds.Bottom + 1.0 &&
                                       footBounds.Bottom <= view.ActualHeight + 1.0;
            bool toastClearOfFoot = view.ToastRackControl.Children.Count == 0 || !toastBounds.IntersectsWith(footBounds);
            Check(view.IsInspectorOpen &&
                  view.InspectorOverlayShadowControl.Visibility == Visibility.Visible &&
                  view.InspectorOverlayShadowControl.Effect is System.Windows.Media.Effects.DropShadowEffect &&
                  footButtons.Length >= 1 &&
                  footInsideInspector &&
                  toastClearOfFoot,
                "窄窗浮层详情保留真实浮动柔影，且底部操作按钮完整可见、不被窗口或 Toast 遮挡");
            await ShotAtScaleAsync("27-wpf-narrow-inspector-100", 1.0, 1040, 760);

            view.CloseInspector();
            for (int i = 0; i < 40 && view.IsInspectorClosing; i++)
                await Task.Delay(25);
            await Idle();
            Check(!view.IsInspectorOpen && !view.IsInspectorClosing && view.InspectorOverlayShadowControl.Visibility == Visibility.Collapsed,
                "窄窗关闭详情后浮层柔影同步收起");
        }
        finally
        {
            Width = savedWinW;
            Height = savedWinH;
            await Idle();
        }

        string preferences = Path.Combine(NeonDataRoot, "工作台偏好.json");
        var selector = Descendants<ComboBox>(view).Single(c => AutomationProperties.GetName(c) == "每页显示上限");
        Check(view.ModPageSizeLimit == 100 && Equals(selector.SelectedItem, "100/页") &&
              view.AllowedModPageSizeLimits.SequenceEqual(new[] { 50, 100, 200, 300 }) &&
              !File.Exists(preferences), "冷启动默认 100，单页也显示四档选择且不创建工作台偏好文件");

        void CheckReload(int expected)
        {
            byte[] before = File.ReadAllBytes(preferences);
            var restarted = CreateNeonWorkbenchView();
            try
            {
                Check(restarted.ModPageSizeLimit == expected &&
                      before.SequenceEqual(File.ReadAllBytes(preferences)),
                    $"启动工厂重新装配工作台视图并恢复每页上限 {expected}，启动读取没有回写");
            }
            finally { restarted.ReleaseWorkbenchResources(); }
        }

        view.SetModPageSizeLimit(50);
        var stored = JsonNode.Parse(File.ReadAllText(preferences))!;
        Check(stored["schemaVersion"]?.GetValue<int>() == 1 && stored["modPageSizeLimit"]?.GetValue<int>() == 50 &&
              Equals(selector.SelectedItem, "50/页"), "View 接口与下拉同步，并将 50 写入独立偏好文件");
        CheckReload(50);
        stored["futureOption"] = new JsonObject { ["density"] = "compact" };
        File.WriteAllText(preferences, stored.ToJsonString());
        selector.SelectedItem = "200/页";
        stored = JsonNode.Parse(File.ReadAllText(preferences))!;
        Check(view.ModPageSizeLimit == 200 && stored["modPageSizeLimit"]?.GetValue<int>() == 200 &&
              stored["futureOption"]?["density"]?.GetValue<string>() == "compact",
            "下拉变更到 200 即时保存，未知偏好字段原样保留");
        CheckReload(200);
        view.SetModPageSizeLimit(999, notifyHost: false);
        Check(view.ModPageSizeLimit == 100 && Equals(selector.SelectedItem, "100/页") &&
              NeonWorkbenchPreferencesStore.LoadModPageSizeLimit(NeonDataRoot) == 200 &&
              !Directory.EnumerateFiles(NeonDataRoot, "*.tmp").Any(),
            "非法 View 上限回退 100，禁用通知时保持磁盘上的 200，原子写后无临时文件");

        string invalidRoot = Path.Combine(parent, "invalid-workbench-preferences");
        Directory.CreateDirectory(invalidRoot);
        foreach (string json in new[] { "{broken", "{}", """{"modPageSizeLimit":0}""",
                     """{"modPageSizeLimit":-1}""", """{"modPageSizeLimit":999}""",
                     """{"modPageSizeLimit":"50"}""" })
        {
            File.WriteAllText(Path.Combine(invalidRoot, "工作台偏好.json"), json);
            Check(NeonWorkbenchPreferencesStore.LoadModPageSizeLimit(invalidRoot) == 100,
                $"损坏或无效分页偏好安全回退 100（{json}）");
        }

        CloseModWatch();
    }
}
