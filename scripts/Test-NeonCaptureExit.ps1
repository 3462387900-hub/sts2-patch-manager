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
    [IO.Directory]::CreateDirectory($case) | Out-Null
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    foreach ($arg in $binary, '--capture-neon-exit-probe', $fixture) { $start.ArgumentList.Add($arg) }
    if ($mode -eq 'hold') { $start.ArgumentList.Add('--hold-fixture') }
    $original = Join-Path (Split-Path -Parent $binary) 'startup-error.txt'
    $oldTime = if (Test-Path $original) { (Get-Item $original).LastWriteTimeUtc.Ticks }
    $proc = [Diagnostics.Process]::Start($start)
    try {
        if (!$proc.WaitForExit(90000)) {
            $proc.Kill()
            throw "$mode did not exit within the watchdog"
        }
        if ($proc.ExitCode -ne 1) { throw "$mode exit=$($proc.ExitCode)" }
    } finally { $proc.Dispose() }
    if ((Get-Item $original).LastWriteTimeUtc.Ticks -eq $oldTime) { throw "$mode stale startup-error.txt" }
    Copy-Item -LiteralPath $original -Destination (Join-Path $case 'first-error.txt')
    if (!(Select-String -LiteralPath $original -Pattern 'Injected Neon fixture failure during Ray write' -Quiet)) {
        throw "$mode did not preserve the injected first error"
    }
    $journal = @(Get-ChildItem $fixture -Filter capture-exit.txt -File -Recurse)
    $marker = @(Get-ChildItem $fixture -Filter .spirepatch-fixture -File -Recurse)
    if ($journal.Count -ne 1 -or $marker.Count -ne 1) { throw "$mode missing fixture evidence" }
    $lines = @(Get-Content -LiteralPath $journal[0].FullName)
    if ($lines.Count -ne 2 -or $lines[0] -notmatch '^draining .*writing=True') { throw "$mode missing active write" }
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
