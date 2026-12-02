using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SpirePatch;

public partial class MainWindow
{
    Func<Task>? neonTestBeforeToggleApply;
    TaskCompletionSource? releaseOnCaptureFailure;
    internal bool NeonOffscreenCheck { get; init; }

    internal async Task RunNeonCaptureExitProbeAsync(string parent, bool holdFixture, bool normalExit)
    {
        await SetupNeonIsolatedFixtureAsync(Path.GetFullPath(parent));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        neonTestBeforeToggleApply = () => gate.Task;
        var button = neonWorkbenchView!.TryGetModRowToggleButton("Ray")
            ?? throw new InvalidOperationException("Exit probe could not locate the fixture row.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        if (!transactionWriting || !neonWorkbenchView.IsModToggleInFlight("Ray"))
            throw new InvalidOperationException("Exit probe did not enter the write transaction.");
        if (!holdFixture) releaseOnCaptureFailure = gate;
        if (normalExit)
        {
            File.WriteAllText(Path.Combine(neonFixtureDataRoot!, "exit-probe-entered.txt"),
                $"normal exit requested while writing={transactionWriting} busy={busy}");
            return;
        }
        throw new InvalidOperationException("Injected Neon fixture failure during Ray write.");
    }

    bool IsolatedNeonCapture => !rememberEnvironment && neonFixtureRoot != null &&
        string.Equals(neonFixtureRoot, selectedInstallRoot, StringComparison.OrdinalIgnoreCase) &&
        File.Exists(Path.Combine(neonFixtureRoot, ".spirepatch-fixture"));

    internal async Task<bool> DrainNeonFixtureBeforeShutdownAsync()
    {
        neonWindowClosing = true;
        pendingNeonRequest = null;
        StopNeonGameMonitor();
        StopLegacyControls();
        CloseModWatch();

        var elapsed = Stopwatch.StartNew();
        void Record(string stage) => RecordNeonCaptureExit(
            $"{stage} elapsedMs={elapsed.ElapsedMilliseconds} root={selectedInstallRoot} writing={transactionWriting} " +
            $"busy={busy} preview={neonPreviewPreparationCancellation != null} zip={localZipOperationCancellation != null}");
        Record("draining");
        releaseOnCaptureFailure?.TrySetResult();
        neonPreviewPreparationCancellation?.Cancel();
        localZipOperationCancellation?.Cancel();
        while (busy || transactionWriting || activeNeonRequest != null || modInventoryRefreshRunning ||
            neonPreviewPreparationCancellation != null || localZipOperationCancellation != null)
        {
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(15))
            {
                Record("fixture retained for recovery");
                return false;
            }
            await Task.Delay(25);
        }
        Record("drained");
        return true;
    }

    void RecordNeonCaptureExit(string message)
    {
        string journal = Path.Combine(neonFixtureDataRoot ?? AppContext.BaseDirectory, "capture-exit.txt");
        try { File.AppendAllText(journal, message + Environment.NewLine); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceError($"Cannot record Neon capture exit at {journal}: {message} ({error.Message})");
        }
    }
}
