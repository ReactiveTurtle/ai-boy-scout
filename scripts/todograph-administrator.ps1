function Invoke-TodoGraphAdministrator {
    param(
        [Parameter(Mandatory = $true)][string]$ScriptPath,
        [string[]]$ScriptArguments = @()
    )

    $identity = [System.Security.Principal.WindowsIdentity]::GetCurrent()
    try {
        $principal = [System.Security.Principal.WindowsPrincipal]::new($identity)
        if ($principal.IsInRole([System.Security.Principal.WindowsBuiltInRole]::Administrator)) { return }
    } finally {
        $identity.Dispose()
    }

    $powerShell = Join-Path $PSHOME "powershell.exe"
    $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$ScriptPath`""
    if ($ScriptArguments.Count -gt 0) { $arguments += " " + ($ScriptArguments -join " ") }
    $process = Start-Process -FilePath $powerShell -Verb RunAs -ArgumentList $arguments -Wait -PassThru
    exit $process.ExitCode
}

function Test-TodoGraphProcessElevated {
    param([Parameter(Mandatory = $true)][int]$ProcessId)

    if (-not ('TodoGraph.ProcessElevation' -as [type])) {
        Add-Type -TypeDefinition @'
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TodoGraph {
    public static class ProcessElevation {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int processId);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, out int value, int size, out int returned);

        public static bool IsElevated(int processId) {
            using (var process = OpenProcess(0x1000, false, processId)) {
                if (process.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
                SafeAccessTokenHandle token;
                if (!OpenProcessToken(process, 8, out token)) throw new Win32Exception(Marshal.GetLastWin32Error());
                using (token) {
                    int value, returned;
                    if (!GetTokenInformation(token, 20, out value, sizeof(int), out returned))
                        throw new Win32Exception(Marshal.GetLastWin32Error());
                    return value != 0;
                }
            }
        }
    }
}
'@
    }

    return [TodoGraph.ProcessElevation]::IsElevated($ProcessId)
}

function Assert-TodoGraphOpenCodeAdministrator {
    foreach ($listener in Get-NetTCPConnection -State Listen -LocalPort 4096 -ErrorAction SilentlyContinue) {
        if (-not (Test-TodoGraphProcessElevated -ProcessId $listener.OwningProcess)) {
            throw "OpenCode on port 4096 (PID $($listener.OwningProcess)) is not elevated. Stop that server explicitly before starting the independent TodoGraph.OpenCode task."
        }
    }
}
