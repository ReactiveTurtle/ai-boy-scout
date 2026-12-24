param(
    [ValidateSet('Launch','Inspect','Read','Key','Mouse','Capture','Close')][string]$Action='Read',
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
if ($Action -eq 'Launch') {
    if (Test-Path $StatePath) { throw 'State already exists; reconcile the original test client, do not launch twice.' }
    New-Item -ItemType Directory -Force -Path (Split-Path $StatePath) | Out-Null
    $exe=(Get-Command opencode).Source
    # A CLI attachment publishes its environment to its existing native session.
    # Never leak transient verifier/deployment markers into that durable context.
    $environment=@{BOY_SCOUT_VERIFY_SESSION=$null;BOY_SCOUT_UPDATE_SESSION=$null;BOY_SCOUT_UPDATE_MODE=$null;BOY_SCOUT_WISHES_TUI_PROOF=$null;OPENCODE_CLI_CONFIG_CONTENT=$null}
    if ($ProofDirectory) {
        $environment.BOY_SCOUT_WISHES_TUI_PROOF=[IO.Path]::GetFullPath($ProofDirectory)
        New-Item -ItemType Directory -Force -Path $environment.BOY_SCOUT_WISHES_TUI_PROOF | Out-Null
        $environment.OPENCODE_CLI_CONFIG_CONTENT=@{plugins=@((Join-Path $PSScriptRoot 'driver'))} | ConvertTo-Json -Compress
    }
    $process=Start-Process -FilePath $exe -ArgumentList @('-s',$SessionId,$Directory) -WorkingDirectory $Directory -WindowStyle Maximized -PassThru -Environment $environment
    @{pid=$process.Id;started=$process.StartTime.ToUniversalTime().ToString('o');exe=$exe;session=$SessionId} | ConvertTo-Json | Set-Content -Encoding utf8 $StatePath
    Write-Output "Owned TUI client PID $($process.Id). No prompt was supplied."
    return
}
$state=Get-Content $StatePath -Raw | ConvertFrom-Json -DateKind String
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
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr window);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr window);
  [DllImport("dwmapi.dll")] public static extern int DwmFlush();
  [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr window,out WINRECT rect);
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
$previousDpi=[IntPtr]::Zero
# Physical capture/pointer coordinates must agree with the renderer on scaled
# displays. This changes only this helper's coordinate interpretation, never the
# owned window bounds, terminal size, viewport or desktop scaling settings.
if ($Action -in @('Capture','Inspect') -or ($Action -eq 'Mouse' -and $RealPointer)) {
    $previousDpi=[OwnedWishTerminal]::SetThreadDpiAwarenessContext([IntPtr]::new(-4))
    if ($previousDpi -eq [IntPtr]::Zero) { [OwnedWishTerminal]::FreeConsole() | Out-Null; throw 'Cannot obtain physical coordinates for the owned window.' }
}
$cell=if ($Action -in @('Capture','Mouse','Inspect')) { [OwnedWishTerminal]::CellSize() } else { $null }
# UI automation must not leave the PowerShell helper attached to the live TUI:
# ConsoleHost output/teardown can overwrite its screen and disturb mouse state.
if ($Action -eq 'Capture' -or ($Action -eq 'Mouse' -and $RealPointer)) { [OwnedWishTerminal]::FreeConsole() | Out-Null }
try {
    if ($Action -eq 'Inspect') {
        if (!$Output) { throw 'Supply output JSON path.' }
        $selection=[OwnedWishTerminal+SELECTION]::new()
        if (![OwnedWishTerminal]::GetConsoleSelectionInfo([ref]$selection)) { throw 'Cannot inspect owned console selection.' }
        $window=[OwnedWishTerminal]::GetConsoleWindow()
        $rect=[OwnedWishTerminal+WINRECT]::new(); $point=[OwnedWishTerminal+POINT]::new()
        [OwnedWishTerminal]::GetClientRect($window,[ref]$rect) | Out-Null
        [OwnedWishTerminal]::ClientToScreen($window,[ref]$point) | Out-Null
        @{pid=$process.Id;window=$window.ToInt64();foreground=[OwnedWishTerminal]::GetForegroundWindow().ToInt64();
          maximized=[OwnedWishTerminal]::IsZoomed($window);selectionFlags=$selection.Flags;inputMode=[OwnedWishTerminal]::InputMode();
          cell=@{width=$cell.X;height=$cell.Y};
          client=@{x=$point.X;y=$point.Y;width=$rect.Right-$rect.Left;height=$rect.Bottom-$rect.Top}} |
          ConvertTo-Json -Depth 3 | Set-Content -Encoding utf8 $Output
    } elseif ($Action -eq 'Capture') {
        if (!$Output) { throw 'Supply output PNG path.' }
        @{window=$window.ToInt64();maximized=[OwnedWishTerminal]::IsZoomed($window);foreground=[OwnedWishTerminal]::GetForegroundWindow().ToInt64()} | ConvertTo-Json | Set-Content -Encoding utf8 "$StatePath.window.json"
        if (!$window -or ![OwnedWishTerminal]::IsZoomed($window)) { throw 'Owned TUI window is not a real maximized console; capture is blocked.' }
        if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { [OwnedWishTerminal]::SetForegroundWindow($window) | Out-Null }
        for ($attempt=0;$attempt -lt 10 -and [OwnedWishTerminal]::GetForegroundWindow() -ne $window;$attempt++) { Start-Sleep -Milliseconds 50 }
        if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { throw 'Could not focus the owned TUI window. Do not capture another application.' }
        [OwnedWishTerminal]::DwmFlush() | Out-Null
        Start-Sleep -Milliseconds 120
        if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { throw 'Owned TUI lost foreground before capture. No screenshot was taken.' }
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
            if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { [OwnedWishTerminal]::SetForegroundWindow($window) | Out-Null }
            for ($attempt=0;$attempt -lt 10 -and [OwnedWishTerminal]::GetForegroundWindow() -ne $window;$attempt++) { Start-Sleep -Milliseconds 50 }
            if ([OwnedWishTerminal]::GetForegroundWindow() -ne $window) { throw 'Could not focus owned console for mouse input.' }
            [OwnedWishTerminal]::DwmFlush() | Out-Null
            $rect=[OwnedWishTerminal+WINRECT]::new(); $point=[OwnedWishTerminal+POINT]::new()
            if (![OwnedWishTerminal]::GetClientRect($window,[ref]$rect) -or ![OwnedWishTerminal]::ClientToScreen($window,[ref]$point)) { throw 'Could not read real window coordinates.' }
            if ($cell.X*$Columns -gt ($rect.Right-$rect.Left)+$cell.X -or $cell.Y*$Rows -gt ($rect.Bottom-$rect.Top)+$cell.Y) { throw 'Console font cells do not fit the actual window/frame; pointer blocked.' }
            $x=$point.X+[int](($Column+0.5)*$cell.X)
            $y=$point.Y+[int](($Row+0.5)*$cell.Y)
            @{cell=@{width=$cell.X;height=$cell.Y};frame=@{columns=$Columns;rows=$Rows};client=@{x=$point.X;y=$point.Y;width=$rect.Right-$rect.Left;height=$rect.Bottom-$rect.Top};pointer=@{x=$x;y=$y;column=$Column;row=$Row};wheel=$Wheel;click=[bool]$Click} | ConvertTo-Json -Depth 4 | Set-Content -Encoding utf8 "$StatePath.pointer.json"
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
