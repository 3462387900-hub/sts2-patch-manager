# Run with Windows PowerShell 5.1 or PowerShell 7 against an isolated Release build.
param(
    [Parameter(Mandatory)][string]$Dll,
    [Parameter(Mandatory)][string]$EvidenceRoot
)
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$ErrorActionPreference = 'Stop'
$binary = (Resolve-Path -LiteralPath $Dll).Path
$appHost = [IO.Path]::ChangeExtension($binary, '.exe')
$original = Join-Path (Split-Path -Parent $binary) 'startup-error.txt'
if (Test-Path -LiteralPath $original) { throw "Use a clean isolated build without startup-error.txt: $binary" }
$root = [IO.Path]::GetFullPath($EvidenceRoot)
if (Test-Path -LiteralPath $root) { throw "Use a new evidence directory: $root" }
[IO.Directory]::CreateDirectory($root) | Out-Null
foreach ($mode in 'normal', 'drain', 'hold') {
    $case = Join-Path $root $mode
    $fixture = Join-Path $case fixture
    $temp = Join-Path $case 'temp'
    [IO.Directory]::CreateDirectory($temp) | Out-Null
    # Resolved Windows paths cannot contain quotes. Both arguments are file
    # paths ending in a file/directory name (no trailing backslash).
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.WorkingDirectory = $case
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.Arguments = '--capture-neon-exit-probe "' + $fixture + '"'
    if (Test-Path -LiteralPath $appHost -PathType Leaf) {
        $start.FileName = $appHost
    } else {
        $start.FileName = 'dotnet'
        $start.Arguments = ('"' + $binary + '" ' + $start.Arguments)
    }
    foreach ($name in 'TEMP', 'TMP', 'TMPDIR') { $start.EnvironmentVariables[$name] = $temp }
    foreach ($name in 'DOTNET_STARTUP_HOOKS', 'SPIRE_REVIEW_ROOT', 'CORECLR_ENABLE_PROFILING', 'COR_ENABLE_PROFILING') {
        $start.EnvironmentVariables.Remove($name)
    }
    if ($mode -eq 'normal') { $start.Arguments += ' --normal-exit' }
    if ($mode -eq 'hold') { $start.Arguments += ' --hold-fixture' }
    $oldTime = if (Test-Path -LiteralPath $original) { (Get-Item -LiteralPath $original).LastWriteTimeUtc.Ticks }
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    $proc = [Diagnostics.Process]::Start($start)
    try {
        if (!$proc.WaitForExit(90000)) {
            "$mode did not exit within the 90s watchdog; PID=$($proc.Id)" | Set-Content -LiteralPath (Join-Path $case 'timeout.txt')
            $proc.Kill()
            $proc.WaitForExit()
            throw "$mode did not exit within the watchdog"
        }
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
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $case 'run.json') -Encoding UTF8
    if ($residual -ne 0) { throw "$mode left $residual SpirePatch processes" }
    $expectedExitCode = if ($mode -eq 'normal') { 0 } else { 1 }
    if ($exitCode -ne $expectedExitCode) { throw "$mode exit=$exitCode, expected=$expectedExitCode" }
    if ($mode -eq 'normal') {
        if (Test-Path -LiteralPath $original) { throw 'Normal exit unexpectedly wrote startup-error.txt' }
        $entered = @(Get-ChildItem -LiteralPath $fixture -Filter exit-probe-entered.txt -File -Recurse)
        if ($entered.Count -ne 1 -or !(Select-String -LiteralPath $entered[0].FullName -Pattern 'writing=True' -Quiet)) {
            throw 'Normal exit did not start during a write'
        }
        Copy-Item -LiteralPath $entered[0].FullName -Destination (Join-Path $case 'exit-probe-entered.txt')
    } else {
        if (!(Test-Path -LiteralPath $original) -or (Get-Item -LiteralPath $original).LastWriteTimeUtc.Ticks -eq $oldTime) {
            throw "$mode missing fresh startup-error.txt"
        }
        Copy-Item -LiteralPath $original -Destination (Join-Path $case 'first-error.txt')
        if (!(Select-String -LiteralPath $original -Pattern 'Injected Neon fixture failure during Ray write' -Quiet)) {
            throw "$mode did not preserve the injected first error"
        }
    }
    $journal = @(Get-ChildItem -LiteralPath $fixture -Filter capture-exit.txt -File -Recurse)
    $marker = @(Get-ChildItem -LiteralPath $fixture -Filter .spirepatch-fixture -File -Recurse)
    if ($journal.Count -ne 1 -or $marker.Count -ne 1) { throw "$mode missing fixture evidence" }
    $lines = @(Get-Content -LiteralPath $journal[0].FullName)
    $expectedLines = if ($mode -eq 'hold') { 3 } else { 2 }
    if ($lines.Count -ne $expectedLines -or $lines[0] -notmatch '^draining .*writing=True') { throw "$mode missing active write" }
    if ($mode -eq 'hold' -and $lines[2] -notmatch '^closing with transactionWriting=True') {
        throw 'Missing nonmodal Closing diagnostic for the retained transaction'
    }
    Copy-Item -LiteralPath $journal[0].FullName -Destination (Join-Path $case 'capture-exit.txt')
    $active = Test-Path -LiteralPath (Join-Path $marker[0].DirectoryName 'mods/Ray/Ray.json')
    if ($mode -ne 'hold') {
        if ($lines[1] -notmatch '^drained .*writing=False' -or $active) { throw 'Write did not finish' }
        $vault = Join-Path $marker[0].DirectoryName '已停用模组_尖塔修补站'
        if (!(Test-Path -LiteralPath $vault -PathType Container)) { throw 'Missing disabled fixture directory' }
        $receipts = @(Get-ChildItem -LiteralPath $vault -Filter '记录.json' -File -Recurse | Where-Object {
            $record = Get-Content -LiteralPath $_.FullName -Raw -Encoding utf8 | ConvertFrom-Json
            $record.ModId -eq 'Ray' -and $record.Status -eq 'disabled' -and
                (Test-Path -LiteralPath (Join-Path $_.DirectoryName '内容/Ray.json'))
        })
        if ($receipts.Count -ne 1) { throw 'Missing committed fixture payload or receipt' }
    } elseif ($lines[1] -notmatch '^fixture retained for recovery .*writing=True' -or !$active) {
        throw 'Timed out fixture did not retain its pending payload'
    }
    $proof = switch ($mode) {
        normal { 'drained a live write, committed the Ray receipt and left startup-error.txt absent' }
        drain  { 'preserved the injected exception and committed the Ray receipt' }
        hold   { 'preserved the injected exception and left the pending fixture for recovery' }
    }
    "PASS $mode $proof (exit=$exitCode, residual=$residual)" | Tee-Object -FilePath (Join-Path $case 'result.txt')
}
# The two deliberate failures are retained as first-error.txt in the evidence.
Remove-Item -LiteralPath $original
