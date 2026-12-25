[CmdletBinding()]
param([Parameter(Mandatory)][string]$CliExecutable)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if (-not $IsWindows -or $env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or
    $env:GITHUB_REPOSITORY -ne 'MomentumWS/Arca' -or -not $env:GITHUB_RUN_ID) {
    throw 'The isolated portable program check runs on GitHub-hosted Windows only.'
}

# Use only the hosted image's 7-Zip command-line binaries and generated documents.
# Nothing from this temporary fixture is uploaded or bundled with Arca.
$cli = (Get-Item -LiteralPath $CliExecutable).FullName
$tools = Join-Path $env:ProgramFiles '7-Zip'
$root = Join-Path $env:RUNNER_TEMP ('arca-portable-' + [Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $root) { throw 'Expected a fresh temporary directory.' }
$program = Join-Path $root 'Original Program'
$data = Join-Path $root 'User Data'
$target = Join-Path $root '新电脑 提取目录'
$archive = Join-Path $root 'Portable.arca'
$plan = Join-Path $root 'plan.json'
$document = Join-Path $root '迁移 样本.txt'
$null = New-Item -ItemType Directory -Path $program, $data
$hashes = @{}
foreach ($file in '7z.exe', '7z.dll') {
    $source = Join-Path $tools $file
    $hashes[$file] = (Get-FileHash -LiteralPath $source).Hash
    Copy-Item -LiteralPath $source -Destination $program
}
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $tools '7z.exe')).FileVersion
[IO.File]::WriteAllText($document, 'Arca portable app fixture · 中文资料')
$documentHash = (Get-FileHash -LiteralPath $document).Hash
Push-Location -LiteralPath $root
try {
    & (Join-Path $program '7z.exe') a -t7z -mx=1 (Join-Path $data '示例资料.7z') (Split-Path $document -Leaf)
    if ($LASTEXITCODE -ne 0) { throw 'Source program failed to create the test archive.' }
}
finally { Pop-Location }

$selection = @{
    schemaVersion = '1.0'; kind = 'AppPort.PreviewOnly'; isDemo = $false; warnings = @()
    applications = @(@{
        application = @{ id = 'portable-check'; name = '7-Zip CLI'; version = $version; installLocation = $program }
        strategy = 'Hosted program and generated data'; migrationVerified = $false; notes = @(); ruleIds = @()
        selectedAssociations = @(
            @{ id = 'program'; kind = 'Directory'; path = $program; portablePath = '{InstallDir}'; label = '程序'; category = '程序目录'
               evidenceKind = 'UserAdded'; evidence = 'Isolated copy'; availability = 'Present' }
            @{ id = 'data'; kind = 'Directory'; path = $data; portablePath = $data; label = '资料'; category = '用户资料'
               evidenceKind = 'UserAdded'; evidence = 'Synthetic archive'; availability = 'Present' }
        )
    })
}
[IO.File]::WriteAllText($plan, ($selection | ConvertTo-Json -Depth 10))
& $cli backup $plan --to $archive --closed
if ($LASTEXITCODE -ne 0) { throw 'Portable program backup failed.' }
& $cli verify $archive
if ($LASTEXITCODE -ne 0) { throw 'Portable program verification failed.' }
# Move just the two generated source folders inside this exact fresh fixture.
foreach ($folder in $program, $data) {
    if ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($folder)) -ne [IO.Path]::GetFullPath($root) -or
        ((Get-Item -LiteralPath $folder).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Unexpected source folder.'
    }
    Rename-Item -LiteralPath $folder -NewName ((Split-Path $folder -Leaf) + '-retained')
}
& $cli restore $archive --to $target --closed
if ($LASTEXITCODE -ne 0) { throw 'Portable program restore failed.' }
$restored = @(Get-ChildItem -LiteralPath $target -Filter 7z.exe -File -Recurse)
$documents = @(Get-ChildItem -LiteralPath $target -Filter '示例资料.7z' -File -Recurse)
if ($restored.Count -ne 1 -or $documents.Count -ne 1) { throw 'Unexpected restored program or data layout.' }
foreach ($file in $hashes.Keys) {
    $path = Join-Path $restored[0].DirectoryName $file
    if ((Get-FileHash -LiteralPath $path).Hash -ne $hashes[$file]) { throw "Restored $file differs." }
}
$output = Join-Path $root 'Reopened'
& ($restored[0].FullName) x -y "-o$output" $documents[0].FullName
if ($LASTEXITCODE -ne 0 -or (Get-FileHash -LiteralPath (Join-Path $output '迁移 样本.txt')).Hash -ne $documentHash) {
    throw 'The restored program did not recover the original document.'
}
Write-Output "PASS 7-Zip CLI $version restored with its DLL and opened a restored .7z archive. Unicode document SHA-256 matches."
