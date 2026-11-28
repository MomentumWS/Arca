[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$InstallerPath,
    [ValidateSet('WelcomeDlg','InstallDirDlg','BrowseDlg','ReadyDlg','MaintenanceDlg','ProgressDlg','ExitDlg','UserExitDlg','FatalErrorDlg','FilesInUse')][string]$Dialog='WelcomeDlg',
    [ValidateRange(5,120)][int]$Seconds=45
)
$ErrorActionPreference='Stop'
# Windows Installer's read-only UI-preview API does not run installation actions or register a product.
# https://learn.microsoft.com/windows/win32/api/msiquery/nf-msiquery-msienableuipreview
# https://learn.microsoft.com/windows/win32/api/msiquery/nf-msiquery-msipreviewdialogw
Add-Type -AssemblyName System.Windows.Forms
if(-not('ArcaInstaller.Preview' -as [type])) {
Add-Type -ReferencedAssemblies @('System.Windows.Forms','System.Threading.Thread') -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace ArcaInstaller {
 public static class Preview {
  [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern uint MsiOpenDatabaseW(string path,IntPtr mode,out uint db);
  [DllImport("msi.dll")] static extern uint MsiEnableUIPreview(uint db,out uint preview);
  [DllImport("msi.dll",CharSet=CharSet.Unicode)] static extern uint MsiPreviewDialogW(uint preview,string dialog);
  [DllImport("msi.dll")] static extern uint MsiCloseHandle(uint handle);
  static void Check(uint code,string action){if(code!=0)throw new InvalidOperationException(action+": "+code);}
  public static void Show(string path,string dialog,int seconds){uint db=0,preview=0;
   try{Check(MsiOpenDatabaseW(path,IntPtr.Zero,out db),"open MSI read-only");Check(MsiEnableUIPreview(db,out preview),"enable UI preview");Check(MsiPreviewDialogW(preview,dialog),"preview dialog");
    DateTime until=DateTime.UtcNow.AddSeconds(seconds);while(DateTime.UtcNow<until){Application.DoEvents();System.Threading.Thread.Sleep(25);}
    uint close=MsiPreviewDialogW(preview,"");if(close!=0 && close!=1626)Check(close,"close preview");
   }finally{if(preview!=0)MsiCloseHandle(preview);if(db!=0)MsiCloseHandle(db);}
  }
 }
}
'@
}
[ArcaInstaller.Preview]::Show([IO.Path]::GetFullPath($InstallerPath),$Dialog,$Seconds)
Write-Output ('PASS read-only native MSI preview: '+$Dialog+'; no installation actions executed.')
