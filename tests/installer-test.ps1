# Installs, starts, updates and removes a test copy of GameLane. Needs no admin rights and leaves a real install alone.
# Build the setup first: tools/build-installer.ps1 -Test
$ErrorActionPreference = 'Stop'
$setup = (Get-ChildItem "$PSScriptRoot\..\publish\installer\test\GameLane-*-setup.exe" | Sort-Object LastWriteTime | Select-Object -Last 1).FullName
if (Get-Process GameLane -ErrorAction SilentlyContinue) { Write-Host 'Close GameLane first.'; exit 1 }
$dir = Join-Path $env:TEMP ('gamelane-install-' + [guid]::NewGuid().ToString('N'))
$link = Join-Path ([Environment]::GetFolderPath('Programs')) 'GameLane Test.lnk'
$desktop = Join-Path ([Environment]::GetFolderPath('Desktop')) 'GameLane Test.lnk'
$key = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\{0C2D1B57-61C8-4B0E-9E0B-5C1D7A3F2E90}_is1'
$settings = "$env:APPDATA\GameLane"; $hadSettings = Test-Path $settings
$script:failed = 0
function Expect($name, $ok) { if ($ok) { Write-Host "PASS  $name" } else { Write-Host "FAIL  $name"; $script:failed++ } }
function Wait-For($seconds, $test) { $end = (Get-Date).AddSeconds($seconds); do { if (& $test) { return $true }; Start-Sleep -Milliseconds 250 } while ((Get-Date) -lt $end); return $false }
function Run($file, $arguments) { $p = Start-Process $file -ArgumentList $arguments -PassThru; [void]$p.Handle; if (-not $p.WaitForExit(120000)) { $p.Kill(); return -1 }; return $p.ExitCode }
$quiet = '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART'
$app = $null
try {
    Expect 'setup finishes' ((Run $setup "$quiet /DIR=`"$dir`"") -eq 0)
    Expect 'the program and the sensor modules are there' ((Test-Path "$dir\GameLane.exe") -and (Test-Path "$dir\PawnIO\AMDFamily17.bin") -and (Test-Path "$dir\PawnIO\IntelMSR.bin") -and (Test-Path "$dir\PawnIO\COPYING.txt"))
    Expect 'setup downloads the official signed PawnIO' ((Test-Path "$dir\PawnIO_setup.exe") -and (Get-AuthenticodeSignature "$dir\PawnIO_setup.exe").Status -eq 'Valid')
    Remove-Item "$dir\PawnIO_setup.exe" -ErrorAction SilentlyContinue
    Expect 'the Start menu entry opens the installed program' ((Test-Path $link) -and (New-Object -ComObject WScript.Shell).CreateShortcut($link).TargetPath -eq "$dir\GameLane.exe")
    Expect 'there is no desktop shortcut unless asked for' (-not (Test-Path $desktop))
    Expect 'Windows lists it under installed apps' ((Test-Path $key) -and (Get-ItemProperty $key).DisplayName -eq 'GameLane Test')

    $env:__COMPAT_LAYER = 'RunAsInvoker'; $env:DOTNET_ROOT = 'C:\none'
    $app = Start-Process "$dir\GameLane.exe" -PassThru
    Remove-Item env:__COMPAT_LAYER, env:DOTNET_ROOT
    Expect 'the installed program opens its window' (Wait-For 30 { $app.Refresh(); $app.MainWindowHandle -ne 0 })
    Expect 'setup stops while GameLane runs' ((Run $setup "$quiet /DIR=`"$dir`"") -ne 0)
    [void](Run "$dir\unins000.exe" $quiet)
    Expect 'uninstall stops while GameLane runs' ((Test-Path "$dir\GameLane.exe") -and (Test-Path $link))
    [void]$app.CloseMainWindow()
    Expect 'the program closes' ($app.WaitForExit(15000))

    Expect 'setup updates an existing install' ((Run $setup "$quiet /TASKS=desktopicon") -eq 0 -and (Test-Path "$dir\GameLane.exe"))
    Expect 'the desktop shortcut appears when asked for' (Test-Path $desktop)
    Expect 'PawnIO is skipped when it is not ticked' (-not (Test-Path "$dir\PawnIO_setup.exe"))
    # The wrong file stands for a changed download. The missing one stands for no internet.
    foreach ($url in 'https://raw.githubusercontent.com/namazso/PawnIO.Setup/HEAD/README.md', 'https://gamelane.invalid/PawnIO_setup.exe') {
        Expect "setup still finishes without PawnIO from $url" ((Run $setup "$quiet /TASKS=pawnio /PawnUrl=$url") -eq 0 -and -not (Test-Path "$dir\PawnIO_setup.exe"))
    }
}
finally {
    if ($app -and -not $app.HasExited) { $app.Kill(); $app.WaitForExit() }
    if (Test-Path "$dir\unins000.exe") { [void](Run "$dir\unins000.exe" $quiet) }
    Expect 'uninstall removes the files, shortcuts and entry' (Wait-For 15 { -not (Test-Path $dir) -and -not (Test-Path $link) -and -not (Test-Path $desktop) -and -not (Test-Path $key) })
    # The start above may have saved default choices. Remove them only if there were none before.
    if (-not $hadSettings -and (Test-Path $settings)) { Remove-Item -Recurse $settings }
}
Write-Host "$script:failed failed"
exit $script:failed
