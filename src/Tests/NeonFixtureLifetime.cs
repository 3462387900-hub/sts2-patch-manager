using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace SpirePatch;

public partial class MainWindow
{
    Func<Task>? neonTestBeforeToggleApply;
    TaskCompletionSource? releaseOnCaptureFailure;
    bool closingFailedNeonCapture;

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

    internal async Task DrainFailedNeonFixtureAsync()
    {
        if (!IsolatedNeonCapture) return;
        var elapsed = Stopwatch.StartNew();
        string journal = Path.Combine(neonFixtureDataRoot!, "capture-exit.txt");
        void Record(string stage) => File.AppendAllText(journal,
            $"{stage} elapsedMs={elapsed.ElapsedMilliseconds} root={selectedInstallRoot} writing={transactionWriting} " +
            $"busy={busy} preview={neonPreviewPreparationCancellation != null} zip={localZipOperationCancellation != null}{Environment.NewLine}");
        closingFailedNeonCapture = true;
        Record("draining");
        releaseOnCaptureFailure?.TrySetResult();
        neonPreviewPreparationCancellation?.Cancel();
        localZipOperationCancellation?.Cancel();
        while (busy || transactionWriting || neonPreviewPreparationCancellation != null || localZipOperationCancellation != null)
        {
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(15))
            {
                Record("fixture retained for recovery");
                if (IsolatedNeonCapture) Environment.Exit(1);
                return;
            }
            await Task.Delay(25);
        }
        Record("drained");
    }
}
