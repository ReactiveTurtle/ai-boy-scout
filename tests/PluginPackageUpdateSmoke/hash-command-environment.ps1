param([switch]$Native)
$ErrorActionPreference='Stop'
$source = if ($Native) { Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1' } else { 'Microsoft.PowerShell.Utility' }
$module = Import-Module $source -PassThru -ErrorAction Stop
$data = [ordered]@{
    PSHome = $PSHOME
    PSVersion = $PSVersionTable.PSVersion.ToString()
    ModulePath = $module.Path
    ModuleVersion = $module.Version.ToString()
    ExportedHash = @($module.ExportedFunctions.Keys | Where-Object { $_ -eq 'Get-FileHash' })
    Command = @(Get-Command 'Get-FileHash','Microsoft.PowerShell.Utility\Get-FileHash' -ErrorAction SilentlyContinue | Select-Object Name,CommandType,Source)
    NativeManifest = Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1'
}
$data | ConvertTo-Json -Depth 4
