# Builds publish\installer\GameLane-<version>-setup.exe. Needs the .NET 10 SDK and Inno Setup 6.
# -Test also builds a setup that needs no admin rights, for tests/installer-test.ps1.
param([switch]$Test)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$app = "$root\publish\installer\app"
$out = "$root\publish\installer"

$keys = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
        'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
        'HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1'
$iscc = $keys | Where-Object { Test-Path $_ } | ForEach-Object { Join-Path (Get-ItemProperty $_).InstallLocation 'ISCC.exe' } | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 is missing. Run: winget install JRSoftware.InnoSetup' }

$version = ([xml](Get-Content "$root\src\GameLane\GameLane.csproj")).SelectSingleNode('//Version').InnerText
# An empty folder keeps files of an older build out of the setup.
if (Test-Path $app) { Remove-Item -Recurse -Force $app }
# Loose files, because a single-file program would unpack its libraries into a folder that any program can change.
& "$env:ProgramFiles\dotnet\dotnet.exe" publish "$root\src\GameLane" -c Release -r win-x64 --self-contained true -p:DebugType=none -p:SatelliteResourceLanguages=en -o $app
if ($LASTEXITCODE) { throw 'The publish step failed.' }

function Build-Setup($folder, $extra) {
    & $iscc "/DAppVersion=$version" "/DSourceDir=$app" "/DOutputDir=$folder" /Q @extra "$root\installer\GameLane.iss"
    if ($LASTEXITCODE) { throw 'Inno Setup failed.' }
    Get-Item "$folder\GameLane-$version-setup.exe" | ForEach-Object { '{0}  {1:N1} MB' -f $_.FullName, ($_.Length / 1MB) }
}
Build-Setup $out @()
if ($Test) { Build-Setup "$out\test" @('/DTestBuild') }
