param(
    [Parameter(Mandatory=$true)][string]$Url,
    [Parameter(Mandatory=$true)][string]$OutputDirectory,
    [switch]$Probe,
    [switch]$ProbeNavigation,
    [switch]$CloseOnly,
    [switch]$ReadOnly,
    [switch]$WaitForUserFocus,
    [string]$BlockedDirectory,
    [string]$CleanDirectory,
    [string]$BlockedBranch,
    [string]$CleanBranch
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$uri = [Uri]$Url
if ($uri.Scheme -ne 'http' -or $uri.Host -ne '127.0.0.1' -or $uri.Port -eq 5207 -and -not $ReadOnly) { throw 'Only an owned local fixture; installed application requires the read-only sequence.' }
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ($ProbeNavigation -and -not $Probe) { throw 'Address-navigation control requires the isolated static probe.' }
. (Join-Path $PSScriptRoot 'chrome-window-discovery.ps1')
Add-Type -AssemblyName System.Windows.Forms,System.Drawing,UIAutomationClient,UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class WorktreeChromeWindow {
    [StructLayout(LayoutKind.Sequential)] public struct Rect { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr window,int command);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window,out uint processId);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window,out Rect rect);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr window,int x,int y,int width,int height,bool repaint);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr window,uint message,IntPtr wparam,IntPtr lparam);
}
'@
[WorktreeChromeWindow]::SetProcessDPIAware() | Out-Null
if ($CloseOnly) {
    $receipt = Join-Path $output 'native-window-owner.json'
    if (Test-Path -LiteralPath $receipt) {
        $saved = Get-Content -LiteralPath $receipt -Raw -Encoding UTF8 | ConvertFrom-Json
    } else {
        $failed = Join-Path $output 'native-window-result.json'
        if (-not (Test-Path -LiteralPath $failed)) { return }
        $profileRecord = (Get-Content -LiteralPath $failed -Raw -Encoding UTF8 | ConvertFrom-Json).profile
        $expectedParent = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Temp/opencode'))
        if ([IO.Path]::GetDirectoryName($profileRecord) -ne $expectedParent -or [IO.Path]::GetFileName($profileRecord) -notmatch '^permanent-window-[0-9a-f]{32}$') { throw 'Cleanup is not an owned native test profile.' }
        $roots = @(Get-CimInstance Win32_Process -Filter "Name = 'chrome.exe'" | Where-Object { $_.CommandLine -like ('*' + $profileRecord + '*') -and $_.CommandLine -notmatch '--type=' })
        if ($roots.Count -eq 0) { return }
        if ($roots.Count -ne 1) { throw 'Ambiguous owned Chrome root. No close sent.' }
        $resolved = Get-Process -Id $roots[0].ProcessId -ErrorAction Stop
        $saved = @{ pid=$resolved.Id; creationFileTime=$resolved.StartTime.ToUniversalTime().ToFileTimeUtc(); window=$resolved.MainWindowHandle.ToInt64(); profile=$profileRecord }
    }
    $process = Get-Process -Id $saved.pid -ErrorAction SilentlyContinue
    if (-not $process) { return }
    if ($process.StartTime.ToUniversalTime().ToFileTimeUtc() -ne $saved.creationFileTime) { throw 'Cleanup owner identity changed; no close sent.' }
    if ($process.MainWindowHandle -eq [IntPtr]::Zero) {
        if (-not $process.WaitForExit(5000)) { throw ('Owned window is already closed but its process is still draining. No force applied. PID ' + $saved.pid) }
        return
    }
    if ($process.MainWindowHandle.ToInt64() -ne $saved.window) { throw 'Cleanup window identity changed; no close sent.' }
    $native = Get-CimInstance Win32_Process -Filter ('ProcessId = ' + $saved.pid)
    if ($native.Name -ne 'chrome.exe' -or $native.CommandLine -notlike ('*' + $saved.profile + '*')) { throw 'Cleanup profile mismatch; no close sent.' }
    [WorktreeChromeWindow]::PostMessage($process.MainWindowHandle,0x10,[IntPtr]::Zero,[IntPtr]::Zero) | Out-Null
    if (-not $process.WaitForExit(5000)) { throw ('Owned Chrome did not close; no force applied. PID ' + $saved.pid) }
    return
}
$profile = Join-Path $env:LOCALAPPDATA ('Temp/opencode/permanent-window-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $profile -ErrorAction Stop | Out-Null
& tests/WorktreeCatalogSmoke/read-session-lock-state.ps1 -OutputPath (Join-Path $output 'session-before.json')
$session = Get-Content -LiteralPath (Join-Path $output 'session-before.json') -Raw | ConvertFrom-Json
if ($session.lockState -ne 'Unlocked') { throw 'Native visible Chrome requires an unlocked desktop.' }
$owner = $null; $identity = $null; $handle = [IntPtr]::Zero
$result = [ordered]@{ passed=$false; mode='visible Chrome / native Windows UI Automation'; cdp=$false; url=$Url; profile=$profile; screenshots=@(); actions=@() }
function Demand-Owner {
    $script:owner.Refresh()
    if ($script:owner.HasExited -or $script:owner.StartTime.ToUniversalTime().ToFileTimeUtc() -ne $script:identity) { throw 'Owned browser identity changed.' }
    if ($script:owner.MainWindowHandle -ne $script:handle) { throw 'Owned browser window changed.' }
}
function Foreground {
    Demand-Owner
    if ([WorktreeChromeWindow]::GetForegroundWindow() -eq $script:handle) { return }
    try { [Windows.Automation.AutomationElement]::FromHandle($script:handle).SetFocus() } catch { $script:result.activationError=$_.Exception.Message }
    [WorktreeChromeWindow]::SetForegroundWindow($script:handle) | Out-Null
    $waitForActivation = $WaitForUserFocus -and -not $script:focusWaitUsed
    $script:focusWaitUsed = $true
    if ($waitForActivation -and [WorktreeChromeWindow]::GetForegroundWindow() -ne $script:handle) { Write-Output 'Waiting for the user to activate only the newly opened test Chrome window; no input is being sent.' }
    $until = [DateTime]::UtcNow.AddSeconds($(if ($waitForActivation) { 90 } else { 2 }))
    while ([WorktreeChromeWindow]::GetForegroundWindow() -ne $script:handle -and [DateTime]::UtcNow -lt $until) { Start-Sleep -Milliseconds 50; Demand-Owner }
    if ([WorktreeChromeWindow]::GetForegroundWindow() -ne $script:handle) {
        [uint32]$foregroundPid = 0
        [WorktreeChromeWindow]::GetWindowThreadProcessId([WorktreeChromeWindow]::GetForegroundWindow(),[ref]$foregroundPid) | Out-Null
        $script:result.foregroundPid=$foregroundPid
        throw ('Owned Chrome is not foreground. No input was sent to another window. Owned PID ' + $script:owner.Id + ', foreground PID ' + $foregroundPid)
    }
}
function Capture([string]$Name) {
    Foreground
    $rectangle = New-Object WorktreeChromeWindow+Rect
    if (-not [WorktreeChromeWindow]::GetWindowRect($script:handle,[ref]$rectangle)) { throw 'Cannot read owned Chrome bounds.' }
    $window = [Drawing.Rectangle]::FromLTRB($rectangle.Left,$rectangle.Top,$rectangle.Right,$rectangle.Bottom)
    $bounds = [Drawing.Rectangle]::Intersect($window,[Windows.Forms.SystemInformation]::VirtualScreen)
    $bitmap = New-Object Drawing.Bitmap($bounds.Width,$bounds.Height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.CopyFromScreen($bounds.Left,$bounds.Top,0,0,$bounds.Size)
        if ([WorktreeChromeWindow]::GetForegroundWindow() -ne $script:handle) { throw 'Foreground changed during capture; not a verified Chrome screenshot.' }
        $path = Join-Path $output ($Name + '.png'); $bitmap.Save($path,[Drawing.Imaging.ImageFormat]::Png)
        $script:result.screenshots += $path
    } finally { $graphics.Dispose(); $bitmap.Dispose() }
}
function Find-Name($Root,[string]$Name,[int]$Seconds=20) {
    $until = [DateTime]::UtcNow.AddSeconds($Seconds)
    $condition = New-Object Windows.Automation.PropertyCondition([Windows.Automation.AutomationElement]::NameProperty,$Name)
    do {
        Demand-Owner
        $element = $Root.FindFirst([Windows.Automation.TreeScope]::Descendants,$condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $until)
    throw ('Native accessible element not found: ' + $Name)
}
function Invoke-Element($Element) {
    Foreground
    if (-not $Element.Current.IsEnabled) { throw ('Native control is disabled: ' + $Element.Current.Name) }
    $Element.SetFocus()
    $pattern = $Element.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern)
    $script:result.actions += $Element.Current.Name
    $pattern.Invoke()
}
function Save-Accessible([string]$Name) {
    Demand-Owner
    $root = [Windows.Automation.AutomationElement]::FromHandle($script:handle)
    $nodes = $root.FindAll([Windows.Automation.TreeScope]::Descendants,[Windows.Automation.Condition]::TrueCondition)
    $names = @($nodes | Select-Object -First 1000 | ForEach-Object { if ($_.Current.Name) { @{name=$_.Current.Name; type=$_.Current.ControlType.ProgrammaticName; offscreen=$_.Current.IsOffscreen} } })
    $names | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output ($Name + '.json')) -Encoding UTF8
}
function Navigate-Address($Root,[string]$Address) {
    Foreground
    [Windows.Forms.SendKeys]::SendWait('^l')
    $addressControl = Find-Name $Root 'Адресная строка и строка поиска'
    $value = $addressControl.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern)
    $navigation = [ordered]@{ requested=$Address; valueBefore=$value.Current.Value; focusedAfterCtrlL=$addressControl.Current.HasKeyboardFocus }
    $script:result.navigation = $navigation
    $until = [DateTime]::UtcNow.AddSeconds(2)
    while (-not $addressControl.Current.HasKeyboardFocus -and [DateTime]::UtcNow -lt $until) { Start-Sleep -Milliseconds 50; Demand-Owner }
    $navigation.focusedBeforeSet=$addressControl.Current.HasKeyboardFocus
    if (-not $navigation.focusedBeforeSet) { throw 'Ctrl+L did not give keyboard focus to the owned Chrome address bar; no URL or Enter sent.' }
    $value.SetValue($Address)
    $navigation.valueAfterSet=$value.Current.Value
    $navigation.focusedBeforeEnter=$addressControl.Current.HasKeyboardFocus
    if (-not $navigation.focusedBeforeEnter -or $navigation.valueAfterSet -cne $Address) { throw 'Address value or keyboard focus was not confirmed; Enter was not sent.' }
    Foreground
    [Windows.Forms.SendKeys]::SendWait('{ENTER}')
    $navigation.enterSent=$true
    $navigation.valueAfterEnter=$value.Current.Value
    $script:result.actions += 'Открыть проверенный адрес стенда через адресную строку'
}
try {
    $executable = Join-Path $env:ProgramFiles 'Google/Chrome/Application/chrome.exe'
    $startupUrl = if ($Probe) { $Url } else { 'about:blank' }
    $launcher = Start-Process -FilePath $executable -ArgumentList @('--start-maximized','--no-first-run','--no-default-browser-check',('--user-data-dir="' + $profile + '"'),$startupUrl) -PassThru
    $until = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $candidate = Get-CimInstance Win32_Process -Filter "Name = 'chrome.exe'" | Where-Object { $_.CommandLine -like ('*' + $profile + '*') -and $_.CommandLine -notmatch '--type=' } | Select-Object -First 1
        if ($candidate) {
            $owner = Get-Process -Id $candidate.ProcessId -ErrorAction SilentlyContinue
            if ($owner) {
                # Chrome may re-exec between CIM discovery and Process property reads.
                # A vanished process can return null here; null -ne IntPtr.Zero is
                # true in PowerShell, but it is not a window ready for automation.
                $snapshot = Get-LiveChromeWindowSnapshot $owner
                if ($null -ne $snapshot) {
                    $handle = $snapshot.Window; $identity = $snapshot.Creation
                    break
                }
            }
        }
        Start-Sleep -Milliseconds 200
    } while ([DateTime]::UtcNow -lt $until)
    if (-not $owner -or $handle -eq [IntPtr]::Zero) { throw 'Owned ordinary Chrome did not create its window.' }
    Demand-Owner
    $result.pid=$owner.Id; $result.startedAt=$owner.StartTime.ToUniversalTime().ToString('O'); $result.window=$handle.ToInt64()
    @{ pid=$owner.Id; creationFileTime=$identity; window=$handle.ToInt64(); profile=$profile } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'native-window-owner.json') -Encoding UTF8
    Save-Accessible 'accessible-before-focus'
    [WorktreeChromeWindow]::ShowWindow($handle,3) | Out-Null; Foreground
    $root = [Windows.Automation.AutomationElement]::FromHandle($handle)
    if (-not $Probe) {
        Navigate-Address $root $Url
    }
    Capture 'initial-window'
    Save-Accessible 'accessible-initial'
    if ($Probe) {
        $button = Find-Name $root 'Проверить управление'
        Capture 'ordinary-chrome-before'
        Invoke-Element $button
        Find-Name $root 'Управление работает' | Out-Null
        Capture 'ordinary-chrome-after'
        if ($ProbeNavigation) {
            Navigate-Address $root ($uri.GetLeftPart([UriPartial]::Authority) + '/native-window-next')
            Find-Name $root 'Переход работает' | Out-Null
            Capture 'ordinary-chrome-navigation'
        }
    } elseif ($ReadOnly) {
        if (-not $BlockedDirectory -or -not $BlockedBranch -or $CleanDirectory -or $CleanBranch) { throw 'Read-only sequence requires just the existing target, never a deletion target.' }
        $blocked = Find-Name $root ('Worktree ' + $BlockedBranch + ' ' + $BlockedDirectory) 30
        (Find-Name $blocked 'Удалить навсегда').SetFocus()
        Capture 'installed-permanent-wide'
        [WorktreeChromeWindow]::ShowWindow($handle,9) | Out-Null
        [WorktreeChromeWindow]::MoveWindow($handle,32,32,560,940,$true) | Out-Null
        (Find-Name $blocked 'Удалить навсегда').SetFocus()
        Capture 'installed-permanent-narrow'
        Foreground; [Windows.Forms.SendKeys]::SendWait('^{+}'); [Windows.Forms.SendKeys]::SendWait('^{+}')
        Capture 'installed-permanent-narrow-zoom'
        [Windows.Forms.SendKeys]::SendWait('^0')
        [WorktreeChromeWindow]::ShowWindow($handle,3) | Out-Null
        Capture 'installed-permanent-final'
    } else {
        if (-not $BlockedDirectory -or -not $CleanDirectory -or -not $BlockedBranch -or -not $CleanBranch) { throw 'Exact owned fixture targets are required.' }
        $blocked = Find-Name $root ('Worktree ' + $BlockedBranch + ' ' + $BlockedDirectory) 30
        $delete = Find-Name $blocked 'Удалить навсегда'; $delete.SetFocus()
        Capture 'permanent-wide'
        Invoke-Element (Find-Name $blocked 'Проблемы прошлой попытки')
        $problems = Find-Name $root 'Проблемы удаления'
        Find-Name $problems 'Связанные программы' | Out-Null
        Capture 'permanent-problems'
        Invoke-Element (Find-Name $problems 'Закрыть')
        [WorktreeChromeWindow]::ShowWindow($handle,9) | Out-Null
        [WorktreeChromeWindow]::MoveWindow($handle,32,32,560,940,$true) | Out-Null
        $blocked = Find-Name $root ('Worktree ' + $BlockedBranch + ' ' + $BlockedDirectory)
        (Find-Name $blocked 'Удалить навсегда').SetFocus()
        Capture 'permanent-narrow'
        Foreground; [Windows.Forms.SendKeys]::SendWait('^{+}'); [Windows.Forms.SendKeys]::SendWait('^{+}')
        Capture 'permanent-narrow-zoom'
        [Windows.Forms.SendKeys]::SendWait('^0')
        [WorktreeChromeWindow]::ShowWindow($handle,3) | Out-Null
        $clean = Find-Name $root ('Worktree ' + $CleanBranch + ' ' + $CleanDirectory)
        Invoke-Element (Find-Name $clean 'Удалить навсегда')
        $confirmation = Find-Name $root 'Удалить копию навсегда?'
        Capture 'permanent-confirm'
        Invoke-Element (Find-Name $confirmation 'Удалить навсегда')
        Invoke-Element (Find-Name $root 'Очередь удаления')
        $queue = Find-Name $root 'Очередь удаления worktree'
        $completed = Find-Name $queue ('Удаление ' + $CleanBranch + ' ' + $CleanDirectory)
        Find-Name $completed 'Удалено' 30 | Out-Null
        Find-Name $completed 'Копия удалена навсегда. Ветка и история сохранены.' | Out-Null
        Capture 'permanent-completed'
        Invoke-Element (Find-Name $queue 'Закрыть')
        $blocked = Find-Name $root ('Worktree ' + $BlockedBranch + ' ' + $BlockedDirectory)
        (Find-Name $blocked 'Удалить навсегда').SetFocus()
        Capture 'permanent-final'
    }
    $result.passed=$true
} catch {
    $result.error=$_.Exception.Message
    if ($owner -and $handle -ne [IntPtr]::Zero) {
        try { Save-Accessible 'accessible-failure' } catch { $result.accessibilityError=$_.Exception.Message }
        if ([WorktreeChromeWindow]::GetForegroundWindow() -eq $handle) {
            try { Capture 'ordinary-chrome-failure' } catch { $result.captureError=$_.Exception.Message }
        } else { $result.captureError='Owned Chrome is not foreground; failure capture skipped without another focus wait.' }
    }
    throw
} finally {
    if ($owner -and $handle -ne [IntPtr]::Zero) {
        try { Demand-Owner; $result.closeRequested=[WorktreeChromeWindow]::PostMessage($handle,0x10,[IntPtr]::Zero,[IntPtr]::Zero); $result.exitedAfterClose=$owner.WaitForExit(5000) } catch { $result.closeError=$_.Exception.Message }
    }
    $result | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $output 'native-window-result.json') -Encoding UTF8
}
