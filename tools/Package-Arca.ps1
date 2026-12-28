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

foreach ($name in @('Arca.dll', 'Arca.Cli.dll', 'AppPort.Core.dll',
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
$desktop = @($runtime.runtimeOptions.frameworks | Where-Object name -eq 'Microsoft.WindowsDesktop.App')
$cliCore = @($cliRuntime.runtimeOptions.framework, $cliRuntime.runtimeOptions.frameworks) |
    ForEach-Object { $_ } | Where-Object name -eq 'Microsoft.NETCore.App'
if ($runtime.runtimeOptions.includedFrameworks -or $cliRuntime.runtimeOptions.includedFrameworks -or
    $desktop.Count -ne 1 -or $desktop[0].version -notlike '10.*' -or $cliCore.version -notlike '10.*') {
    throw 'Use .NET 10 framework-dependent win-x64 publish output for both projects.'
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

# Package only the app's managed assemblies, host configuration and checked-in rules.
foreach ($file in 'Arca.dll','Arca.Cli.dll','AppPort.Core.dll','Arca.deps.json','Arca.Cli.deps.json','Arca.runtimeconfig.json','Arca.Cli.runtimeconfig.json') {
    Copy-VerifiedFile (Join-Path $publish $file) ('app\' + $file) $publish
}
$adapterDirectory = Join-Path $publish 'adapters'
$adapterFiles = @(Get-ChildItem -LiteralPath (Join-Path $ProjectRoot 'adapters') -File -Filter '*.json')
if ($adapterFiles.Count -eq 0) { throw 'Adapter rules are missing.' }
foreach ($file in $adapterFiles) {
    $published = Join-Path $adapterDirectory $file.Name
    Assert-SourceFile $published $publish
    if ((Get-FileHash -LiteralPath $published).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) {
        throw "Stale adapter rule: $($file.Name)"
    }
    Copy-VerifiedFile $published ('app\adapters\' + $file.Name) $publish
}

Copy-VerifiedFile (Join-Path $ProjectRoot 'README.md') 'README.md' $ProjectRoot
if ($env:GITHUB_REPOSITORY -eq 'MomentumWS/Arca' -and $env:GITHUB_SHA -match '^[a-f0-9]{40}$') {
    $readmePath = Join-Path $versionedRelease 'README.md'
    $sourceLink = "https://github.com/MomentumWS/Arca/tree/$env:GITHUB_SHA"
    $readmeText = [IO.File]::ReadAllText($readmePath).Replace('https://github.com/MomentumWS/Arca/tree/dev/arca-1.3', $sourceLink)
    if (!$readmeText.Contains($sourceLink)) { throw 'Include a reference to the corresponding source.' }
    [IO.File]::WriteAllText($readmePath, $readmeText, [Text.UTF8Encoding]::new($false))
}
Copy-VerifiedFile (Join-Path $ProjectRoot 'LICENSE') 'LICENSE' $ProjectRoot
Copy-VerifiedFile (Join-Path $ProjectRoot 'docs\quick-start.txt') '开始使用.txt' $ProjectRoot
foreach ($doc in 'quick-start.txt','backup-format.md','design.md','software-support.md','validation.md','migration-rights.md',
    'images\arca-welcome.png','images\arca-workspace.png') {
    Copy-VerifiedFile (Join-Path $ProjectRoot ('docs\' + $doc)) ('docs\' + $doc) $ProjectRoot
}
# Source documentation links to repo adapters; the installed copy links to the packaged application resources.
$support = Join-Path $versionedRelease 'docs\software-support.md'
$supportText = [IO.File]::ReadAllText($support).Replace('(../adapters/', '(../app/adapters/')
[IO.File]::WriteAllText($support, $supportText, [Text.UTF8Encoding]::new($false))
if ([IO.File]::ReadAllText($support) -cne $supportText) { throw 'Packaged rule links were not written correctly.' }

Copy-VerifiedFile (Join-Path $ProjectRoot 'licenses\dotnet-apphost.txt') 'licenses\dotnet-apphost.txt' $ProjectRoot

# SDK apphosts point at the two managed assemblies. Windows resolves the separately installed desktop runtime.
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
