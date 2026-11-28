[CmdletBinding()]
param(
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$PublishDirectory
)

$ErrorActionPreference = 'Stop'
$ProjectRoot = [IO.Path]::GetFullPath($ProjectRoot)
$artifacts = [IO.Path]::GetFullPath((Join-Path $ProjectRoot 'artifacts'))
$releases = Join-Path $artifacts 'releases'
if (-not $PublishDirectory) { $PublishDirectory = Join-Path $artifacts 'publish\win-x64' }
$publish = [IO.Path]::GetFullPath($PublishDirectory)

function Assert-ArtifactDestination([string]$Path) {
    $current = [IO.Path]::GetFullPath($Path)
    if (-not $current.StartsWith($artifacts + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Artifact destination must stay inside artifacts: $current"
    }
    while ($true) {
        if ((Test-Path -LiteralPath $current) -and
            ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Artifact destination is a link: $current"
        }
        if ($current.Equals($artifacts, [StringComparison]::OrdinalIgnoreCase)) { break }
        $current = Split-Path -Parent $current
    }
}

function Assert-SourceFile([string]$Path, [string]$Root) {
    $current = [IO.Path]::GetFullPath($Path)
    $sourceRoot = [IO.Path]::GetFullPath($Root).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if (-not $current.StartsWith($sourceRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Source file escaped its declared root: $current"
    }
    $file = Get-Item -LiteralPath $current -Force
    if ($file.PSIsContainer) { throw "Expected a source file: $current" }
    while ($true) {
        if ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Packaging source is a link: $current"
        }
        if ($current.Equals($sourceRoot, [StringComparison]::OrdinalIgnoreCase)) { break }
        $current = Split-Path -Parent $current
    }
}

foreach ($name in @('Arca.dll', 'Arca.Cli.dll', 'AppPort.Core.dll', 'coreclr.dll', 'hostfxr.dll', 'PresentationFramework.dll',
    'Arca.deps.json', 'Arca.Cli.deps.json', 'Arca.runtimeconfig.json', 'Arca.Cli.runtimeconfig.json')) {
    Assert-SourceFile (Join-Path $publish $name) $publish
}
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publish 'Arca.dll')).ProductVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Unexpected release version.' }
foreach ($name in @('Arca.Cli.dll', 'AppPort.Core.dll')) {
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $publish $name)).ProductVersion -ne $version) {
        throw "Mixed release versions: $name"
    }
}
$runtime = Get-Content -LiteralPath (Join-Path $publish 'Arca.runtimeconfig.json') -Raw | ConvertFrom-Json
$cliRuntime = Get-Content -LiteralPath (Join-Path $publish 'Arca.Cli.runtimeconfig.json') -Raw | ConvertFrom-Json
$coreVersion = ($runtime.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
$desktopVersion = ($runtime.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.WindowsDesktop.App').version
$cliCoreVersion = ($cliRuntime.runtimeOptions.includedFrameworks | Where-Object name -eq 'Microsoft.NETCore.App').version
if (-not $coreVersion -or -not $desktopVersion -or $cliCoreVersion -ne $coreVersion) {
    throw 'Desktop and CLI must include matching self-contained runtimes.'
}

$archiveName = 'Arca-' + $version + '-win-x64'
$versionedRelease = Join-Path $releases $archiveName
$archive = Join-Path $releases ($archiveName + '.zip')
$checksum = Join-Path $releases ($archiveName + '.sha256')
$temporary = Join-Path $releases ('.' + $archiveName + '-' + [Guid]::NewGuid().ToString('N') + '.zip')
foreach ($path in @($versionedRelease, $archive, $checksum, $temporary,
    (Join-Path $versionedRelease 'Arca.exe'), (Join-Path $versionedRelease 'Arca.Cli.exe'))) {
    Assert-ArtifactDestination $path
}
$expectedFiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)

function Copy-VerifiedFile([string]$Source, [string]$RelativeDestination, [string]$SourceRoot) {
    Assert-SourceFile $Source $SourceRoot
    $destination = [IO.Path]::GetFullPath((Join-Path $versionedRelease $RelativeDestination))
    if (-not $destination.StartsWith($versionedRelease + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Mapped release file escaped the versioned release.'
    }
    Assert-ArtifactDestination $destination
    $sourceHash = (Get-FileHash -LiteralPath $Source -Algorithm SHA256).Hash
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $destination))
    Copy-Item -LiteralPath $Source -Destination $destination -Force
    if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -ne $sourceHash) {
        throw "Release copy differs from source: $RelativeDestination"
    }
    [void]$expectedFiles.Add([IO.Path]::GetRelativePath($versionedRelease, $destination))
}

# Use the runtime manifests as the allowlist, so stale files, user backups and test folders are never shipped.
$assets = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($name in @('Arca', 'Arca.Cli')) {
    $deps = Get-Content -LiteralPath (Join-Path $publish ($name + '.deps.json')) -Raw | ConvertFrom-Json -AsHashtable
    $target = $deps.targets[$deps.runtimeTarget.name]
    if (-not $target) { throw "Runtime target is missing from $name.deps.json" }
    foreach ($library in $target.Values) {
        foreach ($kind in @('runtime', 'native', 'resources')) {
            if ($library.ContainsKey($kind)) {
                foreach ($asset in $library[$kind].Keys) { [void]$assets.Add($asset.Replace('/', '\')) }
            }
        }
    }
    foreach ($suffix in @('.deps.json', '.runtimeconfig.json')) { [void]$assets.Add($name + $suffix) }
}
foreach ($relative in $assets) { Copy-VerifiedFile (Join-Path $publish $relative) ('app\' + $relative) $publish }

# Satellite assemblies must remain beside their parent assemblies in culture subdirectories.
foreach ($culture in Get-ChildItem -LiteralPath $publish -Directory) {
    try { [void][Globalization.CultureInfo]::GetCultureInfo($culture.Name) }
    catch [ArgumentException] { continue }
    foreach ($satellite in Get-ChildItem -LiteralPath $culture.FullName -File -Filter '*.resources.dll') {
        $parentAssembly = $satellite.Name.Substring(0, $satellite.Name.Length - '.resources.dll'.Length) + '.dll'
        if ($assets.Contains($parentAssembly)) {
            Copy-VerifiedFile $satellite.FullName ('app\' + $culture.Name + '\' + $satellite.Name) $publish
        }
    }
}
$adapterDirectory = Join-Path $publish 'adapters'
$adapterFiles = @(Get-ChildItem -LiteralPath $adapterDirectory -File -Filter '*.json')
if ($adapterFiles.Count -eq 0) { throw 'Published adapter rules are missing.' }
foreach ($file in $adapterFiles) { Copy-VerifiedFile $file.FullName ('app\adapters\' + $file.Name) $publish }

Copy-VerifiedFile (Join-Path $ProjectRoot 'README.md') 'README.md' $ProjectRoot
Copy-VerifiedFile (Join-Path $ProjectRoot 'LICENSE') 'LICENSE' $ProjectRoot
Copy-VerifiedFile (Join-Path $ProjectRoot 'docs\quick-start.txt') '开始使用.txt' $ProjectRoot
foreach ($file in Get-ChildItem -LiteralPath (Join-Path $ProjectRoot 'docs') -File -Recurse) {
    Copy-VerifiedFile $file.FullName ('docs\' + [IO.Path]::GetRelativePath((Join-Path $ProjectRoot 'docs'), $file.FullName)) $ProjectRoot
}
# Source documentation links to repo adapters; the installed copy links to the packaged application resources.
$support = Join-Path $versionedRelease 'docs\software-support.md'
$supportText = [IO.File]::ReadAllText($support).Replace('(../adapters/', '(../app/adapters/')
[IO.File]::WriteAllText($support, $supportText, [Text.UTF8Encoding]::new($false))
if ([IO.File]::ReadAllText($support) -cne $supportText) { throw 'Packaged rule links were not written correctly.' }

$projectPackageCache = Join-Path (Split-Path -Parent $ProjectRoot) '.dotnet-home\.nuget\packages'
$packages = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } elseif (Test-Path -LiteralPath $projectPackageCache) {
    $projectPackageCache
} else { Join-Path ([Environment]::GetFolderPath('UserProfile')) '.nuget\packages' }
foreach ($item in @(
    @{ Package = 'microsoft.netcore.app.runtime.win-x64'; Version = $coreVersion; Files = @('LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT') },
    @{ Package = 'microsoft.windowsdesktop.app.runtime.win-x64'; Version = $desktopVersion; Files = @('LICENSE') }
)) {
    foreach ($name in $item.Files) {
        $source = Join-Path $packages ($item.Package + '\' + $item.Version + '\' + $name)
        Copy-VerifiedFile $source ('licenses\' + $item.Package + '\' + $name) $packages
    }
}

# SDK-native apphosts keep the entry points in the root, with managed code, runtime and languages under app/.
$hostProject = Join-Path $PSScriptRoot 'Arca.Layout'
& dotnet run --project $hostProject -c Release -- $publish $versionedRelease
if ($LASTEXITCODE -ne 0) { throw 'Creating organized application entry points failed.' }
foreach ($name in @('Arca.exe', 'Arca.Cli.exe')) {
    $entry = Join-Path $versionedRelease $name
    Assert-ArtifactDestination $entry
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo($entry).ProductVersion -ne $version) {
        throw "Generated entry point has the wrong version: $name"
    }
    [void]$expectedFiles.Add($name)
}
$python = (Get-Command python -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
& $python (Join-Path $PSScriptRoot 'Check-ExecutableIcon.py') --exe (Join-Path $versionedRelease 'Arca.exe') --ico (Join-Path $ProjectRoot 'src\AppPort.Desktop\Assets\Arca.ico')
if ($LASTEXITCODE -ne 0) { throw 'Generated entry point icon differs from the source ICO.' }

$files = @(Get-ChildItem -LiteralPath $versionedRelease -File -Recurse -Force)
if ($files.Count -ne $expectedFiles.Count) { throw 'Versioned release contains unexpected files; use a new version or inspect it manually.' }
$expectedDirectories = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($file in $files) {
    Assert-ArtifactDestination $file.FullName
    if (-not $expectedFiles.Contains([IO.Path]::GetRelativePath($versionedRelease, $file.FullName))) {
        throw "Unexpected release file: $($file.FullName)"
    }
    $parent = $file.DirectoryName
    while (-not $parent.Equals($versionedRelease, [StringComparison]::OrdinalIgnoreCase)) {
        [void]$expectedDirectories.Add([IO.Path]::GetRelativePath($versionedRelease, $parent))
        $parent = Split-Path -Parent $parent
    }
}
foreach ($directory in Get-ChildItem -LiteralPath $versionedRelease -Directory -Recurse -Force) {
    Assert-ArtifactDestination $directory.FullName
    if (-not $expectedDirectories.Contains([IO.Path]::GetRelativePath($versionedRelease, $directory.FullName))) {
        throw "Unexpected release directory: $($directory.FullName)"
    }
}
try {
    Compress-Archive -LiteralPath $versionedRelease -DestinationPath $temporary -CompressionLevel Optimal
    $zip = [IO.Compression.ZipFile]::OpenRead($temporary)
    try {
        $entries = @($zip.Entries | Where-Object { -not $_.FullName.EndsWith('/') })
        if ($entries.Count -ne $files.Count) { throw 'Archive file count differs from release.' }
        foreach ($file in $files) {
            $relative = [IO.Path]::GetRelativePath($releases, $file.FullName).Replace('\', '/')
            $entry = $zip.GetEntry($relative)
            if ($null -eq $entry -or $entry.Length -ne $file.Length) { throw "Archive entry missing or incomplete: $relative" }
            $stream = $entry.Open()
            try { $archivedHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            if ($archivedHash -ne (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash) { throw "Archive hash mismatch: $relative" }
        }
    }
    finally { $zip.Dispose() }
    [IO.File]::Move($temporary, $archive, $true)
}
finally { if (Test-Path -LiteralPath $temporary -PathType Leaf) { Remove-Item -LiteralPath $temporary -Force } }
$hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
[IO.File]::WriteAllText($checksum, $hash + '  ' + $archiveName + '.zip' + [Environment]::NewLine)
& (Join-Path $PSScriptRoot 'Refresh-ArcaIcon.ps1') -ExecutablePath (Join-Path $versionedRelease 'Arca.exe')
Write-Output ("PASS organized archive: {0} files, all SHA256 verified; {1:N1} MB" -f $files.Count, ((Get-Item -LiteralPath $archive).Length / 1MB))
Write-Output (Join-Path $versionedRelease 'Arca.exe')
Write-Output $archive
