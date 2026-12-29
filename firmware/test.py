# SPDX-License-Identifier: LicenseRef-AROS-Public-License-1.1
# The contents of this file are subject to the AROS Public License Version 1.1
# (the "License"); you may not use this file except in compliance with the
# License. You may obtain a copy of the License at
#
# http://www.aros.org/license.html
#
# Software distributed under the License is distributed on an "AS IS" basis,
# WITHOUT WARRANTY OF ANY KIND, either express or implied. See the License for
# the specific language governing rights and limitations under the License.
#
# The Original Code is the WSA m68k guest bridge.
# The Initial Developer of the Original Code is the WSA project.
# Portions created by the WSA project are Copyright (C) 2026 WSA contributors.
# All Rights Reserved.
# Contributor(s): WSA contributors.
"""Optional machine-code tests. Requires the Python unicorn package.

Runs only the WSA additions with mocked Exec/DOS vectors. No Amiga
firmware startup or third-party guest software is executed by this test.
"""
import struct
import sys
from pathlib import Path

from unicorn import Uc, UC_ARCH_M68K, UC_MODE_BIG_ENDIAN, UC_HOOK_CODE, UC_PROT_READ, UC_PROT_EXEC
import unicorn.m68k_const as cpu

import build


EXEC = 0x10000
DOS = 0x20000
PROGRAM = 0x30000
INPUT = 0x40000
STACK = 0xf0000
END = 0x80000
COMMAND = b'APP:Tools/My Test\0'
VECTORS = {
    EXEC: {96, 636, 552, 414, 666, 672, 366, 384, 372},
    DOS: {798, 858, 870, 84, 90, 96, 150, 156, 498, 60, 48},
}


def verify_files(root, raw, hunk):
    pair = (root / 'WSA.combined.bin').read_bytes()
    ext = (root / 'WSA.ext.rom').read_bytes()
    main = (root / 'WSA.rom').read_bytes()
    assert ext + main == pair and main == raw[build.BANK:]
    assert len(ext) == len(main) == build.BANK
    assert build.rom_checksum(main) == build.rom_checksum(ext) == 0xffffffff
    offset = build.TAG - build.EXT
    head = struct.unpack_from('>HII3BbIII', ext, offset)
    assert head == (0x4afc, build.TAG, build.PAYLOAD + len(hunk), 0, 1, 0, -127,
                    build.TAG + 64, build.TAG + 76, build.TAG + 128)
    assert ext[offset+64:offset+73] == b'wsa.host\0'
    assert ext[offset+256:offset+256+len(hunk)] == hunk
    for pos, original in enumerate(raw[:build.BANK]):
        if original != ext[pos] and not (build.BANK-24 <= pos < build.BANK-20):
            assert original == 255 and offset <= pos < head[2] - build.EXT
    for name in ('WSABootstrap', 'WSAProbe'):
        loaded = (root / name).read_bytes()
        header = struct.unpack_from('>8I', loaded)
        assert header[:5] == (1011, 0, 1, 0, 0) and header[6] == 1001
        assert header[5] >= header[7] == (len(loaded) - 36) // 4
        assert loaded[-4:] == build.words(1010)
    return ext


def run(model, extension, program, hunk, is_probe, scenario='normal', failure=None):
    emu = Uc(UC_ARCH_M68K, UC_MODE_BIG_ENDIAN)
    emu.ctl_set_cpu_model(model)
    emu.mem_map(0, 0x100000)
    emu.mem_map(build.EXT, build.BANK)
    ext = bytearray(extension)
    if scenario == 'missing':
        ext[build.TAG - build.EXT:build.TAG - build.EXT+2] = b'\xff\xff'
    faults = {'bad marker': 28, 'bad vector': 32, 'bad hunk': 256, 'bad data': 312}
    if scenario in faults:
        ext[build.TAG - build.EXT + faults[scenario]] ^= 1
    emu.mem_write(build.EXT, bytes(ext))
    emu.mem_protect(build.EXT, build.BANK, UC_PROT_READ | UC_PROT_EXEC)
    emu.mem_write(PROGRAM, program[32:-4])
    emu.mem_write(INPUT, COMMAND)
    emu.mem_write(4, build.words(EXEC))
    emu.mem_write(STACK, build.words(END))
    read = emu.reg_read
    write = emu.reg_write
    write(cpu.UC_M68K_REG_A7, STACK)
    preserved = {**{cpu.UC_M68K_REG_D0+i: i*1000 for i in range(2, 8)},
                 **{cpu.UC_M68K_REG_A0+i: i*100 for i in range(2, 7)}}
    for register, value in preserved.items():
        write(register, value)
    traces, printed, owned = [], [], set()
    message = None
    body = hunk[32:-4]
    ram = PROGRAM + len(program) - 36
    used_rom = False

    def word(address):
        return struct.unpack('>I', emu.mem_read(address, 4))[0]

    def string(address):
        return bytes(emu.mem_read(address, 80)).split(b'\0')[0]

    def call(uc, pc, size, state):
        nonlocal message, used_rom
        base = read(cpu.UC_M68K_REG_A6)
        offset = base - pc
        assert offset in VECTORS[base]
        d0, d1, d2, d3 = (read(cpu.UC_M68K_REG_D0+i) for i in range(4))
        a0, a1 = read(cpu.UC_M68K_REG_A0), read(cpu.UC_M68K_REG_A1)
        traces.append((base, offset))
        result = 0
        if base == EXEC and offset == 96:
            assert string(a1) == b'wsa.host'
            result = 0 if scenario in ('missing','unlisted') else build.TAG
        elif offset == 636:
            assert bytes(emu.mem_read(ram, len(body))) == body
        elif offset == 552:
            assert d0 == 36 and string(a1) == b'dos.library'
            # The real JSR return address distinguishes the code in our
            # private RAM tail from the file's inline fallback.
            used_rom = word(read(cpu.UC_M68K_REG_A7)) >= ram
            result = DOS
        elif offset == 60:
            result = 0x42
        elif offset == 48:
            assert d1 == 0x42 and 0 < d3 < 100
            printed.append(bytes(emu.mem_read(d2, d3)))
            result = d3
        elif offset == 798:
            assert d3 == 0 and string(d1) == b'PROGRAM/A' and word(d2) == 0
            emu.mem_write(d2, build.words(INPUT))
            result = 0x42000
        elif offset == 870:
            assert d1 == INPUT
            result = INPUT + 10
        elif offset == 84:
            assert d2 == 0xfffffffe and not string(d1)
            result = 0x4300
        elif offset == 150:
            assert string(d1) == COMMAND[:-1]
            result = 0x4400
        elif offset == 666:
            result = 0x45000
        elif offset == 96:
            assert d1 == 0x4300
            result = 0x4600
        elif offset == 498:
            tags = struct.unpack('>12I', emu.mem_read(d1, 48))
            assert tags == (0x800003e9, 0x4400, 0x800003ea, 1, 0x800003f3, 65536,
                            0x800003f4, INPUT+10, 0x800003f8, 0x4600, 0, 0)
            result = 0x47000
            if (base, offset) != failure:
                owned.remove(0x4400)
                owned.remove(0x4600)
        elif offset == 366:
            assert a0 == 0x47000 + 92 and word(a1+20) == a0
            assert word(a1+14) == 0x45000 and emu.mem_read(a1+18, 2) == b'\0('
            assert word(a1+24) == 0x4400 and word(a1+28) == 1 and word(a1+32) == 0
            args = word(a1+36)
            assert word(args) == 0x4300 and string(word(args+4)) == b'My Test'
            message = a1
        elif offset in (384, 372):
            assert a0 == 0x45000 and message
            result = message if offset == 384 or traces.count((EXEC, 372)) > 1 else 0
        elif offset == 672:
            assert a0 == 0x45000
            owned.remove(a0)
        elif offset in (90, 156, 858):
            assert d1 in {90: (0x4300, 0x4600), 156: (0x4400,), 858: (0x42000,)}[offset]
            owned.remove(d1)
        elif offset == 414:
            assert a1 == DOS
            owned.remove(a1)
        else:
            raise AssertionError((base, offset))
        if (base, offset) == failure:
            result = 0
        if result and (offset in (552, 798, 84, 150, 666) or (base, offset) == (DOS, 96)):
            owned.add(result)
        write(cpu.UC_M68K_REG_D0, result)
        for register in (cpu.UC_M68K_REG_D1, cpu.UC_M68K_REG_A0, cpu.UC_M68K_REG_A1):
            write(register, 0xdeadbeef)

    for base, offsets in VECTORS.items():
        for offset in offsets:
            emu.mem_write(base-offset, b'\x4e\x75')  # RTS
    emu.hook_add(UC_HOOK_CODE, call, None, EXEC-1024, DOS)
    emu.emu_start(PROGRAM, END, count=2000)
    assert read(cpu.UC_M68K_REG_PC) == END and read(cpu.UC_M68K_REG_A7) == STACK+4
    assert not owned
    assert all(read(k) == v for k, v in preserved.items())
    valid = scenario in ('normal','unlisted')
    if is_probe:
        assert len(printed) == 1 and (b'verified' in printed[0]) == valid
        assert read(cpu.UC_M68K_REG_D0) == (0 if valid else 20)
    else:
        assert used_rom == valid and ((EXEC, 636) in traces) == valid
        assert read(cpu.UC_M68K_REG_D0) == (20 if failure else 0)
        assert traces.count((EXEC, 372)) == (0 if failure else 2)


def main(source, output):
    if not __debug__:
        raise RuntimeError('Run tests without -O')
    raw, hunk = build.read_aros(source), build.starter()
    extension = verify_files(output, raw, hunk)
    probe = (output / 'WSAProbe').read_bytes()
    launch = (output / 'WSABootstrap').read_bytes()
    for label, model in [('68000', cpu.UC_CPU_M68K_M68000), ('68020', cpu.UC_CPU_M68K_M68020)]:
        for scenario in ('normal', 'missing', 'unlisted', 'bad marker', 'bad vector', 'bad hunk', 'bad data'):
            run(model, extension, probe, hunk, True, scenario)
            run(model, extension, launch, hunk, False, scenario)
        for call in ((EXEC, 552), (DOS, 798), (DOS, 870), (DOS, 84),
                     (DOS, 150), (EXEC, 666), (DOS, 96), (DOS, 498)):
            run(model, extension, launch, hunk, False, failure=call)
        print(f'{label}: 7 probe checks, 7 bootstrap checks and 8 cleanup paths passed.')


if __name__ == '__main__':
    main(Path(sys.argv[1]), Path(sys.argv[2]))
