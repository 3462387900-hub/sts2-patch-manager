param([string]$OutputRoot = '', [switch]$BuildOnly, [string]$Bundle = '', [string]$Fixture = '', [string]$InformationalVersion = '')
[Console]::OutputEncoding = [Text.Encoding]::UTF8
if (!$BuildOnly -and (!$Bundle -or !$Fixture)) { throw '正式打包必须提供 -Bundle 和 -Fixture 运行完整隔离集成测试；仅构建检查请指定 -BuildOnly（不会生成发布 ZIP）。' }
$ErrorActionPreference = 'Stop'
$sourceRoot = Split-Path -Parent $PSScriptRoot
if (!$OutputRoot) { $OutputRoot = Join-Path $sourceRoot 'artifacts' }
$OutputRoot = [IO.Path]::GetFullPath($OutputRoot)
[xml]$project = Get-Content -LiteralPath (Join-Path $sourceRoot 'SpirePatch.csproj')
$version = [string]$project.Project.PropertyGroup.Version
$projectInfoVersion = [string]$project.Project.PropertyGroup.InformationalVersion
if ($version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') { throw '需要规范的三段基础版本号。' }
if ($projectInfoVersion -cne $version) { throw 'SpirePatch.csproj 的 InformationalVersion 必须与 Version 保持相同的基础三段版本；Beta 后缀由发布工作流在编译时注入。' }
if ([string]::IsNullOrWhiteSpace($InformationalVersion)) { $InformationalVersion = $projectInfoVersion }
$infoMatch = [regex]::Match($InformationalVersion, '^(?<base>(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*))(?<suffix>-beta\.[1-9][0-9]{0,8})?$')
if (!$infoMatch.Success -or $infoMatch.Groups['base'].Value -cne $version) { throw '程序集 InformationalVersion 必须是项目基础版本，或该基础版本加 -beta.N。' }
$runRoot = Join-Path $OutputRoot ('发布-' + $version + '-' + [Guid]::NewGuid().ToString('N'))
$appFolder = Join-Path $runRoot ('尖塔修补站-v' + $version)
$testRoot = Join-Path $runRoot '验证记录'
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
# Keep generated C# out of future SDK source globs when OutputRoot is inside the repository.
dotnet publish (Join-Path $sourceRoot 'SpirePatch.csproj') -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -p:DebugType=None "-p:InformationalVersion=$InformationalVersion" --artifacts-path (Join-Path $testRoot '.publish-build') -o $appFolder
if ($LASTEXITCODE -ne 0) { throw '发布构建失败。' }
# Any failing check can write startup-error.txt next to the binary.
# Run all gates from the same isolated copy, leaving the publish output pristine.
$testBin = Join-Path $testRoot 'exit-probe-bin'
Copy-Item -LiteralPath $appFolder -Destination $testBin -Recurse
$app = Join-Path $testBin 'SpirePatch.exe'
$startupError = Join-Path $testBin 'startup-error.txt'

function Invoke-PackagingCheck([string]$Mode, [string[]]$Paths = @(), [string]$Proof = '') {
    $caseRoot = Join-Path $testRoot $Mode
    if (!$Proof) {
        $Proof = Join-Path $caseRoot ($Mode + '.txt')
        $Paths += $Proof
    }
    $temp = Join-Path $caseRoot 'temp'
    [IO.Directory]::CreateDirectory($temp) | Out-Null
    $previousTemp = $env:TEMP
    $previousTmp = $env:TMP
    $previousTmpDir = $env:TMPDIR
    try {
        $env:TEMP = $temp
        $env:TMP = $temp
        $env:TMPDIR = $temp
        # Start-Process joins ArgumentList; quote each absolute path explicitly.
        # Double trailing backslashes before a closing quote on Windows.
        $arguments = @('--' + $Mode) + @($Paths | ForEach-Object { '"' + ($_ -replace '(\\+)$', '$1$1') + '"' })
        $process = Start-Process -FilePath $app -ArgumentList $arguments -WorkingDirectory $caseRoot -WindowStyle Hidden -Wait -PassThru
        $proofExists = Test-Path -LiteralPath $Proof -PathType Leaf
        if ($process.ExitCode -ne 0 -or !$proofExists -or
            (Select-String -LiteralPath $Proof -Pattern '^FAIL\b' -Quiet)) {
            if ($proofExists) { Get-Content -LiteralPath $Proof -Encoding UTF8 | Write-Output }
            if (Test-Path -LiteralPath $startupError) { Get-Content -LiteralPath $startupError -Encoding UTF8 | Write-Output }
            throw ("验证失败：--{0}（退出码 {1}）" -f $Mode, $process.ExitCode)
        }
        Write-Output ('PASS --' + $Mode)
    }
    finally {
        $env:TEMP = $previousTemp
        $env:TMP = $previousTmp
        $env:TMPDIR = $previousTmpDir
    }
}

function Invoke-PackagingCapture([string]$Mode, [string]$FixtureName, [string]$OutputName, [string]$ProofName) {
    $fixtures = Join-Path $testRoot $FixtureName
    $output = Join-Path $testRoot $OutputName
    New-Item -ItemType Directory -Path $fixtures, $output -Force | Out-Null
    Invoke-PackagingCheck $Mode @($fixtures, $output) (Join-Path $output $ProofName)
}

foreach ($mode in @('safety-self-test','self-test','recommendation-self-test','online-self-test','github-mod-install-self-test','github-mod-discovery-self-test','github-network-self-test', 'supply-station-self-test', 'supply-station-manifest-self-test','supply-station-content-self-test','workshop-mod-install-self-test','workshop-mod-update-self-test','update-self-test','auto-update-self-test','coop-self-test','coop-actions-self-test','catalog-v3-self-test','patch-organizer-self-test','patch-lifecycle-self-test','workspace-integration-self-test','manager-update-cleanup-self-test','workshop-zip-self-test','neon-recovery-r1-r2-self-test','neon-core-business-self-test','neon-decouple-self-test','neon-default-theme-self-test','neon-session-scan-self-test','neon-p1-self-test','neon-p2-self-test','neon-perf-self-test')) {
    if ($mode -eq 'workspace-integration-self-test' -and $Bundle) {
        Invoke-PackagingCheck $mode @([IO.Path]::GetFullPath($Bundle))
    }
    else { Invoke-PackagingCheck $mode }
}
# Verify real WPF navigation and row actions against isolated mock game folders.
Invoke-PackagingCapture 'capture-workspace' 'ui-fixtures' 'ui-capture' '四项功能界面验证.txt'
Invoke-PackagingCapture 'capture-neon-workbench' 'neon-workbench-fixtures' 'neon-workbench-capture' '工作台验证报告.txt'
Invoke-PackagingCapture 'capture-neon-motion' 'neon-motion-fixtures' 'neon-motion-capture' '动效验收报告.txt'
Invoke-PackagingCapture 'capture-neon-toggle-repro' 'neon-toggle-fixtures' 'neon-toggle-capture' '复测验收报告.txt'

if (!$BuildOnly) {
    Invoke-PackagingCheck 'integration-check' @([IO.Path]::GetFullPath($Bundle), [IO.Path]::GetFullPath($Fixture))
}

# Exceptional probes deliberately write startup-error.txt. Run them last so
# the normal probe can verify that the earlier gates left the copy clean.
& (Join-Path $PSScriptRoot 'Test-NeonCaptureExit.ps1') -Dll (Join-Path $testBin 'SpirePatch.dll') -EvidenceRoot (Join-Path $testRoot 'exit-probes')
Write-Output 'PASS Test-NeonCaptureExit.ps1 (normal / drain / hold)'

if (Test-Path -LiteralPath (Join-Path $appFolder 'startup-error.txt')) { throw '构建目录包含 startup-error.txt，发布门禁失败。' }
$residual = @(Get-Process -Name SpirePatch -ErrorAction SilentlyContinue).Count
if ($residual -ne 0) { throw "验证结束后仍有 $residual 个 SpirePatch 进程。" }
Write-Output 'PASS appFolder has no startup-error.txt; residual SpirePatch=0'
if ($BuildOnly) { Write-Output ('构建与检查完成，未生成发布包：' + $runRoot); return }
Copy-Item -LiteralPath (Join-Path $sourceRoot 'README.md') -Destination (Join-Path $appFolder '使用说明.md')
Copy-Item -LiteralPath (Join-Path $sourceRoot 'docs/发布指南.md') -Destination (Join-Path $appFolder '发布指南.md')
Copy-Item -LiteralPath (Join-Path $sourceRoot 'docs/补丁发布指南.md') -Destination (Join-Path $appFolder '补丁发布指南.md')
Copy-Item -LiteralPath (Join-Path $sourceRoot 'THIRD-PARTY-NOTICES.md') -Destination $appFolder
Copy-Item -LiteralPath (Join-Path $sourceRoot '鸣谢与来源.md') -Destination $appFolder
$thirdParty = Join-Path $appFolder 'third_party'
New-Item -ItemType Directory -Path $thirdParty -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $sourceRoot 'third_party/WorkshopAndroidDownloader-LICENSE.txt') -Destination $thirdParty
Copy-Item -LiteralPath (Join-Path $sourceRoot 'third_party/SharpCompress-LICENSE.txt') -Destination $thirdParty
$notes = Join-Path $sourceRoot ('releases/v' + $version + '.md')
if (!(Test-Path -LiteralPath $notes)) { throw '缺少本版本发布说明。' }
Copy-Item -LiteralPath $notes -Destination (Join-Path $appFolder '本版更新内容.md')
& (Join-Path $PSScriptRoot '验证发布声明.ps1') -Directory $appFolder -SourceRoot $sourceRoot
& (Join-Path $PSScriptRoot '生成程序清单.ps1') -Directory $appFolder
$archive = Join-Path $runRoot ('SpirePatch-v' + $version + '-win-x64.zip')
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::CreateFromDirectory($appFolder, $archive, [IO.Compression.CompressionLevel]::Optimal, $true)
& (Join-Path $PSScriptRoot '验证发布声明.ps1') -Directory $appFolder -SourceRoot $sourceRoot -ArchivePath $archive
$checksum = [ordered]@{ version=$version; file_name=[IO.Path]::GetFileName($archive); bytes=(Get-Item -LiteralPath $archive).Length; sha256=(Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash }
$checksum | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $runRoot '校验信息.json') -Encoding utf8
Write-Output ('发布文件位于：' + $runRoot)
