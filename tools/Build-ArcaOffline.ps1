[CmdletBinding()]
param(
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$RuntimeInstaller
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$version = ([xml](Get-Content -LiteralPath (Join-Path $ProjectRoot 'Directory.Build.props') -Raw)).Project.PropertyGroup.Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid release version.' }
$release = Join-Path $ProjectRoot 'artifacts/releases'
$msi = "Arca-$version-win-x64-Setup.msi"
$sourceMsi = Join-Path $release $msi
$msiHash = (Get-FileHash -LiteralPath $sourceMsi -Algorithm SHA256).Hash
$hashFile = [IO.Path]::ChangeExtension($sourceMsi, 'sha256')
if ([IO.File]::ReadAllText($hashFile).Trim() -ne "$msiHash  $msi") { throw 'MSI checksum mismatch.' }

# Pinned to the Windows Desktop x64 entry in Microsoft's .NET 10 release metadata.
$net = 'windowsdesktop-runtime-10.0.16-win-x64.exe'
$url = "https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/10.0.16/$net"
$netHash = '1e4789b5cae57483bf4f2f1e8fe7580e0fec466fb440eefd39230765b2eed77f32bcbe661ca3bc68450446ffb082798c3e628a0388f53096a738a464bf13d58d'
$stage = Join-Path $ProjectRoot ('artifacts/offline/' + [guid]::NewGuid().ToString('N'))
$base = "Arca-$version-Offline-x64"
$bundle = Join-Path $stage $base
$packages = Join-Path $bundle 'packages'
$null = New-Item -Path $packages -ItemType Directory -Force
$runtime = Join-Path $packages $net
if ($RuntimeInstaller) {
    Copy-Item -LiteralPath $RuntimeInstaller -Destination $runtime
} else {
    Invoke-WebRequest -Uri $url -OutFile $runtime -MaximumRetryCount 3 -ConnectionTimeoutSeconds 30 -OperationTimeoutSeconds 150
}
if ((Get-FileHash -LiteralPath $runtime -Algorithm SHA512).Hash -ne $netHash) { throw 'Invalid Windows Desktop runtime digest.' }
$signature = Get-AuthenticodeSignature -LiteralPath $runtime
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(^|, )O=Microsoft Corporation(,|$)') {
    throw 'Unexpected Windows Desktop runtime signature.'
}
Write-Output "PASS Microsoft Desktop Runtime 10.0.16 x64: SHA-512, Authenticode and publisher"
Copy-Item -LiteralPath $sourceMsi -Destination $packages
Copy-Item -LiteralPath (Join-Path $ProjectRoot LICENSE) -Destination $bundle
$script = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'Offline-Setup.cmd.in'))
$script = $script.Replace('@NET_FILE@',$net).Replace('@NET_HASH@',$netHash).Replace('@ARCA_FILE@',$msi).Replace('@ARCA_HASH@',$msiHash)
$launcher = Join-Path $bundle 'Setup.cmd'
[IO.File]::WriteAllText($launcher, $script.ReplaceLineEndings([Environment]::NewLine), [Text.Encoding]::ASCII)
$guide = @"
栖迁 Arca $version · Windows x64 · MomentumWS

完整解压后双击 Setup.cmd。程序会先检查两个安装文件。缺少 .NET 10 桌面运行时 x64 时，先打开微软安装向导，再安装栖迁。请阅读微软许可，按向导操作。如提示重启，重启后再次运行 Setup.cmd 即可。
若系统限制批处理脚本，可依次打开 packages 中的 $net 和 $msi。
运行时可能需要管理员权限。栖迁按当前用户安装。请保留离线包用于日后修复。

Arca 使用 GPL-3.0-only，许可正文见 LICENSE。Arca 本体尚未签名。
对应源码 https://github.com/MomentumWS/Arca/tree/v$version
微软运行时由 Microsoft Corporation 签名，按微软许可条款单独授权。安装和再分发请遵循相应条款。
微软许可 https://dotnet.microsoft.com/en-us/dotnet_library_license.htm
运行时来源 $url

运行时 SHA-512
$netHash
Arca MSI SHA-256
$msiHash
"@
[IO.File]::WriteAllText((Join-Path $bundle '安装说明.txt'), $guide, [Text.UTF8Encoding]::new($true))

$built = Join-Path $stage ($base + '.zip')
[IO.Compression.ZipFile]::CreateFromDirectory($bundle, $built, [IO.Compression.CompressionLevel]::NoCompression, $true)
$extracted = Join-Path $stage '新电脑 安装检查'
[IO.Compression.ZipFile]::ExtractToDirectory($built, $extracted)
$copy = Join-Path $extracted $base
$files = @(Get-ChildItem -LiteralPath $copy -Recurse -File -Force)
if ($files.Count -ne 5) {throw 'Offline package file count mismatch.'}
foreach ($file in $files) {
    $original = Join-Path $bundle ([IO.Path]::GetRelativePath($copy, $file.FullName))
    if ((Get-FileHash -LiteralPath $original).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { throw "Mismatched $original" }
}

# /check exits before either installer is launched. Exercise the exact distributed launcher.
function Test-ArcaOfflineEntry([int]$Expected, [string]$Description) {
    $PSNativeCommandUseErrorActionPreference = $false
    & (Join-Path $copy 'Setup.cmd') /check
    if ($LASTEXITCODE -ne $Expected) { throw "Offline setup $Description returned $LASTEXITCODE, expected $Expected" }
    Write-Output "PASS Offline setup $Description"
}
if ($env:GITHUB_ACTIONS -eq 'true' -and $env:RUNNER_ENVIRONMENT -eq 'github-hosted') {
    Test-ArcaOfflineEntry 0 'uses installed desktop runtime'
    $savedProgramFiles = $env:ProgramW6432
    $savedNativePath = $env:ProgramFiles
    try {
        $env:ProgramW6432 = $env:ProgramFiles = $stage
        Test-ArcaOfflineEntry 3 'requests bundled runtime for an empty installation root'
    } finally {
        $env:ProgramW6432 = $savedProgramFiles
        $env:ProgramFiles = $savedNativePath
    }
    [IO.File]::AppendAllText((Join-Path $copy "packages/$msi"), 'intentional test corruption')
    Test-ArcaOfflineEntry 2 'rejects a damaged MSI'
}
$final = Join-Path $release ($base + '.zip')
[IO.File]::Move($built, $final, $true)
$hash = (Get-FileHash -LiteralPath $final -Algorithm SHA256).Hash
[IO.File]::WriteAllText($final + '.sha256', "$hash  $base.zip" + [Environment]::NewLine)
Write-Output 'PASS offline archive: 5 verified files'
$global:LASTEXITCODE = 0
