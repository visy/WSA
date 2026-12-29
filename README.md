# Windows Subsystem for Amiga

WSA opens Amiga software from 64-bit Windows Explorer. Each launch has its own emulated machine, native window, input, taskbar identity and private boot files. A game can take over one machine while a player continues running in another. This is an experimental desktop integration build of [WinUAE 6.1.1](https://github.com/tonioni/WinUAE/commit/3e182d8e61ab611825b4462c24dcedbdd86d9c14), with [AROS-based firmware](firmware/README.md).

## Start here

1. Extract the entire package to a permanent local folder. Run `AmigaSubsystem.exe` once as your usual Windows user. No administrator account is needed.
2. Check the **Work** folder. Optionally select a separate read-only **Windows** folder. Leave ROM paths blank for the included firmware. **Install WHDLoad** checks the official 21.0 user-small archive in Downloads first, then tries the [official site](https://www.whdload.de/). It is only needed for slave-based installs.
3. Save with **Enable Explorer integration** checked. Press Enter on `examples\WindowTest` to test an extensionless Amiga executable. Right-click `examples\FirstLight.adf` and choose **Autoboot on Amiga** to run the included Copper display. Windows 11 may put the verbs under **Show more options** (Shift+F10). If Explorer still has the old extension cached, sign out and back in.
4. Save documents to `Work:` before quitting. Use an application's own Quit command first. The Windows close button ends its entire guest session. To unregister this copy, run `.\AmigaSubsystem.exe remove` before moving it. Use `.\AmigaSubsystem.exe eject-all` to disconnect its mappings. Neither removes user files.

WSA registers a per-user classic shell context-menu handler with MayChangeDefaultMenu. It probes a bounded local header before offering actions. It leaves Windows EXE associations intact. Explorer, file policies and third-party handlers can override default verbs. Use the explicit right-click command where needed. Only open software you trust.

| Explorer selection | Action |
|---|---|
| m68k HUNK program, with any extension or none | Open on an OCS Amiga. A companion Workbench tool icon enables WBStartup. |
| ADF, flat HDF or RDB | Mount recognized AmigaDOS volumes and open them in Explorer. Right-click bootable floppies to autoboot. Shift extends the menu for manual boot and other profiles. |
| SCP flux dump | Open a recognized tool disk or boot directly. Selecting the Program disk also loads matching Art Disk and Animation images from the same directory. |
| LHA with a single slave, ordinary application or floppy set | Extract into a persistent local cache, select an unambiguous target and launch it. Browse ambiguous archives in Explorer. Up to four floppies are attached. |
| WHDLoad slave or matching project icon | Use the installed loader with PRELOAD, and DATA=data when present. Some installs require [original ROMs and RTB files](https://www.whdload.de/docs/en/need.html) in `Devs:Kickstarts`. Use an appropriate Workbench template. |
| WSA drive | Right-click to eject its mapping. |

For a local Deluxe Paint III 7z containing SCPs, extract the three files together and open the one ending in `(Program).scp`. The tested 1989 Program dump is recognized by its digest. Enter starts DPaint from DF0 using WBStartup, with Work available. Right-click **Autoboot on Amiga** to run the disk's normal startup. Enable **Share folders with boot disks** to use Work in that mode when the booted OS supports host volumes. The supplied originals stay write-protected.

## Windows controls

Right-click the window title bar or press Alt+Space, then choose **Amiga (WSA)**. Choices are per window.

| Control | Function |
|---|---|
| Windows mouse | Amiga port 1. Uses the Windows pointer and absolute coordinates when the guest driver is available. Classic Intuition SetPointer images can temporarily replace it. A .cur or .ani file in settings overrides the default arrow inside the client. |
| Raw mouse, keyboard mouse | Use relative capture for games, or arrows with Right Ctrl and Right Shift for buttons. The middle mouse button releases capture. |
| Gamepad or numpad | Select an enumerated joystick on port 2. Numpad 4, 6, 8, 2 move and 0 or 5 fires. |
| Insert, Home, Page Down | Left Amiga, Right Amiga and Help. Optionally map F9/F10 to the two Amiga keys. Ctrl+letter activates an unambiguous matching native menu shortcut. |
| 1× to 5× | Integer scaling of the 376×288 nominal low-resolution viewport. Default 2×. Intuition client dimensions follow the actual window borders. |
| Show full Amiga screen | Restore the whole framebuffer to access another guest window, custom control or original menu. |
| F12 | Advanced WinUAE configuration for this session. |

A read-only Intuition snapshot supplies native titles and menus. The compositor clips the active standard window to its client rectangle using its real border fields. Its mouse coordinates stay relative to the original rendering surface. The per-launch Windows frame follows the active guest window. Secondary windows within the same machine do not have independent Windows handles. Guest-drawn gadgets, requesters and custom screens can still show Amiga artwork. Menu items without a unique keyboard command remain available via the original guest menu. Direct hardware programs may continue to draw and capture their own pointer.

The D3D11 renderer presents the final WinUAE chipset raster through DirectComposition, with an ordinary HWND fallback. WinUAE still handles cycle timing, Denise, Lisa, the blitter, copper and Paula. Fast boot accelerates a fresh reset and early emulation. It avoids resuming stale file handles or memory from another program. It does not eliminate all startup or disk loading time. WSA omits WinUAE's interactive beta notice, automatic ROM scan and status bar. This remains a development build. Keep backups.

## Files and trust

| Inside the Amiga | Windows backing |
|---|---|
| `SYS:` | Private disposable boot directory, optionally copied from a Workbench directory containing `S\Startup-Sequence`. |
| `APP:` | Directory containing the selected executable, read-only. Put each program in its own folder. |
| `Work:` | Shared writable folder for files to keep, initially `%LOCALAPPDATA%\AmigaSubsystem\Work`. |
| `Windows:` | Optional user-selected read-only Windows folder. |
| Mounted volumes | Read-only views of the current Explorer mirrors when a session starts. |

Boot disks have no folder shares by default. Windows drive, network, CD and removable-media auto-mapping, socket emulation, clipboard sharing and WinUAE native calls are off by default. Clipboard sharing is optional for applications. Keep Work separate from anything sensitive. Guest programs can overwrite or delete its contents, including across simultaneous sessions. WSA checks local paths, protected roots, links, shortcuts, filesystem metadata and writable hard links at launch. Live shares are not a security sandbox. Other processes can change folders after these checks. Do not run untrusted guests or execute files deposited by them.

Image mounts are extracted OFS/FFS directory mirrors exposed with DefineDosDevice. Each recognized partition gets its own letter when Windows permits. Windows edits persist in the mirror after ejection. There is no writeback into the original image, block-device emulation in Explorer, or live insertion into running guests. A denied drive mapping opens the mirror folder instead. Custom trackloaders, extended ADFs and some damaged volumes must be booted directly. Archive and image caches live under `%LOCALAPPDATA%\AmigaSubsystem`. Unsafe Windows filenames may be changed during extraction, which can affect software that expects those exact names.

## Development

PowerShell 7, .NET 8 SDK, Python 3.10+, MSYS2 UCRT64 g++, Visual Studio 2022 C++ v143, a Windows SDK with fxc.exe and NASM are needed. The firmware test also uses Python unicorn. Use a short local checkout path. For a normal build the engine script downloads the pinned source and upstream include/library package. Both are checked before use.

~~~powershell
.\build.ps1 -Test -Live
.\build.ps1 -SourceZip C:\inputs\WinUAE.zip -LibZip C:\inputs\winuaeinclibs.zip
.\tools\test-media.ps1
.\tests\bin\Release\net8.0-windows\Tests.exe --media --scan E:\games\amiga
~~~

`-Live` opens and closes real test guests. For fast iteration use `-Engine <patched-winuae64.exe> -ArosCpp <matching-aros.rom.cpp>`. Set `WSA_LHA_SAMPLES` to a game folder before tests to verify its archives locally. See [test media](docs/test-media.md) and [verification](docs/verification.md). The portable package includes a Git bundle and pinned upstream source in `source`. To restore the checkout use `git clone .\source\WSA.bundle WSA`. Set its remote to `https://github.com/visy/WSA.git` before running `.\tools\publish.ps1`. Publishing uses GitHub CLI credentials and never forces a push.

## Licensing

WSA host, shell, tests, compositor and WinUAE integration changes are GPL-2.0-or-later unless indicated otherwise. See [COPYING](COPYING). WinUAE is based on UAE by Bernd Schmidt with the Windows port by Toni Wilen and contributors. See the upstream source for its component notices. The AROS banks and WSA firmware additions have separate [license](firmware/LICENSE) and [component notices](firmware/LEGAL). The 68k workbench starter in `tools/make_wbstart.py` also uses the AROS Public License. Runtime notices accompany the Windows distribution. WHDLoad is separate software by Bert Jahn under its [own terms](https://www.whdload.de/docs/en/copy.html). No commercial ROMs, third-party games or downloaded Amiga applications are included.
