[CmdletBinding()]
param(
    [string[]]$ExecutablePath
)

$ErrorActionPreference = 'Stop'
if (-not $ExecutablePath) {
    $projectRoot = Split-Path -Parent $PSScriptRoot
    $version = ([xml](Get-Content -LiteralPath (Join-Path $projectRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Unexpected release version.' }
    $ExecutablePath = @((Join-Path $projectRoot ('artifacts\releases\Arca-' + $version + '-win-x64\Arca.exe')))
}
$executables = @($ExecutablePath | ForEach-Object {
    $item = Get-Item -LiteralPath $_
    if ($item.PSIsContainer -or $item.Extension -ine '.exe') { throw "Expected an executable file: $_" }
    $item.FullName
} | Select-Object -Unique)

if (-not ('Arca.Tools.ShellIconNotification' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace Arca.Tools
{
    public static class ShellIconNotification
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern void SHChangeNotify(uint eventId, uint flags, string item1, IntPtr item2);

        public static void Refresh(string executable, string directory)
        {
            // Notify only these paths; do not clear system-wide icon caches or restart Explorer.
            const uint pathAndFlushNoWait = 0x00003005; // SHCNF_PATHW | SHCNF_FLUSHNOWAIT
            SHChangeNotify(0x00002000, pathAndFlushNoWait, executable, IntPtr.Zero); // SHCNE_UPDATEITEM
            SHChangeNotify(0x00001000, pathAndFlushNoWait, directory, IntPtr.Zero); // SHCNE_UPDATEDIR
        }
    }
}
'@
}

foreach ($executable in $executables) {
    [Arca.Tools.ShellIconNotification]::Refresh($executable, [IO.Path]::GetDirectoryName($executable))
    Write-Output "Shell icon refresh requested: $executable"
}
