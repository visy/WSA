"""Package a tested build, its committed Git history and upstream inputs.
Usage: python tools/package.py WinUAE-master.zip winuaeinclibs.zip path/to/WSA-windows-x64.zip
"""
from hashlib import sha256
from pathlib import Path
import subprocess
import sys
import zipfile

repo = Path(__file__).resolve().parents[1]
dist = repo/'dist'
files = ['AmigaSubsystem.exe', 'AmigaShell.dll', 'README.md', 'COPYING',
         'engine/winuae64.exe', 'examples/FirstLight.adf', 'examples/WindowTest',
         'firmware/WSA.rom', 'firmware/WSA.ext.rom', 'firmware/WSABootstrap',
         'firmware/WSAProbe', 'firmware/README.md', 'firmware/LEGAL', 'firmware/LICENSE',
         'docs/test-media.md', 'docs/verification.md',
         'licenses/Microsoft.NETCore.App-LICENSE.TXT',
         'licenses/Microsoft.NETCore.App-THIRD-PARTY-NOTICES.TXT',
         'licenses/Microsoft.WindowsDesktop.App-LICENSE']

def digest(path):
    with path.open('rb') as f:
        h = sha256()
        for block in iter(lambda: f.read(1024*1024), b''):
            h.update(block)
        return h.hexdigest()

def git(*args):
    return subprocess.check_output(['git', *args], cwd=repo, text=True).strip()

def package(source, libs, output):
    if git('status','--porcelain'):
        raise SystemExit('Commit and test all source changes before creating a release.')
    if digest(libs) != '81eac66cf9aa4a86bf5147ba7f127c8f63d78c828be5dc77b185ef29ccfb3052':
        raise ValueError('Expected the pinned upstream libraries.')
    with zipfile.ZipFile(source) as z:
        h = sha256()
        for f in z.infolist():
            if f.is_dir():
                continue
            name = f.filename.split('/',1)[1]
            h.update((name+'\0'+sha256(z.read(f)).hexdigest()+'\n').encode())
        if h.hexdigest() != '083716b8f6e1ec07cb5ad33ea6ecddc7dcab5aac50f904ea2df533de197c87e3':
            raise ValueError('Expected pinned upstream source tree.')
    bundle = repo/'work'/'WSA.bundle'
    git('bundle','create',str(bundle),'main','HEAD')
    git('bundle','verify',str(bundle))
    output.parent.mkdir(parents=True, exist_ok=True)
    inputs = {n:dist/n for n in files}
    inputs.update({'source/WSA.bundle':bundle,'source/WinUAE.zip':source,
                   'source/winuaeinclibs.zip':libs})
    checksums = ''.join(digest(p)+'  '+n+'\n' for n,p in inputs.items())
    # Explicit allowlist prevents incidental logs, config, media or private ROMs
    # inside dist/ from entering the distribution.
    with zipfile.ZipFile(output,'x',zipfile.ZIP_DEFLATED,compresslevel=6) as z:
        for name,path in inputs.items():
            z.write(path,name)
        z.writestr('SHA256SUMS.txt',checksums)
        z.writestr('source/REVISION.txt',git('rev-parse','HEAD')+'\n')
    with zipfile.ZipFile(output) as z:
        if z.testzip() is not None:
            raise ValueError('ZIP integrity failure.')
        for name,path in inputs.items():
            if sha256(z.read(name)).hexdigest()!=digest(path):
                raise ValueError('Packaged bytes differ for '+name)
    print(output,output.stat().st_size,digest(output))

if __name__ == '__main__':
    package(*(Path(p).resolve() for p in sys.argv[1:]))
