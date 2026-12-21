param([Parameter(Mandatory)][string]$Path)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
# Test-only Windows file lease. CREATE_NEW cannot replace a baseline; sharing
# permits readers but denies concurrent writers/rename/delete. Cleanup marks the
# SAME validated handle for deletion, never a check-then-unlink of a pathname.
Add-Type -TypeDefinition @'
using System;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
public static class OwnedConfigHandle {
  [StructLayout(LayoutKind.Sequential)] struct Info {
    public uint Attr; public System.Runtime.InteropServices.ComTypes.FILETIME Created,Accessed,Written;
    public uint Volume,SizeHigh,SizeLow,Links,IndexHigh,IndexLow;
  }
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
  static extern SafeFileHandle CreateFile(string path,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetFileInformationByHandle(SafeFileHandle h,out Info info);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool SetFileInformationByHandle(SafeFileHandle h,int kind,ref byte value,uint size);
  public static FileStream Create(string path) {
    var handle=CreateFile(path,0xC0010000,1,IntPtr.Zero,1,0x80,IntPtr.Zero);
    if(handle.IsInvalid) { var error=Marshal.GetLastWin32Error();handle.Dispose();throw new System.ComponentModel.Win32Exception(error); }
    return new FileStream(handle,FileAccess.ReadWrite);
  }
  public static string Identity(FileStream file) {
    Info info; if(!GetFileInformationByHandle(file.SafeFileHandle,out info))throw new System.ComponentModel.Win32Exception();
    return info.Volume.ToString("X8")+":"+info.IndexHigh.ToString("X8")+info.IndexLow.ToString("X8");
  }
  public static void DeleteOwned(FileStream file) {
    byte yes=1;if(!SetFileInformationByHandle(file.SafeFileHandle,4,ref yes,1))throw new System.ComponentModel.Win32Exception();
  }
}
'@
$file=$null
try {
  $inputLine=[Console]::ReadLine()
  if (!$inputLine) { throw 'Missing publication request.' }
  $request=$inputLine|ConvertFrom-Json
  $bytes=[Convert]::FromBase64String($request.base64)
  if ($bytes.Length -gt 65536) { throw 'Fixture config exceeds bounded size.' }
  $file=[OwnedConfigHandle]::Create([IO.Path]::GetFullPath($Path))
  $file.Write($bytes,0,$bytes.Length);$file.Flush($true)
  $identity=[OwnedConfigHandle]::Identity($file)
  [Console]::WriteLine((@{state='Published';identity=$identity}|ConvertTo-Json -Compress))
  $line=[Console]::ReadLine()
  if (!$line) { throw 'Release not confirmed; owned config retained. Do not retry publication.' }
  $release=$line|ConvertFrom-Json
  if ($release.action -cne 'release' -or $release.identity -cne $identity) { throw 'Release identity differs; config retained.' }
  $file.Position=0;$current=[byte[]]::new($file.Length);$file.ReadExactly($current)
  if ([OwnedConfigHandle]::Identity($file) -cne $identity -or [Convert]::ToBase64String($current) -cne $request.base64) { throw 'Current config differs; retained without deletion.' }
  [OwnedConfigHandle]::DeleteOwned($file)
  $file.Dispose();$file=$null
  [Console]::WriteLine((@{state='Removed';identity=$identity}|ConvertTo-Json -Compress))
} catch {
  [Console]::WriteLine((@{state='Refused';error=$_.Exception.Message}|ConvertTo-Json -Compress))
  throw
} finally { if ($file) { $file.Dispose() } }
