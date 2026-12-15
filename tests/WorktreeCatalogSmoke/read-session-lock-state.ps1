param([Parameter(Mandatory=$true)][string]$OutputPath)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
# Documented read-only WTS query, current local process session only. No unlock,
# input injection, token/credential lookup, power write or desktop switch.
# https://learn.microsoft.com/windows/win32/api/wtsapi32/ns-wtsapi32-wtsinfoex_level1_w
Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
public static class WorktreeSessionLockReadOnly {
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct Level1 {
        public uint SessionId;
        public int SessionState;
        public int SessionFlags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=33)] public string WinStationName;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=21)] public string UserName;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=18)] public string DomainName;
        public long LogonTime, ConnectTime, DisconnectTime, LastInputTime, CurrentTime;
        public uint IncomingBytes, OutgoingBytes, IncomingFrames, OutgoingFrames, IncomingCompressedBytes, OutgoingCompressedBytes;
    }
    [StructLayout(LayoutKind.Sequential, CharSet=CharSet.Unicode)]
    private struct InfoEx { public uint Level; public Level1 Data; }
    [DllImport("wtsapi32.dll", EntryPoint="WTSQuerySessionInformationW", ExactSpelling=true, SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool Query(IntPtr server,uint session,int infoClass,out IntPtr buffer,out uint bytes);
    [DllImport("wtsapi32.dll", ExactSpelling=true)] private static extern void WTSFreeMemory(IntPtr buffer);
    public sealed class Snapshot {
        public uint SessionId;
        public int ConnectionState;
        public int SessionFlags;
        public string LockState;
        public uint ReturnedBytes;
        public int StructureBytes;
        public int DataOffset;
    }
    public static Snapshot Read() {
        uint session = checked((uint)Process.GetCurrentProcess().SessionId);
        IntPtr buffer; uint bytes;
        if(!Query(IntPtr.Zero,session,25,out buffer,out bytes))throw new Win32Exception(Marshal.GetLastWin32Error());
        try {
            int size=Marshal.SizeOf(typeof(InfoEx));
            if(buffer==IntPtr.Zero || bytes<size)throw new InvalidOperationException("Unsupported WTSSessionInfoEx buffer size.");
            var value=(InfoEx)Marshal.PtrToStructure(buffer,typeof(InfoEx));
            if(value.Level!=1 || value.Data.SessionId!=session)throw new InvalidOperationException("Unexpected WTS level or session address.");
            // Windows7/Server2008R2 have reversed flags. Do not silently interpret
            // those versions using the current Windows10+ contract.
            var os=Environment.OSVersion.Version;
            string state=os.Major<6 || os.Major==6&&os.Minor<2 ? "UnknownLegacyWindows" : value.Data.SessionFlags==0 ? "Locked" : value.Data.SessionFlags==1 ? "Unlocked" : "Unknown";
            return new Snapshot {SessionId=session,ConnectionState=value.Data.SessionState,SessionFlags=value.Data.SessionFlags,LockState=state,ReturnedBytes=bytes,StructureBytes=size,DataOffset=Marshal.OffsetOf(typeof(InfoEx),"Data").ToInt32()};
        } finally { WTSFreeMemory(buffer); }
    }
}
'@
$state = [WorktreeSessionLockReadOnly]::Read()
$result = [ordered]@{
    observedAt = [DateTimeOffset]::UtcNow.ToString('o')
    method = 'WTSQuerySessionInformationW/WTSSessionInfoEx/current-local-session'
    sessionId = $state.SessionId
    connectionStateValue = $state.ConnectionState
    sessionFlags = $state.SessionFlags
    lockState = $state.LockState
    returnedBytes = $state.ReturnedBytes
    structureBytes = $state.StructureBytes
    dataOffset = $state.DataOffset
    logonUiInSameSession = @(Get-Process -Name LogonUI -ErrorAction SilentlyContinue | Where-Object SessionId -eq $state.SessionId | Select-Object Id,SessionId)
}
$json = $result | ConvertTo-Json -Depth 4
$parent = Split-Path -Parent $OutputPath
if ($parent) { [IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($parent)) | Out-Null }
[IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputPath),$json,[Text.UTF8Encoding]::new($false))
$json
