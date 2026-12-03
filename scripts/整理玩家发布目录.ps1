#requires -Version 5.1
param(
    [Parameter(Mandatory=$true)][string]$ApplicationDirectory,
    [Parameter(Mandatory=$true)][string]$InformationalVersion
)
$ErrorActionPreference = 'Stop'
$app = (Resolve-Path -LiteralPath $ApplicationDirectory).ProviderPath
$source = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $app 'SpirePatch.exe'
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw '缺少 SpirePatch.exe。' }
if ($InformationalVersion -cnotmatch '^[0-9]+\.[0-9]+\.[0-9]+(-beta\.[1-9][0-9]{0,8})?$') { throw '发布版本无效。' }

$documents = [ordered]@{
    '使用说明.md' = 'README.md'
    '发布指南.md' = 'docs/发布指南.md'
    '补丁发布指南.md' = 'docs/补丁发布指南.md'
    '本版更新内容.md' = "releases/v$InformationalVersion.md"
    '鸣谢与来源.md' = '鸣谢与来源.md'
    'THIRD-PARTY-NOTICES.md' = 'THIRD-PARTY-NOTICES.md'
}
$docs = Join-Path $app '使用说明'
$licenses = Join-Path $app 'third_party'
[IO.Directory]::CreateDirectory($docs) | Out-Null
[IO.Directory]::CreateDirectory($licenses) | Out-Null
foreach ($entry in $documents.GetEnumerator()) {
    Copy-Item -LiteralPath (Join-Path $source $entry.Value) -Destination (Join-Path $docs $entry.Key)
}
foreach ($name in 'WorkshopAndroidDownloader-LICENSE.txt','SharpCompress-LICENSE.txt') {
    Copy-Item -LiteralPath (Join-Path $source "third_party/$name") -Destination $licenses
}

if (!('SpirePatch.ReleasePackaging.WindowsShortcut' -as [type])) {
    Add-Type -Language CSharp -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace SpirePatch.ReleasePackaging
{
    [ComImport, Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath(IntPtr path, int maxPath, IntPtr findData, uint flags);
        void GetIDList(out IntPtr itemIdList);
        void SetIDList(IntPtr itemIdList);
        void GetDescription(IntPtr name, int maxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory(IntPtr directory, int maxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string directory);
        void GetArguments(IntPtr arguments, int maxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string arguments);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCommand);
        void SetShowCmd(int showCommand);
        void GetIconLocation(IntPtr iconPath, int maxPath, out int iconIndex);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int iconIndex);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string shortcutPath, uint reserved);
        void Resolve(IntPtr window, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("45E2B4AE-B1C3-11D0-B92F-00A0C90312E1")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkDataList
    {
        void AddDataBlock(IntPtr block);
        void CopyDataBlock(uint signature, out IntPtr block);
        [PreserveSig] int RemoveDataBlock(uint signature);
        void GetFlags(out uint flags);
        void SetFlags(uint flags);
    }

    public static class WindowsShortcut
    {
        public static void Create(string shortcut, string executable, string directory, string description)
        {
            var clsid = new Guid("00021401-0000-0000-C000-000000000046");
            object instance = Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true));
            try
            {
                var link = (IShellLinkW)instance;
                link.SetPath(executable);
                link.SetWorkingDirectory(directory);
                link.SetDescription(description);
                link.SetShowCmd(1);
                link.SetRelativePath(shortcut, 0);
                var data = (IShellLinkDataList)instance;
                uint flags;
                data.GetFlags(out flags);
                // ForceNoLinkInfo and ForceNoLinkTrack keep Shell from following the seed file.
                data.SetFlags(flags | 0x00040100u);
                data.RemoveDataBlock(0xA0000003u);
                ((IPersistFile)instance).Save(shortcut, false);
            }
            finally { Marshal.FinalReleaseComObject(instance); }
        }
    }
}
'@
}
# Give Shell a valid sibling target when constructing the ID list and relative
# path. Remove this private seed before distributing the link so it can never
# win resolution against the player's sibling executable.
$seed = Join-Path ([IO.Path]::GetTempPath()) ('spirepatch-link-' + [Guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($seed) | Out-Null
try {
    $seedExe = Join-Path $seed 'SpirePatch.exe'
    $seedLink = Join-Path $seed '00-启动尖塔修补站.lnk'
    [IO.File]::Copy($exe, $seedExe)
    [SpirePatch.ReleasePackaging.WindowsShortcut]::Create($seedLink, $seedExe, $seed, '启动尖塔修补站')
    [IO.File]::Copy($seedLink, (Join-Path $app '00-启动尖塔修补站.lnk'), $true)
}
finally {
    if ([IO.Path]::GetDirectoryName($seed) -eq [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')) {
        [IO.Directory]::Delete($seed, $true)
    }
}
