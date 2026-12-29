# Guest test material

Run these commands from the repository root in PowerShell 7 on Windows. The script uses the Windows build of libarchive's tar with ZIP and LHA support. No administrator access, ROM or emulator is needed for staging.

~~~powershell
.\tools\test-media.ps1
.\tools\test-media.ps1 -Offline
.\tools\test-media.ps1 -Offline -Only pt23d,hippoplayer
~~~

The first command downloads missing archives to the ignored `media\archives` directory. Offline mode uses cached files exclusively. The script checks the exact archive SHA-256 digests recorded in the script, checks member paths and extracts selected files into separate directories under `media\staged`. It checks HUNK signatures and both floppy boot checksums. These digests identify the tested downloads. They do not authenticate the publishers or guarantee that a program runs.

Rerunning compares each original staged file against a fresh extraction. Extra files are left alone. Move a modified fixture directory aside before refreshing it. Back up changed archives before obtaining the pinned versions again. Keep the entire media tree out of source control and release packages.

## What to open

Paths below are relative to `media\staged`. Staging never runs the guests or installs files into an Amiga system. Supply your own system files and input material where needed.

| Fixture and source | Target | Setup and purpose |
|---|---|---|
| [ProTracker 2.3d](https://aminet.net/mus/edit/pt23d.lha) | `pt23d\PROTRACKER_23D\PT2.3D` | Direct executable with a dotted name. The seven-byte PROTRACKER file is a script. |
| [HippoPlayer 2.45](https://aminet.net/mus/play/hippoplayer.lha) | `hippoplayer\HippoPlayer\HiP` | Workbench tool with a companion icon. See the library requirements below. |
| [Belle's Paint](https://aminet.net/gfx/edit/BPaint.lha) | `BPaint\BPaint\Belle's Paint` | Workbench 2 and at least 1 MiB chip RAM. Keep the whole inner BPaint directory together. The disk instructions list diskfont.library and mathtrans.library. |
| [DeMiner](https://aminet.net/game/think/deminer.lha) | `deminer\DeMiner\DeMiner` | Its readme requires an AmigaDOS assignment named DeMiner: pointing to the drawer containing the tool. |
| [Super Gridder](https://www.lemonamiga.com/game/super-gridder) • [Aminet](https://aminet.net/game/actio/CRB-GridderGame.lha) | `Gridder\CRB-GridderGame.exe` | Amiga HUNK with an .exe suffix. Lemon Amiga specifies Kickstart 1.3. Test this separately from a Workbench 2.x/3.x profile. |
| [Fizzleboot](https://aminet.net/package/demo/intro/Void-Fizzleboot) | `Fizzleboot\Fizzleboot\Fizzleboot.adf` | PAL A500 bootblock. The author also provides a CLI version, Fizzleboot.exe, beside the image. Hold the right mouse button to pause. Left exits to an intentionally incomplete boot disk. |
| [Copperophilia](https://ada.untergrund.net/?p=demo&i=763) • [scene.org](https://files.scene.org/get:de-https/parties/2012/assembly12/in1k/copperophilia_by_spaceballs.zip) | `Copperophilia\SpbCphilia.adf` | Boot the disk in DF0: to exercise the Copper. A valid bootblock alone does not imply a browsable filesystem. |
| [Useless](https://aminet.net/demo/aga/apx-usel.lha) | `Useless\Useless.exe` | AGA intro. The author requires CrM.library in LIBS:. This dependency is absent from the archive. |
| [3D-Boing](https://aminet.net/demo/intro/3D-Boing.lha) | `Boing\3d-boing\3D-Boing.exe` | AGA and Paula intro. The archive includes assembly source. |
| [3DSpaceBattle](https://aminet.net/game/2play/3DSpaceBattle.lha) | `Battle\3DSpaceBattle` | AGA two-player game. Its Fonts drawer is staged beside the program. Consult 3DSB.readme for controls. |
| [A_Sweeper](https://aminet.net/game/think/A_Sweeper_1.05.lha) | `Sweeper\A_SweepDir_1.05\A_Sweeper` | Requires an AGA machine and a Workbench screen with at least eight colours. Keep the Gadgets drawer beside the executable. |

**Local copy only.** [A.D.A. demo entry 276](https://ada.untergrund.net/?i=276&p=demo) is a separate manual test. Use your own local copy under the ignored `media\local` directory. The script does not fetch, verify or stage this title. Its results must be recorded separately from those of the pinned fixtures.

## HippoPlayer dependencies

Read `hippoplayer\HippoPlayer\Install.readme` and the installation section of HiP.guide. In a disposable guest system, make reqtools.library available through LIBS:. For the tested archive WSA stages the verified reqtools binary in a private guest system if none exists and copies the group and PS3M files into its S drawer. The package includes an older version under `hippoplayer\HippoSupport\Libs`. Keep a newer installed version if present. Make HippoPlayer.group and HippoPlayer.PS3M available through S:. The guide also describes a preferences setting for the group file. Other player libraries depend on the formats you intend to play.

For a multitasking check, open a module you own, then switch to ProTracker and Belle's Paint. Check background audio, input focus and independent closing in the running emulator. The staging script reports only the available test targets.
