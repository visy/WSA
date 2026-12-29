"""Generate a small CLI HUNK for testing real Intuition border removal on m68k."""
from pathlib import Path
from struct import pack, pack_into

code = bytearray()
refs, labels = [], {}
def emit(*values):
    for v in values:
        if isinstance(v, str):
            refs.append((v,len(code)))
            v=0
        code.extend(pack('>H',v & 65535))
def label(name):
    labels[name] = len(code)

emit(0x48e7,0x003e, 0x2c78,4,0x43fa,'lib',0x7000,0x4eae,-552) # OpenLibrary
emit(0x4a80,0x6700,'done',0x2c40,0x41fa,'window',0x43fa,'title')
emit(0x2149,26,0x4eae,-204,0x4a80,0x6700,'close') # NewWindow.Title / OpenWindow
emit(0x2840,0x2a4e,0x2c78,4)
label('wait')
emit(0x206c,86,0x4eae,-384) # WaitPort(a0)
emit(0x206c,86,0x4eae,-372,0x4a80,0x6700,'wait',0x2240,0x4eae,-378) # GetMsg(a0) / ReplyMsg(a1)
emit(0x2c4d,0x204c,0x4eae,-72) # CloseWindow
label('close')
emit(0x224e,0x2c78,4,0x4eae,-414)
label('done')
emit(0x4cdf,0x7c00,0x7000,0x4e75)
label('window')
code.extend(pack('>4HBB7I5H',34,32,260,116,255,255,0x200,0x100e,0,0,0,0,0,0,0,65535,65535,1))
label('lib')
code.extend(b'intuition.library\0')
label('title')
code.extend(b'WSA Client\0')
for name,pos in refs:
    pack_into('>h',code,pos,labels[name]-pos)
code.extend(bytes(-len(code)%4))
n=len(code)//4
target=Path(__file__).resolve().parents[1]/'work'/'demo'/'WindowTest'
target.parent.mkdir(exist_ok=True,parents=True)
target.write_bytes(pack('>8I',1011,0,1,0,0,n,1001,n)+code+pack('>I',1010))
print(target)
