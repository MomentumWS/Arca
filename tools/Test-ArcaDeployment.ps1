[CmdletBinding()]
param([Parameter(Mandatory)][string]$ReleaseDirectory)

$ErrorActionPreference = 'Stop'
$release = (Get-Item -LiteralPath $ReleaseDirectory).FullName
$cli = Join-Path $release 'Arca.Cli.exe'
$desktop = Join-Path $release 'Arca.exe'
$artifacts = [IO.Path]::GetFullPath((Join-Path (Split-Path -Parent $PSScriptRoot) 'artifacts'))
$fixture = Join-Path $artifacts ('deployment-checks_' + [Guid]::NewGuid().ToString('N'))
$working = Join-Path $fixture '独立 工作目录'
$utf8 = [Text.UTF8Encoding]::new($false)
$expectedRules = @(Get-ChildItem -LiteralPath (Join-Path (Split-Path -Parent $PSScriptRoot) 'adapters') -File -Filter '*.json').Count
$allowed = @('Arca.exe','Arca.Cli.exe','app\Arca.dll','app\Arca.Cli.dll','app\AppPort.Core.dll')
$binaries = @(Get-ChildItem -LiteralPath $release -File -Recurse -Force | Where-Object Extension -In '.dll','.exe' |
    ForEach-Object { [IO.Path]::GetRelativePath($release, $_.FullName) })
if (Compare-Object $allowed $binaries) { throw 'The package contains missing or unexpected binaries.' }
if (!(Test-Path -LiteralPath (Join-Path $release 'licenses\dotnet-apphost.txt'))) {throw 'Missing apphost notice.'}
$passed = $false

function Invoke-Cli([string[]]$Arguments, [int]$ExpectedExit) {
    $previousPreference = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $lines = @(& $cli @Arguments 2>&1)
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previousPreference }
    if ($code -ne $ExpectedExit) { throw "Root CLI exit $code, expected $ExpectedExit`: $($lines -join [Environment]::NewLine)" }
    $lines
}

try {
    [void][IO.Directory]::CreateDirectory($working)
    Push-Location -LiteralPath $working
    try {
        $process = Start-Process -FilePath $desktop -ArgumentList '--check-installation' -WorkingDirectory $working -WindowStyle Hidden -PassThru -Wait
        if ($process.ExitCode -ne 0) { throw "Root WPF self-check exit: $($process.ExitCode)" }
        $rules = @(Invoke-Cli @('rules') 0)
        if (-not ($rules -match "共 $expectedRules 条位置规则")) { throw 'Root CLI did not load all bundled rules.' }
        [void](Invoke-Cli @('verify', '不存在 的备份.arca') 1)
        $source = [IO.Directory]::CreateDirectory((Join-Path $working '源 资料')).FullName
        [void][IO.Directory]::CreateDirectory((Join-Path $source '空目录'))
        $sourceFile = Join-Path $source '设置 文档.txt'
        [IO.File]::WriteAllText($sourceFile, 'Owned deployment fixture; 中文与空格路径。', $utf8)
        $sourceHash = (Get-FileHash -LiteralPath $sourceFile -Algorithm SHA256).Hash
        $plan = [ordered]@{
            schemaVersion = '1.0'; kind = 'AppPort.PreviewOnly'; isDemo = $false
            applications = @([ordered]@{
                application = [ordered]@{ id = 'deployment-fixture'; name = '隔离部署检查'; installLocation = $source }
                strategy = 'Owned deployment fixture'; migrationVerified = $false; notes = @(); ruleIds = @()
                selectedAssociations = @([ordered]@{
                    id = 'data'; label = '测试资料'; path = $source; portablePath = $source
                    kind = 'Directory'; evidenceKind = 'UserAdded'; evidence = 'GUID-owned fixture'
                    availability = 'Present'; category = '程序目录'; registryView = ''
                })
            })
            warnings = @('Generated deployment data only; no user application scan.')
        }
        [IO.File]::WriteAllText((Join-Path $working '计划 文件.json'), ($plan | ConvertTo-Json -Depth 20), $utf8)
        [void](Invoke-Cli @('backup', '计划 文件.json', '--to', '单个 备份.arca', '--closed') 0)
        if (-not (Test-Path -LiteralPath (Join-Path $working '单个 备份.arca') -PathType Leaf)) { throw 'Root entry changed the relative output location.' }
        [void](Invoke-Cli @('verify', '单个 备份.arca') 0)
        # RestorePlanner requires an absolute destination; the plan, backup output and bundle arguments above remain relative to the caller.
        [void](Invoke-Cli @('restore', '单个 备份.arca', '--to', (Join-Path $working '恢复 位置'), '--closed') 0)
        $restored = @(Get-ChildItem -LiteralPath (Join-Path $working '恢复 位置') -File -Recurse -Filter '设置 文档.txt')
        if ($restored.Count -ne 1 -or (Get-FileHash -LiteralPath $restored[0].FullName -Algorithm SHA256).Hash -ne $sourceHash -or
            (Get-FileHash -LiteralPath $sourceFile -Algorithm SHA256).Hash -ne $sourceHash) { throw 'Deployment round trip changed source or restored bytes.' }
        $passed = $true
    }
    finally { Pop-Location }
}
finally {
    if ($passed) {
        $resolved = [IO.Path]::GetFullPath($fixture)
        if ([IO.Path]::GetDirectoryName($resolved) -ne $artifacts -or [IO.Path]::GetFileName($resolved) -notmatch '^deployment-checks_[a-f0-9]{32}$') {
            throw 'Refusing cleanup outside this exact deployment fixture.'
        }
        foreach ($item in @((Get-Item -LiteralPath $resolved)) + @(Get-ChildItem -LiteralPath $resolved -Force -Recurse)) {
            if (-not ($item.FullName -eq $resolved -or $item.FullName.StartsWith($resolved + '\', [StringComparison]::OrdinalIgnoreCase)) -or
                ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Refusing cleanup of redirected fixture content.' }
        }
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
    elseif (Test-Path -LiteralPath $fixture) { Write-Output "Retained deployment fixture: $fixture" }
}
if ($passed) {
    Write-Output "PASS framework-dependent package: only five Arca binaries, WPF and $expectedRules rules, CLI round trip and SHA-256."
}
