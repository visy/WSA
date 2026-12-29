# Windows x64 checks

Tested on 29 December 2026 using the integrated WinUAE build pinned in `tools/build-engine.ps1`. Tests use disposable directories below `work` and read-only input media. No guest games or commercial system files are in the repository.

## Reproduce

~~~powershell
.\build.ps1 -Test -Live
.\tools\test-media.ps1 -Offline
$env:WSA_LHA_SAMPLES = 'E:\games\amiga'
$check = '.\tests\bin\Release\net8.0-windows\Tests.exe'
& $check --media --scan $env:WSA_LHA_SAMPLES
& $check --window work\demo\WindowTest open 20 --test-scale
& $check --window work\demo\WindowTest open 25 --test-maximize
& $check --window work\demo\FirstLight.adf boot 25 --test-maximize
& $check --window work\demo\FirstLight.adf boot 35 --test-button
$options = [guid]::NewGuid().ToString()
& $check --window work\demo\FirstLight.adf boot 25 --test-options --reuse $options
& $check --window work\demo\FirstLight.adf boot 25 --test-options --reuse $options
$cache = [guid]::NewGuid().ToString()
& $check --window work\demo\FirstLight.adf boot 8 --reuse $cache
& $check --window media\staged\Fizzleboot\Fizzleboot\Fizzleboot.adf boot 8 --reuse $cache --expect-restore
& $check --window work\demo\FirstLight.adf boot 8 --reuse $cache --expect-restore
& $check --window work\demo\FirstLight.adf boot 8 --reuse $cache --original
& $check --window media\archives\hippoplayer.lha open 25 --test-hip
& $check --window 'E:\games\amiga\adfs\North & South.adf' boot 50 --test-north-south --mouse-scale 6
& $check --window 'E:\games\amiga\adfs\Super Wonderboy in Monsterland.adf' boot 30 --test-wonderboy
& $check --window media\archives\pt23d.lha open 16
~~~

Use your own local path in place of the sample drive. Omit `-Offline` if you need to fetch the optional fixtures. For WHDLoad tests place the pinned [user small archive](https://www.whdload.de/whdload/WHDLoad_usr_small.lha) under `media`. The live window harness watches only the engine process it created. It closes the window when the interval expires. A working render child alone cannot establish gameplay, audio, input accuracy or document compatibility.

| Check | Observed |
|---|---|
| Native host | 46 unregistered Explorer menu checks, COM lifetime and 12 test-process dispatches passed. A simulated registry covers install, repair, relocation, removal and rollback. |
| ADF defaults | The registered Windows Shell selected Autoboot for FirstLight and a copy with the AmigaDOS root block cleared. Both launched WinUAE with the selected image write-protected in DF0. A blank ADF kept Mount as its default. These checks used Shell APIs. |
| Settings | The layout harness rendered all four tabs at 96 to 240 DPI and after returning to 96 DPI. It checks for overlapping controls and clipped labels at default and minimum sizes. |
| Per-path controls | Reopened FirstLight.adf and HippoPlayer.lha after toggling the menu options. Checked original drive timing on relaunch, observed DF0 motor and HD idle indicators, verified LED bounds in windowed and fullscreen modes and confirmed A500 sample initialization and shutoff. Launcher tests cover independent ADF paths, identical LHA copies and replacement archives. Speaker output needs a listening check. |
| Cursor lock | Native tests simulated desktop clipping, Ctrl+Alt, menu suspension, negative monitor coordinates, loss of foreground and clip failure. Windows denied desktop clipping in the test environment. The cursor test used real Win32 cursor handles to verify fullscreen hiding and restoration. |
| Maximize and fullscreen | On a 4096×2160 monitor, FirstLight maximized to a 3200×2000 client. Alt+Enter put that same picture at (448, 80) on a borderless monitor-sized surface. Both FirstLight and WindowTest returned to their original 2× crop and position without rewriting their preferences. |
| HippoPlayer 2.45 | Sent mouse motion and button messages to the test process's render child at 5×. Eject retained the player and Add opened the guest file requester. A diagnostic readback of the D3D11 buffer contained the expected four colors, including gray #999999 and muted blue #6688BB. No audio or desktop color-management test. |
| OFS, FFS, RDB | Synthetic disk geometry, recovery, corruption, extraction and simulated drive lifecycle tests passed. The managed shell denied live inspection of DOS device letters. |
| File sharing | Three concurrent guests ran the diagnostic from a read-only Windows volume. Each wrote its own response on Work. Attempts to create a file on the read-only volume failed. The test included non-ASCII and comma-containing paths. NTFS metadata cases passed. Creating test hard links, symlinks and junctions was restricted. |
| Firmware | Unicorn 68000 and 68020 checks cover guest code, failure cleanup and missing or corrupt extensions. Actual 68000/OCS, 68020/AGA and 68060/AGA boots all reported a verified ROM module. |
| Presentation | The hardware D3D11 test presented and read back pixels, resized, encountered a forced resize failure and continued presenting on the fallback HWND chain. Run the command in `graphics/Smoke.cpp` from the VS x64 tools prompt. |
| Decorations | The real 68k WindowTest produced a native title and a 252×194 client clipped from a 752×576 renderer on all three profiles. No WinUAE status child was visible. |
| Game mouse | Sent mouse motion to the render child and checked screenshots from the test process. The North & South language screen arrow moved from (12, 8) to (156, 68) and back at 6×. The Super Wonderboy FLASHTRO trainer highlight moved from row 1 to 7 and back at 2×. |
| Menus and controls | Synthetic Intuition structures and hidden Windows handles exercised menus, Ctrl shortcuts, device changes, keyboard mouse, scale selections and the full-view toggle. Cursor tests checked Windows pointer hiding and restoration, hotspot, scaling, invalid memory and GDI lifetime. A connected USB controller (2DC8:3106) was detected and assigned to port 2 at startup. Hot-plug and manual overrides were simulated. |
| Application sessions | HippoPlayer, ProTracker 2.3d and the supplied three-disk Deluxe Paint III set launched concurrently. All three waited for image content and appeared at 4× on the test monitor. Observed clients measured 512×508, 1280×1024 and 1280×800 respectively. The tracker used AGA. No manual interaction or sound check. |
| Scale | The live WindowTest changed from 252×194 at 2× to 378×291 at 3× to 2646×2037 at 21× in Fit. A fresh process restored the saved Fit preference. Unit tests cover fractional DPI and screen limits. Physical mixed-DPI monitor changes still need manual testing. |
| Title bar | The FirstLight test found the scale button next to the standard caption controls, clicked it through every integer from 2× to 10× and verified the wrap to 1× and the saved value. |
| Checkpoints | On 68000 and 68020 the restored firmware reached the new program and the current Windows shares. A changed, read-only host folder supplied the probe, which wrote to a new Work folder. FirstLight and Fizzleboot switched displays across compatible floppy checkpoints on both models. Corrupted records fall back to a fresh boot. |
| Floppy speed | An OCS FirstLight run showed a first window at 5.1 s with original timing, 3.5 s with turbo reads on a fresh startup and 2.7 s with turbo reads and a cached boot. The log showed direct DF0 DMA only in turbo mode. Single runs measured from process start, polled at 200 ms. Results include startup and presentation time. |
| WHDLoad | Verified all 210 package members and the main executable digest. Arkanoid and Alien Breed II AGA archive launches used the real loader. Emmanuelle v1.2 progressed past the Kickstart requester using a local mirrored Kickstart 1.3 dump and its SKick RTB. Checked the session's 256 KiB ROM and matching relocation file. No gameplay or save compatibility claim. |
| Deluxe Paint III | Queried DF0 from AmigaDOS, found DPaint and its icon, launched the tool via WBStartup and observed a 640×400 display transition. The verified set has a separate direct-open profile. Drawing, tool cursors and saving still need a user-driven test. |

## Local game collection

The read-only survey validated every CRC across 2,252 LHAs and 103,245 entries. It also checked all 1,592 ADF files. The 1,587 DOS-style images had valid bootblock sums. The other five had UAE extended headers. 1,246 contained supported filesystem roots. Traversal and file reads succeeded on 1,139 complete images. Another 107 failed one or more strict checks. The remaining 341 DOS-style bootblocks lacked a recognized filesystem root. A checksum is only a boot candidate test.

## Manual desktop checks

- Turn on **Lock cursor in window** and move against each edge. Press Ctrl+Alt, leave the window, click back in and switch to another application. Repeat in fullscreen with **Hide Windows pointer in fullscreen** checked. Reopen the same disk to check the saved choices.
- With **Show drive LEDs** and **Floppy drive sounds** enabled, listen during a floppy seek. Disable the sounds and check that the LEDs and guest audio continue.
- Enable Explorer integration and press Enter on the included `WindowTest`. Check Alt+Tab, title-bar drag, different monitor DPIs, Alt+Space, 1× to 5× and the full-screen-view toggle. Try an ordinary Windows document afterward.
- Double-click FirstLight.adf in Explorer and verify the Copper display. Close the guest and repeat with Enter. Right-click the image and choose **Mount Amiga disk**. Check the mapped letter, run Hello, edit the mirror ReadMe and eject. Mount again to verify persistence. Compare the original image hash before and after.
- Open two applications, play a module you own in HippoPlayer and switch focus. Confirm background sound, pointer hot spots, text entry and that the other app does not receive keyboard input.
- Connect a USB gamepad. Check automatic selection under the Amiga system submenu, verify directions and both buttons, disconnect it and test the numpad. Check a custom .cur cursor over a desktop application. In a hardware game, move across the window edge in both directions and check that only the guest pointer is visible inside.
