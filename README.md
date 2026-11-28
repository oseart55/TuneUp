# Tune-up

A checklist of reversible fixes for the MC55A (Windows Embedded Handheld 6.5),
installed from **App Store**.

| Fix | What it does |
| --- | --- |
| CeTls: stop logging, remove debug leftovers | Removes CeTls's `Log` setting and the `Shadow`/`Spy` keys; deletes the ROM dumps and logs left by the debugging tools (TlsProbe, RootTest, SchShadow). |
| Stop dead Microsoft services * | Disables SQM usage reporting and the Windows Live service; hides the MSN Money, MSN Weather and Windows Live shortcuts. |
| Previous owner: Micronet installer and Wi-Fi profile | Renames `\Application\2577` (a broken Route Rider installer run at every boot) and `\Application\Marin.reg` (their Wi-Fi profile). `airbeam.reg` is kept: it keeps AirBEAM off. |
| Previous owner: remove MobiControl Stage | Uninstalls SOTI's MobiControl Stage agent. |
| Previous owner: hide AirBEAM, MSP and Rapid Deployment | Hides their shortcuts (they're in ROM and already inactive). |
| Network: 64 KB TCP window * | `HKLM\Comm\Tcpip\Parms\TcpWindowSize` = 65535. |
| Internet Explorer: mobile view | `HKCU\...\Internet Explorer\Main\User Agent` = 0. |
| Tidy up | Hides a broken `BookScanner` shortcut; deletes ClockSync's old log. |

\* takes effect after a soft reset.

## How it stays put, and how Undo works

- Before every change, Tune-up records how to reverse it in
  `\Application\TuneUpData\undo.txt`. Hidden shortcuts are moved to
  `\Application\TuneUpData\Backup`. **Undo all** reverses everything, newest first.
  Deleted debug files and uninstalled apps can't come back.
- The TCP and Internet Explorer settings are also written to
  `\Application\TuneUp.reg`, which the device re-applies early in every cold boot.
  The service changes deliberately aren't: if one ever kept the device from
  booting properly, a cold boot would put it back.
- A `TuneUp.lnk` in `\Application\StartUp` runs `TuneUp.exe /boot` at startup to
  re-apply the chosen fixes (each step does nothing if it's already done), so they
  survive a cold boot too.

## Building and releasing

Open `TuneUp.sln` in Visual Studio 2008, build **Release**, bump `AssemblyVersion`
in `Properties\AssemblyInfo.cs` for each release, then run `release.bat "notes"`.
