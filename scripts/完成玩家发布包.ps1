#requires -Version 5.1
param(
    [Parameter(Mandatory=$true)][string]$ApplicationDirectory,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [Parameter(Mandatory=$true)][string]$InformationalVersion
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $ApplicationDirectory).ProviderPath
$version = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $app 'SpirePatch.dll')).Version.ToString(3)
if ($InformationalVersion -cnotmatch ('^' + [regex]::Escape($version) + '(-beta\.[1-9][0-9]{0,8})?$')) {
    throw '发布信息版本与程序集基础版本不一致。'
}
$productVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $app 'SpirePatch.dll')).ProductVersion
if ($productVersion -cne $InformationalVersion) { throw '发布信息版本与程序集 ProductVersion 不一致。' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
$archive = Join-Path $output "SpirePatch-v$InformationalVersion-win-x64.zip"
& (Join-Path $PSScriptRoot '整理玩家发布目录.ps1') -ApplicationDirectory $app -InformationalVersion $InformationalVersion
$validator = Join-Path $PSScriptRoot '验证发布声明.ps1'
& $validator -Directory $app -InformationalVersion $InformationalVersion
& (Join-Path $PSScriptRoot '生成程序清单.ps1') -Directory $app
& (Join-Path $PSScriptRoot '创建干净发布包.ps1') -ApplicationDirectory $app -ArchivePath $archive -Version $version
$checksum = [ordered]@{
    version = $version
    informational_version = $InformationalVersion
    file_name = [IO.Path]::GetFileName($archive)
    bytes = (Get-Item -LiteralPath $archive).Length
    sha256 = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
}
$checksumPath = Join-Path $output 'checksum.json'
[IO.File]::WriteAllText($checksumPath, ($checksum | ConvertTo-Json))
& $validator -Directory $app -InformationalVersion $InformationalVersion -ArchivePath $archive -ChecksumPath $checksumPath
