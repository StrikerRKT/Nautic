# Security

## Reporting a problem

Please report security problems privately, not in a public issue: on GitHub, open the **Security** tab
of [StrikerRKT/Nautic](https://github.com/StrikerRKT/Nautic/security) and choose **Report a
vulnerability**. Say which version of Nautic is affected and how to reproduce the problem.

## What Nautic exposes

- **Dolphin's USB Gecko port.** While the Nautic menu runs, Dolphin's USB Gecko device in
  slot B listens on TCP port 55020, or the next free one up to 55030, on every network interface; this is Dolphin's own behaviour.
  Nautic connects only through loopback and checks that the remote address is a loopback
  address. Another device on the network could connect to the port while the menu runs.
  Nautic does not need Dolphin to be allowed in Windows Firewall, because its connection stays inside
  the PC: declining when Windows asks keeps other devices out. Allow Dolphin only for features of its
  own that receive connections, such as hosting NetPlay. Nautic never changes firewall rules.
- **Processes.** Nautic starts Dolphin and DolphinTool without a shell and with an argument
  list, never a command string. It closes the menu and game processes it started itself, with a
  close request first. When the user asks to stop and Dolphin does not close in 5 seconds, Nautic
  terminates that process. It never does so by itself, nor with a Dolphin it did not start.
- **Files.** Nautic writes to its data folder (`%LOCALAPPDATA%\Nautic`, or `Data` next to the
  executable in portable mode), with two exceptions:
  - The Dolphin profile's `Dolphin.ini`, only when the user changes the game folders, full screen or
    the GameCube language in Nautic Settings. The file is backed up first, and the write is cancelled
    if Dolphin changed the file meanwhile.
  - Nautic's own program files, only when the user accepts an update (see "Updates").
- **Network.** No telemetry. The only connections Nautic makes to the Internet are the update check
  and, when the user accepts an update, its download. Both go to GitHub over HTTPS and send no
  personal data beyond what any web request carries (the IP address, and Nautic's name and version).
  Nautic Settings checks at most once every 24 hours, and when the user asks in About Nautic.
  `Nautic.exe` never checks.

## Updates

- An update is installed only when the user accepts it. Drafts, pre-releases and versions that are
  not newer are refused.
- The package must come from the official repository's release and carry a valid ECDSA P-256
  signature made with a key this version of Nautic trusts: a main key or a reserve key. A key that
  has been replaced cannot sign newer versions. The SHA-256 of every file is checked
  against the signed manifest before and after it is copied.
- The updater works only inside the Nautic folder, in `.nautic-update` and on the files listed in
  the signed manifests. It refuses links inside the folder, and changed or unknown files in the
  places it would write. Settings, `Data` and `portable.txt` are never part of an update.
- Every replaced file is kept as a backup until the new version has been verified. An interrupted
  replacement is undone from those backups; an interrupted download changes nothing and can be
  started again.
- The updater asks Nautic to close and never ends a process by force. It never closes Dolphin.
- It needs Nautic on a local drive. On a network drive Nautic runs, and is updated by hand.
- The programs carry no Authenticode signature; Windows may warn the first time they run.
