[CmdletBinding()]
param(
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$CliExecutable,
    [switch]$KeepArtifacts,
    [switch]$SkipBuild
)

$ErrorActionPreference = 'Stop'
$ProjectRoot = [IO.Path]::GetFullPath($ProjectRoot)
$fixtureId = [Guid]::NewGuid().ToString('N')
$artifactsRoot = Join-Path $ProjectRoot 'artifacts'
$fixtureRoot = [IO.Path]::GetFullPath((Join-Path $artifactsRoot ('cli-smoke_' + $fixtureId)))
$utf8 = New-Object Text.UTF8Encoding($false)
$oldCliHome = $env:DOTNET_CLI_HOME
$oldTelemetry = $env:DOTNET_CLI_TELEMETRY_OPTOUT
$succeeded = $false
$commandIndex = 0

function Assert-Owned([string]$Path) {
    $resolved = [IO.Path]::GetFullPath($Path)
    if (-not [IO.Path]::GetDirectoryName($fixtureRoot).Equals([IO.Path]::GetFullPath($artifactsRoot), [StringComparison]::OrdinalIgnoreCase) -or
        -not [IO.Path]::GetFileName($fixtureRoot).Equals(('cli-smoke_' + $fixtureId), [StringComparison]::Ordinal) -or
        (-not $resolved.Equals($fixtureRoot, [StringComparison]::OrdinalIgnoreCase) -and
            -not $resolved.StartsWith($fixtureRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase))) {
        throw 'Refusing access outside the exact GUID-owned CLI fixture.'
    }
}

function Assert-Check([bool]$Condition, [string]$Description) {
    if (-not $Condition) { throw $Description }
    Write-Output ('PASS ' + $Description)
}

function Invoke-CheckedDotnet([string[]]$CommandArguments, [int]$ExpectedExit, [string]$Label) {
    $script:commandIndex++
    $logPath = Join-Path $fixtureRoot ('command-{0:d2}.log' -f $script:commandIndex)
    $previousPreference = $ErrorActionPreference
    try {
        # Expected CLI validation failures write stderr; capture it without a PowerShell terminating error.
        $ErrorActionPreference = 'Continue'
        $executable = 'dotnet'
        $actualArguments = $CommandArguments
        if ($CliExecutable -and $CommandArguments[0] -eq $cliDll) {
            $executable = $CliExecutable
            $actualArguments = $CommandArguments[1..($CommandArguments.Length - 1)]
        }
        $lines = @(& $executable @actualArguments 2>&1)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previousPreference }
    $rendered = @($lines | ForEach-Object { $_.ToString() })
    [IO.File]::WriteAllLines($logPath, $rendered, $utf8)
    if ($code -ne $ExpectedExit) {
        throw "$Label returned $code; expected $ExpectedExit. See $logPath`n$($rendered -join [Environment]::NewLine)"
    }
    Write-Output ('PASS {0}: exit {1}' -f $Label, $code)
}

try {
    Assert-Owned $fixtureRoot
    if (Test-Path -LiteralPath $fixtureRoot) { throw 'Fixture must be a new GUID directory.' }
    [void][IO.Directory]::CreateDirectory($fixtureRoot)
    $env:DOTNET_CLI_HOME = Join-Path (Split-Path -Parent $ProjectRoot) '.dotnet-home'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $cliProject = Join-Path $ProjectRoot 'src\AppPort.Cli\AppPort.Cli.csproj'
    $cliDll = Join-Path $ProjectRoot 'src\AppPort.Cli\bin\Release\net10.0-windows\Arca.Cli.dll'
    if (-not $SkipBuild -and -not $CliExecutable) {
        Invoke-CheckedDotnet @('build', $cliProject, '-c', 'Release', '--no-restore', '--nologo') 0 'Release CLI build'
    }
    $binaryToCheck = if ($CliExecutable) { $CliExecutable = [IO.Path]::GetFullPath($CliExecutable); $CliExecutable } else { $cliDll }
    if (-not (Test-Path -LiteralPath $binaryToCheck -PathType Leaf)) { throw "CLI binary missing: $binaryToCheck" }

    $source = Join-Path $fixtureRoot 'source\中文软件资料'
    $sourceConfig = Join-Path $source '配置\设置.json'
    $sourceEmpty = Join-Path $source '空目录\仍为空'
    [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($sourceConfig))
    [void][IO.Directory]::CreateDirectory($sourceEmpty)
    [IO.File]::WriteAllText($sourceConfig, '{"theme":"深色","note":"仅用于隔离 CLI 测试"}', $utf8)
    $largeBytes = New-Object byte[] (4 * 1024 * 1024 + 137)
    (New-Object Random(15027)).NextBytes($largeBytes)
    [IO.File]::WriteAllBytes((Join-Path $source 'large.bin'), $largeBytes)
    [IO.File]::WriteAllBytes((Join-Path $source 'empty.bin'), [byte[]]@())
    $sourceHashes = @{}
    Get-ChildItem -LiteralPath $source -File -Recurse | ForEach-Object {
        $relative = $_.FullName.Substring($source.Length + 1)
        $sourceHashes[$relative] = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
    }

    $planPath = Join-Path $fixtureRoot '计划.json'
    $plan = [ordered]@{
        schemaVersion = '1.0'; kind = 'AppPort.PreviewOnly'; isDemo = $false
        applications = @([ordered]@{
            application = [ordered]@{ id = 'cli-fixture'; name = 'CLI 隔离测试软件'; installLocation = $source }
            strategy = 'Isolated CLI smoke fixture'; migrationVerified = $false; notes = @(); ruleIds = @()
            selectedAssociations = @([ordered]@{
                id = 'cli-data'; label = '隔离资料'; path = $source; portablePath = '{Documents}\ArcaCliFixture'
                kind = 'Directory'; evidenceKind = 'UserAdded'; evidence = 'GUID-owned test fixture'
                availability = 'Present'; category = '程序目录'; registryView = ''
            })
        })
        warnings = @('Only GUID-owned test data; this plan never scans real applications.')
    }
    [IO.File]::WriteAllText($planPath, ($plan | ConvertTo-Json -Depth 20), $utf8)
    $bundle = Join-Path $fixtureRoot '完整备份.arca'
    $rejectedBackup = Join-Path $fixtureRoot 'unconfirmed-backup.arca'
    Invoke-CheckedDotnet @($cliDll, 'backup', $planPath, '--to', $rejectedBackup) 1 'Backup requires --closed'
    Assert-Check (-not (Test-Path -LiteralPath $rejectedBackup)) 'Unconfirmed backup creates no package'
    Invoke-CheckedDotnet @($cliDll, 'backup', $planPath, '--to', $bundle, '--closed') 0 'Real CLI backup'
    Assert-Check (Test-Path -LiteralPath $bundle -PathType Leaf) 'Backup is a single compressed file'
    Assert-Check (@(Get-ChildItem -LiteralPath $fixtureRoot -Directory -Force -Filter '.arca-work-*').Count -eq 0) 'Successful backup removes its temporary workspace'
    Invoke-CheckedDotnet @($cliDll, 'verify', $bundle) 0 'Real CLI package verification'
    $badVerifyTarget = Join-Path $fixtureRoot 'inappropriate-verify-target'
    Invoke-CheckedDotnet @($cliDll, 'verify', $bundle, '--to', $badVerifyTarget) 1 'Verify rejects inappropriate --to'
    Assert-Check (-not (Test-Path -LiteralPath $badVerifyTarget)) 'Invalid verify arguments create no destination'

    $restoreRoot = Join-Path $fixtureRoot '恢复目录'
    Invoke-CheckedDotnet @($cliDll, 'restore', $bundle, '--to', $restoreRoot, '--closed') 0 'Real CLI restore'
    $configs = @(Get-ChildItem -LiteralPath $restoreRoot -Recurse -File -Filter '设置.json')
    Assert-Check ($configs.Count -eq 1) 'Exactly one remapped configuration file exists'
    $restoredConfig = $configs[0].FullName
    $dataTargetRoot = Split-Path -Parent (Split-Path -Parent $restoredConfig)
    Assert-Owned $dataTargetRoot
    foreach ($relative in $sourceHashes.Keys) {
        $restoredFile = Join-Path $dataTargetRoot $relative
        Assert-Check ((Test-Path -LiteralPath $restoredFile -PathType Leaf) -and
            (Get-FileHash -LiteralPath $restoredFile -Algorithm SHA256).Hash -eq $sourceHashes[$relative]) ('Restored SHA256 matches: ' + $relative)
    }
    Assert-Check (Test-Path -LiteralPath (Join-Path $dataTargetRoot '空目录\仍为空') -PathType Container) 'Empty directories survive restore'
    $packageArchive = [IO.Compression.ZipFile]::OpenRead($bundle)
    try {
        $manifestEntry = $packageArchive.GetEntry('bundle.json')
        Assert-Check ($null -ne $manifestEntry) 'ZIP container contains the Arca manifest'
        $reader = [IO.StreamReader]::new($manifestEntry.Open(), $utf8)
        try { $manifestEnvelope = $reader.ReadToEnd() | ConvertFrom-Json }
        finally { $reader.Dispose() }
    }
    finally { $packageArchive.Dispose() }
    $manifest = $utf8.GetString([Convert]::FromBase64String($manifestEnvelope.data)) | ConvertFrom-Json
    Assert-Check ($manifest.state -eq 'Complete' -and $manifest.files.Where({ $_.relativePath -eq 'large.bin' })[0].content.chunks.Count -gt 1) 'Complete package contains chunked data above 4 MiB'

    [IO.File]::WriteAllText($restoredConfig, '{"note":"existing target bytes must survive replacement"}', $utf8)
    $previousHash = (Get-FileHash -LiteralPath $restoredConfig -Algorithm SHA256).Hash
    Invoke-CheckedDotnet @($cliDll, 'restore', $bundle, '--to', $restoreRoot, '--closed', '--replace') 0 'CLI replacement restore'
    Assert-Check ((Get-FileHash -LiteralPath $restoredConfig -Algorithm SHA256).Hash -eq $sourceHashes['配置\设置.json']) 'Replacement restores original configuration bytes'
    $journals = @(Get-ChildItem -LiteralPath (Join-Path $restoreRoot 'Arca-RestoreJournal') -Recurse -File -Filter 'restore-journal.json')
    Assert-Check ($journals.Count -eq 2) 'Each restore retains a separate journal'
    $foundRollback = $false
    $replacementJournal = $null
    foreach ($journalFile in $journals) {
        $journal = Get-Content -LiteralPath $journalFile.FullName -Raw | ConvertFrom-Json
        foreach ($entry in $journal.entries) {
            if ($entry.target -eq $restoredConfig -and $entry.previousCopy) {
                Assert-Owned $entry.previousCopy
                if ((Test-Path -LiteralPath $entry.previousCopy -PathType Leaf) -and
                    (Get-FileHash -LiteralPath $entry.previousCopy -Algorithm SHA256).Hash -eq $previousHash) { $foundRollback = $true; $replacementJournal = $journalFile.FullName }
            }
        }
    }
    Assert-Check $foundRollback 'Rollback copy preserves modified target configuration bytes'

    Invoke-CheckedDotnet @($cliDll, 'rollback', $replacementJournal) 1 'CLI rollback requires --closed'
    Assert-Check ((Get-FileHash -LiteralPath $restoredConfig).Hash -eq $sourceHashes['配置\设置.json']) 'Unconfirmed rollback keeps the restored file'

    # Alter a separate, synthetic journal. A valid entry must not be applied before a bad record is detected.
    $invalidRun = Join-Path (Join-Path $restoreRoot 'Arca-RestoreJournal') ('arca-restore-' + [Guid]::NewGuid().ToString('N'))
    Assert-Owned $invalidRun
    [void][IO.Directory]::CreateDirectory($invalidRun)
    $invalidJournal = Join-Path $invalidRun 'restore-journal.json'
    $otherJournal = ($journals | Where-Object { $_.FullName -ne $replacementJournal }).FullName
    $invalid = Get-Content -LiteralPath $otherJournal -Raw | ConvertFrom-Json
    $invalid.entries[0].target = $sourceConfig
    [IO.File]::WriteAllText($invalidJournal, ($invalid | ConvertTo-Json -Depth 20), $utf8)
    Invoke-CheckedDotnet @($cliDll, 'rollback', $invalidJournal, '--closed') 1 'CLI rejects target outside original extraction tree'
    foreach ($relative in $sourceHashes.Keys) {
        Assert-Check ((Get-FileHash -LiteralPath (Join-Path $dataTargetRoot $relative)).Hash -eq $sourceHashes[$relative]) ('Rejected journal changes no files: ' + $relative)
    }

    Invoke-CheckedDotnet @($cliDll, 'rollback', $replacementJournal, '--closed') 0 'CLI undo of replacement'
    Assert-Check ((Get-FileHash -LiteralPath $restoredConfig).Hash -eq $previousHash) 'Undo restores the exact prior configuration bytes'
    Invoke-CheckedDotnet @($cliDll, 'rollback', $otherJournal, '--closed') 2 'Earlier extraction skips a subsequently modified configuration'
    Assert-Check ((Get-FileHash -LiteralPath $restoredConfig).Hash -eq $previousHash) 'Undo preserves the changed file'
    Assert-Check (-not (Test-Path -LiteralPath (Join-Path $dataTargetRoot 'large.bin'))) 'Undo removes unchanged extracted files'
    foreach ($relative in $sourceHashes.Keys) {
        Assert-Check ((Get-FileHash -LiteralPath (Join-Path $source $relative) -Algorithm SHA256).Hash -eq $sourceHashes[$relative]) ('Source unchanged: ' + $relative)
    }
    Invoke-CheckedDotnet @($cliDll, 'verify', $bundle) 0 'Package still verifies after replacement restore'
    $succeeded = $true
    Write-Output ('PASS CLI smoke integration complete. Fixture: ' + $fixtureRoot)
}
finally {
    $env:DOTNET_CLI_HOME = $oldCliHome
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = $oldTelemetry
    if ($succeeded -and -not $KeepArtifacts -and (Test-Path -LiteralPath $fixtureRoot)) {
        Assert-Owned $fixtureRoot
        $allItems = @((Get-Item -LiteralPath $fixtureRoot)) + @(Get-ChildItem -LiteralPath $fixtureRoot -Recurse -Force)
        foreach ($item in $allItems) {
            Assert-Owned $item.FullName
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Refusing recursive cleanup of redirected fixture content.' }
        }
        Remove-Item -LiteralPath $fixtureRoot -Recurse -Force
        Write-Output 'Removed the exact GUID-owned CLI fixture.'
    }
    elseif (Test-Path -LiteralPath $fixtureRoot) { Write-Output ('Retained CLI fixture and logs for review: ' + $fixtureRoot) }
}
