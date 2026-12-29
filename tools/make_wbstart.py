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
"""Build a tiny AmigaOS 2.x/3.x CLI-to-Workbench launcher, stdlib only.

    CD "APP:Tools"
    SYS:C/WSAStart "APP:Tools/My Tool"

The caller sets the current directory to the tool's drawer first. This
command is for Workbench-aware tools only. It waits for the tool to reply
to its WBStartup. A CLI-only program must instead be run from the shell.
One process per invocation. Do not mark this command resident or pure.

ABI references (classic Amiga, not the PPC interfaces):
    https://d0.se/include/workbench/startup.i
    https://d0.se/include/pragmas/dos_pragmas.h
    https://d0.se/include/pragmas/exec_pragmas.h
    https://developer.amigaos3.net/autodocs/dos.library/CreateNewProc.html
"""

import struct
from pathlib import Path


def longs(*words):
    return struct.pack('>%dI' % len(words), *words)


def build():
    code = bytearray()
    labels = {}
    fixups = []

    def label(name):
        labels[name] = len(code)

    def w(*words):
        for value in words:
            if isinstance(value, str):
                fixups.append((len(code), value))
                value = 0
            code.extend(struct.pack('>H', value & 0xffff))

    def fail_if_zero(destination):
        w(0x4a80, 0x6700, destination)      # tst.l d0 / beq.w

    # d7 = status, d6 = RDArgs, d5 = WBArg lock, d4 = seglist,
    # d3 = reply port, d2 = child's home lock. a4 = private storage,
    # a5 = DOSBase. Library calls can clobber d0/d1/a0/a1/CCR.
    w(0x48e7, 0x3f3e, 0x7e14)             # movem.l d2-d7/a2-a6,-(sp) / RETURN_FAIL
    w(0x2c78, 4, 0x43fa, 'dos', 0x7024)   # ExecBase / dos.library / v36
    w(0x4eae, -552)                       # OpenLibrary
    fail_if_zero('return')
    w(0x2a40, 0x2c4d, 0x49fa, 'work')     # a5 = a6 = DOSBase / lea work(pc),a4
    w(0x41fa, 'template', 0x2208)         # d1 = "PROGRAM/A"
    w(0x41ec, 48, 0x2408, 0x7600)         # d2 = &argument / d3 = NULL
    w(0x4eae, -798)                       # ReadArgs
    fail_if_zero('close')
    w(0x2c00, 0x222c, 48, 0x4eae, -870)   # d6 = RDArgs / FilePart(argument)
    fail_if_zero('free_args')
    w(0x2940, 44, 0x2940, 80)             # wa_Name, NP_Name = basename
    w(0x41fa, 'empty', 0x2208, 0x74fe)    # Lock("",ACCESS_READ)
    w(0x4eae, -84)
    fail_if_zero('free_args')
    w(0x2a00, 0x2940, 40)                 # d5 = wa_Lock = lock on caller's current dir
    w(0x222c, 48, 0x4eae, -150)           # LoadSeg(argument)
    fail_if_zero('unlock')
    w(0x2800, 0x2940, 24, 0x2940, 56)     # d4 = sm_Segment = NP_Seglist
    w(0x2c78, 4, 0x4eae, -666)            # exec/CreateMsgPort
    w(0x2c4d)                             # movea.l a5,a6 (doesn't set flags)
    fail_if_zero('unload')
    w(0x2600, 0x2940, 14)                 # d3 = mn_ReplyPort
    w(0x41ec, 40, 0x2948, 36)             # sm_ArgList = &WBArg
    w(0x2205, 0x4eae, -96)                # DupLock(wa_Lock) for PROGDIR:
    fail_if_zero('delete_port')
    w(0x2400, 0x2940, 88)                 # d2 = NP_HomeDir
    w(0x41ec, 52, 0x2208, 0x4eae, -498)   # dos/CreateNewProc(tags)
    fail_if_zero('release_home')

    # On success DOS owns the duplicate lock and unloads the seglist when
    # the process exits, even if the client replies before returning.
    w(0x2040, 0x41e8, 92, 0x2948, 20)     # sm_Process = &child->pr_MsgPort
    w(0x224c, 0x2c78, 4, 0x4eae, -366)    # exec/PutMsg(a0, a4)
    label('wait')
    w(0x2043, 0x4eae, -384)               # WaitPort(reply)
    w(0x2043, 0x4eae, -372)               # GetMsg(reply)
    w(0x220c, 0xb081, 0x6600, 'wait')     # cmp.l d1,d0 / bne wait
    w(0x7e00, 0x6000, 'delete_port')      # RETURN_OK

    label('release_home')
    w(0x2202, 0x4eae, -90)                # failed creation: release duplicate lock
    label('delete_port')
    w(0x2c78, 4, 0x2043, 0x4eae, -672)    # exec/DeleteMsgPort(reply)
    w(0x2c4d, 0x4a87, 0x6700, 'unlock')    # success: child owns the seglist
    label('unload')
    w(0x2204, 0x4eae, -156)               # dos/UnLoadSeg
    label('unlock')
    w(0x2205, 0x4eae, -90)                # UnLock(wa_Lock)
    label('free_args')
    w(0x2206, 0x4eae, -858)               # FreeArgs
    label('close')
    w(0x224d, 0x2c78, 4, 0x4eae, -414)    # exec/CloseLibrary
    label('return')
    w(0x2007, 0x4cdf, 0x7cfc, 0x4e75)     # d0 = status / restore registers / rts

    label('dos')
    code.extend(b'dos.library\0')
    label('template')
    code.extend(b'PROGRAM/A\0')
    label('empty')
    code.extend(b'\0')
    code.extend(bytes(-len(code) % 4))
    label('work')
    # WBStartup, WBArg, one ReadArgs result. All pointer fields start at 0.
    data = bytearray(52)
    data[8] = 5                           # NT_MESSAGE
    struct.pack_into('>H', data, 18, 40)  # mn_Length = sizeof(struct WBStartup)
    struct.pack_into('>I', data, 28, 1)   # sm_NumArgs = 1 (the tool itself)
    code.extend(data)
    np = 0x80000000 + 1000
    code.extend(longs(np + 1, 0,          # NP_Seglist
                      np + 2, 1,          # NP_FreeSeglist (explicit TRUE)
                      np + 11, 65536,     # NP_StackSize
                      np + 12, 0,         # NP_Name
                      np + 16, 0,         # NP_HomeDir
                      0, 0))              # TAG_DONE
    for pos, target in fixups:
        struct.pack_into('>h', code, pos, labels[target] - pos)
    assert len(code) % 4 == 0
    size = len(code) // 4
    return longs(1011, 0, 1, 0, 0, size, 1001, size) + code + longs(1010)


if __name__ == '__main__':
    output = Path(__file__).resolve().parents[1] / 'work' / 'guest' / 'WSAStart'
    output.parent.mkdir(exist_ok=True, parents=True)
    output.write_bytes(build())
    print(f'{output} ({output.stat().st_size} bytes)')
