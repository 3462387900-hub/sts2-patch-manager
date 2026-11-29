using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows.Controls;

namespace SpirePatch;

public partial class MainWindow
{
    // The latency case times UI feedback with a one-shot fixture backend. Real Preview/Apply
    // are exercised separately by the held write, restore, and tampered-slot scenarios.
    // Only the synthetic leaf selected by the fixture can be moved by this backend.
    sealed class FastFixtureDisable : IModToggleWorkflowBackend, IDisposable
    {
        readonly MainWindow window;
        readonly ModTogglePlan plan;
        readonly string parkedSlot, slot, payload;
        readonly ModInventory after;
        readonly ModToggleWorkflowService? previousWorkflow;
        readonly Func<string, ModInventory>? previousScan;

        internal FastFixtureDisable(MainWindow window, string id)
        {
            if (!window.IsolatedNeonCapture) throw new InvalidOperationException("Expected isolated game fixture.");
            this.window = window;
            string root = window.neonFixtureRoot!;
            var before = window.modInventory!;
            var mod = before.Mods.Single(x => x.Id == id && x.Enabled);
            plan = ModManager.Preview(root, mod.Folder, false);
            string key = Guid.NewGuid().ToString("N");
            parkedSlot = Path.Combine(window.neonFixtureDataRoot!, key);
            slot = Path.Combine(root, ModManager.StorageName, key);
            payload = Path.Combine(parkedSlot, "内容");
            Directory.CreateDirectory(parkedSlot);
            string relative = Path.GetRelativePath(root, mod.Folder);
            var record = new DisabledModRecord(id, relative, ModManager.FileSnapshot(mod.Folder), "disabled");
            File.WriteAllText(Path.Combine(parkedSlot, "记录.json"), JsonSerializer.Serialize(record));
            string finalFolder = Path.Combine(slot, "内容");
            var disabled = mod with { Enabled = false, Folder = finalFolder, Storage = slot, Original = relative,
                Manifest = Path.Combine(finalFolder, Path.GetFileName(mod.Manifest)) };
            after = new(before.Mods.Select(m => m == mod ? disabled : m).ToList(), before.Issues);
            previousWorkflow = window.modToggleWorkflow;
            previousScan = window.neonTestScanOverride;
            window.modToggleWorkflow = new ModToggleWorkflowService(this);
            window.neonTestScanOverride = path => path == root && Directory.Exists(finalFolder)
                ? after : throw new InvalidOperationException("Unexpected fixture scan.");
        }

        public string? BlockReason(string root, ManagedMod mod, ModInventory inventory) =>
            ModManager.BlockReason(root, mod, inventory);

        public ModTogglePlan Preview(string root, string folder, bool enable) =>
            !enable && root == plan.Root && folder == plan.Folder ? plan :
            throw new InvalidOperationException("Unexpected fixture preview.");

        public void Apply(ModTogglePlan requested)
        {
            if (requested != plan || !File.Exists(Path.Combine(plan.Root, ".spirepatch-fixture")))
                throw new InvalidOperationException("Unexpected fixture write.");
            Directory.Move(plan.Folder, payload);
            try { Directory.Move(parkedSlot, slot); }
            catch { Directory.Move(payload, plan.Folder); throw; }
        }

        public void Dispose()
        {
            window.modToggleWorkflow = previousWorkflow;
            window.neonTestScanOverride = previousScan;
        }
    }

    // The fixture creates or tampers with files outside the UI. Let their native quiet
    // callback finish before using this same directory to time an independent click.
    async Task AwaitFixtureWriteAndWatchAsync(string root, Func<Task> write)
    {
        if (selectedInstallRoot != root || modFileWatcher.CurrentRoot != root ||
            !File.Exists(Path.Combine(root, ".spirepatch-fixture")))
            throw new InvalidOperationException("Expected selected, monitored game fixture.");
        var session = NeonCaptureScanStamp(root);
        int quietVersion = -1;
        void Quiet(object? sender, ModFileWatchQuietEventArgs e)
        {
            if (e.Root == root && modFileWatcher.IsSession(e.Session))
                Volatile.Write(ref quietVersion, e.Version);
        }
        modFileWatcher.QuietPeriodElapsed += Quiet;
        try
        {
            await write();
            var timer = Stopwatch.StartNew();
            while (true)
            {
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                int version = modFileWatcher.ChangeVersion;
                if (version > session.Generation && Volatile.Read(ref quietVersion) == version &&
                    SameNeonSession(session) && (!UiThemes.IsNeon || modInventoryCleanVersion == version) &&
                    !modInventoryDirty &&
                    !busy && !transactionWriting && !modInventoryRefreshRunning && !neonRescanPending && activeNeonRequest == null)
                    return;
                if (timer.Elapsed > TimeSpan.FromSeconds(20))
                    throw new TimeoutException($"Fixture write root={root} generation={session.Generation}->{version} " +
                        $"quiet={quietVersion} clean={modInventoryCleanVersion} dirty={modInventoryDirty} " +
                        $"active={activeNeonRequest?.Work} pending={pendingNeonRequest?.Work} busy={busy}: {modStatus}");
                await Task.Delay(15);
            }
        }
        finally { modFileWatcher.QuietPeriodElapsed -= Quiet; }
    }

    string ToggleWaitState(string id) => $"root={selectedInstallRoot} mod={id} writing={transactionWriting} " +
        $"busy={busy} refreshing={modInventoryRefreshRunning} inFlight={neonWorkbenchView?.IsModToggleInFlight(id)} " +
        $"sortHold={neonWorkbenchView?.IsVisualSortHoldActive} phase={neonWorkbenchView?.GetInlineToggleStatus(id)?.Phase}";

    bool ToggleSettled(string id) => !busy && !transactionWriting && !modInventoryRefreshRunning &&
        neonWorkbenchView is { } view && !view.IsModToggleInFlight(id) && !view.IsVisualSortHoldActive &&
        (view.TryGetModRowToggleKnob(id) is not { } knob || !NeonMotion.IsJellyFlipping(knob));

    async Task WaitForToggleAsync(string id, Action? observe = null)
    {
        var elapsed = Stopwatch.StartNew();
        do
        {
            observe?.Invoke();
            if (ToggleSettled(id)) return;
            if (elapsed.Elapsed.TotalSeconds > 20) throw new TimeoutException(ToggleWaitState(id));
            await Task.Delay(12);
        } while (true);
    }
}
