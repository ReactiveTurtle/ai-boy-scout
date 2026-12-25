param([Parameter(Mandatory)][string]$Output,[int]$TerminalProcessId=12932,[switch]$WaitForeground)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Windows.Forms,System.Drawing
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class QueueTabProof {
 [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
 [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr window);
 [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
 [DllImport("dwmapi.dll")] public static extern int DwmFlush();
}
'@
$process=Get-Process -Id $TerminalProcessId
if ($process.ProcessName -ne 'WindowsTerminal') { throw 'Expected existing Windows Terminal.' }
$window=$process.MainWindowHandle
if ($WaitForeground) {
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds(60)
    while (([QueueTabProof]::GetForegroundWindow() -ne $window -or ![QueueTabProof]::IsZoomed($window)) -and [DateTimeOffset]::UtcNow -lt $deadline) {
        Start-Sleep -Milliseconds 500
    }
}
if ([QueueTabProof]::GetForegroundWindow() -ne $window -or ![QueueTabProof]::IsZoomed($window)) {
    throw 'Existing terminal must already be foreground and maximized. No activation/resize performed.'
}
$root=[System.Windows.Automation.AutomationElement]::FromHandle($window)
$tabCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::TabItem)
$tabs=@($root.FindAll([System.Windows.Automation.TreeScope]::Descendants,$tabCondition))
if ($tabs.Count -gt 32) { throw 'Tab inventory exceeds bounded inspection limit.' }
$selectionPattern=[System.Windows.Automation.SelectionItemPattern]::Pattern
$original=@($tabs | Where-Object { $_.GetCurrentPattern($selectionPattern).Current.IsSelected })
if ($original.Count -ne 1) { throw 'Original tab selection is ambiguous.' }
$outputPath=[IO.Path]::GetFullPath($Output)
New-Item -ItemType Directory -Path $outputPath | Out-Null
$records=[Collections.Generic.List[object]]::new()
$previousDpi=[QueueTabProof]::SetThreadDpiAwarenessContext([IntPtr]::new(-4))
if ($previousDpi -eq [IntPtr]::Zero) { throw 'Physical coordinates unavailable.' }
$last=$null
try {
    foreach ($tab in $tabs) {
        if ($tab.Current.Name -notlike 'OC |*') { continue }
        if ([QueueTabProof]::GetForegroundWindow() -ne $window) { throw 'Terminal lost foreground; no further selection or capture.' }
        $tab.GetCurrentPattern($selectionPattern).Select(); $last=$tab
        Start-Sleep -Milliseconds 400
        if (!$tab.GetCurrentPattern($selectionPattern).Current.IsSelected -or [QueueTabProof]::GetForegroundWindow() -ne $window) { throw 'Tab changed outside this inspector.' }
        $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::IsTextPatternAvailableProperty,$true)
        $documents=@($root.FindAll([System.Windows.Automation.TreeScope]::Descendants,$condition) | Where-Object { !$_.Current.IsOffscreen })
        if ($documents.Count -gt 16) { throw 'Accessible document limit exceeded.' }
        $text=(@($documents | ForEach-Object { $_.GetCurrentPattern([System.Windows.Automation.TextPattern]::Pattern).DocumentRange.GetText(100000) }) -join "`n")
        $footer=(@($text -split "`n" | Select-Object -Last 12) -join "`n")
        $ownName=$tab.Current.Name -like '*Wish 24:*'
        $project=$footer -match '(?im)^\s*D:[\\/]Projects[\\/]boy-scout(?:-wish-\d+)?(?:[\\/: ]|$)'
        $screenshot=$null
        if ($ownName -or $project) {
            if ([QueueTabProof]::GetForegroundWindow() -ne $window -or !$tab.GetCurrentPattern($selectionPattern).Current.IsSelected) { throw 'Capture guard changed.' }
            [QueueTabProof]::DwmFlush() | Out-Null
            $screen=[System.Windows.Forms.Screen]::FromHandle($window).Bounds
            $image=[Drawing.Bitmap]::new($screen.Width,$screen.Height); $graphics=[Drawing.Graphics]::FromImage($image)
            $screenshot="tab-$($records.Count).png"
            try { $graphics.CopyFromScreen($screen.Location,[Drawing.Point]::Empty,$screen.Size); $image.Save((Join-Path $outputPath $screenshot),[Drawing.Imaging.ImageFormat]::Png) }
            finally { $graphics.Dispose(); $image.Dispose() }
        }
        $records.Add([pscustomobject]@{tab=$tab.Current.Name;scope=if($ownName -or $project){'BoyScout'}else{'UnconfirmedOrOtherProject'};
            queueTextPresent=$text.Contains('Очередь задач');groupTextPresent=$text.Contains('Выполняются') -or $text.Contains('Ожидают ответа');
             defaultAllPresent=$text.Contains('Фильтр: Все');progressiveHistoryPresent=$text.Contains('Прочитано ');
             answerOrderingPresent=$text.Contains('В группах: старые ответы выше');
            screenshot=$screenshot;visualReviewRequired=($null -ne $screenshot)})
    }
} finally {
    # Never overwrite a human's subsequent tab choice or steal foreground back.
    if ($last -and $last.GetCurrentPattern($selectionPattern).Current.IsSelected -and [QueueTabProof]::GetForegroundWindow() -eq $window) { $original[0].GetCurrentPattern($selectionPattern).Select() }
    [QueueTabProof]::SetThreadDpiAwarenessContext($previousDpi) | Out-Null
    @{processId=$process.Id;processStarted=$process.StartTime.ToUniversalTime().ToString('o');observedAt=[DateTime]::UtcNow.ToString('o');tabs=@($records);
      inputSent=$false;reloadPerformed=$false;originalTab=$original[0].Current.Name} | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 (Join-Path $outputPath 'result.json')
}
