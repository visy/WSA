<#
Build the WinUAE x64 backend from a pinned source revision. Requires the
VS 2022 Desktop C++ tools (v143), Windows SDK, NASM, and Python 3. Use
-SourceZip and -LibZip for a completely offline build. -Stock omits the
WSA integration. All intermediate files stay in the local build tree.
#>
[CmdletBinding()]
param(
    [string] $SourceZip,
    [string] $LibZip,
    [string] $BuildRoot = (Join-Path $PSScriptRoot '..\work\engine'),
    [string] $OutputDirectory,
    [string] $IntegrationRoot = (Join-Path $PSScriptRoot '..'),
    [switch] $Stock,
    [ValidateRange(1,64)][int] $Jobs = [Math]::Min(12, [Environment]::ProcessorCount)
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$revision = '3e182d8e61ab611825b4462c24dcedbdd86d9c14'
$root = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($BuildRoot)
$stage = Join-Path $root 'stage'
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'bin' }
$OutputDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputDirectory)
[void][IO.Directory]::CreateDirectory($stage)
$utf8 = [Text.UTF8Encoding]::new($true)
$vswhere = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Microsoft Visual Studio\Installer\vswhere.exe'
$vs = & $vswhere -latest -products '*' -version '[17.0,18.0)' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (!$vs) { throw 'Install Visual Studio 2022 Build Tools with Desktop development with C++.' }
$msbuild = Join-Path $vs 'MSBuild\Current\Bin\amd64\MSBuild.exe'
$kits = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10'
$sdk = Get-ChildItem (Join-Path $kits 'Include') -Directory | Where-Object {
    $_.Name -match '^10\.0\.\d+\.0$' -and
    (Test-Path -LiteralPath (Join-Path $kits "bin\$($_.Name)\x64\fxc.exe")) -and
    (Test-Path -LiteralPath (Join-Path $kits "Lib\$($_.Name)\um\x64\kernel32.lib"))
} | Sort-Object { [Version] $_.Name } -Descending | Select-Object -First 1 -ExpandProperty Name
if (!$sdk) { throw 'A Windows SDK with the x64 libraries and HLSL compiler is required.' }
$null = Get-Command nasm.exe -CommandType Application
$python = (Get-Command python.exe -CommandType Application | Select-Object -First 1).Source

function Get-EngineInput([string] $Path, [string] $Name, [string] $Url) {
    if ($Path) { return (Resolve-Path -LiteralPath $Path).Path }
    $cached = Join-Path $root $Name
    if (!(Test-Path -LiteralPath $cached)) {
        Write-Host "Downloading $Name from $Url"
        Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile "$cached.part"
        Move-Item -LiteralPath "$cached.part" -Destination $cached
    }
    return $cached
}
function Write-EngineText([string] $Path, [string] $Text) {
    if (![IO.File]::Exists($Path) -or [IO.File]::ReadAllText($Path) -cne $Text) {
        [IO.File]::WriteAllText($Path, $Text, $utf8)
    }
}

$source = Get-EngineInput $SourceZip "WinUAE-$revision.zip" "https://github.com/tonioni/WinUAE/archive/$revision.zip"
$deps = Get-EngineInput $LibZip 'winuaeinclibs.zip' 'https://download.abime.net/winuae/files/b/winuaeinclibs.zip'
if ((Get-FileHash -LiteralPath $deps -Algorithm SHA256).Hash -ne '81EAC66CF9AA4A86BF5147BA7F127C8F63D78C828BE5DC77B185EF29CCFB3052') {
    throw 'The WinUAE include/library package differs from the tested archive. Supply the matching archive with -LibZip.'
}

# GitHub branch and commit archives have different top-level directory names.
# Validate the unwrapped file names and contents, then extract only changed
# files. Preserve timestamps on unchanged files for MSBuild dependency tracking.
@'
from pathlib import Path
from hashlib import sha256
import sys, zipfile

src, libs, stage = map(Path, sys.argv[1:])
def put(dest, data):
    if not dest.is_file() or dest.read_bytes() != data:
        dest.parent.mkdir(parents=True, exist_ok=True)
        dest.write_bytes(data)

with zipfile.ZipFile(src) as z:
    names = [(f, f.filename.split('/', 1)[1]) for f in z.infolist() if not f.is_dir()]
    digest = sha256()
    for f, name in names:
        digest.update((name + '\0' + sha256(z.read(f)).hexdigest() + '\n').encode())
    if digest.hexdigest() != '083716b8f6e1ec07cb5ad33ea6ecddc7dcab5aac50f904ea2df533de197c87e3':
        raise SystemExit('WinUAE source does not match the pinned commit. Check -SourceZip.')
    for f, name in names:
        put(stage/'src'/name, z.read(f))
with zipfile.ZipFile(libs) as z:
    for f in z.infolist():
        if not f.is_dir():
            put(stage/'deps'/f.filename, z.read(f))
'@ | & $python -B - $source $deps $stage
if ($LASTEXITCODE) { throw 'WinUAE archive validation or extraction failed.' }

$src = Join-Path $stage 'src'
if (!$Stock) {
    $patch = Join-Path $IntegrationRoot 'graphics\patch.py'
    & $python -B $patch $src
    if ($LASTEXITCODE) { throw 'The graphics patch failed.' }

    # WinUAE sets the process AppUserModelID before loading the emulator
    # profile. Take the program-specific ID from the launcher at that point.
    # Keep upstream behaviour for ordinary WinUAE launches.
    $hostPath = Join-Path $src 'od-win32\win32.cpp'
    $hostCode = [IO.File]::ReadAllText($hostPath)
    $captionAnchor = '_tcscat (txt, _T("WinUAE"));'
    $identityAnchor = 'pSetCurrentProcessExplicitAppUserModelID (WINUAEAPPNAME);'
    if (!$hostCode.Contains($captionAnchor) -or !$hostCode.Contains($identityAnchor)) {
        throw 'WinUAE title or process identity code has changed.'
    }
    $caption = @'
if (wsa_portable()) {
        SetWindowText(hwnd, currprefs.config_window_title[0] ? currprefs.config_window_title : _T("Amiga"));
        return;
    }
    _tcscat (txt, _T("WinUAE"));
'@
    $identity = @'
{
        TCHAR wsaCompose[2], wsaId[129];
        DWORD length = GetEnvironmentVariable(_T("WSA_APP_ID"), wsaId, 129);
        bool useId = GetEnvironmentVariable(_T("WSA_COMPOSE"), wsaCompose, 2) == 1 &&
                     wsaCompose[0] == _T('1') && length && length <= 128;
        pSetCurrentProcessExplicitAppUserModelID(useId ? wsaId : WINUAEAPPNAME);
    }
'@
    $hostCode = $hostCode.Replace($captionAnchor, $caption).Replace($identityAnchor, $identity)
    # Create the render and top-level windows with their session caption.
    # setmaintitle runs later, after the HWND may already have been shown.
    $gfxPath = Join-Path $src 'od-win32\win32gfx.cpp'
    $gfxCode = [IO.File]::ReadAllText($gfxPath)
    $initial = @'
static bool firstwindow = true;
    extern bool wsa_portable();
    const TCHAR *wsaInitialTitle = wsa_portable()
        ? (currprefs.config_window_title[0] ? currprefs.config_window_title : _T("Amiga"))
        : _T("WinUAE");
'@
    $gfxCode = $gfxCode.Replace('static bool firstwindow = true;', $initial)
    foreach ($class in @('PCsuxRox','AmigaPowah')) {
        $gfxCode = $gfxCode.Replace(('_T("{0}"), _T("WinUAE"),' -f $class),
                                    ('_T("{0}"), wsaInitialTitle,' -f $class))
    }
    [IO.File]::WriteAllText($gfxPath, $gfxCode, [Text.UTF8Encoding]::new($false))
    # Upstream public beta builds open HKCU for their warning token even
    # with an explicit INI. A WSA session must keep using its own INI when
    # registry access is unavailable and never fall back to winuae.ini.
    $portable = @'
static TCHAR *inipath = NULL;
bool wsa_portable()
{
    TCHAR value[2];
    return GetEnvironmentVariable(_T("WSA_APP_ID"), nullptr, 0) > 1 ||
        (GetEnvironmentVariable(_T("WSA_COMPOSE"), value, 2) == 1 && value[0] == _T('1'));
}
'@
    $init = @'
if (wsa_portable() && !inipath) {
        TCHAR sessionName[64];
        _stprintf(sessionName, _T("wsa-%lu.ini"), GetCurrentProcessId());
        inipath = my_strdup(sessionName);
    }
    if (wsa_portable()) {
        // Validate before passing the name to WinUAE's fixed-size buffers.
        // Refuse to fall back to a shared directory if the session vanished.
        TCHAR *leaf = nullptr;
        DWORD length = GetFullPathName(inipath, MAX_DPATH, start_path_data, &leaf);
        if (!leaf || length < 5 || length >= MAX_DPATH - 96 ||
            _tcsicmp(start_path_data + length - 4, _T(".ini")))
            ExitProcess(ERROR_BAD_PATHNAME);
        xfree(inipath);
        inipath = my_strdup(start_path_data);
        *leaf = 0;
        if (!SetCurrentDirectory(start_path_data)) ExitProcess(ERROR_PATH_NOT_FOUND);
    }
    reginitializeinit (&inipath);
'@
    $paths = @'
if (wsa_portable()) {
        // Each WSA instance has its own data root. Keep the executable's
        // directory for plugins, just as when using -datapath manually.
        start_data = -1;
        relativepaths = 0;
        path_type = PATH_TYPE_WINUAE;
        _tcscpy(start_path_data, inipath);
        _tcsrchr(start_path_data, '\\')[1] = 0;
        if (!start_path_plugins[0]) {
            _tcscpy(start_path_plugins, start_path_exe);
            _tcscat(start_path_plugins, WIN32_PLUGINDIR);
        }
        fixtrailing(start_path_plugins);
        return;
    }
    if (path_type == PATH_TYPE_DEFAULT && inipath) {
'@
    $hostCode = $hostCode.Replace('static TCHAR *inipath = NULL;', $portable)
    $hostCode = $hostCode.Replace('reginitializeinit (&inipath);', $init)
    $hostCode = $hostCode.Replace('if (path_type == PATH_TYPE_DEFAULT && inipath) {', $paths)
    # Keep one diagnostic stream even if a session dies before real_main.
    # -nobootlog alone still creates no log at all.
    $hostCode = $hostCode.Replace('bool ok = logging_open(first ? 0 : 1, 0);',
        'bool combined = wsa_portable() && winuaelog_temporary_enable && !createbootlog;
    bool ok = logging_open((first || combined) ? 0 : 1, combined && first);')
    $writerPath = Join-Path $src 'od-win32\writelog.cpp'
    $writer = [IO.File]::ReadAllText($writerPath)
    $writer = $writer.Replace('if (!f && bootlog) {', 'extern bool wsa_portable();
            if (!f && bootlog && !wsa_portable()) {')
    [IO.File]::WriteAllText($writerPath, $writer, [Text.UTF8Encoding]::new($false))
    $hostCode = $hostCode.Replace('if (getregmode () == NULL || WINUAEPUBLICBETA > 0) {',
        'if (!wsa_portable() && (getregmode () == NULL || WINUAEPUBLICBETA > 0)) {')
    $hostCode = $hostCode.Replace('if (betamessage ()) {','if (wsa_portable() || betamessage ()) {')
    # WSA passes a specific ROM (or the embedded AROS ROM). A new INI has
    # no DetectedROMs key, which otherwise starts an interactive folder scan.
    $hostCode = $hostCode.Replace('if (!exists || forceroms) {',
        'if (!wsa_portable() && (!exists || forceroms)) {')
    $hostCode = $hostCode.Replace('if (!_tcsicmp (path, _T("floppysounds"))) {',
        'if (path && !_tcsicmp (path, _T("floppysounds"))) {')
    $registryPath = Join-Path $src 'od-win32\registry.cpp'
    $registry = [IO.File]::ReadAllText($registryPath)
    $registry = $registry.Replace('if (inidata->modified)', 'if (inidata && inidata->modified)')
    $registry = $registry.Replace('inidata = ini_load(inipath, true);',
        'inidata = ini_load(inipath, true); if (!inidata) inidata = ini_new();')
    [IO.File]::WriteAllText($registryPath, $registry, [Text.UTF8Encoding]::new($false))
    [IO.File]::WriteAllText($hostPath, $hostCode, [Text.UTF8Encoding]::new($false))
    & $python -B (Join-Path $IntegrationRoot 'native\patch.py') $src
    if ($LASTEXITCODE) { throw 'The Intuition bridge patch failed.' }
    & $python -B (Join-Path $IntegrationRoot 'native\frame_patch.py') $src
    if ($LASTEXITCODE) { throw 'The frame patch failed.' }
    & $python -B (Join-Path $IntegrationRoot 'native\cursor_patch.py') $src
    if ($LASTEXITCODE) { throw 'The pointer patch failed.' }
    & $python -B (Join-Path $IntegrationRoot 'native\boot_patch.py') $src
    if ($LASTEXITCODE) { throw 'The startup checkpoint patch failed.' }
}

# The standalone VS Build Tools do not include ATL by default. The two
# consumers need only ownership and COM out-parameter semantics.
$adapter = @'
#pragma once
// WinUAE uses only this small subset of CComPtr in the DXGI and DirectShow
// modules. Each instance owns one reference returned by an out parameter.
template<class T> class CComPtr {
    T* value = nullptr;
public:
    CComPtr() = default;
    CComPtr(const CComPtr&) = delete;
    CComPtr& operator=(const CComPtr&) = delete;
    ~CComPtr() { Release(); }
    void Release() {
        T* old = value;
        value = nullptr;
        if (old) old->Release();
    }
    T** operator&() { Release(); return &value; }
    T* operator->() const { return value; }
    operator T*() const { return value; }
    HRESULT CoCreateInstance(REFCLSID clsid) {
        Release();
        return ::CoCreateInstance(clsid, nullptr, CLSCTX_ALL, __uuidof(T),
                                  reinterpret_cast<void**>(&value));
    }
};
'@
Write-EngineText (Join-Path $stage 'deps\include\atlcomcli.h') $adapter

# Generate a private project instead of requiring C:\dev or D:\Amiga.
# The FullRelease project already includes the CPU tables and AROS firmware.
# Turn off PDB generation and LTCG for fast incremental builds without the
# shared PDB service. v143 takes minutes optimizing the unrelated ET4000
# emulation, so disable optimization for that translation unit alone.
$projectDir = Join-Path $src 'od-win32\winuae_msvc15'
$xml = [IO.File]::ReadAllText((Join-Path $projectDir 'winuae_msvc.vcxproj'))
$escaped = [Security.SecurityElement]::Escape($stage).Replace('$','$$')
$xml = $xml -ireplace 'c:\\dev\\', "$escaped\deps\" -ireplace 'd:\\amiga\\', "$escaped\bin\"
$xml = $xml.Replace('<WholeProgramOptimization>true', '<WholeProgramOptimization>false')
$xml = $xml.Replace('<LinkTimeCodeGeneration>UseLinkTimeCodeGeneration', '<LinkTimeCodeGeneration>Default')
$xml = $xml.Replace('<GenerateDebugInformation>true','<GenerateDebugInformation>false')
$xml = $xml.Replace('<Link>', '<Link><GenerateMapFile>true</GenerateMapFile><MapFileName>$(OutDir)winuae64.map</MapFileName>')
$xml = $xml.Replace('<Optimization>MaxSpeed','<DebugInformationFormat>None</DebugInformationFormat><Optimization>MaxSpeed')
$xml = $xml.Replace('vid_et4000w32.cpp">','vid_et4000w32.cpp"><Optimization>Disabled</Optimization>')
$xml = $xml.Replace('nasm -f win64 %(FullPath) -o $(IntDir)%(filename).obj','nasm -f win64 "%(FullPath)" -o "$(IntDir)%(filename).obj"')
$project = Join-Path $projectDir 'asw.vcxproj'
Write-EngineText $project $xml

$arguments = @(
    $project, '/m:4', '/nologo', '/nr:false', '/v:minimal', '/clp:ErrorsOnly;Summary',
    '/p:Platform=x64', '/p:Configuration=FullRelease', '/p:PlatformToolset=v143',
    '/p:PreferredToolArchitecture=x64', '/p:BuildProjectReferences=false',
    '/p:MultiProcessorCompilation=true', "/p:CL_MPCount=$Jobs", '/p:RunCodeAnalysis=false',
    "/p:TargetPlatformSdkRootOverride=$kits", '/p:TargetPlatformDisplayName=Windows',
    "/p:_LatestWindowsTargetPlatformVersion=$sdk", "/p:WindowsTargetPlatformVersion=$sdk"
)
Write-Host "Compiling WinUAE x64 with SDK $sdk ($Jobs workers)."
& $msbuild @arguments
if ($LASTEXITCODE) { throw "WinUAE compilation failed (MSBuild exit $LASTEXITCODE)." }
$binary = Join-Path $stage 'bin\winuae64.exe'
[void][IO.Directory]::CreateDirectory($OutputDirectory)
$destination = Join-Path $OutputDirectory 'winuae64.exe'
if ($binary -ne $destination) { Copy-Item -LiteralPath $binary -Destination $destination -Force }
Write-Host "Built $destination"
