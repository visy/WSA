# WSA guest firmware 1.0

WSA uses the open-source [AROS](https://aros.org/) m68k operating system as its Kickstart replacement. A WSA-specific module in the extension ROM supplies the 68000 Workbench tool launcher. The same guest code targets OCS and AGA profiles. WinUAE emulates the chipset, CPU, display and sound. Software that depends on a particular Commodore ROM, undocumented entry points, custom boot code or missing libraries can still fail.

## Rebuild

Start at the repository root with Python 3 and the exact `aros.rom.cpp` used for the build. WinUAE lists [this archive](https://download.abime.net/winuae/files/b/aros.rom.cpp.zip) in its [build instructions](https://github.com/tonioni/WinUAE/blob/master/README.md). That URL can change in place. The builder checks the compressed and expanded bytes before modifying anything. Retain the matching input for a reproducible build.

~~~powershell
python firmware/build.py path/to/aros.rom.cpp work/firmware
~~~

The builder needs only the Python standard library. It reads a precompiled AROS image and assembles the WSA additions. It does not compile AROS from its source tree.

| Output in `work/firmware` | Use |
|---|---|
| `WSA.rom` | Main 512 KiB bank at $F80000, AROS 46.12, byte-for-byte unchanged. |
| `WSA.ext.rom` | Matching 512 KiB extension at $E00000, AROS 46.11 plus the WSA module. |
| `WSA.combined.bin` | Both banks in WinUAE's embedded AROS order, extension first. |
| `WSABootstrap` | CLI command that checks the resident, copies its launcher to RAM and enters the code. Contains a standalone fallback for an absent or incompatible resident. |
| `WSAProbe` | Diagnostic AmigaDOS command. Reports a verified resident with return code 0, or the need for fallback with return code 20. |

Use the two ROMs together. A standalone main bank lacks AROS extension libraries. The commands require AmigaDOS 2.x or newer. After Workbench has loaded, change the guest current directory to the drawer containing the tool and invoke the bootstrap with one quoted tool path. WSA can install this wrapper under the name `SYS:C/WSAStart`.

~~~text
CD "APP:Tools"
SYS:C/WSAStart "APP:Tools/My Tool"
~~~

The tool receives one WBArg containing its filename and a lock on its drawer. The new non-CLI process inherits the current directory and gets a duplicate lock for PROGDIR:, a 64 KiB stack and ownership of its seglist. The starter waits for a WBStartup reply. CLI-only programs need a direct shell launch. They may never reply to a Workbench message. The helper does not implement project icons, extra selected files or arbitrary icon tool-window and stack overrides.

## Resident ABI

The extension's trailing $FF region originally spans [$E76B34, $E7FFE8). The WSA addition occupies [$E78000, $E782CC) in this build. The only other change is the extension checksum at $E7FFE8. Both 512 KiB banks have an end-around sum of $FFFFFFFF over big-endian longwords.

The 26-byte Exec Resident header has a self-pointer, an exclusive `rt_EndSkip`, zero startup flags, type NT_UNKNOWN and priority -127. Its init function returns zero. There is no boot-time hook. Call Exec FindResident with A1 pointing at the NUL-terminated name `wsa.host`. Check the returned address, signature and query vector before calling. If Exec has only a prelinked resident list and returns NULL, the supplied bootstrap checks the known extension address directly. All tag, pointer, ABI and payload checks still apply. Use this direct lookup only with the WSA pair. The host uses a RAM-only launcher with other selected ROMs.

| Offset from $E78000 | Big-endian field |
|---|---|
| +28 | Four bytes `WSAX` |
| +32 | Query function pointer $E78084 |
| +36 | ABI version $00010000 |
| +40 | Capabilities bit 0, embedded WSAStart |
| +44 | Complete Amiga LoadSeg HUNK file at $E78100 |
| +48 | Byte length, 460 in this build |
| +52 | Sum of big-endian payload longwords modulo 2³² |

The query takes no arguments. It checks the HUNK header and payload sum, then returns D0 = ABI version, D1 = capabilities, A0 = start of the HUNK and A1 = exclusive end. All four registers are zero on failure. The sum catches accidental corruption. It provides no authenticity guarantee.

The launcher is position independent and uses writable fields. The bootstrap copies the single CODE hunk body into private RAM reserved by LoadSeg and calls Exec CacheClearU before entering it. The inline fallback has separate storage. This command must not be made resident or shared between invocations.

## Verification

The optional machine-code tests require Python's `unicorn` package. Run them after building.

~~~powershell
python firmware/test.py path/to/aros.rom.cpp work/firmware
~~~

The tests compare each ROM byte with the original, check the trailer and checksums, and run the WSA machine code in 68000 and 68020 modes with a read-only extension. They simulate Exec and DOS calls. Cases cover a valid, missing or damaged module, return values, the actual code address used, message delivery and cleanup on eight launch failures. These tests do not boot AROS. The host's separate live tests boot the ROM pair and run the probe from a read-only host share on each hardware profile. Run `WSAProbe` from an Amiga shell to check resident discovery in a particular emulator configuration.

## Source and notices

The original AROS image is copyright 1995–2026 The AROS Development Team. Its embedded build information identifies the [WinUAE maintainer's AROS source revision](https://github.com/tonioni/AROS/tree/1f68677c81761dd8cb68f52cb16584ee5f3139cd), built on 1 December 2026. The [upstream AROS project](https://github.com/aros-development-team/AROS) develops the operating system. WSA is a downstream project with separate changes.

**Source availability** — The WSA additions are distributed under the [AROS Public License 1.1](LICENSE). Their complete source accompanies this repository in [build.py](build.py), [test.py](test.py) and [make_wbstart.py](../tools/make_wbstart.py). The original AROS sources are available at the revision above. The accompanying [LEGAL](LEGAL) identifies upstream components with separate terms. Keep these notices, the license and the corresponding sources with firmware distributions.

**Change record, 29 December 2026** — WSA added the passive guest module and embedded launcher in unused extension space, updated that bank's checksum, and provided two separate CLI commands. Existing AROS executable code and the main bank remain unchanged.

| Reproducibility check | SHA-256 |
|---|---|
| Gzip bytes in the C++ array | `fdc9b620d864a5080e825a41486a7af4862dc1bfb749d2d2536974c2c570d999` |
| Uncompressed upstream AROS pair | `a6eb1b0d30be90b9b4b6ba7dce8d0a9c2da322d4dfe2c20e49c5403078bee64b` |
| WSA.rom | `15b4be0b3fee4916fd259dd60e9c37f13beadefa19799cb13574c6ae3408b134` |
| WSA.ext.rom | `7d7b84e806908733453c454f96ee00a1e9f3975fdb68fcb4a8051b67b8bcc7eb` |
| WSA.combined.bin | `b7694f422a815a3bb4ca3407dc63aaf5b8e0fdf7d3b44786917f84bf74a6cf74` |
