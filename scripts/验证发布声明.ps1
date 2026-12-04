#requires -Version 5.1
param(
    [Parameter(Mandatory=$true)][string]$Directory,
    [Parameter(Mandatory=$true)][string]$InformationalVersion,
    [string]$SourceRoot=(Split-Path -Parent $PSScriptRoot),
    [string]$ArchivePath='',
    [string]$ChecksumPath=''
)
$ErrorActionPreference='Stop'
$Directory=[IO.Path]::GetFullPath($Directory)
$SourceRoot=[IO.Path]::GetFullPath($SourceRoot)
$shortcut='00-启动尖塔修补站.lnk'
$sourcePaths=[ordered]@{
    '使用说明/使用说明.md'='README.md'
    '使用说明/发布指南.md'='docs/发布指南.md'
    '使用说明/补丁发布指南.md'='docs/补丁发布指南.md'
    '使用说明/本版更新内容.md'="releases/v$InformationalVersion.md"
    '使用说明/鸣谢与来源.md'='鸣谢与来源.md'
    '使用说明/THIRD-PARTY-NOTICES.md'='THIRD-PARTY-NOTICES.md'
    'third_party/WorkshopAndroidDownloader-LICENSE.txt'='third_party/WorkshopAndroidDownloader-LICENSE.txt'
    'third_party/SharpCompress-LICENSE.txt'='third_party/SharpCompress-LICENSE.txt'
}
function Assert-CleanRoot([string]$RelativePath) {
    $first=($RelativePath -split '/')[0]
    if ($first -in @('00-启动尖塔修补站.exe','数据','startup-error.txt') -or
        (!$RelativePath.Contains('/') -and $first.EndsWith('.md',[StringComparison]::OrdinalIgnoreCase))) {
        throw "发布目录包含禁止的根目录项目：$RelativePath"
    }
}
foreach ($item in Get-ChildItem -LiteralPath $Directory -Force) { Assert-CleanRoot $item.Name }
$hashes=@{}
foreach ($relative in @($sourcePaths.Keys)+@($shortcut)) {
    $file=Get-Item -LiteralPath (Join-Path $Directory $relative)
    if ($file.PSIsContainer -or $file.Length -le 0) { throw "发布文件无效：$relative" }
    $hash=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    if ($relative -ne $shortcut) {
        $source=Join-Path $SourceRoot $sourcePaths[$relative]
        if ($hash -cne (Get-FileHash -LiteralPath $source -Algorithm SHA256).Hash) {
            throw "发布文件与仓库源文件不一致：$relative"
        }
    }
    $hashes[$relative]=$hash
}

if ($ArchivePath) {
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    Add-Type -AssemblyName System.IO.Compression
    $archive=[IO.Compression.ZipFile]::OpenRead([IO.Path]::GetFullPath($ArchivePath))
    try {
        $prefix='尖塔修补站-v'+($InformationalVersion -split '-')[0]+'/'
        $seen=@{}
        foreach ($entry in $archive.Entries) {
            $name=$entry.FullName
            if (!$name.StartsWith($prefix,[StringComparison]::Ordinal) -or $name.Contains('\')) {
                throw "发布 ZIP 路径无效：$name"
            }
            $relative=$name.Substring($prefix.Length).TrimEnd('/')
            Assert-CleanRoot $relative
            if (!$hashes.ContainsKey($relative)) { continue }
            if ($seen.ContainsKey($relative) -or $entry.Length -le 0) { throw "发布 ZIP 文件无效或重复：$relative" }
            $stream=$entry.Open()
            $algorithm=[Security.Cryptography.SHA256]::Create()
            try { $digest=[BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-','') }
            finally { $algorithm.Dispose(); $stream.Dispose() }
            if ($digest -cne $hashes[$relative]) { throw "发布 ZIP 文件哈希不一致：$relative" }
            $seen[$relative]=$true
        }
        if ($seen.Count -ne $hashes.Count) { throw '发布 ZIP 缺少使用说明、许可证或快捷方式。' }
    }
    finally { $archive.Dispose() }
}
if ($ChecksumPath) {
    if (!$ArchivePath -or [IO.Path]::GetFileName($ChecksumPath) -cne 'checksum.json') {
        throw '校验附件必须命名为 checksum.json，并与发布 ZIP 一起验证。'
    }
    $zipFile=Get-Item -LiteralPath $ArchivePath
    $checksum=Get-Content -LiteralPath $ChecksumPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($checksum.version -cne ($InformationalVersion -split '-')[0] -or
        $checksum.informational_version -cne $InformationalVersion -or
        $checksum.file_name -cne $zipFile.Name -or $checksum.bytes -ne $zipFile.Length -or
        $checksum.sha256 -cne (Get-FileHash -LiteralPath $ArchivePath -Algorithm SHA256).Hash.ToLowerInvariant()) {
        throw 'checksum.json 与发布 ZIP 不一致。'
    }
    Write-Output 'PASS checksum.json 文件名、版本、字节数及 SHA-256 校验。'
}
Write-Output 'PASS 整洁发布目录、使用说明、快捷方式及第三方许可证校验。'
