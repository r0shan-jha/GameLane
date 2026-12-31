# GameLane

GameLane is a Windows program that blocks internet access for everything except your game while game mode is on. GameLane is a working name.

It is an early version. Valorant is the only tested game.

## Download

[Download GameLane for Windows](https://github.com/r0shan-jha/GameLane/releases/latest), open the setup file and follow the steps. .NET is included. It needs 64-bit Windows 10 version 2004 or later.

The setup is not signed, so Windows may show "Windows protected your PC". To continue, click `More info`, then `Run anyway`.

## Build

Install the .NET 10 SDK, then run:

```
dotnet build src/GameLane
```

The program is `src/GameLane/bin/Debug/net10.0-windows/GameLane.exe`. Windows asks for admin rights when it starts, because only administrators can change network filters.

## Installer

Install Inno Setup 6 with `winget install JRSoftware.InnoSetup`, then run:

```
powershell -ExecutionPolicy Bypass -File tools/build-installer.ps1
```

This makes `publish/installer/GameLane-<version>-setup.exe`. The version comes from `src/GameLane/GameLane.csproj`. Raise it before each release.

The setup installs GameLane in `Program Files` with .NET included, adds a Start menu entry and offers a desktop shortcut. It needs 64-bit Windows 10 version 2004 or later. Running a newer setup updates the old version and keeps the choices. Setup and uninstall ask you to close GameLane first. Uninstall asks whether to delete the saved choices.

If PawnIO is missing, the setup offers to install it, and the option is ticked. It downloads PawnIO 2.2.0 from its official GitHub release, checks the SHA-256 and runs it. Without internet, GameLane installs without it. Uninstalling GameLane leaves PawnIO, because other programs may use it. PawnIO has its own entry under installed apps.

## Use

1. Choose the game. `Add game` takes the `.exe` of a game that is not in the picker.
2. Tick the programs that should stay online.
3. Click `Turn on`. Every other program goes offline, even if it is not listed.
4. Click `Turn off` when you finish.

Game mode is always off when the program starts. Ticks also work while game mode is on. A program that is blocked while you play is added to the list. Programs that are part of Windows are blocked but not listed.

The `Blocked` tab shows each program that tried to use the internet, what it is, how often it tried and the last address. `Allow` ticks it. Windows services share one file, so the tab cannot say which service tried. The list is kept in memory only.

Closing the window while game mode is on keeps the program in the tray. Closing it while game mode is off quits it.

Choices are saved in `%APPDATA%\GameLane\settings.json`.

## Close apps

The `Close apps` tab closes the apps you tick each time game mode turns on. Nothing is ticked at first. `Tick usual extras` ticks open apps for file sync, music and video, downloads, live wallpapers and updates.

- GameLane sends the same message as a click on the X. If the app then only hides in the tray, Windows asks it to end, as it does before an update. GameLane never ends an app by force, so an app that asks you to save stays open.
- Apps close before the internet goes off. Turning on can take up to about 15 seconds if an app does not answer.
- The list leaves out Windows, the programs of the chosen game, graphics driver tools and antivirus. It also leaves out game launchers, except for Valorant, because other games may need theirs.
- The apps open again when game mode turns off, or if it cannot turn on. Untick `Open them again when game mode turns off` to stop that. GameLane opens only apps that it closed itself.
- Apps open minimized if they support that, and without admin rights. They do not get back their open documents or special start options. If GameLane crashes or the PC restarts during game mode, they stay closed.

## PC check

The `PC check` tab looks for things that can lower FPS. It only reports. It does not change settings, stop programs or install drivers.

- It runs 15 checks when the program starts: power and charger, power mode, processor slowdown, graphics driver, devices, Windows Update, Store updates, sudden shutdowns, hardware errors, graphics driver crashes, screen refresh rate, memory, drive space, background recording and network.
- It shows processor and graphics card power, graphics card temperature, load, and battery power on a laptop.
- It can show the temperature of an AMD Ryzen or Intel Core processor. This is off until you tick it.
- It lists the background programs that use the processor, graphics card or drive.

The readings update every 3 seconds while the tab is open and during game mode.

## Readings during a game

While game mode is on, the readings go on even if the window is closed. You can see them in three places:

- The text of the tray icon.
- A small window that stays on top. It is off until you tick it in the `PC check` tab. Drag it to move it. It works over a game in borderless or windowed mode. Exclusive fullscreen hides it.
- The session summary in the `PC check` tab, with the average and highest values. It stays after game mode turns off, until the next session or until GameLane closes.

The small window is an ordinary window. It draws nothing inside the game and does not take the keyboard from it. Riot has not reviewed it.

## Which PCs share which readings

| Reading | Source | Missing when |
| --- | --- | --- |
| Processor, graphics and memory use | Windows | Not expected |
| Graphics temperature | NVIDIA or AMD driver, otherwise Windows | The driver reports it to neither |
| Graphics power | NVIDIA or AMD driver | Intel graphics, many laptop cards, old drivers |
| Processor power | Windows energy meter | Many Windows 10 PCs and some processors |
| Processor temperature | PawnIO | PawnIO is not installed, or the option is off |

A missing reading says `Not shared` in the tab and stays empty in the small window. On a PC with two graphics chips, GameLane reads the stronger one. It finds the NVIDIA library in both places that NVIDIA drivers use.

Windows does not share the processor temperature. GameLane reads it through [PawnIO](https://pawnio.eu), a signed driver that programs such as LibreHardwareMonitor and FanControl use. The option appears only if PawnIO is already installed. The setup can install it. The option stays off until you tick it. If the option is on, GameLane also reads PawnIO during a match. Riot has not said whether it accepts that. FACEIT reportedly blocks PawnIO.

`src/GameLane.Core/PawnIO/` holds the signed modules `AMDFamily17.bin` and `IntelMSR.bin` from [PawnIO.Modules](https://github.com/namazso/PawnIO.Modules) 0.2.12, under LGPL 2.1. The modules can also write processor settings. GameLane calls only their read functions.

Only one desktop PC has been tested, with an AMD processor and an AMD graphics card on Windows 11. NVIDIA cards, Intel processors and graphics, laptops and Windows 10 are untested.

## Test

Build both projects, then run the tests:

```
dotnet build src/GameLane
dotnet build src/GameLane.BlockTest
powershell -ExecutionPolicy Bypass -File tests/run-all.ps1
```

Test the installer with a separate copy named `GameLane Test`. This needs no admin rights:

```
powershell -ExecutionPolicy Bypass -File tools/build-installer.ps1 -Test
powershell -ExecutionPolicy Bypass -File tests/installer-test.ps1
```

`tests/run-all.ps1` asks for admin rights once. Only temporary copies of curl can lose internet.

`gamelane-test` in `src/GameLane.BlockTest` is the command-line version for Valorant. It also has `list`, `check`, `units`, `selftest` and `--allow <program.exe>`.

Its logs are in `%LOCALAPPDATA%\GameLane\logs`.

## How it works

The program adds filters to the Windows Filtering Platform, the part of Windows that the built-in firewall uses. The filters block every program except the game, its launcher and its anti-cheat. The local network, DNS, DHCP, ping and Windows certificate checks stay open.

Windows deletes the filters when the program closes or crashes.

The program has no driver of its own. The setup can install PawnIO for the processor temperature. GameLane does not read or change the game's memory or files. Riot has not reviewed or approved it.
