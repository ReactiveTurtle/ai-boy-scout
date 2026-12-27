param(
    [ValidateSet('Launch','Process','Inspect','Read','Key','Mouse','Capture','Close','FocusOwned','WindowOwnership')][string]$Action='Read',
    [Parameter(Mandatory)][string]$StatePath,
    [string]$Output,
    [ValidateSet('CtrlP','Enter','Escape','Down','Up','Text')][string]$Key,
    [string]$Text,
    [string]$ProofDirectory,
    [int]$Column,
    [int]$Row,
    [switch]$Click,
    [switch]$RealPointer,
    [ValidateRange(-120,120)][int]$Wheel=0,
    [int]$Columns,
    [int]$Rows,
    [switch]$StrictInteractiveGuard,
    [switch]$DedicatedTerminal,
    [string]$ExpectedServiceUrl,
    [string]$LaunchId,
    [int]$ExpectedClientPid,
    [string]$ExpectedClientStarted,
    [string]$ExpectedClientExe,
    [string]$SessionId='ses_d7d04f6b4ffeCbNTs7bUBSmULY',
    [string]$Directory=(Get-Location).Path
)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
# AttachConsole/FreeConsole affect the calling process. This helper must own its
# own pwsh process; calling it with & inside invoke-verify breaks terminal
# publication by detaching the verifier's console before its final Git/owner call.
$entryArgs=[Environment]::GetCommandLineArgs()
$fileIndex=[Array]::IndexOf($entryArgs,'-File')
if ($fileIndex -lt 0 -or $fileIndex+1 -ge $entryArgs.Length -or [IO.Path]::GetFullPath($entryArgs[$fileIndex+1]) -ne $PSCommandPath) {
    throw 'Launch terminal.ps1 only in a separate pwsh -NoProfile -File process, never with & in the verifier process.'
}
if ($Wheel -and ($Action -ne 'Mouse' -or !$RealPointer)) { throw 'Wheel requires Mouse -RealPointer and the owned foreground guard.' }
$StatePath=[IO.Path]::GetFullPath($StatePath)
if ($Action -eq 'FocusOwned' -and (!$StrictInteractiveGuard -or !$LaunchId -or
    $ExpectedClientPid -le 0 -or !$ExpectedClientStarted -or !$ExpectedClientExe)) {
    throw 'FocusOwned requires strict mode and explicit original launchId/PID/start/exe.'
}
. (Join-Path $PSScriptRoot 'focus-owned.ps1')
if ($StrictInteractiveGuard -and $Action -in @('Launch','Inspect','Key','Mouse','Capture','FocusOwned')) {
    & (Join-Path $PSScriptRoot '../WorktreeCatalogSmoke/read-session-lock-state.ps1') -OutputPath "$StatePath.desktop.json" | Out-Null
    $desktop=Get-Content -Raw "$StatePath.desktop.json" | ConvertFrom-Json
    if ($desktop.lockState -ne 'Unlocked') { throw 'Desktop is not confirmed Unlocked; no interactive action.' }
}
if ($Action -eq 'Launch') {
    if (Test-Path $StatePath) { throw 'State already exists; reconcile the original test client, do not launch twice.' }
    New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
    $exe=(Get-Command opencode).Source
    if ($ExpectedServiceUrl) {
        $service=& $exe service status
        if ($LASTEXITCODE -ne 0 -or $service.Trim() -cne $ExpectedServiceUrl) { throw 'Original service unavailable/changed; no TUI launch.' }
    }
    # A CLI attachment publishes its environment to its existing native session.
    # Never leak transient verifier/deployment markers into that durable context.
    $environment=@{BOY_SCOUT_VERIFY_SESSION=$null;BOY_SCOUT_UPDATE_SESSION=$null;BOY_SCOUT_UPDATE_MODE=$null;BOY_SCOUT_WISHES_TUI_PROOF=$null;OPENCODE_CLI_CONFIG_CONTENT=$null}
    if ($ProofDirectory) {
        $environment.BOY_SCOUT_WISHES_TUI_PROOF=[IO.Path]::GetFullPath($ProofDirectory)
        New-Item -ItemType Directory -Force -Path $environment.BOY_SCOUT_WISHES_TUI_PROOF | Out-Null
        $environment.OPENCODE_CLI_CONFIG_CONTENT=@{plugins=@((Join-Path $PSScriptRoot 'driver'))} | ConvertTo-Json -Compress
    }
    if ($StrictInteractiveGuard) {
        if (!$LaunchId) { throw 'Strict launch requires an original attempt ID.' }
        $intent=@{launchId=$LaunchId;session=$SessionId;directory=$Directory;exe=$exe;state='Attempting';outcome='Unknown'}
        if ($DedicatedTerminal) {
            # Explicit new window, never default-terminal routing into a user's tab.
            $wt=(Get-Command wt.exe -ErrorAction Stop).Source
            $pwsh=(Get-Command pwsh.exe -ErrorAction Stop).Source
            $intent.terminalMode='dedicated-wt-v1';$intent.terminalTitle="wishes-test-$LaunchId"
            $intent.proofDirectory=$environment.BOY_SCOUT_WISHES_TUI_PROOF
        }
        $intent=$intent | ConvertTo-Json
        $intentFile=[IO.File]::Open("$StatePath.launch.json",[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
        try { $bytes=[Text.Encoding]::UTF8.GetBytes($intent);$intentFile.Write($bytes);$intentFile.Flush($true) } finally { $intentFile.Dispose() }
    }
    if ($DedicatedTerminal) {
        if (!$StrictInteractiveGuard) { throw 'Dedicated terminal requires strict original launch identity.' }
        $childScript=Join-Path $PSScriptRoot 'terminal-child.ps1'
        Start-Process -FilePath $wt -ArgumentList @('-w','new','--maximized','new-tab','--title',"wishes-test-$LaunchId",
          '--suppressApplicationTitle','--startingDirectory',"`"$Directory`"","`"$pwsh`"",'-NoProfile','-File',"`"$childScript`"",
          '-StatePath',"`"$StatePath`"",'-LaunchId',$LaunchId) -PassThru | Out-Null
        $deadline=[DateTimeOffset]::UtcNow.AddSeconds(30)
        while (!(Test-Path -LiteralPath $StatePath) -and [DateTimeOffset]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
        if (!(Test-Path -LiteralPath $StatePath)) { throw 'Original dedicated client launch is Unknown; inspect original intent, never relaunch.' }
        $record=Get-Content -Raw $StatePath | ConvertFrom-Json -DateKind String
        if ($record.launchId -cne $LaunchId -or $record.exe -cne $exe -or $record.session -cne $SessionId) { throw 'Dedicated child identity differs.' }
        Write-Output "Owned dedicated TUI client PID $($record.pid). No prompt was supplied."
        return
    }
    $process=Start-Process -FilePath $exe -ArgumentList @('-s',$SessionId,$Directory) -WorkingDirectory $Directory -WindowStyle Maximized -PassThru -Environment $environment
    $identity=@{pid=$process.Id;started=$process.StartTime.ToUniversalTime().ToString('o');exe=$exe;session=$SessionId}
    if ($StrictInteractiveGuard) {
        $identity.launchId=$LaunchId
        $stateFile=[IO.File]::Open($StatePath,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
        try { $bytes=[Text.Encoding]::UTF8.GetBytes(($identity|ConvertTo-Json));$stateFile.Write($bytes);$stateFile.Flush($true) } finally { $stateFile.Dispose() }
    } else { $identity | ConvertTo-Json | Set-Content -Encoding utf8 $StatePath }
    Write-Output "Owned TUI client PID $($process.Id). No prompt was supplied."
    return
}
$state=Get-Content $StatePath -Raw | ConvertFrom-Json -DateKind String
if ($LaunchId -and $state.launchId -cne $LaunchId) { throw 'Original launch attempt differs; no process action.' }
if (($ExpectedClientPid -and $state.pid -ne $ExpectedClientPid) -or ($ExpectedClientStarted -and $state.started -cne $ExpectedClientStarted) -or ($ExpectedClientExe -and $state.exe -cne $ExpectedClientExe)) { throw 'Original expected client identity changed; no process action.' }
if ($Action -eq 'Process') {
    if (!$state.pid -or !$state.started -or !$state.exe) { throw 'Saved process identity incomplete; Unknown.' }
    try { $owned=Get-Process -Id $state.pid -ErrorAction Stop }
    catch {
        if ($_.FullyQualifiedErrorId -like 'NoProcessFoundForGivenId,*') {
            @{state='Absent';pid=$state.pid;started=$state.started;exe=$state.exe;session=$state.session} | ConvertTo-Json; return
        }
        throw
    }
    $actualPath=$owned.Path;$actualStart=$owned.StartTime.ToUniversalTime().ToString('o')
    if (!$actualPath -or !$actualStart) { throw 'Process access incomplete; Unknown.' }
    @{state=$(if ($actualPath -ceq $state.exe -and $actualStart -ceq $state.started) {'OwnedLive'} else {'Reused'});pid=$owned.Id;started=$actualStart;exe=$actualPath;session=$state.session} | ConvertTo-Json
    return
}
$process=Get-Process -Id $state.pid
if ($process.Path -ne $state.exe -or $process.StartTime.ToUniversalTime().ToString('o') -ne $state.started) { throw 'Owned TUI process identity differs.' }
if ($Action -eq 'Close') { Stop-Process -Id $process.Id; Write-Output 'Closed only the owned TUI client process; no session interrupt API.'; return }
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class OwnedWishTerminal {
  [StructLayout(LayoutKind.Sequential)] public struct COORD { public short X,Y; public COORD(short x, short y){X=x;Y=y;} }
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public short Left,Top,Right,Bottom; }
  [StructLayout(LayoutKind.Sequential)] public struct INFO { public COORD Size,Cursor; public ushort Attributes; public RECT Window; public COORD Maximum; }
  [StructLayout(LayoutKind.Sequential)] public struct WINRECT { public int Left,Top,Right,Bottom; }
  [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X,Y; }
  [StructLayout(LayoutKind.Sequential)] public struct SELECTION { public uint Flags; public COORD Anchor; public RECT Region; }
  [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)] public struct FONTINFO {
    public uint Size,Index; public COORD Cell; public int Family,Weight;
    [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Face;
  }
  [StructLayout(LayoutKind.Explicit,Size=20)] public struct INPUT {
    [FieldOffset(0)] public ushort Type;
    [FieldOffset(4)] public int Down;
    [FieldOffset(8)] public ushort Repeat;
    [FieldOffset(10)] public ushort VirtualKey;
    [FieldOffset(12)] public ushort Scan;
    [FieldOffset(14)] public char Unicode;
    [FieldOffset(16)] public uint Control;
    [FieldOffset(4)] public COORD MousePosition;
    [FieldOffset(8)] public uint MouseButton;
    [FieldOffset(12)] public uint MouseControl;
    [FieldOffset(16)] public uint MouseFlags;
  }
  [DllImport("kernel32.dll",SetLastError=true)] public static extern bool FreeConsole();
  [DllImport("kernel32.dll",SetLastError=true)] public static extern bool AttachConsole(uint id);
    [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
    [DllImport("kernel32.dll",SetLastError=true)] public static extern uint GetConsoleProcessList([Out] uint[] ids,uint count);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern int GetClassNameW(IntPtr window,StringBuilder name,int count);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr window);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr window);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr window);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window,out uint processId);
  [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window,uint flags);
  [DllImport("dwmapi.dll")] public static extern int DwmFlush();
  [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr window,out WINRECT rect);
  [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr window);
  [DllImport("user32.dll")] public static extern bool ClientToScreen(IntPtr window,ref POINT point);
  [DllImport("user32.dll")] public static extern bool SetCursorPos(int x,int y);
  [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
  [DllImport("user32.dll")] public static extern void mouse_event(uint flags,uint x,uint y,uint data,UIntPtr extra);
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr CreateFile(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
  [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetConsoleScreenBufferInfo(IntPtr handle,out INFO info);
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool ReadConsoleOutputCharacterW(IntPtr handle,StringBuilder text,uint count,COORD start,out uint read);
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool WriteConsoleInputW(IntPtr handle,INPUT[] data,uint count,out uint written);
  [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
  [DllImport("kernel32.dll")] public static extern bool GetConsoleSelectionInfo(out SELECTION selection);
  [DllImport("kernel32.dll")] static extern bool GetConsoleMode(IntPtr handle,out uint mode);
  [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern bool GetCurrentConsoleFontEx(IntPtr handle,bool maximum,ref FONTINFO font);
  public static COORD CellSize() {
    var h=Open("CONOUT$",0x80000000); try {
      var font=new FONTINFO{Size=(uint)Marshal.SizeOf<FONTINFO>()};
      if(!GetCurrentConsoleFontEx(h,false,ref font)||font.Cell.X<=0||font.Cell.Y<=0)throw new System.ComponentModel.Win32Exception();
      return font.Cell;
    } finally { CloseHandle(h); }
  }
  public static COORD WindowCells() {
    var h=Open("CONOUT$",0x80000000); try {
      INFO info; if(!GetConsoleScreenBufferInfo(h,out info))throw new System.ComponentModel.Win32Exception();
      return new COORD((short)(info.Window.Right-info.Window.Left+1),(short)(info.Window.Bottom-info.Window.Top+1));
    } finally { CloseHandle(h); }
  }
  public static uint InputMode() {
    var h=Open("CONIN$",0x80000000); try { uint mode; if(!GetConsoleMode(h,out mode))throw new System.ComponentModel.Win32Exception(); return mode; }
    finally { CloseHandle(h); }
  }
  static IntPtr Open(string name,uint access) { var h=CreateFile(name,access,3,IntPtr.Zero,3,0,IntPtr.Zero); if(h.ToInt64()==-1)throw new System.ComponentModel.Win32Exception(); return h; }
  public static string Read() {
    var h=Open("CONOUT$",0x80000000); try {
      INFO info; if(!GetConsoleScreenBufferInfo(h,out info)) throw new System.ComponentModel.Win32Exception();
      var result=new StringBuilder();
      for(short y=info.Window.Top;y<=info.Window.Bottom;y++) {
        var line=new StringBuilder(info.Size.X); uint count;
        if(!ReadConsoleOutputCharacterW(h,line,(uint)info.Size.X,new COORD(0,y),out count))throw new System.ComponentModel.Win32Exception();
        result.AppendLine(line.ToString().TrimEnd());
      }
      return result.ToString();
    } finally { CloseHandle(h); }
  }
  public static void Key(ushort key,char c,uint control) {
    var h=Open("CONIN$",0x40000000); try {
      var events=new INPUT[2];
      events[0]=new INPUT{Type=1,Down=1,Repeat=1,VirtualKey=key,Unicode=c,Control=control};
      events[1]=events[0]; events[1].Down=0; uint written;
      if(!WriteConsoleInputW(h,events,2,out written)||written!=2)throw new System.ComponentModel.Win32Exception();
    } finally { CloseHandle(h); }
  }
  public static void Mouse(short x, short y, bool click) {
    var h=Open("CONIN$",0x40000000); try {
      var move=new INPUT{Type=2,MousePosition=new COORD(x,y),MouseFlags=1};
      var data=click ? new[]{move,new INPUT{Type=2,MousePosition=new COORD(x,y),MouseButton=1},new INPUT{Type=2,MousePosition=new COORD(x,y)}} : new[]{move};
      uint written; if(!WriteConsoleInputW(h,data,(uint)data.Length,out written)||written!=data.Length)throw new System.ComponentModel.Win32Exception();
    } finally { CloseHandle(h); }
  }
}
'@
[OwnedWishTerminal]::FreeConsole() | Out-Null
if (![OwnedWishTerminal]::AttachConsole([uint32]$process.Id)) { throw "Cannot attach to the owned TUI console: $([Runtime.InteropServices.Marshal]::GetLastWin32Error())" }
$window=[OwnedWishTerminal]::GetConsoleWindow()
function Assert-OwnedTerminalTab([IntPtr]$Handle,[string]$Title) {
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    $element=[System.Windows.Automation.AutomationElement]::FromHandle($Handle)
    $condition=[System.Windows.Automation.PropertyCondition]::new(
      [System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::TabItem)
    $tabs=@($element.FindAll([System.Windows.Automation.TreeScope]::Descendants,$condition))
    if ($tabs.Count -ne 1 -or $tabs[0].Current.Name -cne $Title -or $tabs[0].Current.IsOffscreen -or
        !$tabs[0].GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected) {
        throw 'FocusOwned: dedicated window must contain exactly the original selected test tab.'
    }
}
function Read-OwnedWindowSnapshot {
    & (Join-Path $PSScriptRoot '../WorktreeCatalogSmoke/read-session-lock-state.ps1') -OutputPath "$StatePath.desktop.json" | Out-Null
    $desktopNow=Get-Content -Raw "$StatePath.desktop.json" | ConvertFrom-Json
    $savedNow=Get-Content -Raw $StatePath | ConvertFrom-Json -DateKind String
    foreach ($key in @('pid','started','exe','launchId','session','terminalMode','terminalTitle')) {
        if ($savedNow.$key -cne $state.$key) { throw "FocusOwned: saved original identity changed ($key)." }
    }
    $ownedNow=Get-Process -Id $state.pid -ErrorAction Stop
    $console=[OwnedWishTerminal]::GetConsoleWindow();$handle=$console;$bridge=$null
    if ($state.terminalMode -ceq 'dedicated-wt-v1') {
        $intent=Get-Content -Raw "$StatePath.launch.json" | ConvertFrom-Json -DateKind String
        if ($intent.terminalMode -cne $state.terminalMode -or $intent.launchId -cne $state.launchId -or
            $intent.terminalTitle -cne $state.terminalTitle) { throw 'FocusOwned: dedicated original intent changed.' }
        $consolePid=[uint32]0
        if (![OwnedWishTerminal]::GetWindowThreadProcessId($console,[ref]$consolePid)) { throw 'FocusOwned: console PID unavailable.' }
        $name=[Text.StringBuilder]::new(256)
        [void][OwnedWishTerminal]::GetClassNameW($console,$name,256)
        $ids=[uint32[]]::new(32);$count=[OwnedWishTerminal]::GetConsoleProcessList($ids,32)
        if ($count -lt 1 -or $count -gt 32) { throw 'FocusOwned: console process scope unavailable.' }
        $scopePids=@($ids[0..($count-1)])
        $supervisor=Get-Process -Id $state.supervisor.pid -ErrorAction Stop
        if ($supervisor.Path -cne $state.supervisor.exe -or $supervisor.StartTime.ToUniversalTime().ToString('o') -cne $state.supervisor.started -or
            $supervisor.SessionId -ne $ownedNow.SessionId) { throw 'FocusOwned: original supervisor identity differs.' }
        $handle=[OwnedWishTerminal]::GetAncestor($console,3)
        $hostPid=[uint32]0
        if (![OwnedWishTerminal]::GetWindowThreadProcessId($handle,[ref]$hostPid)) { throw 'FocusOwned: physical host PID unavailable.' }
        $hostProcess=Get-Process -Id $hostPid -ErrorAction Stop
        $hostClass=[Text.StringBuilder]::new(256);[void][OwnedWishTerminal]::GetClassNameW($handle,$hostClass,256)
        Assert-OwnedTerminalTab $handle $state.terminalTitle
        $bridge=@{contract='owned-dedicated-terminal-v1';console=$console.ToInt64();consolePid=$consolePid;consoleClass=$name.ToString();
          consolePids=$scopePids;helperPid=$PID;supervisorPid=$supervisor.Id;
          supervisorExe=$supervisor.Path;supervisorStarted=$supervisor.StartTime.ToUniversalTime().ToString('o');title=$state.terminalTitle;
          consoleRootOwner=$handle.ToInt64();hostClass=$hostClass.ToString();hostPid=$hostProcess.Id;
          hostExe=$hostProcess.Path;hostStarted=$hostProcess.StartTime.ToUniversalTime().ToString('o');
          hostSession=$hostProcess.SessionId;clientSession=$ownedNow.SessionId;singleSelectedTab=$true}
    }
    $root=[OwnedWishTerminal]::GetAncestor($handle,2);$rootOwner=[OwnedWishTerminal]::GetAncestor($handle,3)
    $windowPid=[uint32]0;$rootPid=[uint32]0;$rootOwnerPid=[uint32]0
    if (![OwnedWishTerminal]::GetWindowThreadProcessId($handle,[ref]$windowPid) -or
        ![OwnedWishTerminal]::GetWindowThreadProcessId($root,[ref]$rootPid) -or
        ![OwnedWishTerminal]::GetWindowThreadProcessId($rootOwner,[ref]$rootOwnerPid)) { throw 'FocusOwned: HWND ownership read unavailable.' }
    @{lockState=$desktopNow.lockState;pid=$ownedNow.Id;started=$ownedNow.StartTime.ToUniversalTime().ToString('o');exe=$ownedNow.Path;
      launchId=$savedNow.launchId;session=$savedNow.session;hwnd=$handle.ToInt64();windowPid=$windowPid;root=$root.ToInt64();rootPid=$rootPid;
      rootOwner=$rootOwner.ToInt64();rootOwnerPid=$rootOwnerPid;visible=[OwnedWishTerminal]::IsWindowVisible($handle);bridge=$bridge;
      maximized=[OwnedWishTerminal]::IsZoomed($handle);iconic=[OwnedWishTerminal]::IsIconic($handle);foreground=[OwnedWishTerminal]::GetForegroundWindow().ToInt64()}
}
if ($StrictInteractiveGuard -and $state.terminalMode -ceq 'dedicated-wt-v1' -and $Action -in @('FocusOwned','Inspect','Key','Mouse','Capture')) {
    $initial=Read-OwnedWindowSnapshot
    Write-OwnedFocusRecord "$StatePath.binding-$([Guid]::NewGuid().ToString('N')).json" $initial
    $expected=@{pid=$state.pid;started=$state.started;exe=$state.exe;launchId=$state.launchId;session=$state.session;
      terminalMode=$state.terminalMode;terminalTitle=$state.terminalTitle;consoleCreatorPid=$state.supervisor.pid}
    Assert-OwnedFocusSnapshot $expected $initial
    $window=[IntPtr]::new($initial.hwnd)
    if ($Action -ne 'FocusOwned') {
        $pin=Get-Content -Raw "$StatePath.focus-attempt.json" | ConvertFrom-Json -DateKind String
        foreach ($identityField in @('pid','started','exe','launchId','session','terminalMode','terminalTitle','consoleCreatorPid')) {
            if ($pin.identity.$identityField -cne $expected.$identityField) { throw "FocusOwned: original pinned client identity changed ($identityField)." }
        }
        Assert-OwnedFocusSnapshot $expected $initial $pin.window $pin.before.bridge
    }
}
$previousDpi=[IntPtr]::Zero
# Physical capture/pointer coordinates must agree with the renderer on scaled
# displays. This changes only this helper's coordinate interpretation, never the
# owned window bounds, terminal size, viewport or desktop scaling settings.
if ($Action -in @('Capture','Inspect') -or ($Action -eq 'Mouse' -and $RealPointer)) {
    $previousDpi=[OwnedWishTerminal]::SetThreadDpiAwarenessContext([IntPtr]::new(-4))
    if ($previousDpi -eq [IntPtr]::Zero) { [OwnedWishTerminal]::FreeConsole() | Out-Null; throw 'Cannot obtain physical coordinates for the owned window.' }
}
$cell=$null;$logicalCell=$null;$consoleGrid=$null;$windowDpi=0
if ($Action -in @('Capture','Mouse','Inspect')) {
    $windowDpi=[OwnedWishTerminal]::GetDpiForWindow($window)
    if (!$windowDpi) { [OwnedWishTerminal]::FreeConsole() | Out-Null; throw 'Owned console DPI unavailable; pointer geometry is not confirmed.' }
    # Full-screen capture needs no console font/cell API (unsupported by ConPTY).
    # Pointer/hover/Inspect still require the complete original geometry checks.
    if ($Action -ne 'Capture' -or $Columns -gt 0 -or $Rows -gt 0) {
        $logicalCell=[OwnedWishTerminal]::CellSize()
        $consoleGrid=[OwnedWishTerminal]::WindowCells()
        $cell=[OwnedWishTerminal+COORD]::new([short][Math]::Round($logicalCell.X*$windowDpi/96.0),[short][Math]::Round($logicalCell.Y*$windowDpi/96.0))
    }
}
# UI automation must not leave the PowerShell helper attached to the live TUI:
# ConsoleHost output/teardown can overwrite its screen and disturb mouse state.
if ($Action -eq 'Capture' -or ($Action -eq 'Mouse' -and $RealPointer)) { [OwnedWishTerminal]::FreeConsole() | Out-Null }
try {
    if ($Action -eq 'WindowOwnership') {
        if (!$Output) { throw 'Supply output JSON path.' }
        $ids=[uint32[]]::new(32)
        $count=[OwnedWishTerminal]::GetConsoleProcessList($ids,32)
        if ($count -lt 1 -or $count -gt 32) { throw 'Console process scope unavailable or exceeds bounded limit.' }
        $ownerPid=[uint32]0
        if (![OwnedWishTerminal]::GetWindowThreadProcessId($window,[ref]$ownerPid)) { throw 'Console HWND owner unavailable.' }
        $hostProcess=Get-Process -Id $ownerPid -ErrorAction Stop
        $name=[Text.StringBuilder]::new(256)
        if (![OwnedWishTerminal]::GetClassNameW($window,$name,256)) { throw 'Console HWND class unavailable.' }
        $root=[OwnedWishTerminal]::GetAncestor($window,2);$rootOwner=[OwnedWishTerminal]::GetAncestor($window,3)
        $rootOwnerPid=[uint32]0
        if (![OwnedWishTerminal]::GetWindowThreadProcessId($rootOwner,[ref]$rootOwnerPid)) { throw 'Root owner PID unavailable.' }
        $rootOwnerProcess=Get-Process -Id $rootOwnerPid -ErrorAction Stop
        $rootName=[Text.StringBuilder]::new(256)
        if (![OwnedWishTerminal]::GetClassNameW($rootOwner,$rootName,256)) { throw 'Root owner class unavailable.' }
        @{readOnly=$true;activationCalled=$false;client=$state;helperPid=$PID;consolePids=@($ids[0..($count-1)]);
          window=$window.ToInt64();root=$root.ToInt64();rootOwner=$rootOwner.ToInt64();class=$name.ToString();
          host=@{pid=$hostProcess.Id;exe=$hostProcess.Path;started=$hostProcess.StartTime.ToUniversalTime().ToString('o');session=$hostProcess.SessionId};
          rootOwnerWindow=@{hwnd=$rootOwner.ToInt64();class=$rootName.ToString();visible=[OwnedWishTerminal]::IsWindowVisible($rootOwner);
            maximized=[OwnedWishTerminal]::IsZoomed($rootOwner);root=[OwnedWishTerminal]::GetAncestor($rootOwner,2).ToInt64();
            rootOwner=[OwnedWishTerminal]::GetAncestor($rootOwner,3).ToInt64();
            pid=$rootOwnerProcess.Id;exe=$rootOwnerProcess.Path;started=$rootOwnerProcess.StartTime.ToUniversalTime().ToString('o');session=$rootOwnerProcess.SessionId};
          clientSession=$process.SessionId;visible=[OwnedWishTerminal]::IsWindowVisible($window);maximized=[OwnedWishTerminal]::IsZoomed($window);
          foreground=[OwnedWishTerminal]::GetForegroundWindow().ToInt64()} | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 $Output
        return
    }
    if ($Action -eq 'FocusOwned') {
        $expected=@{pid=$ExpectedClientPid;started=$ExpectedClientStarted;exe=$ExpectedClientExe;launchId=$LaunchId;session=$state.session;
          terminalMode=$state.terminalMode;terminalTitle=$state.terminalTitle;consoleCreatorPid=$state.supervisor.pid}
        $snapshot={
            Read-OwnedWindowSnapshot
        }
        Invoke-OwnedFocus -Strict:$StrictInteractiveGuard -StatePath $StatePath -Expected $expected -ReadSnapshot $snapshot -Activate {
            param($handle) [OwnedWishTerminal]::SetForegroundWindow([IntPtr]$handle)
        } | Out-Null
        return
    }
    if ($StrictInteractiveGuard -and $Action -in @('Inspect','Key','Mouse','Capture')) {
        if (!$window -or ![OwnedWishTerminal]::IsZoomed($window)) { throw 'Strict guard: owned console is not maximized.' }
        if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { throw 'Strict guard: owned console lost foreground; no input/capture or focus steal.' }
    }
    if ($Action -eq 'Inspect') {
        if (!$Output) { throw 'Supply output JSON path.' }
        $selection=[OwnedWishTerminal+SELECTION]::new()
        if (![OwnedWishTerminal]::GetConsoleSelectionInfo([ref]$selection)) { throw 'Cannot inspect owned console selection.' }
        $rect=[OwnedWishTerminal+WINRECT]::new(); $point=[OwnedWishTerminal+POINT]::new()
        [OwnedWishTerminal]::GetClientRect($window,[ref]$rect) | Out-Null
        [OwnedWishTerminal]::ClientToScreen($window,[ref]$point) | Out-Null
        @{pid=$process.Id;window=$window.ToInt64();foreground=[OwnedWishTerminal]::GetForegroundWindow().ToInt64();
          maximized=[OwnedWishTerminal]::IsZoomed($window);selectionFlags=$selection.Flags;inputMode=[OwnedWishTerminal]::InputMode();
          cell=@{width=$cell.X;height=$cell.Y};
          logicalCell=@{width=$logicalCell.X;height=$logicalCell.Y};dpi=$windowDpi;consoleGrid=@{columns=$consoleGrid.X;rows=$consoleGrid.Y};
          client=@{x=$point.X;y=$point.Y;width=$rect.Right-$rect.Left;height=$rect.Bottom-$rect.Top}} |
          ConvertTo-Json -Depth 3 | Set-Content -Encoding utf8 $Output
    } elseif ($Action -eq 'Capture') {
        if (!$Output) { throw 'Supply output PNG path.' }
        @{window=$window.ToInt64();maximized=[OwnedWishTerminal]::IsZoomed($window);foreground=[OwnedWishTerminal]::GetForegroundWindow().ToInt64()} | ConvertTo-Json | Set-Content -Encoding utf8 "$StatePath.window.json"
        if (!$window -or ![OwnedWishTerminal]::IsZoomed($window)) { throw 'Owned TUI window is not a real maximized console; capture is blocked.' }
        Invoke-OwnedForegroundFallback -Strict:$StrictInteractiveGuard -Window $window -ReadForeground { [OwnedWishTerminal]::GetForegroundWindow() } -Activate { param($handle) [OwnedWishTerminal]::SetForegroundWindow($handle) }
        if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { throw 'Could not focus the owned TUI window. Do not capture another application.' }
        [OwnedWishTerminal]::DwmFlush() | Out-Null
        Start-Sleep -Milliseconds 120
        if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { throw 'Owned TUI lost foreground before capture. No screenshot was taken.' }
        if ($state.terminalMode -ceq 'dedicated-wt-v1') { Assert-OwnedTerminalTab $window $state.terminalTitle }
        if ($Columns -gt 0 -and $Rows -gt 0) {
            $rect=[OwnedWishTerminal+WINRECT]::new(); $point=[OwnedWishTerminal+POINT]::new()
            [OwnedWishTerminal]::GetClientRect($window,[ref]$rect) | Out-Null
            [OwnedWishTerminal]::ClientToScreen($window,[ref]$point) | Out-Null
            $x=$point.X+[int](($Column+0.5)*$cell.X)
            $y=$point.Y+[int](($Row+0.5)*$cell.Y)
            [OwnedWishTerminal]::SetCursorPos($x+1,$y) | Out-Null
            [OwnedWishTerminal]::SetCursorPos($x,$y) | Out-Null
            Start-Sleep -Milliseconds 200
            [OwnedWishTerminal]::DwmFlush() | Out-Null
            if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { throw 'Owned TUI lost foreground before hover capture.' }
        }
        Add-Type -AssemblyName System.Windows.Forms,System.Drawing
        $screen=[System.Windows.Forms.Screen]::FromHandle($window).Bounds
        @{window=$window.ToInt64();maximized=[OwnedWishTerminal]::IsZoomed($window);foreground=[OwnedWishTerminal]::GetForegroundWindow().ToInt64();
          capture=@{x=$screen.X;y=$screen.Y;width=$screen.Width;height=$screen.Height};coordinateMode='PerMonitorV2'} |
          ConvertTo-Json -Depth 3 | Set-Content -Encoding utf8 "$StatePath.window.json"
        $image=[Drawing.Bitmap]::new($screen.Width,$screen.Height)
        $graphics=[Drawing.Graphics]::FromImage($image)
        try { $graphics.CopyFromScreen($screen.Location,[Drawing.Point]::Empty,$screen.Size); $image.Save([IO.Path]::GetFullPath($Output),[Drawing.Imaging.ImageFormat]::Png) }
        finally { $graphics.Dispose(); $image.Dispose() }
    } elseif ($Action -eq 'Read') {
        $screen=[OwnedWishTerminal]::Read()
        if ($Output) { $screen | Set-Content -Encoding utf8 $Output }
        $screen
    } elseif ($Action -eq 'Mouse') {
        if ($Column -lt 0 -or $Row -lt 0) { throw 'Negative mouse cell.' }
        if ($RealPointer) {
            if ($Columns -lt 1 -or $Rows -lt 1 -or $Column -ge $Columns -or $Row -ge $Rows) { throw 'Invalid actual native frame dimensions.' }
            if (![OwnedWishTerminal]::IsZoomed($window)) { throw 'Owned console is not maximized.' }
            Invoke-OwnedForegroundFallback -Strict:$StrictInteractiveGuard -Window $window -ReadForeground { [OwnedWishTerminal]::GetForegroundWindow() } -Activate { param($handle) [OwnedWishTerminal]::SetForegroundWindow($handle) }
            if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { throw 'Could not focus owned console for mouse input.' }
            [OwnedWishTerminal]::DwmFlush() | Out-Null
            $rect=[OwnedWishTerminal+WINRECT]::new(); $point=[OwnedWishTerminal+POINT]::new()
            if (![OwnedWishTerminal]::GetClientRect($window,[ref]$rect) -or ![OwnedWishTerminal]::ClientToScreen($window,[ref]$point)) { throw 'Could not read real window coordinates.' }
            $x=$point.X+[int](($Column+0.5)*$cell.X)
            $y=$point.Y+[int](($Row+0.5)*$cell.Y)
            @{cell=@{width=$cell.X;height=$cell.Y};logicalCell=@{width=$logicalCell.X;height=$logicalCell.Y};dpi=$windowDpi;consoleGrid=@{columns=$consoleGrid.X;rows=$consoleGrid.Y};frame=@{columns=$Columns;rows=$Rows};client=@{x=$point.X;y=$point.Y;width=$rect.Right-$rect.Left;height=$rect.Bottom-$rect.Top};pointer=@{x=$x;y=$y;column=$Column;row=$Row};wheel=$Wheel;click=[bool]$Click} | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 "$StatePath.pointer.json"
            if ($Columns -ne $consoleGrid.X -or $Rows -ne $consoleGrid.Y) { throw 'Actual console grid changed since the renderer frame; pointer blocked.' }
            $spareWidth=($rect.Right-$rect.Left)-$cell.X*$Columns
            $spareHeight=($rect.Bottom-$rect.Top)-$cell.Y*$Rows
            if ($cell.X -le 0 -or $cell.Y -le 0 -or $spareWidth -lt 0 -or $spareWidth -ge $cell.X -or $spareHeight -lt 0 -or $spareHeight -ge $cell.Y) { throw 'DPI-scaled console cells do not match the actual grid/window; pointer blocked.' }
            [OwnedWishTerminal]::SetCursorPos($x,$y) | Out-Null
            if ($Wheel) {
                for ($notch=0;$notch -lt [Math]::Abs($Wheel);$notch++) {
                    if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { throw 'Owned console lost focus; wheel cancelled.' }
                    $delta=[BitConverter]::ToUInt32([BitConverter]::GetBytes([int]([Math]::Sign($Wheel)*120)),0)
                    [OwnedWishTerminal]::mouse_event(0x0800,0,0,$delta,[UIntPtr]::Zero)
                    Start-Sleep -Milliseconds 30
                }
            }
            if ($Click) {
                if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { throw 'Owned console lost focus; click cancelled.' }
                [OwnedWishTerminal]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
                [OwnedWishTerminal]::mouse_event(4,0,0,0,[UIntPtr]::Zero)
            }
        } else { [OwnedWishTerminal]::Mouse([short]$Column,[short]$Row,[bool]$Click) }
    } elseif ($Action -eq 'Key') {
        switch ($Key) {
            CtrlP { [OwnedWishTerminal]::Key(80,[char]16,8) }
            Enter { [OwnedWishTerminal]::Key(13,[char]13,0) }
            Escape { [OwnedWishTerminal]::Key(27,[char]27,0) }
            Down { [OwnedWishTerminal]::Key(40,[char]0,256) }
            Up { [OwnedWishTerminal]::Key(38,[char]0,256) }
            Text { foreach ($character in $Text.ToCharArray()) { [OwnedWishTerminal]::Key(0,$character,0) } }
            default { throw 'Supply Key.' }
        }
    }
} catch {
    [IO.File]::WriteAllText("$StatePath.error.txt",$_.Exception.Message)
    throw
} finally {
    if ($previousDpi -ne [IntPtr]::Zero) { [OwnedWishTerminal]::SetThreadDpiAwarenessContext($previousDpi) | Out-Null }
    [OwnedWishTerminal]::FreeConsole() | Out-Null
}
