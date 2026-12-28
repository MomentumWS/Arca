[CmdletBinding()]
param(
    [string]$ProjectRoot = (Split-Path -Parent $PSScriptRoot),
    [string]$ReleaseDirectory
)

# Uses only Windows' msi.dll and makecab.exe. Does not install the product or modify the host registry.
# Schema/UI references: https://learn.microsoft.com/windows/win32/msi/database-tables
# Per-user package: https://learn.microsoft.com/windows/win32/msi/installation-context
$ErrorActionPreference = 'Stop'
$ProjectRoot = [IO.Path]::GetFullPath($ProjectRoot)
$artifacts = Join-Path $ProjectRoot 'artifacts'
if (-not $ReleaseDirectory) {
    $versionProps = [xml](Get-Content -LiteralPath (Join-Path $ProjectRoot 'Directory.Build.props') -Raw)
    $currentVersion = [string]$versionProps.Project.PropertyGroup.Version
    $ReleaseDirectory = Join-Path $artifacts ('releases\Arca-' + $currentVersion + '-win-x64')
}
$release = [IO.Path]::GetFullPath($ReleaseDirectory).TrimEnd('\')
$entry = Join-Path $release 'Arca.exe'
$version = [Diagnostics.FileVersionInfo]::GetVersionInfo($entry).ProductVersion
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Release version must have three numeric fields.' }
$parts = $version.Split('.') | ForEach-Object { [int]$_ }
if ($parts[0] -gt 255 -or $parts[1] -gt 255 -or $parts[2] -gt 65535) { throw 'Version exceeds Windows Installer limits.' }
foreach ($name in @('app\Arca.dll', 'app\Arca.Cli.dll', 'app\AppPort.Core.dll')) {
    if ([Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $release $name)).ProductVersion -ne $version) { throw "Mixed release versions: $name" }
}

function Assert-Artifact([string]$Path) {
    $current = [IO.Path]::GetFullPath($Path)
    if (-not $current.StartsWith($artifacts + '\', [StringComparison]::OrdinalIgnoreCase)) { throw "Path must be inside artifacts: $current" }
    while ($true) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Reparse point is not allowed: $current" }
        if($current.Equals($artifacts,[StringComparison]::OrdinalIgnoreCase)) {break}
        $current = Split-Path -Parent $current
    }
}
Assert-Artifact $release
$baseName = 'Arca-' + $version + '-win-x64-Setup'
$msi = Join-Path $artifacts ('releases\' + $baseName + '.msi')
$work = Join-Path $artifacts ('installer\build-' + [Guid]::NewGuid().ToString('N'))
$candidate = Join-Path $work ($baseName + '.msi')
Assert-Artifact $msi
Assert-Artifact $work
[void][IO.Directory]::CreateDirectory((Join-Path $work 'payload'))

if (-not ('ArcaInstaller.Native' -as [type])) {
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Text;
using System.Runtime.InteropServices;
namespace ArcaInstaller {
 public static class Native {
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiOpenDatabaseW(string path, IntPtr mode, out uint db);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiDatabaseOpenViewW(uint db, string query, out uint view);
  [DllImport("msi.dll")] static extern uint MsiViewExecute(uint view, uint record);
  [DllImport("msi.dll")] static extern uint MsiViewFetch(uint view, out uint record);
  [DllImport("msi.dll")] static extern uint MsiViewModify(uint view, int mode, uint record);
  [DllImport("msi.dll")] public static extern uint MsiCloseHandle(uint handle);
  [DllImport("msi.dll")] static extern uint MsiCreateRecord(uint fields);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiRecordSetStringW(uint record,uint field,string value);
  [DllImport("msi.dll")] static extern uint MsiRecordSetInteger(uint record,uint field,int value);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiRecordGetStringW(uint record,uint field,StringBuilder value,ref uint size);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiRecordSetStreamW(uint record,uint field,string path);
  [DllImport("msi.dll")] static extern uint MsiRecordReadStream(uint record,uint field,byte[] buffer,ref uint size);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] public static extern uint MsiDatabaseImportW(uint db,string folder,string file);
  [DllImport("msi.dll")] public static extern uint MsiDatabaseCommit(uint db);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiGetSummaryInformationW(uint db,string path,uint count,out uint summary);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiSummaryInfoSetPropertyW(uint summary,uint id,uint type,int value,IntPtr time,string text);
  [DllImport("msi.dll")] static extern uint MsiSummaryInfoPersist(uint summary);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiGetFileHashW(string path,uint options,ref HashInfo info);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiOpenPackageExW(string path,uint options,out uint session);
  [DllImport("msi.dll")] static extern uint MsiSetInternalUI(uint level,ref IntPtr owner);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiDoActionW(uint session,string action);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiGetPropertyW(uint session,string property,StringBuilder value,ref uint size);
  [DllImport("msi.dll", CharSet=CharSet.Unicode)] static extern uint MsiEnableLogW(uint mode,string path,uint attributes);
  [StructLayout(LayoutKind.Sequential)] struct HashInfo { public uint Size; public int A,B,C,D; }
  public static void Check(uint result,string operation) { if(result!=0) throw new InvalidOperationException(operation+" failed: Windows Installer error "+result); }
  public static void Sql(uint db,string query) { uint v; Check(MsiDatabaseOpenViewW(db,query,out v),query); try {Check(MsiViewExecute(v,0),query);}finally{MsiCloseHandle(v);} }
  public static void Insert(uint db,string table,string[] columns,object[] values) {
   string[] q=new string[columns.Length]; for(int i=0;i<q.Length;i++) q[i]="?";
   for(int i=0;i<columns.Length;i++) columns[i]="`"+columns[i]+"`";
   uint view,record=0; string sql="INSERT INTO `"+table+"` ("+string.Join(",",columns)+") VALUES ("+string.Join(",",q)+")";
   Check(MsiDatabaseOpenViewW(db,sql,out view),sql);
   try { record=MsiCreateRecord((uint)values.Length); for(uint i=0;i<values.Length;i++) if(values[i]!=null) {
     if(values[i] is int) Check(MsiRecordSetInteger(record,i+1,(int)values[i]),"integer");
     else Check(MsiRecordSetStringW(record,i+1,Convert.ToString(values[i],System.Globalization.CultureInfo.InvariantCulture)),"string");
    } Check(MsiViewExecute(view,record),"insert "+table);
   } finally { if(record!=0)MsiCloseHandle(record); MsiCloseHandle(view); }
  }
  public static void Stream(uint db,string table,string name,string path) {
   uint view,rec=0; Check(MsiDatabaseOpenViewW(db,"SELECT `Name`,`Data` FROM `"+table+"`",out view),"open stream");
   try {Check(MsiViewExecute(view,0),"execute stream"); rec=MsiCreateRecord(2);Check(MsiRecordSetStringW(rec,1,name),"stream name");Check(MsiRecordSetStreamW(rec,2,path),"stream path");Check(MsiViewModify(view,1,rec),"insert stream");}
   finally {if(rec!=0)MsiCloseHandle(rec);MsiCloseHandle(view);}
  }
  public static void ExtractStream(uint db,string name,string path) {
   uint view,rec=0; Check(MsiDatabaseOpenViewW(db,"SELECT `Data` FROM `_Streams` WHERE `Name`='"+name+"'",out view),"read stream");
   try {Check(MsiViewExecute(view,0),"stream execute");Check(MsiViewFetch(view,out rec),"stream fetch");using(var f=File.Create(path)){byte[] b=new byte[65536];while(true){uint n=(uint)b.Length;Check(MsiRecordReadStream(rec,1,b,ref n),"read cabinet");if(n==0)break;f.Write(b,0,(int)n);}}}
   finally {if(rec!=0)MsiCloseHandle(rec);MsiCloseHandle(view);}
  }
  public static string[][] Rows(uint db,string query,int fields) {
   var rows=new System.Collections.Generic.List<string[]>();uint view;Check(MsiDatabaseOpenViewW(db,query,out view),query);
   try {Check(MsiViewExecute(view,0),query);while(true){uint rec;uint result=MsiViewFetch(view,out rec);if(result==259)break;Check(result,"fetch row");try{var row=new string[fields];for(uint i=0;i<fields;i++){uint n=0;MsiRecordGetStringW(rec,i+1,null,ref n);var b=new StringBuilder((int)n+1);n++;Check(MsiRecordGetStringW(rec,i+1,b,ref n),"read field");row[i]=b.ToString();}rows.Add(row);}finally{MsiCloseHandle(rec);}}}finally{MsiCloseHandle(view);}return rows.ToArray();
  }
  public static void Summary(uint db,string packageCode,string version) {
   uint s;Check(MsiGetSummaryInformationW(db,null,20,out s),"summary");
   try {SetSummary(s,1,2,936,null);SetSummary(s,2,30,0,"Installation Database");SetSummary(s,3,30,0,"Arca "+version);SetSummary(s,4,30,0,"MomentumWS");SetSummary(s,7,30,0,"x64;2052");SetSummary(s,9,30,0,packageCode);SetSummary(s,14,3,500,null);SetSummary(s,15,3,10,null);SetSummary(s,18,30,0,"Arca native Windows Installer builder");SetSummary(s,19,3,2,null);Check(MsiSummaryInfoPersist(s),"summary persist");}finally{MsiCloseHandle(s);}
  }
  static void SetSummary(uint s,uint id,uint type,int number,string text){Check(MsiSummaryInfoSetPropertyW(s,id,type,number,IntPtr.Zero,text),"summary property "+id);}
  public static int[] FileHash(string path){var h=new HashInfo();h.Size=20;Check(MsiGetFileHashW(path,0,ref h),"file hash");return new[]{h.A,h.B,h.C,h.D};}
  public static string[] Preflight(string path,string log) {
   uint session=0;IntPtr owner=IntPtr.Zero;uint previous=MsiSetInternalUI(2,ref owner);
   try {
    Check(MsiEnableLogW(0x1fff,log,0),"enable preflight log");Check(MsiOpenPackageExW(path,1,out session),"open package for non-installing preflight");
    // Deliberate allowlist: no ExecuteAction, InstallInitialize or any target-writing action is ever run.
    foreach(string action in new[]{"FindRelatedProducts","AppSearch","LaunchConditions","CostInitialize","FileCost","CostFinalize","SetARPInstallLocation"})Check(MsiDoActionW(session,action),"preflight "+action);
    var result=new string[4];int index=0;foreach(string property in new[]{"ProductVersion","ARCAWINDOWSBUILD","INSTALLDIR","ARPINSTALLLOCATION"}){uint n=0;MsiGetPropertyW(session,property,null,ref n);var b=new StringBuilder((int)n+1);n++;Check(MsiGetPropertyW(session,property,b,ref n),"get "+property);result[index++]=b.ToString();}return result;
   } finally {if(session!=0)MsiCloseHandle(session);MsiEnableLogW(0,null,0);MsiSetInternalUI(previous,ref owner);}
  }
 }
}
'@
}

function Stable-Id([string]$Value) {
    $hash = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes('Arca.NativeMsi.v1|' + $Value.ToLowerInvariant()))
    $bytes = [byte[]]$hash[0..15]
    return '{' + ([Guid]::new($bytes)).ToString().ToUpperInvariant() + '}'
}
function Add-Row([string]$Table, [string[]]$Columns, [object[]]$Values) { [ArcaInstaller.Native]::Insert($script:db, $Table, $Columns, $Values) }
function Property([string]$Name,[string]$Value) { Add-Row 'Property' @('Property','Value') @($Name,$Value) }
function Add-Sequence([string]$Table,[string]$Action,[string]$Condition,[int]$Number) { Add-Row $Table @('Action','Condition','Sequence') @($Action,$Condition,$Number) }
function Event([string]$Dialog,[string]$Control,[string]$Name,[string]$Argument,[int]$Order=1,[string]$Condition='1') { Add-Row 'ControlEvent' @('Dialog_','Control_','Event','Argument','Condition','Ordering') @($Dialog,$Control,$Name,$Argument,$Condition,$Order) }
function Control([string]$Dialog,[string]$Name,[string]$Type,[int]$X,[int]$Y,[int]$Width,[int]$Height,[string]$Text,[string]$Next=$null,[string]$Property=$null,[int]$Attributes=3) { Add-Row 'Control' @('Dialog_','Control','Type','X','Y','Width','Height','Attributes','Property','Text','Control_Next') @($Dialog,$Name,$Type,$X,$Y,$Width,$Height,$Attributes,$Property,$Text,$Next) }
function Dialog([string]$Name,[string]$Title,[string]$First,[string]$Default,[string]$Cancel,[int]$Attributes=3) { Add-Row 'Dialog' @('Dialog','HCentering','VCentering','Width','Height','Attributes','Title','Control_First','Control_Default','Control_Cancel') @($Name,50,50,400,290,$Attributes,'[ProductName] 安装向导',$First,$Default,$Cancel); Control $Name 'Heading' 'Text' 22 18 356 32 ('{\Title}' + $Title); Control $Name 'Line' 'Line' 0 244 400 1 $null }
function Cancel([string]$Name,[string]$NextTarget='Next') { Control $Name 'Cancel' 'PushButton' 316 258 65 20 '取消' $NextTarget; Event $Name 'Cancel' 'SpawnDialog' 'CancelDlg' }
function Footer([string]$Name,[string]$Back,[string]$NextText,[string]$BackCondition='1',[string]$First='Back') { Control $Name 'Back' 'PushButton' 170 258 65 20 '< 上一步' 'Next'; Control $Name 'Next' 'PushButton' 240 258 65 20 $NextText 'Cancel'; Cancel $Name $First; Event $Name 'Back' 'NewDialog' $Back 1 $BackCondition }

$db = [uint32]0
$checks = [Collections.Generic.List[string]]::new()
try {
    # Enumerate only the organized, allowlisted release. Never consume a user's working backup directories.
    $allowedRoots = @('app','docs','licenses')
    $permittedBinaries = @('Arca.exe','Arca.Cli.exe','app\Arca.dll','app\Arca.Cli.dll','app\AppPort.Core.dll')
    $binaryPaths = @(Get-ChildItem -LiteralPath $release -Recurse -Force -File | Where-Object Extension -In '.exe','.dll' |
        ForEach-Object { [IO.Path]::GetRelativePath($release, $_.FullName) })
    if (Compare-Object $permittedBinaries $binaryPaths) {throw 'Unexpected or missing binaries in framework-dependent MSI.'}
    foreach ($item in Get-ChildItem -LiteralPath $release -Force) {
        Assert-Artifact $item.FullName
        if ($item.PSIsContainer) { if ($item.Name -notin $allowedRoots) { throw "Unexpected release directory: $($item.Name)" } }
        elseif ($item.Name -notin @('Arca.exe','Arca.Cli.exe','README.md','LICENSE','开始使用.txt')) { throw "Unexpected release root file: $($item.Name)" }
    }
    $files = @(Get-ChildItem -LiteralPath $release -File -Recurse -Force | Sort-Object FullName)
    if ($files.Count -lt 10) { throw 'Release is incomplete.' }
    [ArcaInstaller.Native]::Check([ArcaInstaller.Native]::MsiOpenDatabaseW($candidate,[IntPtr]3,[ref]$db),'create database')
    # Set the database's legacy string code page before writing localized strings; all API calls remain Unicode.
    [IO.File]::WriteAllText((Join-Path $work 'codepage.idt'), "`r`n`r`n936`t_ForceCodepage`r`n", [Text.Encoding]::ASCII)
    [ArcaInstaller.Native]::Check([ArcaInstaller.Native]::MsiDatabaseImportW($db,$work,'codepage.idt'),'database code page')
    $schemas = @(
      'CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(0) LOCALIZABLE PRIMARY KEY `Property`)',
      'CREATE TABLE `Directory` (`Directory` CHAR(72) NOT NULL, `Directory_Parent` CHAR(72), `DefaultDir` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Directory`)',
      'CREATE TABLE `Component` (`Component` CHAR(72) NOT NULL, `ComponentId` CHAR(38), `Directory_` CHAR(72) NOT NULL, `Attributes` SHORT NOT NULL, `Condition` CHAR(255), `KeyPath` CHAR(72) PRIMARY KEY `Component`)',
      'CREATE TABLE `Feature` (`Feature` CHAR(38) NOT NULL, `Feature_Parent` CHAR(38), `Title` CHAR(64) LOCALIZABLE, `Description` CHAR(255) LOCALIZABLE, `Display` SHORT, `Level` SHORT NOT NULL, `Directory_` CHAR(72), `Attributes` SHORT NOT NULL PRIMARY KEY `Feature`)',
      'CREATE TABLE `FeatureComponents` (`Feature_` CHAR(38) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Feature_`, `Component_`)',
      'CREATE TABLE `File` (`File` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL LOCALIZABLE, `FileSize` LONG NOT NULL, `Version` CHAR(72), `Language` CHAR(20), `Attributes` SHORT, `Sequence` LONG NOT NULL PRIMARY KEY `File`)',
      'CREATE TABLE `MsiFileHash` (`File_` CHAR(72) NOT NULL, `Options` SHORT NOT NULL, `HashPart1` LONG NOT NULL, `HashPart2` LONG NOT NULL, `HashPart3` LONG NOT NULL, `HashPart4` LONG NOT NULL PRIMARY KEY `File_`)',
      'CREATE TABLE `Media` (`DiskId` SHORT NOT NULL, `LastSequence` LONG NOT NULL, `DiskPrompt` CHAR(64) LOCALIZABLE, `Cabinet` CHAR(255), `VolumeLabel` CHAR(32), `Source` CHAR(72) PRIMARY KEY `DiskId`)',
      'CREATE TABLE `Registry` (`Registry` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL LOCALIZABLE, `Name` CHAR(255) LOCALIZABLE, `Value` CHAR(0) LOCALIZABLE, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Registry`)',
      'CREATE TABLE `Shortcut` (`Shortcut` CHAR(72) NOT NULL, `Directory_` CHAR(72) NOT NULL, `Name` CHAR(128) NOT NULL LOCALIZABLE, `Component_` CHAR(72) NOT NULL, `Target` CHAR(255), `Arguments` CHAR(255), `Description` CHAR(255) LOCALIZABLE, `Hotkey` SHORT, `Icon_` CHAR(72), `IconIndex` SHORT, `ShowCmd` SHORT, `WkDir` CHAR(72) PRIMARY KEY `Shortcut`)',
      'CREATE TABLE `RemoveFile` (`FileKey` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) LOCALIZABLE, `DirProperty` CHAR(72) NOT NULL, `InstallMode` SHORT NOT NULL PRIMARY KEY `FileKey`)',
      'CREATE TABLE `Icon` (`Name` CHAR(72) NOT NULL, `Data` OBJECT NOT NULL PRIMARY KEY `Name`)',
      'CREATE TABLE `Upgrade` (`UpgradeCode` CHAR(38) NOT NULL, `VersionMin` CHAR(20), `VersionMax` CHAR(20), `Language` CHAR(255), `Attributes` LONG NOT NULL, `Remove` CHAR(255), `ActionProperty` CHAR(72) NOT NULL PRIMARY KEY `UpgradeCode`, `VersionMin`, `VersionMax`, `Language`, `Attributes`)',
      'CREATE TABLE `AppSearch` (`Property` CHAR(72) NOT NULL, `Signature_` CHAR(72) NOT NULL PRIMARY KEY `Property`, `Signature_`)',
      'CREATE TABLE `Signature` (`Signature` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL, `MinVersion` CHAR(20), `MaxVersion` CHAR(20), `MinSize` LONG, `MaxSize` LONG, `MinDate` LONG, `MaxDate` LONG, `Languages` CHAR(255) PRIMARY KEY `Signature`)',
      'CREATE TABLE `CreateFolder` (`Directory_` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL PRIMARY KEY `Directory_`, `Component_`)',
      'CREATE TABLE `Condition` (`Feature_` CHAR(38) NOT NULL, `Level` SHORT NOT NULL, `Condition` CHAR(255) NOT NULL PRIMARY KEY `Feature_`, `Level`)',
      'CREATE TABLE `RegLocator` (`Signature_` CHAR(72) NOT NULL, `Root` SHORT NOT NULL, `Key` CHAR(255) NOT NULL, `Name` CHAR(255), `Type` SHORT PRIMARY KEY `Signature_`)',
      'CREATE TABLE `LaunchCondition` (`Condition` CHAR(255) NOT NULL, `Description` CHAR(255) NOT NULL LOCALIZABLE PRIMARY KEY `Condition`)',
      'CREATE TABLE `CustomAction` (`Action` CHAR(72) NOT NULL, `Type` SHORT NOT NULL, `Source` CHAR(72), `Target` CHAR(255) PRIMARY KEY `Action`)',
      'CREATE TABLE `InstallExecuteSequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)',
      'CREATE TABLE `InstallUISequence` (`Action` CHAR(72) NOT NULL, `Condition` CHAR(255), `Sequence` SHORT PRIMARY KEY `Action`)',
      'CREATE TABLE `Dialog` (`Dialog` CHAR(72) NOT NULL, `HCentering` SHORT NOT NULL, `VCentering` SHORT NOT NULL, `Width` SHORT NOT NULL, `Height` SHORT NOT NULL, `Attributes` LONG, `Title` CHAR(128) LOCALIZABLE, `Control_First` CHAR(50) NOT NULL, `Control_Default` CHAR(50), `Control_Cancel` CHAR(50) PRIMARY KEY `Dialog`)',
      'CREATE TABLE `Control` (`Dialog_` CHAR(72) NOT NULL, `Control` CHAR(50) NOT NULL, `Type` CHAR(20) NOT NULL, `X` SHORT NOT NULL, `Y` SHORT NOT NULL, `Width` SHORT NOT NULL, `Height` SHORT NOT NULL, `Attributes` LONG, `Property` CHAR(72), `Text` CHAR(0) LOCALIZABLE, `Control_Next` CHAR(50), `Help` CHAR(50) LOCALIZABLE PRIMARY KEY `Dialog_`, `Control`)',
      'CREATE TABLE `ControlEvent` (`Dialog_` CHAR(72) NOT NULL, `Control_` CHAR(50) NOT NULL, `Event` CHAR(50) NOT NULL, `Argument` CHAR(255) NOT NULL LOCALIZABLE, `Condition` CHAR(255), `Ordering` SHORT PRIMARY KEY `Dialog_`, `Control_`, `Event`, `Argument`, `Condition`)',
      'CREATE TABLE `EventMapping` (`Dialog_` CHAR(72) NOT NULL, `Control_` CHAR(50) NOT NULL, `Event` CHAR(50) NOT NULL, `Attribute` CHAR(50) NOT NULL PRIMARY KEY `Dialog_`, `Control_`, `Event`)',
      'CREATE TABLE `TextStyle` (`TextStyle` CHAR(72) NOT NULL, `FaceName` CHAR(32) NOT NULL, `Size` SHORT NOT NULL, `Color` LONG, `StyleBits` SHORT PRIMARY KEY `TextStyle`)',
      'CREATE TABLE `ActionText` (`Action` CHAR(72) NOT NULL, `Description` CHAR(64) LOCALIZABLE, `Template` CHAR(128) LOCALIZABLE PRIMARY KEY `Action`)',
      'CREATE TABLE `ListBox` (`Property` CHAR(72) NOT NULL, `Order` SHORT NOT NULL, `Value` CHAR(64) NOT NULL, `Text` CHAR(64) LOCALIZABLE PRIMARY KEY `Property`, `Order`)'
    )
    foreach ($schema in $schemas) { [ArcaInstaller.Native]::Sql($db,$schema) }
    $upgradeCode = Stable-Id 'upgrade/x64/current-user'
    $productCode = Stable-Id ('product/x64/current-user/' + $version)
    $packageCode = '{' + [Guid]::NewGuid().ToString().ToUpperInvariant() + '}'
    foreach ($p in @{
        ProductName='栖迁 Arca';ProductVersion=$version;ProductLanguage='2052';Manufacturer='MomentumWS';ProductCode=$productCode;UpgradeCode=$upgradeCode;
        INSTALLLEVEL='1';DefaultUIFont='Body';ARPPRODUCTICON='Arca.ico';ARPNOMODIFY='1';
        SecureCustomProperties='ARCAOLDERPRODUCTS;ARCANEWERPRODUCTS;INSTALLDIR';ErrorDialog='ErrorDlg';MSIFASTINSTALL='1'
    }.GetEnumerator()) { Property $p.Key $p.Value }
    Add-Row 'Directory' @('Directory','Directory_Parent','DefaultDir') @('TARGETDIR',$null,'SourceDir')
    Add-Row 'Directory' @('Directory','Directory_Parent','DefaultDir') @('LocalAppDataFolder','TARGETDIR','.')
    Add-Row 'Directory' @('Directory','Directory_Parent','DefaultDir') @('UserPrograms','LocalAppDataFolder','Programs')
    Add-Row 'Directory' @('Directory','Directory_Parent','DefaultDir') @('INSTALLDIR','UserPrograms','Arca')
    Add-Row 'Directory' @('Directory','Directory_Parent','DefaultDir') @('ProgramMenuFolder','TARGETDIR','.')
    Add-Row 'Directory' @('Directory','Directory_Parent','DefaultDir') @('ArcaMenu','ProgramMenuFolder','Arca')
    $directories = @{ ''='INSTALLDIR' }
    $directoryNumber=0
    foreach ($dir in Get-ChildItem -LiteralPath $release -Directory -Recurse | Sort-Object { $_.FullName.Length },FullName) {
        Assert-Artifact $dir.FullName
        $relative = [IO.Path]::GetRelativePath($release,$dir.FullName)
        $parentRelative = [IO.Path]::GetRelativePath($release,$dir.Parent.FullName)
        if ($parentRelative -eq '.') { $parentRelative='' }
        $directoryNumber++
        $id = 'D' + $directoryNumber.ToString('D5')
        $directories[$relative]=$id
        Add-Row 'Directory' @('Directory','Directory_Parent','DefaultDir') @($id,$directories[$parentRelative],('D'+$directoryNumber.ToString('D5')+'|'+$dir.Name))
    }
    Add-Row 'Feature' @('Feature','Title','Description','Display','Level','Directory_','Attributes') @('Arca','栖迁 Arca','软件迁移与数据保全',1,1,'INSTALLDIR',0)
    $manifest = [Collections.Generic.List[object]]::new()
    $ddf=[Collections.Generic.List[string]]::new()
    foreach($line in @('.OPTION EXPLICIT','.Set Cabinet=ON','.Set Compress=ON','.Set CompressionType=LZX','.Set CompressionMemory=21','.Set MaxDiskSize=0','.Set CabinetNameTemplate=payload.cab','.Set DiskDirectoryTemplate=.','.Set InfFileName=NUL','.Set RptFileName=NUL')) { $ddf.Add($line) }
    $sequenceNumber=0
    $mainFile=$null
    $createdFolders=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach($file in $files) {
        Assert-Artifact $file.FullName
        $relative=[IO.Path]::GetRelativePath($release,$file.FullName)
        if ($file.Extension -eq '.arca' -or $relative -match '(^|\\)(test|vm-debug|Journal|backup)(\\|$)') { throw "Unexpected backup/test content: $relative" }
        $sequenceNumber++
        $id='F'+$sequenceNumber.ToString('D6')
        $component='C'+$sequenceNumber.ToString('D6')
        $reg='R'+$sequenceNumber.ToString('D6')
        $relativeDirectory=[IO.Path]::GetRelativePath($release,$file.DirectoryName)
        if($relativeDirectory -eq '.') {$relativeDirectory=''}
        Add-Row 'Component' @('Component','ComponentId','Directory_','Attributes','KeyPath') @($component,(Stable-Id ('component/'+$relative)),$directories[$relativeDirectory],260,$reg)
        Add-Row 'Registry' @('Registry','Root','Key','Name','Value','Component_') @($reg,1,'Software\Arca\Installer\Components',(Stable-Id ('file/'+$relative)),$version,$component)
        Add-Row 'FeatureComponents' @('Feature_','Component_') @('Arca',$component)
        if($createdFolders.Add($directories[$relativeDirectory])) {Add-Row 'CreateFolder' @('Directory_','Component_') @($directories[$relativeDirectory],$component)}
        $fileVersion=[Diagnostics.FileVersionInfo]::GetVersionInfo($file.FullName).FileVersion
        if($fileVersion -notmatch '^\d+(\.\d+){1,3}$' -or @($fileVersion.Split('.') | Where-Object {[int64]$_ -gt 65535}).Count -gt 0) { $fileVersion=$null }
        Add-Row 'File' @('File','Component_','FileName','FileSize','Version','Attributes','Sequence') @($id,$component,($id+'|'+$file.Name),[int]$file.Length,$fileVersion,16384,$sequenceNumber)
        if(-not $fileVersion) { $h=[ArcaInstaller.Native]::FileHash($file.FullName);Add-Row 'MsiFileHash' @('File_','Options','HashPart1','HashPart2','HashPart3','HashPart4') @($id,0,$h[0],$h[1],$h[2],$h[3]) }
        $sourceHash=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
        $staged=Join-Path $work ('payload\'+$id)
        Copy-Item -LiteralPath $file.FullName -Destination $staged
        if((Get-FileHash -LiteralPath $staged -Algorithm SHA256).Hash -ne $sourceHash) {throw "Staged file differs: $relative"}
        # ASCII relative aliases keep makecab's DDF independent of source path names and system ANSI code page.
        $ddf.Add('"payload\'+$id+'" '+$id)
        $manifest.Add([pscustomobject]@{Id=$id;Path=$relative;Length=$file.Length;SHA256=$sourceHash;Component=$component;Directory=$directories[$relativeDirectory]})
        if($relative -eq 'Arca.exe') {$mainFile=$id}
    }
    if(-not $mainFile) {throw 'Arca.exe entry point is missing.'}
    Add-Row 'Component' @('Component','ComponentId','Directory_','Attributes','KeyPath') @('Integration',(Stable-Id 'component/integration'),'INSTALLDIR',260,'InstallLocation')
    Add-Row 'FeatureComponents' @('Feature_','Component_') @('Arca','Integration')
    Add-Row 'CreateFolder' @('Directory_','Component_') @('ArcaMenu','Integration')
    Add-Row 'Registry' @('Registry','Root','Key','Name','Value','Component_') @('InstallLocation',1,'Software\Arca\Installer','InstallDir','[INSTALLDIR]','Integration')
    Add-Row 'Shortcut' @('Shortcut','Directory_','Name','Component_','Target','Description','Icon_','IconIndex','ShowCmd','WkDir') @('ArcaShortcut','ArcaMenu','Arca|栖迁 Arca','Integration',('[#'+$mainFile+']'),'软件迁移与数据保全','Arca.ico',0,1,'INSTALLDIR')
    Add-Row 'RemoveFile' @('FileKey','Component_','DirProperty','InstallMode') @('ArcaMenuFolder','Integration','ArcaMenu',2)
    [ArcaInstaller.Native]::Stream($db,'Icon','Arca.ico',(Join-Path $ProjectRoot 'src\AppPort.Desktop\Assets\Arca.ico'))
    Add-Row 'AppSearch' @('Property','Signature_') @('INSTALLDIR','PreviousInstallDir')
    Add-Row 'RegLocator' @('Signature_','Root','Key','Name','Type') @('PreviousInstallDir',1,'Software\Arca\Installer','InstallDir',18)
    Add-Row 'AppSearch' @('Property','Signature_') @('ARCAWINDOWSBUILD','WindowsBuild')
    Add-Row 'RegLocator' @('Signature_','Root','Key','Name','Type') @('WindowsBuild',2,'Software\Microsoft\Windows NT\CurrentVersion','CurrentBuildNumber',18)
    Add-Row 'Upgrade' @('UpgradeCode','VersionMax','Attributes','ActionProperty') @($upgradeCode,$version,1,'ARCAOLDERPRODUCTS')
    Add-Row 'Upgrade' @('UpgradeCode','VersionMin','Attributes','ActionProperty') @($upgradeCode,$version,2,'ARCANEWERPRODUCTS')
    Add-Row 'LaunchCondition' @('Condition','Description') @('NOT ALLUSERS','此安装包为当前用户安装。请勿设置 ALLUSERS；默认位置是当前用户的 Programs 目录。')
    Add-Row 'LaunchCondition' @('Condition','Description') @('Installed OR (VersionNT64 AND ARCAWINDOWSBUILD >= 17763)','栖迁 Arca 需要 64 位 Windows 10（1809 或更高版本）或 Windows 11。')
    Add-Row 'LaunchCondition' @('Condition','Description') @('Installed OR NOT ARCANEWERPRODUCTS','已经安装相同或更新版本的栖迁 Arca。请在 Windows 程序列表中修复或卸载现有版本。')
    # Property.Value is plain text. Built-in type 51 formats the resolved directory after costing;
    # this action sets a session property only and does not load or execute custom code.
    Add-Row 'CustomAction' @('Action','Type','Source','Target') @('SetARPInstallLocation',51,'ARPINSTALLLOCATION','[INSTALLDIR]')

    foreach($style in @(@('Body','Microsoft YaHei UI',9,0,0),@('Title','Microsoft YaHei UI',16,6701322,1),@('Small','Microsoft YaHei UI',8,7368816,0))) { Add-Row 'TextStyle' @('TextStyle','FaceName','Size','Color','StyleBits') $style }
    Dialog 'WelcomeDlg' '欢迎安装栖迁 Arca' 'Next' 'Next' 'Cancel'
    Control 'WelcomeDlg' 'Body' 'Text' 22 70 356 100 "软件迁移与数据保全`r`n`r`n安装版本：[ProductVersion]（64 位）`r`n安装范围：仅当前 Windows 用户`r`n`r`n运行需要微软 .NET 10 桌面运行时（x64），请从微软官网下载。"
    Control 'WelcomeDlg' 'Hint' 'Text' 22 202 356 24 '{\Small}运行时下载  dotnet.microsoft.com/download/dotnet/10.0'
    Control 'WelcomeDlg' 'Next' 'PushButton' 240 258 65 20 '下一步 >' 'Cancel';Cancel 'WelcomeDlg';Event 'WelcomeDlg' 'Next' 'NewDialog' 'InstallDirDlg'
    Dialog 'InstallDirDlg' '选择安装位置' 'PathLabel' 'Next' 'Cancel'
    Control 'InstallDirDlg' 'Body' 'Text' 22 60 356 40 '软件安装到当前用户目录。你也可以输入其他有写入权限的专用目录。'
    Control 'InstallDirDlg' 'PathLabel' 'Text' 22 111 356 16 '安装目录：' 'Path'
    Control 'InstallDirDlg' 'Path' 'PathEdit' 22 132 356 22 $null 'Browse' 'INSTALLDIR' 7
    Control 'InstallDirDlg' 'Browse' 'PushButton' 288 165 90 21 '浏览目录…' 'Back';Event 'InstallDirDlg' 'Browse' 'SpawnDialog' 'BrowseDlg'
    Control 'InstallDirDlg' 'Hint' 'Text' 22 206 356 25 '{\Small}安装目录仅存放程序文件；请把 .arca 备份保存到其他目录。'
    Footer 'InstallDirDlg' 'WelcomeDlg' '下一步 >' '1' 'PathLabel';Event 'InstallDirDlg' 'Next' 'SetTargetPath' 'INSTALLDIR' 1;Event 'InstallDirDlg' 'Next' 'NewDialog' 'ReadyDlg' 2
    Dialog 'BrowseDlg' '选择文件夹' 'PathLabel' 'OK' 'Cancel'
    Control 'BrowseDlg' 'Folders' 'DirectoryList' 22 62 356 125 '文件夹' 'PathLabel' 'INSTALLDIR' 7
    Control 'BrowseDlg' 'PathLabel' 'Text' 22 197 356 14 '完整路径：' 'Path'
    Control 'BrowseDlg' 'Path' 'PathEdit' 22 216 356 22 $null 'Up' 'INSTALLDIR' 7
    Control 'BrowseDlg' 'Up' 'PushButton' 22 258 65 20 '上一级' 'OK';Event 'BrowseDlg' 'Up' 'DirectoryListUp' '0'
    Control 'BrowseDlg' 'OK' 'PushButton' 240 258 65 20 '确定' 'Cancel';Event 'BrowseDlg' 'OK' 'SetTargetPath' 'INSTALLDIR' 1;Event 'BrowseDlg' 'OK' 'EndDialog' 'Return' 2
    Control 'BrowseDlg' 'Cancel' 'PushButton' 316 258 65 20 '取消' 'Folders';Event 'BrowseDlg' 'Cancel' 'Reset' '0' 1;Event 'BrowseDlg' 'Cancel' 'EndDialog' 'Return' 2
    Dialog 'ReadyDlg' '准备执行' 'Next' 'Next' 'Cancel'
    Control 'ReadyDlg' 'Body' 'Text' 22 63 356 45 '点击“执行”开始安装、修复或卸载栖迁 Arca。已有备份文件与恢复资料会保留。'
    Control 'ReadyDlg' 'Location' 'Text' 22 126 356 70 '安装目录：[INSTALLDIR]'
    Footer 'ReadyDlg' 'InstallDirDlg' '执行' 'NOT Installed';Event 'ReadyDlg' 'Back' 'NewDialog' 'MaintenanceDlg' 2 'Installed';
    # Back has mutually exclusive destinations.
    Event 'ReadyDlg' 'Next' 'EndDialog' 'Return'
    Dialog 'MaintenanceDlg' '维护栖迁 Arca' 'Repair' 'Repair' 'Cancel'
    Control 'MaintenanceDlg' 'Body' 'Text' 22 63 356 50 '选择修复或卸载当前版本。卸载只移除安装包管理的程序文件和入口。你的 .arca 数据包与恢复资料会保留。'
    Control 'MaintenanceDlg' 'Repair' 'PushButton' 22 136 165 30 '修复安装' 'Remove';Event 'MaintenanceDlg' 'Repair' '[REINSTALL]' 'ALL' 1;Event 'MaintenanceDlg' 'Repair' '[REINSTALLMODE]' 'amus' 2;Event 'MaintenanceDlg' 'Repair' '[REMOVE]' '{}' 3;Event 'MaintenanceDlg' 'Repair' 'ReinstallMode' 'amus' 4;Event 'MaintenanceDlg' 'Repair' 'Reinstall' 'ALL' 5;Event 'MaintenanceDlg' 'Repair' 'NewDialog' 'ReadyDlg' 6
    Control 'MaintenanceDlg' 'Remove' 'PushButton' 213 136 165 30 '卸载软件' 'Cancel';Event 'MaintenanceDlg' 'Remove' '[REMOVE]' 'ALL' 1;Event 'MaintenanceDlg' 'Remove' '[REINSTALL]' '{}' 2;Event 'MaintenanceDlg' 'Remove' 'Remove' 'ALL' 3;Event 'MaintenanceDlg' 'Remove' 'NewDialog' 'ReadyDlg' 4
    Control 'MaintenanceDlg' 'Cancel' 'PushButton' 316 258 65 20 '取消' 'Repair';Event 'MaintenanceDlg' 'Cancel' 'SpawnDialog' 'CancelDlg'
    Dialog 'ProgressDlg' '正在处理，请稍候' 'Cancel' 'Cancel' 'Cancel' 1
    Control 'ProgressDlg' 'Body' 'Text' 22 65 356 36 'Windows Installer 正在更新程序文件和开始菜单入口。'
    Control 'ProgressDlg' 'Action' 'Text' 22 119 356 40 '正在准备…'
    Control 'ProgressDlg' 'Progress' 'ProgressBar' 22 175 356 16 $null $null $null 65537
    Control 'ProgressDlg' 'Cancel' 'PushButton' 316 258 65 20 '取消' 'Cancel';Event 'ProgressDlg' 'Cancel' 'SpawnDialog' 'CancelDlg'
    Add-Row 'EventMapping' @('Dialog_','Control_','Event','Attribute') @('ProgressDlg','Progress','SetProgress','Progress')
    Add-Row 'EventMapping' @('Dialog_','Control_','Event','Attribute') @('ProgressDlg','Action','ActionText','Text')
    Dialog 'CancelDlg' '取消安装？' 'No' 'No' 'No'
    Control 'CancelDlg' 'Body' 'Text' 22 74 356 65 '取消后，Windows Installer 将回滚本次未完成的修改。'
    Control 'CancelDlg' 'Yes' 'PushButton' 240 258 65 20 '确定取消' 'No';Event 'CancelDlg' 'Yes' 'EndDialog' 'Exit'
    Control 'CancelDlg' 'No' 'PushButton' 316 258 65 20 '继续' 'Yes';Event 'CancelDlg' 'No' 'EndDialog' 'Return'
    foreach($exit in @(@('ExitDlg','操作已完成','安装或维护操作已完成。你可以从开始菜单中的“栖迁 Arca”启动软件。卸载后该入口会移除。'),@('UserExitDlg','操作已取消','本次操作已取消。已有备份和恢复资料仍保留在原位置。'),@('FatalErrorDlg','操作未完成','Windows Installer 未能完成操作。请检查目录权限、磁盘空间，并在关闭 Arca 后重试。'))) {
        Dialog $exit[0] $exit[1] 'Finish' 'Finish' 'Finish';Control $exit[0] 'Body' 'Text' 22 74 356 115 $exit[2];Control $exit[0] 'Finish' 'PushButton' 316 258 65 20 '完成' 'Finish';Event $exit[0] 'Finish' 'EndDialog' 'Return'
    }
    Dialog 'ErrorDlg' 'Windows Installer' 'ErrorText' $null $null 65539
    Control 'ErrorDlg' 'ErrorText' 'Text' 22 64 356 150 $null
    foreach($button in @(@('ErrorAbort','中止'),@('ErrorCancel','取消'),@('ErrorIgnore','忽略'),@('ErrorNo','否'),@('ErrorOk','确定'),@('ErrorRetry','重试'),@('ErrorYes','是'))) {Control 'ErrorDlg' $button[0] 'PushButton' 240 258 65 20 $button[1];Event 'ErrorDlg' $button[0] 'EndDialog' $button[0]}
    Dialog 'FilesInUse' '请先关闭占用程序' 'Retry' 'Retry' 'Exit'
    Control 'FilesInUse' 'Body' 'Text' 22 62 356 39 '以下程序正在使用需要更新的文件。请关闭这些程序后重试，或取消本次操作。'
    Control 'FilesInUse' 'Processes' 'ListBox' 22 109 356 105 '正在运行的程序' 'Retry' 'FileInUseProcess' 7
    Control 'FilesInUse' 'Retry' 'PushButton' 170 258 65 20 '重试' 'Ignore';Event 'FilesInUse' 'Retry' 'EndDialog' 'Return'
    Control 'FilesInUse' 'Ignore' 'PushButton' 240 258 65 20 '忽略' 'Exit';Event 'FilesInUse' 'Ignore' 'EndDialog' 'Ignore'
    Control 'FilesInUse' 'Exit' 'PushButton' 316 258 65 20 '取消' 'Processes';Event 'FilesInUse' 'Exit' 'EndDialog' 'Exit'
    foreach($a in @(@('FindRelatedProducts',25),@('AppSearch',50),@('LaunchConditions',100),@('CostInitialize',800),@('FileCost',900),@('CostFinalize',1000))) {Add-Sequence 'InstallUISequence' $a[0] $null $a[1]}
    Add-Sequence 'InstallUISequence' 'SetARPInstallLocation' $null 1010
    Add-Sequence 'InstallUISequence' 'WelcomeDlg' 'NOT Installed' 1230;Add-Sequence 'InstallUISequence' 'MaintenanceDlg' 'Installed AND NOT (REMOVE="ALL")' 1231
    Add-Sequence 'InstallUISequence' 'ProgressDlg' $null 1280;Add-Sequence 'InstallUISequence' 'ExecuteAction' $null 1300
    Add-Sequence 'InstallUISequence' 'ExitDlg' $null -1;Add-Sequence 'InstallUISequence' 'UserExitDlg' $null -2;Add-Sequence 'InstallUISequence' 'FatalErrorDlg' $null -3
    foreach($a in @(@('FindRelatedProducts',25),@('AppSearch',50),@('LaunchConditions',100),@('ValidateProductID',700),@('CostInitialize',800),@('FileCost',900),@('CostFinalize',1000),@('MigrateFeatureStates',1200),@('InstallValidate',1400),@('InstallInitialize',1500),@('RemoveExistingProducts',1510),@('ProcessComponents',1600),@('UnpublishFeatures',1800),@('RemoveShortcuts',3200),@('RemoveRegistryValues',3300),@('RemoveFiles',3500),@('RemoveFolders',3600),@('CreateFolders',3700),@('InstallFiles',4000),@('CreateShortcuts',4500),@('WriteRegistryValues',5000),@('RegisterUser',6000),@('RegisterProduct',6100),@('PublishFeatures',6300),@('PublishProduct',6400),@('InstallFinalize',6600))) {Add-Sequence 'InstallExecuteSequence' $a[0] $null $a[1]}
    Add-Sequence 'InstallExecuteSequence' 'SetARPInstallLocation' $null 1010
    foreach($a in @(@('InstallFiles','正在安装程序文件'),@('RemoveFiles','正在移除程序文件'),@('CreateShortcuts','正在创建开始菜单入口'),@('WriteRegistryValues','正在登记软件'),@('RegisterProduct','正在登记 Windows Installer 产品'),@('RemoveExistingProducts','正在升级现有版本'))) {Add-Row 'ActionText' @('Action','Description') @($a[0],$a[1])}
    [IO.File]::WriteAllLines((Join-Path $work 'payload.ddf'),$ddf,[Text.Encoding]::ASCII)
    Push-Location -LiteralPath $work
    try {
        $cabLog = & "$env:SystemRoot\System32\makecab.exe" /F 'payload.ddf' 2>&1
        if($LASTEXITCODE -ne 0) {throw ('makecab failed: '+($cabLog -join [Environment]::NewLine))}
    } finally {Pop-Location}
    $cabinet=Join-Path $work 'payload.cab'
    if(-not(Test-Path -LiteralPath $cabinet)) {throw 'Cabinet was not generated.'}
    Add-Row 'Media' @('DiskId','LastSequence','Cabinet') @(1,$files.Count,'#payload.cab')
    [ArcaInstaller.Native]::Stream($db,'_Streams','payload.cab',$cabinet)
    [ArcaInstaller.Native]::Summary($db,$packageCode,$version)
    [ArcaInstaller.Native]::Check([ArcaInstaller.Native]::MsiDatabaseCommit($db),'commit MSI')
    [void][ArcaInstaller.Native]::MsiCloseHandle($db);$db=0

    # Reopen read-only, extract the *embedded* cabinet, expand it, and compare every SHA-256 to source.
    [ArcaInstaller.Native]::Check([ArcaInstaller.Native]::MsiOpenDatabaseW($candidate,[IntPtr]0,[ref]$db),'verify MSI read-only')
    $tableFiles=[ArcaInstaller.Native]::Rows($db,'SELECT `File`,`Component_`,`FileSize`,`Sequence` FROM `File`',4)
    if($tableFiles.Length -ne $files.Count) {throw 'MSI file table count mismatch.'}
    foreach($f in $manifest) {
        $row=@($tableFiles | Where-Object {$_[0] -eq $f.Id})
        if($row.Count -ne 1 -or [int64]$row[0][2] -ne $f.Length -or $row[0][1] -ne $f.Component) {throw "MSI file mapping differs: $($f.Path)"}
    }
    $componentRows=[ArcaInstaller.Native]::Rows($db,'SELECT `Component`,`ComponentId`,`Directory_`,`Attributes`,`KeyPath` FROM `Component`',5)
    if($componentRows.Length -ne $files.Count+1 -or @($componentRows | Where-Object {$_[3] -ne '260'}).Count -ne 0) {throw 'Components must be x64 with a current-user registry key path.'}
    $regRows=[ArcaInstaller.Native]::Rows($db,'SELECT `Root`,`Key` FROM `Registry`',2)
    if(@($regRows | Where-Object {$_[0] -ne '1' -or -not $_[1].StartsWith('Software\Arca\Installer')}).Count) {throw 'Unexpected registry write in MSI.'}
    $properties=[ArcaInstaller.Native]::Rows($db,'SELECT `Property`,`Value` FROM `Property`',2)
    if(@($properties | Where-Object {$_[0] -eq 'ALLUSERS'}).Count) {throw 'Package must remain per-user.'}
    $customActions=[ArcaInstaller.Native]::Rows($db,'SELECT `Action`,`Type`,`Source`,`Target` FROM `CustomAction`',4)
    if($customActions.Length -ne 1 -or $customActions[0][0] -ne 'SetARPInstallLocation' -or $customActions[0][1] -ne '51' -or $customActions[0][2] -ne 'ARPINSTALLLOCATION' -or $customActions[0][3] -ne '[INSTALLDIR]') {throw 'Only the built-in type-51 property assignment is allowed; no executable custom actions.'}
    foreach($sequenceTable in @('InstallUISequence','InstallExecuteSequence')) {
        $sequenceRows=[ArcaInstaller.Native]::Rows($db,('SELECT `Action`,`Sequence` FROM `'+$sequenceTable+'`'),2)
        $cost=@($sequenceRows | Where-Object {$_[0] -eq 'CostFinalize'})
        $assign=@($sequenceRows | Where-Object {$_[0] -eq 'SetARPInstallLocation'})
        if($cost.Count -ne 1 -or $assign.Count -ne 1 -or [int]$assign[0][1] -le [int]$cost[0][1]) {throw 'ARP install location must resolve after directory costing.'}
    }
    $events=[ArcaInstaller.Native]::Rows($db,'SELECT `Dialog_`,`Control_`,`Event`,`Argument`,`Ordering` FROM `ControlEvent`',5)
    foreach($dialogName in @('WelcomeDlg','InstallDirDlg','BrowseDlg','ReadyDlg','MaintenanceDlg','ProgressDlg','ExitDlg','ErrorDlg','FilesInUse')) {
        if(@($events | Where-Object {$_[0] -eq $dialogName}).Count -eq 0) {throw "UI dialog has no events: $dialogName"}
    }
    $dialogRows=[ArcaInstaller.Native]::Rows($db,'SELECT `Dialog`,`Width`,`Height`,`Control_First`,`Control_Default`,`Control_Cancel`,`Attributes` FROM `Dialog`',7)
    $controlRows=[ArcaInstaller.Native]::Rows($db,'SELECT `Dialog_`,`Control`,`X`,`Y`,`Width`,`Height`,`Control_Next` FROM `Control`',7)
    foreach($dialogRow in $dialogRows) {
        $errorStyle=([int]$dialogRow[6] -band 65536) -ne 0
        if($errorStyle -ne ($dialogRow[0] -eq 'ErrorDlg')) {throw 'Error dialog style bit must be 65536 and appear only on ErrorDlg (MSI 2868/2869).'}
        $names=@($controlRows | Where-Object {$_[0] -eq $dialogRow[0]} | ForEach-Object {$_[1]})
        foreach($index in 3..5) {if($dialogRow[$index] -and $dialogRow[$index] -notin $names) {throw "Missing dialog focus/default/cancel control: $($dialogRow[0])"}}
        foreach($c in $controlRows | Where-Object {$_[0] -eq $dialogRow[0]}) {
            if([int]$c[2] -lt 0 -or [int]$c[3] -lt 0 -or ([int]$c[2]+[int]$c[4]) -gt [int]$dialogRow[1] -or ([int]$c[3]+[int]$c[5]) -gt [int]$dialogRow[2]) {throw "UI control is outside dialog bounds: $($c[0])/$($c[1])"}
            if($c[6] -and $c[6] -notin $names) {throw "Missing tab-order target: $($c[0])/$($c[1])"}
        }
        if($dialogRow[0] -ne 'ErrorDlg') {
            $linked=@($controlRows | Where-Object {$_[0] -eq $dialogRow[0] -and $_[6]})
            $visited=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            $next=$dialogRow[3]
            while($visited.Add($next)) {
                $row=@($linked | Where-Object {$_[1] -eq $next})
                if($row.Count -ne 1) {throw "Broken tab order: $($dialogRow[0])/$next"}
                $next=$row[0][6]
            }
            if($next -ne $dialogRow[3] -or $visited.Count -ne $linked.Count) {throw "Tab order must form one closed cycle: $($dialogRow[0])"}
        }
    }
    foreach($e in $events) {
        if(@($controlRows | Where-Object {$_[0] -eq $e[0] -and $_[1] -eq $e[1]}).Count -ne 1) {throw 'Event publisher control is missing.'}
        if($e[2] -in @('NewDialog','SpawnDialog') -and $e[3] -notin @($dialogRows | ForEach-Object {$_[0]})) {throw 'Event target dialog is missing.'}
    }
    foreach($maintenanceEvent in @(@('Repair','Reinstall'),@('Remove','Remove'))) {
        if(@($events | Where-Object {$_[0] -eq 'MaintenanceDlg' -and $_[1] -eq $maintenanceEvent[0] -and $_[2] -eq $maintenanceEvent[1] -and $_[3] -eq 'ALL'}).Count -ne 1) {throw 'Maintenance UI must update feature action states after UI costing.'}
    }
    $modeEvent=@($events | Where-Object {$_[0] -eq 'MaintenanceDlg' -and $_[1] -eq 'Repair' -and $_[2] -eq 'ReinstallMode' -and $_[3] -eq 'amus'})
    $reinstallEvent=@($events | Where-Object {$_[0] -eq 'MaintenanceDlg' -and $_[1] -eq 'Repair' -and $_[2] -eq 'Reinstall'})
    $repairNextEvent=@($events | Where-Object {$_[0] -eq 'MaintenanceDlg' -and $_[1] -eq 'Repair' -and $_[2] -eq 'NewDialog'})
    if($modeEvent.Count -ne 1 -or [int]$modeEvent[0][4] -ge [int]$reinstallEvent[0][4] -or [int]$reinstallEvent[0][4] -ge [int]$repairNextEvent[0][4]) {throw 'Repair must publish ReinstallMode before Reinstall and before leaving the maintenance dialog.'}
    $embedded=Join-Path $work 'embedded.cab'
    [ArcaInstaller.Native]::ExtractStream($db,'payload.cab',$embedded)
    if((Get-FileHash -LiteralPath $embedded).Hash -ne (Get-FileHash -LiteralPath $cabinet).Hash) {throw 'Embedded cabinet differs.'}
    $expanded=Join-Path $work 'expanded';[void][IO.Directory]::CreateDirectory($expanded)
    $expandLog=& "$env:SystemRoot\System32\expand.exe" $embedded '-F:*' $expanded 2>&1
    if($LASTEXITCODE -ne 0) {throw ('Cabinet extraction failed: '+($expandLog -join [Environment]::NewLine))}
    $expandedFiles=@(Get-ChildItem -LiteralPath $expanded -File)
    if($expandedFiles.Count -ne $manifest.Count) {throw 'Embedded cabinet file count differs.'}
    foreach($f in $manifest) {
        $actual=Join-Path $expanded $f.Id
        if((Get-Item -LiteralPath $actual).Length -ne $f.Length -or (Get-FileHash -LiteralPath $actual).Hash -ne $f.SHA256) {throw "Embedded payload differs: $($f.Path)"}
        $source=Join-Path $release $f.Path
        Assert-Artifact $source
        if((Get-FileHash -LiteralPath $source).Hash -ne $f.SHA256) {throw "Release changed during MSI construction: $($f.Path)"}
    }
    if(@(Get-ChildItem -LiteralPath $release -File -Recurse -Force).Count -ne $manifest.Count) {throw 'Release file set changed during MSI construction.'}
    $checks.Add("PASS MSI database: $($manifest.Count) files, $($componentRows.Length) x64 components; all file sizes/mappings verified.")
    $checks.Add('PASS embedded cabinet: every payload file extracted from MSI and SHA-256 compared with organized release.')
    $checks.Add('PASS native wizard schema: welcome, directory picker, confirmation, progress, completion, cancel, error, files-in-use and maintenance dialogs; control bounds/focus/tab targets and event references verified.')
    $checks.Add('PASS current-user scope: only HKCU Software\Arca\Installer writes; standard MSI registration, shortcut, repair/remove and major-upgrade sequence; only built-in type-51 ARP path assignment, no executable custom code.')
    $preflightLog=Join-Path $artifacts ('installer\Arca-'+$version+'-installer-preflight.log')
    $preflight=[ArcaInstaller.Native]::Preflight($candidate,$preflightLog)
    if($preflight[0] -ne $version -or -not [IO.Path]::IsPathFullyQualified($preflight[2]) -or $preflight[2] -ne $preflight[3]) {throw 'Engine preflight did not resolve matching actual install and ARP paths.'}
    $checks.Add('PASS real MSI session preflight: FindRelatedProducts, AppSearch, LaunchConditions, CostInitialize, FileCost, CostFinalize and ARP path assignment completed; no installation/target-writing actions executed.')
    $checks.Add('PENDING runtime installation, repair, upgrade and uninstall in clean Windows VM; host product was not installed.')
    [void][ArcaInstaller.Native]::MsiCloseHandle($db);$db=0
    [IO.File]::Move($candidate,$msi,$true)
    $installerHash=(Get-FileHash -LiteralPath $msi -Algorithm SHA256).Hash
    [IO.File]::WriteAllText((Join-Path $artifacts ('releases\'+$baseName+'.sha256')),($installerHash+'  '+$baseName+'.msi'+[Environment]::NewLine))
    $report=[pscustomobject]@{Version=$version;ProductCode=$productCode;UpgradeCode=$upgradeCode;PackageCode=$packageCode;Scope='per-user';Architecture='x64';PayloadFiles=$manifest.Count;SHA256=$installerHash;Checks=$checks;Files=$manifest}
    [IO.File]::WriteAllText((Join-Path $artifacts ('installer\Arca-'+$version+'-installer-validation.json')),($report|ConvertTo-Json -Depth 6),[Text.UTF8Encoding]::new($false))
    $checks | Write-Output
    Write-Output $msi
} finally {
    if($db -ne 0) {[void][ArcaInstaller.Native]::MsiCloseHandle($db)}
    # Remove only this invocation's generated GUID staging directory, after verifying its exact containment.
    Assert-Artifact $work
    if((Split-Path -Parent $work) -ne (Join-Path $artifacts 'installer') -or (Split-Path -Leaf $work) -notmatch '^build-[a-f0-9]{32}$') {throw 'Unexpected installer staging path.'}
    if(Test-Path -LiteralPath $work) {
        foreach($generated in Get-ChildItem -LiteralPath $work -Force -Recurse) {
            if(($generated.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $generated.Extension -eq '.arca') {throw "Refusing staging cleanup of a link or backup: $($generated.FullName)"}
            Assert-Artifact $generated.FullName
        }
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
