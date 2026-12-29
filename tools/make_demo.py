"""Build First Light with Python 3 (standard library only).

Booting this disk runs the 68000/Copper scene directly. Browsing the same
OFS disk gives access to a separate AmigaDOS executable and a text file.
No assembler, disk formatter, ROMs or external artwork required.

Disk layout reference: https://adflib.github.io/FAQ/adf_info.html
"""

import math
import struct
from pathlib import Path


ROOT, BITMAP, SECTORS = 880, 881, 1760
MASK = 0xFFFFFFFF


def longs(*values):
    return struct.pack('>%dI' % len(values), *(v & MASK for v in values))


class Code:
    """Tiny 68000 word emitter. PC displacements refer to the extension word."""
    def __init__(self):
        self.data = bytearray()
        self.labels = {}
        self.refs = []

    def label(self, name):
        self.labels[name] = len(self.data)

    def emit(self, *words):
        for w in words:
            if isinstance(w, str):
                self.refs.append((len(self.data), w))
                w = 0
            self.data.extend(struct.pack('>H', w & 0xFFFF))

    def finish(self):
        for pos, name in self.refs:
            struct.pack_into('>h', self.data, pos, self.labels[name] - pos)
        return bytes(self.data)


def hello():
    msg = (b'First Light  /  AmigaDOS\n'
           b'Hello from a 68000. My console is running in its own window.\n'
           b'Press Return to finish.\n')
    a = Code()
    w = a.emit
    w(0x48E7, 0x3002)            # movem.l d2-d3/a6,-(sp)
    w(0x2C78, 4, 0x43FA, 'dos')  # movea.l 4.w,a6 / lea dos(pc),a1
    w(0x7000, 0x4EAE, -552)      # OpenLibrary("dos.library",0)
    w(0x4A80, 0x6700, 'fail')    # tst.l d0 / beq fail
    w(0x2C40, 0x4EAE, -60)       # movea.l d0,a6 / Output()
    w(0x2200, 0x41FA, 'msg')     # move.l d0,d1 / lea msg(pc),a0
    w(0x2408, 0x7600 | len(msg)) # move.l a0,d2 / moveq #length,d3
    w(0x4EAE, -48, 0x4EAE, -54)  # Write() / Input()
    w(0x2200, 0x4FEF, -80)       # move.l d0,d1 / lea -80(sp),sp
    w(0x240F, 0x7650, 0x4EAE, -42, 0x4FEF, 80)  # Read(Input(),sp,80)
    w(0x224E, 0x2C78, 4, 0x4EAE, -414)  # CloseLibrary(dos)
    w(0x7000, 0x6000, 'done')
    a.label('fail')
    w(0x7014)                    # RETURN_FAIL
    a.label('done')
    w(0x4CDF, 0x400C, 0x4E75)    # movem.l (sp)+,d2-d3/a6 / rts
    a.label('dos')
    a.data.extend(b'dos.library\0')
    a.label('msg')
    a.data.extend(msg)
    a.data.extend(bytes(-len(a.data) % 4))
    size = len(a.data) // 4
    return longs(1011, 0, 1, 0, 0, size, 1001, size) + a.finish() + longs(1010)


def logo():
    glyphs = {
        'F': [31, 16, 16, 30, 16, 16, 16],
        'I': [31, 4, 4, 4, 4, 4, 31],
        'R': [30, 17, 17, 30, 20, 18, 17],
        'S': [15, 16, 16, 14, 1, 1, 30],
        'T': [31, 4, 4, 4, 4, 4, 4],
        'L': [16, 16, 16, 16, 16, 16, 31],
        'G': [15, 16, 16, 23, 17, 17, 15],
        'H': [17, 17, 17, 31, 17, 17, 17],
    }
    data = bytearray()
    for y in range(7):
        bits = '0000'.join('0'.join(f'{glyphs[c][y]:05b}' for c in word)
                             for word in ('FIRST', 'LIGHT'))
        data.extend(int(bits.center(64, '0'), 2).to_bytes(8, 'big'))
    return data


def gradient(stops):
    """Interpolate RGB4. The extra red nibble permits a four-bit rotate."""
    for (x0, c0), (x1, c1) in zip(stops, stops[1:]):
        for x in range(x0, x1):
            c = 0
            for shift in (8, 4, 0):
                a, b = (c0 >> shift) & 15, (c1 >> shift) & 15
                c |= round(a + (b - a) * (x - x0) / (x1 - x0)) << shift
            yield c | ((c & 0xF00) << 4)


def scene():
    a = Code()
    w = a.emit
    # Reserve two 320 x 200 bitplanes and a Copper list from Chip RAM. The
    # boot block itself need not reside within reach of the custom chips.
    w(0x2C78, 4, 0x203C, 0, 19000, 0x223C, 1, 2)   # MEMF_CLEAR | MEMF_CHIP
    w(0x4EAE, -198, 0x4A80, 0x6604, 0x70FF, 0x4E75) # AllocMem or boot failure
    w(0x2640, 0x4BF9, 0x00DF, 0xF000)  # a3 = planes, a5 = custom
    w(0x3B7C, 0x7FFF, 0x9A, 0x3B7C, 0x7FFF, 0x96) # disable interrupts and DMA

    # Expand the logotype to 192 x 21 pixels. Each source bit is tripled.
    w(0x41EB, 24 * 40 + 8, 0x43FA, 'logo', 0x7E06)
    a.label('glyph')
    w(0x7C02)
    a.label('row')
    w(0x2449, 0x7A07)  # movea.l a1,a2 / moveq #7,d5
    a.label('copy')
    w(0x121A, 0x7007)
    a.label('bit')
    w(0xD201, 0x55C3, 0x0243, 7)  # add.b d1,d1 / scs d3 / andi.w #7,d3
    w(0xE78A, 0x8403, 0x51C8, 'bit') # lsl.l #3,d2 / or.b d3,d2
    w(0xE19A, 0x7002)
    a.label('triple')
    w(0xE19A, 0x10C2, 0x51C8, 'triple', 0x51CD, 'copy')
    w(0x41E8, 16, 0x51CE, 'row', 0x224A, 0x51CF, 'glyph')

    # Disk of the sun and its broken reflection. Each byte gives half a span.
    w(0x41EB, 60 * 40, 0x3E3C, 139) # a1 now points at the span table
    a.label('span')
    w(0x7200, 0x1219, 0x363C, 160, 0x9641) # d3 = centre - radius
    w(0xD241, 0x5341, 0x6B00, 'empty')     # d1 = 2 * radius - 1
    a.label('pixel')
    w(0x3003, 0x3403, 0xE64A, 0x4640)     # d2 = x >> 3 / d0 = ~x
    w(0x01F0, 0x2000, 0x5243, 0x51C9, 'pixel') # bset d0,(a0,d2.w)
    a.label('empty')
    w(0x41E8, 40, 0x51CF, 'span')

    # Four-pixel-wide mountain columns in plane two, from the waterline up.
    w(0x41EB, 8000 + 139 * 40, 0x7E4F, 0x74F0) # a1 now points at the hills
    a.label('column')
    w(0x2448, 0x7200, 0x1219)
    a.label('fill')
    w(0x8512, 0x45EA, -40, 0x51C9, 'fill') # or.b d2,(a2) / lea -40(a2),a2
    w(0x4602, 0x6A02, 0x5288, 0x51CF, 'column')

    # Copper preamble. Rewind both plane pointers on every raster.
    w(0x49EB, 16000, 0x204C, 0x200B) # a4 = list, a0 = cursor, d0 = plane 1
    for reg in (0xE0, 0xE4):
        if reg == 0xE4:
            w(0x200B, 0x0680, 0, 8000)
        w(0x30FC, reg + 2, 0x30C0, 0x4840, 0x30FC, reg, 0x30C0)
    for reg, value in ((0x8E, 0x2C81), (0x90, 0xF4C1), (0x92, 0x38),
                       (0x94, 0xD0), (0x100, 0x2200), (0x102, 0),
                       (0x104, 0), (0x108, 0), (0x10A, 0),
                       (0x184, 0x112), (0x186, 0x112)):
        w(0x20FC, reg, value)
    w(0x2C48, 0x7800) # movea.l a0,a6 / phase in d4
    a.label('frame')
    w(0x204E, 0x43FA, 'sky', 0x45FA, 'wave') # list cursor / colour tables
    w(0x7C00, 0x0839, 6, 0x00BF, 0xE001, 0x6602, 0x7C04) # left button
    w(0x223C, 0x2C01, 0xFFFE, 0x7E31, 0x3604, 0x0243, 60) # WAIT / 50 bands
    a.label('band')
    w(0x20C1, 0x30FC, 0x180, 0x3019, 0xED78, 0x30C0) # rol.w d6,d0
    w(0x30FC, 0x182, 0x0C47, 15, 0x6500, 'lake')
    w(0x3019, 0xED78, 0x30C0, 0x6000, 'next')
    a.label('lake')
    w(0x3032, 0x3000, 0xED78, 0x30C0) # colour from wave table
    w(0x30FC, 0x102, 0x30F2, 0x3002)  # BPLCON1 fine scroll
    w(0x5843, 0x0243, 60)
    a.label('next')
    w(0x0681, 0x0400, 0, 0x51CF, 'band')
    w(0x20FC, 0xF401, 0xFFFE, 0x20FC, 0x180, 0x112, 0x20FC, 0xFFFF, 0xFFFE)
    w(0x4A45, 0x6700, 'running', 0x4245) # d5 = -1 after copy, start once
    w(0x2B4C, 0x80, 0x3B40, 0x88, 0x3B7C, 0x8380, 0x96) # COP1LC/COPJMP1/DMA
    a.label('running')
    w(0x5244)
    a.label('wait')
    w(0x0C2D, 245, 6, 0x6600, 'wait') # cmpi.b #245,VHPOSR(a5)
    a.label('edge')
    w(0x0C2D, 245, 6, 0x6700, 'edge', 0x6000, 'frame')

    a.label('logo')
    a.data.extend(logo())
    a.label('spans')
    for y in range(80):
        r = round(math.sqrt(45**2 - (y-45)**2))
        a.data.append(0 if y >= 46 and y % 8 < 1+(y-46)//12 else r)
    for y in range(60):
        a.data.append(0 if y % 4 == 3 else 37 - y//2 + (7*y % 11))
    a.label('hills')
    peaks = [(0, 32), (4, 41), (10, 23), (13, 30), (18, 17), (20, 23),
             (26, 7), (29, 11), (34, 3), (40, 0), (48, 4), (53, 14),
             (57, 8), (64, 30), (67, 25), (72, 39), (75, 31), (80, 52)]
    for (x, h), (end, h2) in zip(peaks, peaks[1:]):
        a.data.extend(round(h+(h2-h)*i/(end-x)) for i in range(end-x))
    a.label('sky')
    sky = gradient([(0, 0x112), (9, 0x225), (18, 0x537), (27, 0xC56),
                    (34, 0xFA6), (35, 0x624), (40, 0x337), (50, 0x112)])
    sun = gradient([(0, 0xFFF), (11, 0xBFF), (15, 0xFFB), (24, 0xFC5),
                    (35, 0xF46)])
    for i, c in enumerate(sky):
        w(c)
        if i < 35:
            w(next(sun))
    a.label('wave')
    sea = gradient([(0, 0x956), (4, 0xF85), (6, 0xFC7), (10, 0xC56),
                    (14, 0x646), (16, 0x956)])
    for i, c in enumerate(sea):
        w(c, round(7 + 7 * math.sin(i * math.pi / 8)))
    return a.finish()


def total(block):
    return sum(struct.unpack('>%dI' % (len(block) // 4), block))


def checksum(block, pos=20):
    block[pos:pos+4] = longs(-total(block))


def boot_sum(block):
    value = total(block)
    while value > MASK:
        value = (value & MASK) + (value >> 32)
    return value


def hash_slot(name):
    h = len(name)
    for c in name.upper():
        h = (h * 13 + c) & 0x7FF
    return 24 + 4*(h % 72)


def named_header(name, kind):
    h = bytearray(512)
    h[:4] = longs(2)
    h[420:424] = longs(17532) # days from 1 Jan 1978 to 1 Jan 2026
    h[432:433+len(name)] = bytes([len(name)]) + name
    h[508:] = longs(kind)
    return h


def build():
    code = scene()
    assert len(code) <= 1012
    boot = bytearray((b'DOS\0' + longs(0, ROOT) + code).ljust(1024, b'\0'))
    boot[4:8] = longs(~boot_sum(boot))
    root = named_header(b'FirstLight', 1)
    root[12:16] = longs(72)
    root[312:320] = longs(-1, BITMAP)
    root[472:476] = root[484:488] = root[420:424]
    bitmap = bytearray(512)
    used = {ROOT: root, BITMAP: bitmap}
    entries = {
        b'Hello': hello(),
        b'ReadMe.txt': (
            b'FIRST LIGHT  /  68000 + OCS\n\n'
            b'Boot this disk in DF0: to watch the sun on the water. Hold the\n'
            b'left mouse button for another sky. Reset or close to exit.\n\n'
            b'Hello is a separate AmigaDOS command. Run it from a Shell\n'
            b'or select it in the disk browser. Press Return to finish.\n'
            b'Both examples are original and silent.\n'
        ),
    }
    for i, (name, data) in enumerate(entries.items()):
        # The two demo files each fit in one OFS data block.
        n = BITMAP + 1 + i*2
        h, d = named_header(name, -3), bytearray(512)
        p = hash_slot(name)
        assert len(data) <= 488 and root[p:p+4] == longs(0)
        root[p:p+4] = longs(n)
        h[4:20] = longs(n, 1, 0, n+1)
        h[308:312] = longs(n+1)
        h[324:328] = longs(len(data))
        h[500:504] = longs(ROOT)
        d[:20] = longs(8, n, 1, len(data), 0)
        d[24:24+len(data)] = data
        checksum(h)
        checksum(d)
        used[n], used[n+1] = h, d
    checksum(root)
    for n in range(2, SECTORS):
        if n not in used:
            word, bit = divmod(n-2, 32)
            bitmap[7 + 4*word - bit//8] |= 1 << (bit % 8)
    checksum(bitmap, 0)
    out = bytearray(SECTORS * 512)
    out[:1024] = boot
    for n, data in used.items():
        out[n*512:(n+1)*512] = data
    verify(out, entries)
    return out


def verify(disk, entries):
    def read(b, offset):
        return struct.unpack_from('>I', b, offset)[0]

    def sector(n):
        s = disk[n*512:(n+1)*512]
        assert 2 <= n < SECTORS and total(s) & MASK == 0
        return s

    assert len(disk) == 901120 and disk[:4] == b'DOS\0'
    assert boot_sum(disk[:1024]) == MASK
    root = sector(read(disk, 8))
    bitmap = sector(read(root, 316))
    taken = {ROOT, BITMAP}
    for name, data in entries.items():
        n = read(root, hash_slot(name))
        h = sector(n)
        assert h[433:433+h[432]] == name and h[508:] == longs(-3)
        assert read(h, 500) == ROOT and read(h, 4) == n
        ptr = read(h, 16)
        assert ptr == read(h, 308)
        d = sector(ptr)
        assert d[:20] == longs(8, n, 1, len(data), 0)
        assert d[24:24+read(h, 324)] == data
        taken.update((n, ptr))
    for n in range(2, SECTORS):
        word, bit = divmod(n-2, 32)
        free = bool(read(bitmap, 4 + 4*word) & (1 << bit))
        assert free == (n not in taken)


if __name__ == '__main__':
    path = Path(__file__).resolve().parents[1] / 'work' / 'demo' / 'FirstLight.adf'
    path.parent.mkdir(parents=True, exist_ok=True)
    image = build()
    path.write_bytes(image)
    print(f'{path} ({len(image)} bytes, {len(scene())} bytes of boot payload)')
