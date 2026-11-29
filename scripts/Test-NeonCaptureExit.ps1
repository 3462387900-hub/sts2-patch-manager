# Run with PowerShell 7 against the isolated Release build.
param(
    [Parameter(Mandatory)][string]$Dll,
    [Parameter(Mandatory)][string]$EvidenceRoot
)
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Dll).Path
$root = [IO.Path]::GetFullPath($EvidenceRoot)
if (Test-Path -LiteralPath $root) { throw "Use a new evidence directory: $root" }
[IO.Directory]::CreateDirectory($root) | Out-Null
foreach ($mode in 'drain', 'hold') {
    $case = Join-Path $root $mode
    $fixture = Join-Path $case fixture
    $temp = Join-Path $case 'temp'
    [IO.Directory]::CreateDirectory($temp) | Out-Null
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.WorkingDirectory = $case
    foreach ($name in 'TEMP', 'TMP', 'TMPDIR') { $start.Environment[$name] = $temp }
    foreach ($name in 'DOTNET_STARTUP_HOOKS', 'SPIRE_REVIEW_ROOT', 'CORECLR_ENABLE_PROFILING', 'COR_ENABLE_PROFILING') {
        [void]$start.Environment.Remove($name)
    }
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    foreach ($arg in $binary, '--capture-neon-exit-probe', $fixture) { $start.ArgumentList.Add($arg) }
    if ($mode -eq 'hold') { $start.ArgumentList.Add('--hold-fixture') }
    $original = Join-Path (Split-Path -Parent $binary) 'startup-error.txt'
    $oldTime = if (Test-Path $original) { (Get-Item $original).LastWriteTimeUtc.Ticks }
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    $proc = [Diagnostics.Process]::Start($start)
    try {
        if (!$proc.WaitForExit(90000)) {
            "$mode did not exit within the 90s watchdog; PID=$($proc.Id)" | Set-Content -LiteralPath (Join-Path $case 'timeout.txt')
            $proc.Kill()
            $proc.WaitForExit()
            throw "$mode did not exit within the watchdog"
        }
        if ($proc.ExitCode -ne 1) { throw "$mode exit=$($proc.ExitCode)" }
    } finally {
        $exitCode = if ($proc.HasExited) { $proc.ExitCode }
        $proc.Dispose()
    }
    $residual = @(Get-Process -Name SpirePatch -ErrorAction SilentlyContinue).Count
    @{
        mode = $mode
        exitCode = $exitCode
        seconds = [Math]::Round($elapsed.Elapsed.TotalSeconds, 3)
        residualSpirePatch = $residual
        testTemp = $temp
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $case 'run.json')
    if ($residual -ne 0) { throw "$mode left $residual SpirePatch processes" }
    if ((Get-Item $original).LastWriteTimeUtc.Ticks -eq $oldTime) { throw "$mode stale startup-error.txt" }
    Copy-Item -LiteralPath $original -Destination (Join-Path $case 'first-error.txt')
    if (!(Select-String -LiteralPath $original -Pattern 'Injected Neon fixture failure during Ray write' -Quiet)) {
        throw "$mode did not preserve the injected first error"
    }
    $journal = @(Get-ChildItem $fixture -Filter capture-exit.txt -File -Recurse)
    $marker = @(Get-ChildItem $fixture -Filter .spirepatch-fixture -File -Recurse)
    if ($journal.Count -ne 1 -or $marker.Count -ne 1) { throw "$mode missing fixture evidence" }
    $lines = @(Get-Content -LiteralPath $journal[0].FullName)
    $expectedLines = if ($mode -eq 'hold') { 3 } else { 2 }
    if ($lines.Count -ne $expectedLines -or $lines[0] -notmatch '^draining .*writing=True') { throw "$mode missing active write" }
    if ($mode -eq 'hold' -and $lines[2] -notmatch '^closing with transactionWriting=True') {
        throw 'Missing nonmodal Closing diagnostic for the retained transaction'
    }
    Copy-Item -LiteralPath $journal[0].FullName -Destination (Join-Path $case 'capture-exit.txt')
    $active = Test-Path -LiteralPath (Join-Path $marker[0].DirectoryName 'mods/Ray/Ray.json')
    if ($mode -eq 'drain') {
        if ($lines[1] -notmatch '^drained .*writing=False' -or $active) { throw 'Write did not finish' }
        $vault = Join-Path $marker[0].DirectoryName '已停用模组_尖塔修补站'
        $receipts = @(Get-ChildItem $vault -Filter '记录.json' -Recurse | Where-Object {
            $record = Get-Content $_.FullName -Raw -Encoding utf8 | ConvertFrom-Json
            $record.ModId -eq 'Ray' -and $record.Status -eq 'disabled' -and
                (Test-Path -LiteralPath (Join-Path $_.DirectoryName '内容/Ray.json'))
        })
        if ($receipts.Count -ne 1) { throw 'Missing committed fixture payload or receipt' }
    } elseif ($lines[1] -notmatch '^fixture retained for recovery .*writing=True' -or !$active) {
        throw 'Timed out fixture did not retain its pending payload'
    }
    "PASS $mode retained injected exception, fixture receipt and nonzero exit" | Tee-Object -FilePath (Join-Path $case result.txt)
}
