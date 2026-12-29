# Windows Subsystem for Amiga

WSA opens Amiga software from 64-bit Windows Explorer. Each launch has its own emulated machine, native window, input, taskbar identity and private boot files. A game can take over one machine while a player continues running in another. This is an experimental desktop integration build of [WinUAE 6.1.1](https://github.com/tonioni/WinUAE/commit/3e182d8e61ab611825b4462c24dcedbdd86d9c14), with [AROS-based firmware](firmware/README.md).

## Start here

1. Extract the whole package to a permanent local folder. Keep `AmigaSubsystem.exe`, `AmigaShell.dll`, `engine` and `firmware` together. Run `AmigaSubsystem.exe` as your normal Windows user.
2. On **General**, check **Enable Explorer integration**. On **Sharing**, choose a dedicated **Work folder** for files you want to keep. You can also share a separate read-only **Windows folder**.
3. Leave the ROM fields on **Firmware** blank to use AROS. A Workbench drawer is optional. **Display** controls scaling, Windows frames and menus, pointer appearance, and PAL or NTSC video.
4. Click **Save**. In Explorer, select `examples\WindowTest` and press Enter. If Windows asks for an app, right-click the file and choose **Run on Amiga**. On Windows 11, use **Show more options** or Shift+F10. Double-click `examples\FirstLight.adf` for the Copper display, or right-click it and choose **Mount Amiga disk** to browse the files.
5. Save documents to `Work:`. Use the Amiga program's Quit command before closing its Windows window. Closing the window ends that guest session.

For WHDLoad installs, choose **General → Install WHDLoad**. WSA checks Downloads for the official 21.0 user-small archive before trying the [official site](https://www.whdload.de/).

Some WHDLoad games need an original Kickstart ROM even when WSA boots with AROS. Put your ROM and matching [SKick relocation file](https://aminet.net/package/util/boot/skick346) in `%LOCALAPPDATA%\AmigaSubsystem\Guest\Devs\Kickstarts` or in a private `Kickstarts` folder next to `AmigaSubsystem.exe`. For example, Emmanuelle needs `kick34005.A500` and `kick34005.A500.RTB`. WSA can also use a matching ROM selected on **Firmware** and an RTB beside it. Keep these files private.

## Explorer integration and repair

Registration applies only to the current Windows user. The classic Explorer extension reads a small local file header to identify Amiga software, including programs with no extension. It can offer a default action for recognized content. WSA also registers **Open with** and a separate **Open with Windows Subsystem for Amiga** command for `.adf`, `.hdf`, `.rdb`, `.scp`, `.lha` and `.slave`. It leaves Windows EXE associations and your chosen default applications intact.

To register or repair this copy directly, open **Windows PowerShell 5.1** or **PowerShell 7** in the extracted folder containing `AmigaSubsystem.exe`. Run the following as the Windows user who runs Explorer. The commands wait for the graphical executable and check its actual exit code.

~~~powershell
$wsa = (Get-Item -LiteralPath '.\AmigaSubsystem.exe' -ErrorAction Stop).FullName
foreach ($action in 'register', 'status') {
    $result = Start-Process -FilePath $wsa -ArgumentList $action -WindowStyle Hidden -Wait -PassThru -ErrorAction Stop
    if ($result.ExitCode -ne 0) {
        throw "WSA $action failed with exit code $($result.ExitCode)."
    }
}
Write-Host 'Explorer registration verified for this Windows user.'
~~~

`register` returns 0 on success. `status` returns 0 for a complete registration pointing to this copy and 2 for missing or incomplete registration. Either command returns 1 on error. Running `install` opens Settings interactively.

Registration checks the entries and launcher files. Explorer can still cache an older DLL, policy can block extensions, and another app can take precedence on double-click. Try Shift+F10 first. If you have updated or moved the package, sign out and back in after registration. For a direct launch, drop one trusted file onto `AmigaSubsystem.exe` or run `.\AmigaSubsystem.exe open ".\examples\WindowTest"`. Network paths, offline placeholders and links are excluded from the shell probe.

Before moving or removing the package, clear **General → Enable Explorer integration** and click **Save**, or run `.\AmigaSubsystem.exe remove`. Use `.\AmigaSubsystem.exe eject-all` to disconnect its drive mappings. Neither action deletes your files.

## Relocating a development checkout

Close running guests, then run this from the repository root in PowerShell. Choose an empty or new destination.

~~~powershell
.\tools\relocate.ps1 -Destination 'D:\dev\wsa' -RegisterExplorer
~~~

The helper keeps the original as a backup. It copies the Git checkout, local media, runnable distribution and generated fixtures. It skips disposable sessions and intermediate builds. It checks Git history, working tree status and the hashes of the distribution and media before registering Explorer from the new folder. Supply `-SourceZip` and `-LibZip` to cache the WinUAE source and library archives for offline builds. Omit `-RegisterExplorer` to make a copy without changing Windows settings.

## Opening Amiga software

| Explorer selection | Action |
|---|---|
| m68k HUNK program, with any extension or none | Open on an OCS Amiga by default. The verified ProTracker 2.3d AGA build selects the A1200. A companion Workbench tool icon enables WBStartup. |
| Bootable ADF | Double-click or press Enter to **Autoboot on Amiga**, even if the disk also has an AmigaDOS filesystem. Right-click and choose **Mount Amiga disk** to browse readable volumes. |
| Data ADF, flat HDF or RDB | Mount recognized AmigaDOS volumes and open them in Explorer. Hold Shift while right-clicking for manual boot and other profiles. |
| SCP flux dump | Open a recognized tool disk or boot directly. Selecting the Program disk also loads matching Art Disk and Animation images from the same directory. |
| LHA with a single slave, ordinary application or floppy set | Extract into a persistent local cache, select an unambiguous target and launch it. Browse ambiguous archives in Explorer. Up to four floppies are attached. |
| WHDLoad slave or matching project icon | Use the installed loader with PRELOAD, and DATA=data when present. WSA checks the slave header and copies the requested [Kickstart and RTB](https://www.whdload.de/docs/en/need.html) into the session's `Devs:Kickstarts` when available. Existing Workbench template files take precedence. |
| WSA drive | Right-click to eject its mapping. |

For a local Deluxe Paint III 7z containing SCPs, extract the three files together and open the one ending in `(Program).scp`. The tested 1989 Program dump is recognized by its digest. Enter starts DPaint from DF0 using WBStartup, with Work available. Right-click **Autoboot on Amiga** to run the disk's normal startup. Enable **Share folders with boot disks** to use Work in that mode when the booted OS supports host volumes. The supplied originals stay write-protected.

In **HippoPlayer**, choose **Add** to open the file requester and select a module from `Work:`. **Eject** or Tab unloads the current module. To hear playback while you work, leave the player running and switch to another application.

## Windows controls

**Maximize** sizes the window itself to the largest integer scale that fits the monitor's work area. The picture fills the client without padding. **Alt+Enter** uses the entire monitor in a borderless window, centering the integer-scaled picture with padding where needed. Restore the window or press Alt+Enter again to return to the previous scale. These temporary views preserve the program's saved scale.

Right-click the title bar or press **Alt+Space**, then choose **Amiga (WSA)**. WSA remembers cursor locking, fullscreen pointer hiding, drive LEDs, floppy sounds and Turbo floppy reads for each game or application.

| Control | Function |
|---|---|
| Windows mouse | Amiga port 1. In hardware games the Windows pointer hides over the game and returns as you leave. The game draws its own arrow or highlights menu options. No capture click is needed. Intuition applications use absolute coordinates and support SetPointer images and a preferred .cur or .ani file. |
| Raw mouse, keyboard mouse | Use relative capture for games, or arrows with Right Ctrl and Right Shift for buttons. The middle mouse button releases capture. |
| Lock cursor in window | Keep the cursor inside the visible Amiga picture while this window is active. **Ctrl+Alt** releases it temporarily. Click the picture to lock again, or uncheck this option to leave it unlocked on future launches. |
| Hide Windows pointer in fullscreen | Hide the Windows pointer over the picture and margins in Alt+Enter fullscreen. The guest can still draw its own pointer. |
| Gamepad or numpad | WSA automatically connects an available joystick or gamepad to port 2, including on hot-plug. Choose a specific device or the numpad to override this for the session. With no pad, use numpad 4, 6, 8, 2 to move and 0 or 5 to fire. |
| Insert, Home, Page Down | Left Amiga, Right Amiga and Help. Optionally map F9/F10 to the two Amiga keys. Ctrl+letter activates an unambiguous matching native menu shortcut. |
| Use Windows display scale | Follow this monitor's DPI. Start at 2× for 100%, 3× for 125–150% and 4× for 175–200%. The result rounds up to whole pixels and shrinks if needed to fit the work area. |
| Integer scale fit to screen | Take the largest whole-pixel step that fits the active guest client plus native frame and menus inside the current monitor's work area, up to 21×. |
| ×2 caption button or Next integer scale | The label shows the current scale. Click to advance one step through all fitting integers, up to 21×, then wrap to 1×. If the title bar is too narrow for a fourth button, use Alt+Space and choose Amiga (WSA) → Next integer scale. |
| 1× to 5× | Lock a fixed scale independent of Windows DPI. |
| Turbo floppy reads | Override the default floppy timing for this path. Turn it off before retrying a timing-sensitive loader. |
| Show drive LEDs | Show a click-through panel at the bottom right of the picture. Green indicates a spinning floppy, blue a hard drive read, orange a write and gray an idle drive. |
| Floppy drive sounds | Play WinUAE's built-in A500 drive sounds during floppy activity. |
| Show full Amiga screen | Reveal the full guest framebuffer to access another guest window, custom control or original menu. Alt+Enter separately controls whether the Windows window fills the monitor. |
| F12 | Advanced WinUAE configuration for this session. |

The five mouse and drive options follow the full path of the file you opened. Two copies of an ADF or LHA in different folders have independent settings. Replacing an LHA at the same path keeps its settings even if the extracted files change. WSA stores these choices in `%LOCALAPPDATA%\AmigaSubsystem\LaunchOptions`. Turbo inherits the General tab setting until you change it in the Amiga menu. The other four options start off.

The launcher defaults to Windows display scale. Enable **Display → Fit to screen at an integer scale by default** for programs without a saved scale. The system menu remembers each explicit mode immediately, including Windows display scale. Scale follows the resolved program or disk path, independently of its changing Intuition title. The small files are under `%LOCALAPPDATA%\AmigaSubsystem\WindowScales`. Fit can need a large D3D surface for a small client on a high-resolution monitor. Use a fixed factor if GPU memory is limited.

A read-only Intuition snapshot supplies native titles and menus. The compositor clips the active standard window to its client rectangle using its real border fields. Its mouse coordinates stay relative to the original rendering surface. The per-launch Windows frame follows the active guest window. Secondary windows within the same machine do not have independent Windows handles. Guest-drawn gadgets, requesters and custom screens can still show Amiga artwork. Menu items without a unique keyboard command remain available via the original guest menu. Direct hardware programs may continue to draw and capture their own pointer.

The D3D11 renderer presents the final WinUAE chipset raster through DirectComposition, with an ordinary HWND fallback. WinUAE handles cycle timing, Denise, Lisa, the blitter, Copper and Paula. WSA keeps the Windows frame hidden while the initial image is blank. It samples a small set of scanlines and shows the window after 12 seconds (25 for a recognized flux-disk tool) even if a very sparse picture went undetected. The frame follows the active video area when a standard Intuition client is unavailable. The title comes from the active window or screen. Fallback captions omit common disk, release and year tags. A year that belongs to a title can also be removed. The original filenames stay intact.

## Boot and drive timing

- **Fast boot** starts the machine in warp mode. On an application launch with the built-in system, warp ends when the guest starts opening files on `App:`. For standard turbo ADF launches using WSA firmware, the first completed floppy transfer ends boot warp. Other configurations use bounded startup delays. Disable Fast boot to diagnose a startup problem.
- The first successful run of a supported profile writes a private checkpoint under `%LOCALAPPDATA%\AmigaSubsystem\BootCache`. Later launches copy it into a fresh session. The checkpoint contains RAM, CPU and device state after Zorro configuration, before the filesystem resident starts or floppy DMA begins. It omits host mounts, floppy paths, buffered tracks, screenshots, configuration and logs. A fresh launch binds its own folders and media.
- Checkpoints require the included WSA ROM pair, the patched engine and the OCS 68000 or AGA 68020 profile. They cover program launches and standard 880 KiB ADF sets. Custom ROMs, 68060, SCP flux and hardfile boots use a fresh reset. Incompatible, missing or corrupt checkpoints are skipped. The cache is disposable. Close the guests before clearing it.
- **Turbo floppy reads** defaults to on. The emulator transfers supported standard ADF tracks directly into chip RAM and still delivers the guest completion interrupt. The setting is independent of Fast boot. Custom track formats and flux images retain their own drive timing. Hardfiles and shared drawers use host I/O. Decoding, decompression, execution and software-controlled waits can still take time.

WSA omits WinUAE's interactive beta notice, automatic ROM scan and status bar. This remains a development build. Keep backups.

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
