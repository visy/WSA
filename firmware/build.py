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
"""Compose a WSA ROM pair from the pinned WinUAE AROS m68k image.

The original main ROM is preserved byte for byte. The extension gets a
passive Exec Resident in its empty tail and a new end-around checksum.
See README.md for the guest ABI, attribution and integration notes.
"""
import argparse
import gzip
import hashlib
import importlib.util
from pathlib import Path
import re
import struct


ROOT = Path(__file__).resolve().parents[1]
BANK = 512 * 1024
EXT = 0xE00000
TAG = 0xE78000
PAYLOAD = TAG + 256
QUERY = TAG + 132
ABI = 0x00010000
MASK = 0xFFFFFFFF
NAME = b'wsa.host\0'
IDENTITY = b'wsa.host 1.0 (29.12.2026) WSA guest bridge\r\n\0'
ARCHIVE_SHA256 = 'fdc9b620d864a5080e825a41486a7af4862dc1bfb749d2d2536974c2c570d999'
IMAGE_SHA256 = 'a6eb1b0d30be90b9b4b6ba7dce8d0a9c2da322d4dfe2c20e49c5403078bee64b'


def check(condition, message):
    if not condition:
        raise ValueError(message)


def digest(blob):
    return hashlib.sha256(blob).hexdigest()


def words(*values):
    return struct.pack('>%dI' % len(values), *values)


def total(blob):
    return sum(struct.unpack('>%dI' % (len(blob) // 4), blob))


def rom_checksum(blob):
    result = total(blob)
    while result > MASK:
        result = (result & MASK) + (result >> 32)
    return result


def read_aros(source):
    # Treat C++ as data. Check the compressed stream before inflating it.
    cpp = source.read_bytes()
    check(len(cpp) < 4_000_000, 'unexpected AROS input size')
    stream = bytes.fromhex(b''.join(re.findall(rb'0x([0-9A-Fa-f]{2})', cpp)).decode('ascii'))
    check(digest(stream) == ARCHIVE_SHA256, 'unrecognized aros.rom.cpp gzip payload')
    raw = gzip.decompress(stream)
    check(len(raw) == 2 * BANK and digest(raw) == IMAGE_SHA256, 'unexpected AROS build')
    for bank, revision in ((raw[:BANK], 11), (raw[BANK:], 12)):
        check(bank[12:16] == struct.pack('>HH', 46, revision), 'wrong bank order')
        check(bank[-20:-16] == words(BANK) and rom_checksum(bank) == MASK, 'bad AROS checksum')
    return raw


def starter():
    path = ROOT / 'tools' / 'make_wbstart.py'
    spec = importlib.util.spec_from_file_location('make_wbstart', path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    hunk = module.build()
    n = (len(hunk) - 36) // 4
    # The wrapper copies precisely one flat, position-independent CODE hunk.
    check(0 < n < 4096 and len(hunk) == 36 + n * 4, 'invalid WSAStart size')
    check(hunk[:32] == words(1011, 0, 1, 0, 0, n, 1001, n) and hunk[-4:] == words(1010),
          'WSAStart must be a single CODE hunk without relocations')
    return hunk


class Code:
    """Word emitter with 68000 PC-relative branch and LEA fixups."""
    def __init__(self):
        self.data = bytearray()
        self.labels = {}
        self.refs = []

    def label(self, name):
        self.labels[name] = len(self.data)

    def emit(self, *values):
        for value in values:
            if isinstance(value, str):
                self.refs.append((len(self.data), value))
                value = 0
            self.data.extend(struct.pack('>H', value & 0xFFFF))

    def compare(self, opcode, value, failure, *extra):
        self.emit(opcode, value >> 16, value, *extra, 0x6600, failure)  # cmpi.l / bne

    def align(self):
        self.data.extend(bytes(-len(self.data) % 4))

    def finish(self):
        for pos, name in self.refs:
            struct.pack_into('>h', self.data, pos, self.labels[name] - pos)
        return bytes(self.data)


def module_bytes(hunk):
    m = Code()
    w = m.emit
    end = PAYLOAD + len(hunk)
    # struct Resident. No RTF flags, NT_UNKNOWN, low priority. No boot hook.
    m.data.extend(struct.pack('>HII3BbIII', 0x4AFC, TAG, end, 0, 1, 0, -127,
                              TAG + 64, TAG + 76, TAG + 128))
    m.align()
    m.data.extend(b'WSAX' + words(QUERY, ABI, 1, PAYLOAD, len(hunk), total(hunk) & MASK))
    m.data.extend(bytes(64 - len(m.data)) + NAME)
    m.data.extend(bytes(76 - len(m.data)) + IDENTITY)
    m.data.extend(bytes(128 - len(m.data)))
    w(0x7000, 0x4e75)                        # rt_Init: harmless return NULL
    check(TAG + len(m.data) == QUERY, 'bad query address')
    w(0x41fa, 'payload')                      # lea payload(pc),a0
    m.compare(0x0c90, 1011, 'fail')           # HUNK_HEADER
    w(0x7000, 0x323c, len(hunk) // 4 - 1)    # moveq #0,d0 / move.w #n-1,d1
    m.label('sum')
    w(0xd098, 0x51c9, 'sum')                  # add.l (a0)+,d0 / dbra d1,sum
    m.compare(0x0c80, total(hunk) & MASK, 'fail')
    w(0x2248, 0x41fa, 'payload')              # a1 = end / a0 = payload
    w(0x203c, ABI >> 16, ABI, 0x7201, 0x4e75)
    m.label('fail')
    w(0x7000, 0x7200, 0x2040, 0x2240, 0x4e75)  # clear all four return registers
    m.data.extend(bytes(PAYLOAD - TAG - len(m.data)))
    m.label('payload')
    m.data.extend(hunk)
    return m.finish()


def lookup(m, size, fail):
    """Check the exact resident address, marker, function, ABI and bounds."""
    w = m.emit
    w(0x2c78, 4, 0x43fa, 'name', 0x4eae, -96)  # ExecBase / FindResident(a1)
    # AROS can enumerate a link-time resident table instead of scanning the
    # unused end of the extension. Inspect that known WSA location only when
    # the lookup returned NULL. Require the exact tag and self-pointer.
    w(0x4a80, 0x6600, 'found', 0x203c, TAG >> 16, TAG)
    m.label('found')
    m.compare(0x0c80, TAG, fail)
    w(0x2040)
    w(0x0c50, 0x4afc, 0x6600, fail)
    m.compare(0x0ca8, TAG, fail, 2)
    m.compare(0x0ca8, 0x57534158, fail, 28)   # 'WSAX' at +28
    m.compare(0x0ca8, QUERY, fail, 32)
    w(0x2268, 32, 0x4e91)                     # movea.l 32(a0),a1 / jsr (a1)
    m.compare(0x0c80, ABI, fail)
    m.compare(0x0c81, 1, fail)
    w(0x2008)
    m.compare(0x0c80, PAYLOAD, fail)
    w(0x2009)
    m.compare(0x0c80, PAYLOAD + size, fail)


def executable(code, reserve=0):
    check(len(code) % 4 == reserve % 4 == 0, 'unaligned CODE hunk')
    return words(1011, 0, 1, 0, 0, (len(code) + reserve) // 4,
                 1001, len(code) // 4) + code + words(1010)


def bootstrap(hunk):
    # The command receives a private LoadSeg allocation. The spare bytes at
    # its end are RAM for the writable launcher, separate from the fallback.
    m = Code()
    w = m.emit
    body = hunk[32:-4]
    w(0x48e7, 0xc0c2)                         # save d0-d1/a0-a1/a6
    lookup(m, len(hunk), 'fallback')
    w(0x41e8, 32, 0x43fa, 'ram', 0x303c, len(body) // 4 - 1)
    m.label('copy')
    w(0x22d8, 0x51c8, 'copy')                 # move.l (a0)+,(a1)+ / dbra
    w(0x4eae, -636)                           # exec/CacheClearU (v36)
    w(0x4cdf, 0x4303, 0x6000, 'ram')          # restore and enter RAM copy
    m.label('name')
    m.data.extend(NAME)
    m.align()
    m.label('fallback')
    w(0x4cdf, 0x4303)                         # restore for bundled launcher
    m.data.extend(body)
    m.label('ram')
    return executable(m.finish(), len(body))


def probe(hunk):
    """Standalone CLI check. Reports the ROM path without invoking a tool."""
    m = Code()
    w = m.emit
    good = b'wsa.host 1.0 present, WSAStart verified in extension ROM.\n'
    bad = b'wsa.host missing or incompatible, WSAStart fallback required.\n'
    w(0x48e7, 0x3802)                         # save d2-d4/a6
    lookup(m, len(hunk), 'bad')
    w(0x7800, 0x41fa, 'good_msg', 0x7600 + len(good), 0x6000, 'print')
    m.label('bad')
    w(0x7814, 0x41fa, 'bad_msg', 0x7600 + len(bad))
    m.label('print')
    w(0x2408, 0x43fa, 'dos', 0x7024, 0x4eae, -552)
    w(0x4a80, 0x6700, 'done', 0x2c40)
    w(0x4eae, -60, 0x2200, 0x4eae, -48)       # Write(Output(), message, length)
    w(0x224e, 0x2c78, 4, 0x4eae, -414)        # CloseLibrary
    m.label('done')
    w(0x2004, 0x4cdf, 0x401c, 0x4e75)
    for key, text in [('name', NAME), ('dos', b'dos.library\0'), ('good_msg', good), ('bad_msg', bad)]:
        m.label(key)
        m.data.extend(text)
    m.align()
    return executable(m.finish())


def compose(raw, hunk):
    check(digest(raw) == IMAGE_SHA256, 'unexpected AROS ROM image')
    offset = TAG - EXT
    bank = bytearray(raw[:BANK])
    extension = module_bytes(hunk)
    check(offset + len(extension) <= BANK - 24, 'overruns ROM trailer')
    check(all(value == 255 for value in bank[offset:BANK - 24]), 'ROM tail is occupied')
    bank[offset:offset + len(extension)] = extension
    bank[-24:-20] = bytes(4)
    bank[-24:-20] = words(MASK ^ rom_checksum(bank))
    check(rom_checksum(bank) == MASK, 'extension checksum failed')
    check(bank[:offset] == raw[:offset] and bank[-20:] == raw[BANK - 20:BANK], 'changed AROS code or trailer')
    check(bank[offset + len(extension):-24] == raw[offset + len(extension):BANK - 24], 'unexpected padding change')
    check(bank[offset + 256:offset + len(extension)] == hunk, 'embedded HUNK differs')
    check(struct.unpack_from('>HII', bank, offset) == (0x4afc, TAG, TAG + len(extension)), 'bad Resident header')
    return {
        'WSA.rom': raw[BANK:],
        'WSA.ext.rom': bytes(bank),
        'WSA.combined.bin': bytes(bank) + raw[BANK:],
        'WSABootstrap': bootstrap(hunk),
        'WSAProbe': probe(hunk),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('aros_cpp', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    artifacts = compose(read_aros(args.aros_cpp), starter())
    args.output.mkdir(parents=True, exist_ok=True)
    for name, blob in artifacts.items():
        path = args.output / name
        path.write_bytes(blob)
        check(path.read_bytes() == blob, 'file write failed for ' + name)
        print(f'{digest(blob)}  {name}  ({len(blob)} bytes)')


if __name__ == '__main__':
    main()
