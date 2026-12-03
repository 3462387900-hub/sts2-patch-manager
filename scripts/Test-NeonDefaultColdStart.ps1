# Run on an interactive Windows desktop with Windows PowerShell 5.1.
param(
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$Rollback,
    [Parameter(Mandatory)][string]$EvidenceRoot
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$root = [IO.Path]::GetFullPath($EvidenceRoot)
if (Test-Path -LiteralPath $root) { throw "Choose a fresh evidence directory: $root" }
foreach ($source in $Candidate, $Rollback) {
    if (!(Test-Path -LiteralPath (Join-Path $source 'SpirePatch.exe')) -or
        (Test-Path -LiteralPath (Join-Path $source '数据')) -or
        (Test-Path -LiteralPath (Join-Path $source 'startup-error.txt'))) { throw "Expected clean publish directory: $source" }
}
function Get-ThemeHash($file) {
    if (Test-Path -LiteralPath $file) { return (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash }
    return $null
}
function Find-Control($window, $name) {
    $condition = [Windows.Automation.PropertyCondition]::new([Windows.Automation.AutomationElement]::NameProperty, $name)
    $window.FindFirst([Windows.Automation.TreeScope]::Descendants, $condition)
}
function Wait-Control($window, $name) {
    $timer = [Diagnostics.Stopwatch]::StartNew()
    do {
        $control = Find-Control $window $name
        if ($control) { return $control }
        Start-Sleep -Milliseconds 150
    } while ($timer.Elapsed.TotalSeconds -lt 20)
    throw "Missing UIA control: $name"
}
function Find-SpirePatchWindow($processId) {
    $condition = [Windows.Automation.PropertyCondition]::new(
        [Windows.Automation.AutomationElement]::ProcessIdProperty, $processId)
    $windows = [Windows.Automation.AutomationElement]::RootElement.FindAll(
        [Windows.Automation.TreeScope]::Children, $condition)
    foreach ($window in $windows) {
        try {
            if ($window.Current.Name -like '*尖塔修补站*' -and $window.Current.ProcessId -eq $processId) {
                return $window
            }
        } catch [Windows.Automation.ElementNotAvailableException] {
            # A transient desktop window can disappear during enumeration.
        }
    }
}
function Test-Launch($bin, $case, $phase, $expected, $file) {
    $before = Get-ThemeHash $file
    $info = [Diagnostics.ProcessStartInfo]::new()
    $info.FileName = Join-Path $bin 'SpirePatch.exe'
    $info.WorkingDirectory = $bin
    $info.UseShellExecute = $false
    $p = [Diagnostics.Process]::Start($info) # Arguments is the empty string.
    $win = $null
    try {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        while (!$p.HasExited -and $clock.Elapsed.TotalSeconds -lt 30) {
            $win = Find-SpirePatchWindow $p.Id
            if ($win) { break }
            Start-Sleep -Milliseconds 100
        }
        if (!$win) { throw "Window failed to open: $phase/$case" }
        $shown = Get-ThemeHash $file
        $title = $win.Current.Name
        $backWidth = $null
        $launchWidth = $null
        $detail = $null
        $drawer = $null
        if ($expected -eq 'neon') {
            $gear = Wait-Control $win '环境与设置'
            $marker = $gear.Current.Name
            if ($title -notlike '*SpirePatch*' -or (Find-Control $win '经典 Beta') -or (Find-Control $win '新版 Beta')) {
                throw "Unexpected Neon screen: $phase/$case"
            }
            if ($phase -eq 'candidate') {
                $gear.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
                $drawer = (Wait-Control $win '选择 godot.log 诊断').Current.Name
                if ((Find-Control $win '经典 Beta') -or (Find-Control $win '新版 Beta') -or (Find-Control $win '界面风格')) {
                    throw "Retired theme control in settings drawer: $case"
                }
            }
        } else {
            $classic = Wait-Control $win '经典 Beta'
            $workspace = Wait-Control $win '新版 Beta'
            $marker = $classic.Current.Name + ' / ' + $workspace.Current.Name
            $backWidth = (Wait-Control $win '← 上一步').Current.BoundingRectangle.Width
            $launchWidth = (Wait-Control $win '▶ 启动游戏').Current.BoundingRectangle.Width
            # Capture the overview before navigation. Verify the selected legacy layout
            # using a read-only navigation action, without pressing either theme switch.
            $nav = Wait-Control $win '▦    模组管理'
            $nav.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
            $label = if ($expected -eq 'classic') { '刷新模组' } else { '↻  刷新' }
            $detail = (Wait-Control $win $label).Current.Name
        }

        $win.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close()
        if (!$p.WaitForExit(30000)) { throw "Window failed to close: $phase/$case" }
        $after = Get-ThemeHash $file
        $errorFile = Test-Path -LiteralPath (Join-Path $bin 'startup-error.txt')
        $residual = @(Get-Process -Id $p.Id -ErrorAction SilentlyContinue).Count
        if ($p.ExitCode -ne 0 -or $errorFile -or $residual -or $before -cne $shown -or $before -cne $after) {
            throw "Exit or preference check failed: $phase/$case"
        }
        [pscustomobject]@{phase=$phase; scenario=$case; screen=$expected; pid=$p.Id; arguments=$info.Arguments
            window=$title; marker=$marker; backWidth=$backWidth; launchWidth=$launchWidth; modPage=$detail; drawer=$drawer
            beforeExists=($null -ne $before); before=$before; shown=$shown; after=$after; afterExists=($null -ne $after)
            exit=$p.ExitCode; residual=$residual; startupError=$errorFile}
    } finally {
        if (!$p.HasExited) {
            try {
                if (!$win) { $win = Find-SpirePatchWindow $p.Id }
                if ($win) { $win.GetCurrentPattern([Windows.Automation.WindowPattern]::Pattern).Close() }
            } catch {
                Write-Verbose "UIA cleanup failed: $_"
            }
            if (!$p.WaitForExit(5000)) {
                $p.Kill()
                $p.WaitForExit()
            }
        }
        $p.Dispose()
    }
}
foreach ($case in 'missing','corrupt','atlas-native','classic','workspace','neon') {
    $dir = Join-Path $root $case
    $bin = Join-Path $dir 'app'
    $game = Join-Path $dir 'game'
    [IO.Directory]::CreateDirectory((Join-Path $game 'mods')) | Out-Null
    [IO.File]::WriteAllBytes((Join-Path $game 'SlayTheSpire2.exe'), [byte[]]@())
    [IO.File]::WriteAllText((Join-Path $game '.spirepatch-fixture'), 'isolated')
    Copy-Item -LiteralPath $Candidate -Destination $bin -Recurse
    $data = Join-Path $bin '数据'
    [IO.Directory]::CreateDirectory($data) | Out-Null
    [IO.File]::WriteAllText((Join-Path $data '偏好.json'), (@{gameDirectory=$game} | ConvertTo-Json -Compress))
    $file = Join-Path $data '界面主题.json'
    if ($case -ne 'missing') {
        $value = if ($case -eq 'corrupt') { '{' } else { '{"Schema":1,"Theme":"' + $case + '"}' }
        [IO.File]::WriteAllText($file, $value)
    }
    $candidateRow = Test-Launch $bin $case candidate 'neon' $file
    $candidateRow | ConvertTo-Json | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $dir 'candidate.json')

    # Keep the exact candidate-used data directory at the same absolute path.
    Rename-Item -LiteralPath $bin -NewName 'candidate-app'
    Copy-Item -LiteralPath $Rollback -Destination $bin -Recurse
    Move-Item -LiteralPath (Join-Path $dir 'candidate-app\数据') -Destination $data
    if ((Get-ThemeHash $file) -cne $candidateRow.after) { throw "Preference changed during rollback setup" }
    $expected = if ($case -in 'classic','neon') { $case } else { 'workspace' }
    $rollbackRow = Test-Launch $bin $case rollback $expected $file
    $rollbackRow | ConvertTo-Json | Set-Content -Encoding UTF8 -LiteralPath (Join-Path $dir 'rollback.json')
    Write-Output "PASS $case candidate=$($candidateRow.screen) rollback=$($rollbackRow.screen)"
}

# On the rollback build, both layouts share the same switch labels.
# Use its explicit preferences as references for the first-screen geometry.
$reference = @{}
foreach ($theme in 'classic','workspace') {
    $row = Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $root "$theme/rollback.json") | ConvertFrom-Json
    $reference[$theme] = $row.backWidth / $row.launchWidth
}
if ($reference.classic -le $reference.workspace) { throw 'Legacy overview styles could not be distinguished' }
foreach ($file in Get-ChildItem -Path "$root/*/candidate.json","$root/*/rollback.json") {
    $row = Get-Content -Raw -Encoding UTF8 -LiteralPath $file.FullName | ConvertFrom-Json
    if ($row.screen -ne 'neon' -and $row.backWidth / $row.launchWidth -ne $reference[$row.screen]) {
        throw "Unexpected overview geometry: $($row.phase)/$($row.scenario)"
    }
}
if (Get-Process -Name SpirePatch -ErrorAction SilentlyContinue) { throw 'Residual SpirePatch process' }
