[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$CliExecutable,
    [string]$Label = 'current',
    [string]$FixtureRoot,
    [ValidateRange(100, 20000)][int]$SmallFileCount = 2500,
    [ValidateRange(1, 512)][int]$RandomMiB = 32,
    [ValidateRange(1, 512)][int]$CompressibleMiB = 32,
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot)
)

$ErrorActionPreference = 'Stop'
$ProjectRoot = [IO.Path]::GetFullPath($ProjectRoot)
$perfRoot = [IO.Path]::GetFullPath((Join-Path $ProjectRoot 'artifacts\perf'))
$CliExecutable = (Get-Item -LiteralPath $CliExecutable).FullName
if ($Label -notmatch '^[a-zA-Z0-9_-]{1,40}$') { throw 'Label must be a short filename-safe identifier.' }
$utf8 = [Text.UTF8Encoding]::new($false)

function Assert-Owned([string]$Path) {
    $resolved = [IO.Path]::GetFullPath($Path)
    if ([IO.Path]::GetDirectoryName($FixtureRoot) -ne $perfRoot -or
        [IO.Path]::GetFileName($FixtureRoot) -notmatch '^backup_[a-f0-9]{32}$' -or
        (-not $resolved.Equals($FixtureRoot, [StringComparison]::OrdinalIgnoreCase) -and
         -not $resolved.StartsWith($FixtureRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase))) {
        throw 'Refusing access outside the exact GUID-owned benchmark fixture.'
    }
}

if (-not $FixtureRoot) {
    $FixtureRoot = Join-Path $perfRoot ('backup_' + [Guid]::NewGuid().ToString('N'))
    Assert-Owned $FixtureRoot
    if (Test-Path -LiteralPath $FixtureRoot) { throw 'New fixture already exists.' }
    [void][IO.Directory]::CreateDirectory((Join-Path $FixtureRoot 'source\config'))
    [void][IO.Directory]::CreateDirectory((Join-Path $FixtureRoot 'source\empty\nested'))
    for ($index = 0; $index -lt $SmallFileCount; $index++) {
        $payload = ('{"profile":' + $index + ',"theme":"indigo","settings":{"autosave":true,"width":1320},"notes":"synthetic benchmark configuration"}').PadRight(4096, ' ')
        [IO.File]::WriteAllText((Join-Path $FixtureRoot ('source\config\settings-{0:d5}.json' -f $index)), $payload, $utf8)
    }
    $random = [Random]::new(329871)
    $buffer = [byte[]]::new(1MB)
    $stream = [IO.File]::Open((Join-Path $FixtureRoot 'source\random.bin'), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { for ($index = 0; $index -lt $RandomMiB; $index++) { $random.NextBytes($buffer); $stream.Write($buffer) } }
    finally { $stream.Dispose() }
    $pattern = [Text.Encoding]::ASCII.GetBytes(('Arca synthetic repeated data, independent fixture only. ' * 20000))
    [Array]::Copy($pattern, $buffer, $buffer.Length)
    $stream = [IO.File]::Open((Join-Path $FixtureRoot 'source\compressible.bin'), [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    try { for ($index = 0; $index -lt $CompressibleMiB; $index++) { $stream.Write($buffer) } }
    finally { $stream.Dispose() }
    [IO.File]::WriteAllBytes((Join-Path $FixtureRoot 'source\empty.bin'), [byte[]]@())
    $source = Join-Path $FixtureRoot 'source'
    $hashes = @{}
    $bytes = 0L
    foreach ($file in Get-ChildItem -LiteralPath $source -File -Recurse) {
        $hashes[[IO.Path]::GetRelativePath($source, $file.FullName)] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        $bytes += $file.Length
    }
    $fixture = [ordered]@{
        kind = 'Arca.OwnedBackupBenchmark'; root = $FixtureRoot; createdAt = [DateTimeOffset]::Now.ToString('O')
        sourceFiles = $hashes.Count; sourceBytes = $bytes; smallFileCount = $SmallFileCount
        randomMiB = $RandomMiB; compressibleMiB = $CompressibleMiB; sourceHashes = $hashes
    }
    [IO.File]::WriteAllText((Join-Path $FixtureRoot 'fixture.json'), ($fixture | ConvertTo-Json -Depth 10), $utf8)
    $plan = [ordered]@{
        schemaVersion = '1.0'; kind = 'AppPort.PreviewOnly'; isDemo = $false
        applications = @([ordered]@{
            application = [ordered]@{ id = 'perf-fixture'; name = 'Arca synthetic performance fixture'; installLocation = $source }
            strategy = 'Isolated generated benchmark data'; migrationVerified = $false; notes = @(); ruleIds = @()
            selectedAssociations = @([ordered]@{
                id = 'perf-data'; label = 'Synthetic fixture'; path = $source; portablePath = '{Documents}\ArcaPerfFixture'
                kind = 'Directory'; evidenceKind = 'UserAdded'; evidence = 'GUID-owned generated fixture'
                availability = 'Present'; category = '程序目录'; registryView = ''
            })
        })
        warnings = @('Generated benchmark data only; no user applications are scanned.')
    }
    [IO.File]::WriteAllText((Join-Path $FixtureRoot 'plan.json'), ($plan | ConvertTo-Json -Depth 15), $utf8)
}

$FixtureRoot = [IO.Path]::GetFullPath($FixtureRoot)
Assert-Owned $FixtureRoot
$fixture = Get-Content -LiteralPath (Join-Path $FixtureRoot 'fixture.json') -Raw | ConvertFrom-Json -AsHashtable
if ($fixture.kind -ne 'Arca.OwnedBackupBenchmark' -or $fixture.root -ne $FixtureRoot) { throw 'Fixture ownership marker differs.' }
$source = Join-Path $FixtureRoot 'source'
foreach ($relative in $fixture.sourceHashes.Keys) {
    $path = Join-Path $source $relative
    Assert-Owned $path
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $fixture.sourceHashes[$relative]) { throw "Source changed: $relative" }
}

$trial = Join-Path $FixtureRoot ($Label + '_' + [Guid]::NewGuid().ToString('N'))
Assert-Owned $trial
[void][IO.Directory]::CreateDirectory($trial)
$bundle = Join-Path $trial 'backup.arca'
$restore = Join-Path $trial 'restored'

function Measure-Command([string]$Name, [string[]]$Arguments) {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $lines = @(& $CliExecutable @Arguments 2>&1)
    $exitCode = $LASTEXITCODE
    $watch.Stop()
    [IO.File]::WriteAllLines((Join-Path $trial ($Name + '.log')), @($lines | ForEach-Object { $_.ToString() }), $utf8)
    [IO.File]::WriteAllText((Join-Path $trial ($Name + '.timing.json')), (@{ seconds = $watch.Elapsed.TotalSeconds; exitCode = $exitCode } | ConvertTo-Json), $utf8)
    if ($exitCode -ne 0) { throw "$Name failed ($exitCode); see $trial\$Name.log" }
    $watch.Elapsed.TotalSeconds
}

$backupSeconds = Measure-Command 'backup' @('backup', (Join-Path $FixtureRoot 'plan.json'), '--to', $bundle, '--closed')
$verifySeconds = Measure-Command 'verify' @('verify', $bundle)
$restoreSeconds = Measure-Command 'restore' @('restore', $bundle, '--to', $restore, '--closed')
$anchors = @(Get-ChildItem -LiteralPath $restore -File -Recurse -Filter 'settings-00000.json')
if ($anchors.Count -ne 1) { throw 'Restored fixture root could not be uniquely identified.' }
$restoredSource = Split-Path -Parent (Split-Path -Parent $anchors[0].FullName)
Assert-Owned $restoredSource
foreach ($relative in $fixture.sourceHashes.Keys) {
    $path = Join-Path $restoredSource $relative
    Assert-Owned $path
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $fixture.sourceHashes[$relative]) { throw "Restored hash differs: $relative" }
    if ((Get-FileHash -LiteralPath (Join-Path $source $relative) -Algorithm SHA256).Hash -ne $fixture.sourceHashes[$relative]) { throw "Source changed during operation: $relative" }
}
if (-not (Test-Path -LiteralPath (Join-Path $restoredSource 'empty\nested') -PathType Container)) { throw 'Restored empty directory missing.' }
$isArchive = Test-Path -LiteralPath $bundle -PathType Leaf
$storedFiles = if ($isArchive) { @(Get-Item -LiteralPath $bundle) } else { @(Get-ChildItem -LiteralPath $bundle -File -Recurse) }
$result = [ordered]@{
    label = $Label; executable = $CliExecutable; version = [Diagnostics.FileVersionInfo]::GetVersionInfo($CliExecutable).ProductVersion
    fixtureRoot = $FixtureRoot; trialRoot = $trial; measuredAt = [DateTimeOffset]::Now.ToString('O')
    sourceFiles = $fixture.sourceFiles; sourceBytes = $fixture.sourceBytes; archiveFile = $isArchive
    storedFiles = $storedFiles.Count; storedBytes = ($storedFiles | Measure-Object -Property Length -Sum).Sum
    backupSeconds = $backupSeconds; verifySeconds = $verifySeconds; restoreSeconds = $restoreSeconds
    allRestoredHashesMatch = $true; sourceUnchanged = $true; emptyDirectoryPreserved = $true
    note = 'Single local synthetic run; backup includes mandatory verification and archive finalization. Source hashes are read before each trial (warm read cache). Not a second-PC migration validation.'
}
$resultPath = Join-Path $trial 'result.json'
[IO.File]::WriteAllText($resultPath, ($result | ConvertTo-Json -Depth 8), $utf8)
Write-Output ($result | ConvertTo-Json -Depth 8)
Write-Output "PASS benchmark and exact-byte restore: $resultPath"
