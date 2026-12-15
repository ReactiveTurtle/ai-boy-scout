param([Parameter(Mandatory = $true)][string]$OutputPath)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
# Read-only initial notification, then unregister. No power-setting write, display
# wake request, simulated input or undocumented SystemVideoState query.
# https://learn.microsoft.com/en-us/windows/win32/api/powersetting/nf-powersetting-powersettingregisternotification
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Threading;
public static class WorktreeDisplayStateReadOnly {
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint Notification(IntPtr context, uint type, IntPtr setting);
    [StructLayout(LayoutKind.Sequential)]
    private struct Subscription { public IntPtr Callback; public IntPtr Context; }
    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSettingRegisterNotification(ref Guid guid, uint flags, ref Subscription recipient, out IntPtr handle);
    [DllImport("powrprof.dll", ExactSpelling = true)]
    private static extern uint PowerSettingUnregisterNotification(IntPtr handle);
    public static uint Read(out uint state, out uint unregisterStatus) {
        uint received = uint.MaxValue;
        unregisterStatus = 0;
        Guid guid = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47");
        using (var ready = new ManualResetEvent(false)) {
            Notification callback = (context, type, setting) => {
                if (type == 0x8013 && setting != IntPtr.Zero) {
                    // POWERBROADCAST_SETTING: GUID16, DWORD length, DWORD data.
                    if ((Guid)Marshal.PtrToStructure(setting, typeof(Guid)) == guid && Marshal.ReadInt32(setting, 16) == 4) {
                        received = unchecked((uint)Marshal.ReadInt32(setting, 20));
                        ready.Set();
                    }
                }
                return 0;
            };
            var subscription = new Subscription { Callback = Marshal.GetFunctionPointerForDelegate(callback), Context = IntPtr.Zero };
            IntPtr handle;
            uint status = PowerSettingRegisterNotification(ref guid, 2, ref subscription, out handle);
            if (status != 0) { state = received; GC.KeepAlive(callback); return status; }
            try {
                bool signaled = ready.WaitOne(5000);
                state = received;
                return signaled ? 0u : 1460u;
            } finally {
                unregisterStatus = PowerSettingUnregisterNotification(handle);
                GC.KeepAlive(callback);
            }
        }
    }
}
'@
[uint32]$state = [uint32]::MaxValue
[uint32]$unregisterStatus = 0
$status = [WorktreeDisplayStateReadOnly]::Read([ref]$state, [ref]$unregisterStatus)
$label = 'Unknown'
if ($status -eq 0) {
    $label = switch ($state) { 0 { 'Off' }; 1 { 'On' }; 2 { 'Dimmed' }; default { 'Unknown' } }
}
$result = [ordered]@{
    observedAt = [DateTimeOffset]::Now.ToString('o')
    statusHex = ('0x{0:X8}' -f $status)
    method = 'PowerSettingRegisterNotification/GUID_CONSOLE_DISPLAY_STATE'
    unregisterStatus = $unregisterStatus
    stateValue = $state
    displayState = $label
    sessionId = (Get-Process -Id $PID).SessionId
    sessionName = $env:SESSIONNAME
    logonUiInSameSession = @(Get-Process -Name LogonUI -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId } | Select-Object Id, SessionId)
}
$json = $result | ConvertTo-Json -Depth 4
$parent = Split-Path -Parent $OutputPath
if ($parent) { [IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($parent)) | Out-Null }
[IO.File]::WriteAllText([IO.Path]::GetFullPath($OutputPath), $json, [Text.UTF8Encoding]::new($false))
$json
if ($status -ne 0 -or $unregisterStatus -ne 0) { throw "Read-only display notification failed: $($result.statusHex); unregister=$unregisterStatus" }
