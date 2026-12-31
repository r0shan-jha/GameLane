# Drives the real window. Only two temporary copies of curl can lose internet.
# Without admin rights it checks the layout and a failed start. With admin rights it also checks blocking.
param([string]$OutDir = "$env:TEMP\gamelane-ui")
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type @'
using System; using System.Runtime.InteropServices;
public static class Win {
  [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint flags);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll", EntryPoint="GetWindowLongPtrW")] public static extern IntPtr GetStyle(IntPtr h, int index);
  public struct RECT { public int L, T, R, B; }
}
'@
[void][Win]::SetProcessDPIAware()
$admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
New-Item -ItemType Directory -Force $OutDir | Out-Null
$log = Join-Path $OutDir 'result.log'; Set-Content $log "admin: $admin"
$script:failed = 0
function Say($s) { Write-Host $s; Add-Content $log $s }
function Expect($name, $ok) { if ($ok) { Say "PASS  $name" } else { Say "FAIL  $name"; $script:failed++ } }
function Wait-For($seconds, $test) { $end = (Get-Date).AddSeconds($seconds); do { $r = & $test; if ($r) { return $r }; Start-Sleep -Milliseconds 250 } while ((Get-Date) -lt $end); return $null }

$work = Join-Path $env:TEMP ("gamelane-ui-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
$blocked = "$work\test-blocked.exe"; $ticked = "$work\test-ticked.exe"
Copy-Item "$env:SystemRoot\System32\curl.exe" $blocked; Copy-Item "$env:SystemRoot\System32\curl.exe" $ticked
$env:GAMELANE_SETTINGS = "$work\settings"
$env:GAMELANE_ONLY_BLOCK = "$blocked;$ticked"
if (-not $admin) {
    $env:__COMPAT_LAYER = 'RunAsInvoker'
    $env:GAMELANE_SAMPLE_SESSION = "$work\session"
    $env:GAMELANE_SAMPLE_BLOCKED = "$env:SystemRoot\System32\svchost.exe;$blocked;$ticked;System"
}
New-Item -ItemType Directory $env:GAMELANE_SETTINGS | Out-Null
@{ Ticked = @{ $ticked.ToLower() = $ticked }; Added = @{ $blocked.ToLower() = $blocked } } | ConvertTo-Json | Set-Content "$env:GAMELANE_SETTINGS\settings.json" -Encoding ascii

# Three small apps to close: one closes, one asks to save, one hides in the tray.
$source = @'
using System; using System.Windows.Forms;
[assembly: System.Reflection.AssemblyTitle("NAME")]
static class P { [STAThread] static void Main() {
  var me = new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent());
  System.IO.File.AppendAllText(Application.ExecutablePath + ".log", "admin: " + me.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator) + "\r\n");
  var f = new Form { Text = "NAME", ShowInTaskbar = true, Width = 300, Height = 120 };
  f.FormClosing += (s, e) => {
    if (e.CloseReason != CloseReason.UserClosing) return;
    if ("NAME" == "Test asks") e.Cancel = true;
    if ("NAME" == "Test tray") { e.Cancel = true; f.Hide(); }
  };
  Application.Run(f);
} }
'@
$csc = "$env:SystemRoot\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$names = 'Test closes', 'Test asks', 'Test tray', 'Test unticked'
foreach ($name in $names) { Set-Content "$work\app.cs" $source.Replace('NAME', $name); & $csc /nologo /target:winexe "/out:$work\$name.exe" "$work\app.cs" | Out-Null }
$testApps = @{}

function Test-Apps($name) { @(Get-Process $name -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$work\*" }) }
function Expect-Reopened($when) {
    Expect "${when}: the closed apps open again" (Wait-For 10 { (Test-Apps 'Test closes').Count -eq 1 -and (Test-Apps 'Test tray').Count -eq 1 })
    Expect "${when}: apps that stayed open do not open twice" ((Test-Apps 'Test asks').Count -eq 1 -and (Test-Apps 'Test unticked').Count -eq 1)
    Start-Sleep 1
    Expect "${when}: the opened apps have no admin rights" (@('Test closes', 'Test tray' | Where-Object { (Get-Content "$work\$_.exe.log")[-1] -ne 'admin: False' }).Count -eq 0)
}

function Fetch($exe) { (& $exe -s -f --max-time 4 http://www.msftconnecttest.com/connecttest.txt) -match 'Microsoft Connect Test' }
$exe = "$PSScriptRoot\..\src\GameLane\bin\Debug\net10.0-windows\GameLane.exe"
$A = [System.Windows.Automation.AutomationElement]; $T = [System.Windows.Automation.TreeScope]
function Find($root, $id) { $root.FindFirst($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::AutomationIdProperty, $id)) }
function Row($name) { $script:win.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([System.Windows.Automation.ControlType]::CheckBox))) | Where-Object { $_.Current.HelpText -ne $null -and $_.Current.Name -eq $name } | Select-Object -First 1 }
function Rows { $script:win.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([System.Windows.Automation.ControlType]::CheckBox))) }
function Click($e) { $e.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
function Open-Tab($id) { (Find $script:win $id).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep -Milliseconds 500 }
function Texts { @($script:win.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([System.Windows.Automation.ControlType]::Text))) | ForEach-Object { $_.Current.Name }) }
function Allow-Buttons { @($script:win.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([System.Windows.Automation.ControlType]::Button))) | Where-Object { $_.Current.Name -eq 'Allow' }) }
function State { (Find $script:win 'StateText').Current.Name }
function Small-Window { $A::RootElement.FindFirst($T::Children, (New-Object System.Windows.Automation.AndCondition (New-Object System.Windows.Automation.PropertyCondition $A::ProcessIdProperty, $script:app.Id), (New-Object System.Windows.Automation.PropertyCondition $A::NameProperty, 'GameLane readings'))) }
function Small-Texts { $w = Small-Window; if ($w) { @($w.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::ControlTypeProperty, ([System.Windows.Automation.ControlType]::Text))) | ForEach-Object { $_.Current.Name }) } }
function Expect-SmallWindow($focusBefore) {
    Expect 'the small window opens' (Wait-For 5 { Small-Window })
    Expect 'the small window shows live values' (Wait-For 8 { @(Small-Texts | Where-Object { $_ -match '^\d+( W|%)$' }).Count -ge 3 })
    Say ('small window: ' + ((Small-Texts) -join ' | '))
    $handle = [IntPtr](Small-Window).Current.NativeWindowHandle
    Expect 'the small window does not take the focus' ([Win]::GetForegroundWindow() -eq $focusBefore -and $focusBefore -ne $handle)
    $style = [Win]::GetStyle($handle, -20).ToInt64()
    Expect 'the small window is on top, never active, and not see-through' (($style -band 8) -and ($style -band 0x08000000) -and -not ($style -band 0x80020))
    Shot 'small-window' $handle
}
function Shot($name, $handle = $script:app.MainWindowHandle) {
    $r = New-Object Win+RECT; [void][Win]::GetWindowRect($handle, [ref]$r)
    $b = New-Object Drawing.Bitmap ($r.R - $r.L), ($r.B - $r.T); $g = [Drawing.Graphics]::FromImage($b); $dc = $g.GetHdc()
    [void][Win]::PrintWindow($handle, $dc, 2); $g.ReleaseHdc($dc); $b.Save("$OutDir\$name.png"); $b.Dispose()
}
function Open-App {
    $script:app = Start-Process $exe -PassThru
    $script:win = Wait-For 15 { $script:app.Refresh(); if ($script:app.HasExited) { throw 'The app closed.' }; if ($script:app.MainWindowHandle -ne 0) { $A::FromHandle($script:app.MainWindowHandle) } }
    [void](Wait-For 10 { (Rows).Count -gt 0 })
}
try {
    # curl copies share one display name, so rows are told apart by their tick.
    Open-App
    Expect 'the app starts with game mode off' ((State) -eq 'Game mode is off')
    Start-Sleep 1; Shot 'off'
    Say ("rows: " + ((Rows | ForEach-Object { $_.Current.Name + ' [' + $_.Current.HelpText + ']' }) -join ', '))
    Say (Find $win 'GameInfo').Current.Name
    $curl = [Diagnostics.FileVersionInfo]::GetVersionInfo($blocked).FileDescription
    $toggle = [System.Windows.Automation.TogglePattern]::Pattern
    $mine = @(Rows | Where-Object { $_.Current.Name -eq $curl })
    Expect 'both test programs are listed' ($mine.Count -eq 2)
    $on = @($mine | Where-Object { $_.GetCurrentPattern($toggle).Current.ToggleState -eq 'On' })
    Expect 'the saved tick is shown, the other is not ticked' ($on.Count -eq 1)
    $row = $mine | Where-Object { $_.GetCurrentPattern($toggle).Current.ToggleState -eq 'Off' } | Select-Object -First 1
    function Saved { (Get-Content "$env:GAMELANE_SETTINGS\settings.json" -Raw | ConvertFrom-Json).Ticked.PSObject.Properties.Name -contains $blocked.ToLower() }
    $row.GetCurrentPattern($toggle).Toggle()
    Expect 'a new tick is saved' (Saved)
    $row.GetCurrentPattern($toggle).Toggle()
    Expect 'a removed tick is saved' (-not (Saved))
    Expect 'off: both programs have internet' ((Fetch $blocked) -and (Fetch $ticked))

    Open-Tab 'PcCheckTab'
    Expect 'the PC check finishes' (Wait-For 35 { (Find $win 'CheckButton').Current.IsEnabled })
    Expect 'the live readings arrive' (Wait-For 8 { $texts = Texts; ($texts -contains 'Processor use') -and -not ($texts -contains '...') })
    $texts = Texts
    Expect 'every check is listed' (@('Power', 'Power mode', 'Processor speed', 'Graphics driver', 'Devices', 'Windows Update', 'Store app updates', 'Sudden shutdowns', 'Hardware errors', 'Graphics driver crashes', 'Screen refresh rate', 'Memory', 'Drive space', 'Background recording', 'Network' | Where-Object { $texts -notcontains $_ }).Count -eq 0)
    Expect 'no check failed to run' ($texts -notcontains 'Not checked')
    Say ("PC check: " + ($texts -join ' | '))
    Shot 'pc-check'
    $box = Find $win 'TemperatureBox'
    if ($box) {
        Expect 'the processor temperature is off at first' ($texts -notcontains 'Processor temperature')
        $box.GetCurrentPattern($toggle).Toggle(); $saved = { (Get-Content "$env:GAMELANE_SETTINGS\settings.json" -Raw | ConvertFrom-Json).ReadProcessorTemperature }
        Expect 'ticking it is saved' (Wait-For 3 { & $saved })
        if ($admin) { Expect 'the processor temperature is shown' (Wait-For 8 { $texts = Texts; $i = [array]::IndexOf($texts, 'Processor temperature'); $i -ge 0 -and $texts[$i + 1] -match '^\d+ ' }) }
        else { Expect 'without admin rights: the reason is shown' (Wait-For 8 { (Texts) -contains 'PawnIO needs admin rights.' }) }
        Shot 'temperature'
        $box.GetCurrentPattern($toggle).Toggle()
        Expect 'unticking hides it again' (Wait-For 8 { (Texts) -notcontains 'Processor temperature' })
    }
    $small = (Find $win 'SmallWindowBox').GetCurrentPattern($toggle)
    Expect 'the small window is off at first' ($small.Current.ToggleState -eq 'Off')
    if (-not $admin) {
        # A pretend session, because game mode needs admin rights.
        Set-Content "$work\session" ''; $focus = [Win]::GetForegroundWindow()
        $small.Toggle(); Expect-SmallWindow $focus
        Expect 'the session is recorded' (Wait-For 8 { (Texts) -like 'This session, *' })
        Shot 'session'
        Open-Tab 'ProgramsTab'; $before = (Small-Texts) -join ' ';
        Expect 'the readings go on while the tab is closed' (Wait-For 12 { ((Small-Texts) -join ' ') -ne $before })
        Open-Tab 'PcCheckTab'
        $small.Toggle(); Expect 'unticking closes the small window' (Wait-For 3 { -not (Small-Window) })
        Remove-Item "$work\session"; $small.Toggle(); $small.Toggle()
        Expect 'the summary stays after the session' (Wait-For 3 { (Texts) -like 'Last session, *' })
        Say ('session: ' + ((Texts | Where-Object { $_ -like 'average *' }) -join ' | '))
    }
    $list = $win.FindAll($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::IsScrollPatternAvailableProperty, $true)) | Where-Object { $_.Current.BoundingRectangle.Height -gt 100 } | Select-Object -First 1
    $list.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern).SetScrollPercent(-1, 100); Start-Sleep -Milliseconds 500; Shot 'pc-check-end'

    Open-Tab 'BlockedTab'
    if (-not $admin) {
        $texts = Texts
        Expect 'the blocked list names Windows services and counts attempts' (($texts -contains 'Windows services, such as Windows Update and Store downloads') -and ($texts -contains '4 programs blocked, 46 attempts'))
        Expect 'only the unticked program can be allowed' ((Allow-Buttons).Count -eq 1)
        Shot 'blocked'
        Click (Allow-Buttons)[0]
        Expect 'the Allow button saves a tick' (Wait-For 3 { Saved })
        Open-Tab 'ProgramsTab'; $row.GetCurrentPattern($toggle).Toggle(); Open-Tab 'BlockedTab'
        Expect 'removing the tick brings the Allow button back' ((Allow-Buttons).Count -eq 1)
    }
    foreach ($name in $names) { $testApps[$name] = Start-Process "$work\$name.exe" -PassThru }
    [void](Wait-For 10 { @($testApps.Values | Where-Object { $_.Refresh(); $_.MainWindowHandle -eq 0 }).Count -eq 0 })
    Open-Tab 'CloseAppsTab'
    Expect 'the open apps are listed' (Wait-For 10 { $n = @(Rows | ForEach-Object { $_.Current.Name }); @($names | Where-Object { $n -notcontains $_ }).Count -eq 0 })
    Say ('apps: ' + ((Rows | ForEach-Object { $_.Current.Name + ' [' + $_.Current.HelpText + ']' }) -join ', '))
    Expect 'no app is ticked at first' (@(Rows | Where-Object { $_.Current.AutomationId -ne 'ReopenBox' -and $_.GetCurrentPattern($toggle).Current.ToggleState -eq 'On' }).Count -eq 0)
    Expect 'opening them again is on at first' ((Find $win 'ReopenBox').GetCurrentPattern($toggle).Current.ToggleState -eq 'On')
    foreach ($name in $names[0..2]) { (Row $name).GetCurrentPattern($toggle).Toggle() }
    Expect 'the apps to close are saved' (@((Get-Content "$env:GAMELANE_SETTINGS\settings.json" -Raw | ConvertFrom-Json).Close.PSObject.Properties).Count -eq 3)
    Shot 'close-apps'

    $clock = [Diagnostics.Stopwatch]::StartNew()
    Click (Find $win 'SwitchButton')
    Expect 'the result names the app that is still open' (Wait-For 25 { (Texts) -contains 'Closed 2 apps. Still open: Test asks.' })
    Say ('closing took {0:N1} s: {1}' -f $clock.Elapsed.TotalSeconds, ((Texts | Where-Object { $_ -match 'Closed|Still open' }) -join ' | '))
    Expect 'the normal app and the tray app closed' ($testApps['Test closes'].HasExited -and $testApps['Test tray'].HasExited)
    Expect 'the app that asks to save and the unticked app stay open' (-not $testApps['Test asks'].HasExited -and -not $testApps['Test unticked'].HasExited)
    Shot 'close-apps-done'
    if (-not $admin) {
        $box = Wait-For 20 { $win.FindFirst($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::ClassNameProperty, '#32770')) }
        Expect 'without admin rights: an error is shown' ($null -ne $box)
        if ($box) { Say (($box.FindAll($T::Descendants, [System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object { $_.Current.Name }) -join ' | '); $box.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() }
        Start-Sleep 1
        Expect 'without admin rights: game mode stays off' ((State) -eq 'Game mode is off')
        Expect-Reopened 'after a failed start'
        Expect 'the result says so' (Wait-For 5 { (Texts) -contains 'Opened 2 apps again.' })
        Expect 'the list shows them as open' (Wait-For 8 { (Row 'Test closes').Current.HelpText -match 'MB$' -and (Row 'Test tray').Current.HelpText -match 'MB$' })
        Shot 'close-apps-reopened'
        (Find $win 'ReopenBox').GetCurrentPattern($toggle).Toggle()
        Expect 'the choice to keep them closed is saved' (-not (Get-Content "$env:GAMELANE_SETTINGS\settings.json" -Raw | ConvertFrom-Json).ReopenClosed)
        Click (Find $win 'SwitchButton')
        $box = Wait-For 25 { $win.FindFirst($T::Descendants, (New-Object System.Windows.Automation.PropertyCondition $A::ClassNameProperty, '#32770')) }
        if ($box) { $box.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close() }
        Start-Sleep 3
        Expect 'unticked: the closed apps stay closed' ($box -and (Test-Apps 'Test closes').Count -eq 0 -and (Test-Apps 'Test tray').Count -eq 0)
    }
    else {
        Expect 'the button turns game mode on' (Wait-For 8 { (State) -eq 'Game mode is on' })
        Open-Tab 'PcCheckTab'; $focus = [Win]::GetForegroundWindow(); $small.Toggle(); Expect-SmallWindow $focus
        Expect 'on: the session is recorded' (Wait-For 8 { (Texts) -like 'This session, *' })
        Open-Tab 'ProgramsTab'
        Expect 'on: the unticked program is blocked' (-not (Fetch $blocked))
        Expect 'on: the ticked program has internet' (Fetch $ticked)
        Expect 'on: the list says Blocked' (Wait-For 10 { $row.Current.HelpText -eq 'Blocked' })
        Shot 'on'
        Open-Tab 'BlockedTab'
        Expect 'on: the Blocked tab shows the blocked program' ((Texts) -match '^1 program blocked, \d+ attempts?$')
        Shot 'blocked-on'
        Click (Allow-Buttons)[0]
        Expect 'on: the Allow button gives internet back' (Wait-For 6 { Fetch $blocked })
        Open-Tab 'ProgramsTab'
        $row.GetCurrentPattern($toggle).Toggle(); Start-Sleep 1
        $row.GetCurrentPattern($toggle).Toggle(); 
        Expect 'on: ticking gives internet back' (Wait-For 6 { Fetch $blocked })
        $row.GetCurrentPattern($toggle).Toggle(); Start-Sleep 1
        Expect 'on: unticking blocks again' (-not (Fetch $blocked))
        [void](Start-Process $exe -PassThru).WaitForExit(8000)
        Expect 'a second start does not open a second app' (@(Get-Process GameLane).Count -eq 1)
        $win.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close(); Start-Sleep 1
        Expect 'on: closing the window keeps the app running and blocking' (-not $app.HasExited -and -not (Fetch $blocked))
        [void](Start-Process $exe -PassThru).WaitForExit(8000)
        Expect 'a second start brings the window back' (Wait-For 5 { $app.Refresh(); $app.MainWindowHandle -ne 0 })
        $script:win = $A::FromHandle($app.MainWindowHandle)
        Click (Find $win 'SwitchButton')
        Expect 'the button turns game mode off' (Wait-For 5 { (State) -eq 'Game mode is off' })
        Expect-Reopened 'off again'
        Expect 'off again: the small window closes' (Wait-For 3 { -not (Small-Window) })
        Expect 'off again: internet is back' (Wait-For 6 { Fetch $blocked })
        Click (Find $win 'SwitchButton'); [void](Wait-For 8 { (State) -eq 'Game mode is on' })
        Expect 'on again: blocked' (-not (Fetch $blocked))
        $app.Kill(); $app.WaitForExit()
        Expect 'after a crash: internet is back' (Wait-For 6 { Fetch $blocked })
        Open-App
        Expect 'after a restart: game mode is off' ((State) -eq 'Game mode is off')
    }
    $win.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    Expect 'off: closing the window quits the app' $app.WaitForExit(5000)
}
catch { Say "FAIL  $_ $($_.ScriptStackTrace)"; $script:failed++ }
finally {
    if ($app -and -not $app.HasExited) { $app.Kill(); $app.WaitForExit() }
    foreach ($name in $names) { foreach ($p in Test-Apps $name) { $p.Kill(); [void]$p.WaitForExit(5000) } }
    Remove-Item -Recurse -Force $work
}
Say "RESULT  $script:failed failed"
exit $script:failed
