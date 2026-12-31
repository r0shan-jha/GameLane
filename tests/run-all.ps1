# Runs the filter checks and the window checks. Asks for admin rights once.
# Only temporary copies of curl can lose internet.
param([string]$OutDir = "$env:TEMP\gamelane-ui", [switch]$Elevated)
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
# The second start never starts a third, whatever the check above says.
if (-not $admin -and $Elevated) { Write-Host 'No admin rights. Stopped.'; exit 1 }
if (-not $admin) {
    Start-Process powershell -Verb RunAs -Wait -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -OutDir `"$OutDir`" -Elevated"
    Get-Content "$OutDir\*.log" -ErrorAction SilentlyContinue
    exit
}
New-Item -ItemType Directory -Force $OutDir | Out-Null
& "$PSScriptRoot\..\src\GameLane.BlockTest\bin\Debug\net10.0-windows\gamelane-test.exe" units
& "$PSScriptRoot\..\src\GameLane.BlockTest\bin\Debug\net10.0-windows\gamelane-test.exe" selftest "$OutDir\selftest.log"
& "$PSScriptRoot\ui-test.ps1" -OutDir $OutDir
