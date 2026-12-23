# Getting Started

[Requirements](#requirements) · [Installation](#installation) · [Settings](#settings) ·
[The menu](#the-menu) · [Controllers](#controllers) · [Updating](#updating) ·
[Portable mode](#portable-mode) · [Troubleshooting](#troubleshooting)

## Requirements

For the current release:

- Windows 10 or 11 (x64).
- [Microsoft .NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0).
- An official Dolphin build with `Dolphin.exe` and `DolphinTool.exe`. Tested with Dolphin 2609b.
- Your own GameCube BIOS (IPL) dump: NTSC-U, PAL or NTSC-J.
- Your own games: ISO, GCM, CISO, GCZ, WIA or RVZ images. DOL and ELF programs also work.

## Installation

There is no installer.

1. Install the .NET 10 Desktop Runtime (x64).
2. Download the ZIP from the [latest release](https://github.com/StrikerRKT/Nautic/releases/latest) and
   extract it to a folder you can write to.
3. Run `Nautic.exe`. The first time, it opens **Nautic Settings**, which looks for Dolphin and your BIOS.
   Check what it found and save.
4. Check your game folders in **Library** and press **Launch**.

Windows may show a warning the first time, because the programs carry no Authenticode signature.

Windows Firewall may also ask about Dolphin, which opens a network port while the menu runs. Nautic does not
need that access: it connects to Dolphin inside your PC. You can decline, unless you use a Dolphin feature that
receives connections, such as hosting NetPlay. See [SECURITY.md](../SECURITY.md).

## Settings

Once set up, `Nautic.exe` goes straight to the menu. `Nautic Settings.exe` holds everything else:

| Tab | What you set |
|---|---|
| **General** | Dolphin and the BIOS |
| **Library** | Game folders, shared with Dolphin, and the folders of the menu |
| **Controllers** | Return to menu and Exit combinations |
| **Boot & Menu** | Layout (small banners, square icons or large banners), colors and boot logo |

Nautic edits only one file of Dolphin, your profile's `Dolphin.ini`, and only when you change the game
folders, full screen or the GameCube language. It backs the file up first.

## The menu

The menu uses the controller you have configured in Dolphin.

| Button | Action |
|---|---|
| Control Stick, D-pad | Choose a game or a folder |
| **A** | Open it |
| **START** | Start the game you opened |
| **B** | Go back |

The menu remembers where you left off.

## Controllers

**Return to menu** (in-game reset, IGR) closes the game and brings the menu back. By default, hold it for
one second:

| Controller | Default combination |
|---|---|
| Xbox and other XInput controllers | RB + A + START |
| DualShock 4, DualSense | R1 + Cross + OPTIONS |
| Other USB and Bluetooth controllers | None: capture your own |

**Exit** closes Nautic from the menu. It is off until you turn it on, with the same combination or one of
its own.

The **Controllers** tab captures, tests and times the combinations of each controller. A GameCube controller
on the official adapter plays normally, but Dolphin keeps the adapter to itself, so Nautic cannot read its
combinations.

## Updating

Nautic Settings looks for a new version at most once a day, and whenever you choose **About Nautic > Check
for updates**. Nothing is installed until you accept, and your settings and library are kept.

To update by hand:

1. Extract the new ZIP to a temporary folder.
2. Close Nautic and Dolphin. If your Nautic folder contains `.nautic-update`, open `Nautic Settings.exe` once to
   finish or undo that update, and close it.
3. In your Nautic folder, delete `Nautic.exe`, `Nautic Settings.exe` and the `System` folder, so that no file of the
   old version is left. **Keep `Data` and `portable.txt` if they are there**: they are your portable mode.
4. Copy the contents of the new `Nautic` folder into yours.

Without portable mode, your settings and library are in `%LOCALAPPDATA%\Nautic`, and these steps do not touch
them.

## Portable mode

Nautic keeps its settings in `%LOCALAPPDATA%\Nautic`. To keep them beside the program instead, in a `Data`
folder, create an empty file called `portable.txt` next to `Nautic.exe`.

## Troubleshooting

**The keyboard gives no input in Dolphin.** This can happen in Dolphin's own start-up, also without Nautic,
when a DirectInput controller is connected. Starting again usually solves it. To avoid it, turn off **Enable
DirectInput Detection** in Dolphin's SDL controller settings; controllers that work only through DirectInput
then stop being available there.

**An update was interrupted.** Open `Nautic Settings.exe`: it recovers the previous version when needed. If it
does not start, run `.nautic-update\runner\Nautic Updater.exe`.

**Something else.** Look for it or report it in [Issues](https://github.com/StrikerRKT/Nautic/issues), with your
versions of Nautic and Dolphin. For a security problem, follow [SECURITY.md](../SECURITY.md) instead. Never
attach a BIOS or a game.
