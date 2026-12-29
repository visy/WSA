// x64 Explorer IContextMenu handler. Registry opt-in is handled by the host.
#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <strsafe.h>
#include <new>
#include <cstdint>

namespace {
constexpr CLSID clsid = {0x61C580F8,0x88B3,0x4EA7,{0xA4,0x98,0x61,0x46,0x1D,0xCE,0x9D,0xF8}};
constexpr size_t pathChars = 4096;
HMODULE self;
LONG objects, probes;

enum Kind : DWORD { Unknown, Program, Floppy, BootableFloppy, HardDisk, MountedDrive, Archive, Slave, Flux,
                    UnverifiedDisk };
struct Prefix {
    BYTE bytes[4096];
    DWORD read;
    LONGLONG length;

    uint32_t word(size_t i) const {
        const BYTE* p = bytes + 4*i;
        return (uint32_t(p[0])<<24) | (uint32_t(p[1])<<16) | (uint32_t(p[2])<<8) | p[3];
    }

    // Recognize a load file, not just the magic bytes. Bound every read by the
    // prefix, including resident-library strings and extended memory flags.
    bool executable(bool slave = false) const {
        const size_t words = read / 4;
        if (words < 9 || word(0) != 0x3f3) return false;
        size_t pos = 1;
        for (;;) {
            if (pos == words) return false;
            uint32_t longs = word(pos++);
            if (!longs) break;
            if (longs > words - pos) return false;
            pos += longs;
        }
        if (words-pos < 3) return false;
        const uint32_t slots = word(pos++), first = word(pos++), last = word(pos++);
        if (!slots || slots > 65536 || last < first || last >= slots) return false;
        uint32_t firstSize = 0;
        for (uint32_t i = first; i <= last; ++i) {
            if (pos >= words) return false;
            const uint32_t flags = word(pos++);
            if (i == first) firstSize = flags & 0x3fffffff;
            if (flags >> 30 == 3) ++pos;
        }
        if (pos+2 > words || (word(pos) & 0x3fffffff) != 0x3e9) return false;
        const uint32_t code = word(pos+1);
        if (!code || code > firstSize || (pos+2+uint64_t(code))*4 > uint64_t(length)) return false;
        return !slave || (code >= 4 && pos+6 <= words &&
            !memcmp(bytes + 4*(pos+3), "WHDLOADS", 8));
    }

    // Validate one LHA header on the menu path. The out-of-process reader
    // handles limits, paths, decompression and CRCs only when invoked.
    bool archive() const {
        if (read < 24 || bytes[0] < 22 || unsigned(bytes[0])+2 > read || bytes[20] > 1)
            return false;
        if (memcmp(bytes+2, "-lh0-", 5) && memcmp(bytes+2, "-lh5-", 5) &&
            memcmp(bytes+2, "-lh6-", 5) && memcmp(bytes+2, "-lh7-", 5) &&
            memcmp(bytes+2, "-lhd-", 5)) return false;
        unsigned sum = 0;
        for (unsigned i = 2; i < unsigned(bytes[0])+2; ++i) sum += bytes[i];
        return (sum & 255) == bytes[1];
    }

    bool bootable() const {
        if (read < 1024) return false;
        if (memcmp(bytes, "DOS", 3)) {
            // Trackloaders can use a non-DOS format. Don't flag blank disks.
            for (size_t i = 1; i < 1024; ++i)
                if (bytes[i] != bytes[0]) return true;
            return false;
        }
        uint32_t sum = 0;
        for (size_t i = 0; i != 256; ++i) {
            const uint32_t old = sum;
            sum += word(i);
            if (sum < old) ++sum;
        }
        return sum == 0xffffffff;
    }

    bool amigaVolume() const {
        if (read >= 4 && !memcmp(bytes, "DOS", 3) && bytes[3] <= 7) return true;
        // RigidDiskBlock may follow unused sectors. Keep the menu probe
        // bounded; a later RDB can still be opened explicitly.
        for (DWORD i = 0; i + 4 <= read; i += 512)
            if (!memcmp(bytes+i, "RDSK", 4)) return true;
        return false;
    }
};

constexpr DWORD skipFlags = FILE_ATTRIBUTE_REPARSE_POINT | FILE_ATTRIBUTE_OFFLINE |
    FILE_ATTRIBUTE_RECALL_ON_OPEN | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS;

bool readPrefix(const wchar_t* path, Prefix& p) {
    if (GetFileAttributesW(path) & (skipFlags | FILE_ATTRIBUTE_DIRECTORY)) return false;
    HANDLE f = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT | FILE_FLAG_OPEN_NO_RECALL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return false;
    LARGE_INTEGER size{};
    bool ok = GetFileType(f) == FILE_TYPE_DISK && GetFileSizeEx(f, &size) &&
              ReadFile(f, p.bytes, sizeof p.bytes, &p.read, nullptr);
    CloseHandle(f);
    p.length = size.QuadPart;
    return ok;
}

bool drivePath(const wchar_t* s) {
    return ((s[0] >= L'A' && s[0] <= L'Z') || (s[0] >= L'a' && s[0] <= L'z')) &&
           s[1] == L':' && s[2] == L'\\';
}

Kind detect(wchar_t* path) {
    wchar_t drive[] = {path[0], L':', 0}, target[pathChars];
    if (!path[3]) {
        if (!QueryDosDeviceW(drive, target, _countof(target))) return Unknown;
        const bool subst = !_wcsnicmp(target, L"\\??\\", 4) && drivePath(target+4);
        return subst && StrStrIW(target, L"\\AmigaSubsystem\\Mounts\\") ? MountedDrive : Unknown;
    }

    // Avoid network drives, cloud placeholders and indirect paths.
    const wchar_t root[] = {path[0], L':', L'\\', 0};
    const UINT type = GetDriveTypeW(root);
    if (type != DRIVE_FIXED && type != DRIVE_REMOVABLE) return Unknown;
    for (wchar_t* s = path+3; (s = wcschr(s, L'\\')); ++s) {
        *s = 0;
        DWORD attr = GetFileAttributesW(path);
        *s = L'\\';
        if (attr & skipFlags) return Unknown;
    }
    Prefix header;
    if (!readPrefix(path, header)) return Unknown;
    wchar_t* dot = wcsrchr(path, L'.');
    if (dot && !_wcsicmp(dot, L".slave")) return header.executable(true) ? Slave : Unknown;
    if (header.executable()) return Program;
    if (!dot) return Unknown;
    if (!_wcsicmp(dot, L".lha")) return header.archive() ? Archive : Unknown;
    if (!_wcsicmp(dot, L".info") && header.read >= 2 &&
        header.bytes[0] == 0xe3 && header.bytes[1] == 0x10) {
        *dot = 0; // Probe has a private copy. Pass the original icon to the host.
        if (readPrefix(path, header) && header.executable()) {
            wchar_t* ext = wcsrchr(path, L'.');
            if (ext && !_wcsicmp(ext, L".slave")) return header.executable(true) ? Slave : Unknown;
            return Program;
        }
        if (SUCCEEDED(StringCchCatW(path, pathChars, L".slave")) &&
            readPrefix(path, header) && header.executable(true)) return Slave;
        return Unknown;
    }
    if (header.length < 1024) return Unknown;
    if (!_wcsicmp(dot, L".scp") && !memcmp(header.bytes, "SCP", 3)) return Flux;
    if (!_wcsicmp(dot, L".adf")) {
        // Avoid making a small unrelated file the default boot target.
        if (!header.amigaVolume() && header.length != 901120 && header.length != 1802240 &&
            memcmp(header.bytes, "UAE--ADF", 8) && memcmp(header.bytes, "UAE-1ADF", 8))
            return UnverifiedDisk;
        return header.bootable() ? BootableFloppy : Floppy;
    }
    if (!_wcsicmp(dot, L".hdf") || !_wcsicmp(dot, L".rdb")) {
        // HDF scientific data and Redis snapshots share these extensions.
        if (!memcmp(header.bytes, "\x89HDF\r\n\x1a\n", 8) ||
            !memcmp(header.bytes, "\x0e\x03\x13\x01", 4) || !memcmp(header.bytes, "REDIS", 5))
            return Unknown;
        return header.amigaVolume() ? HardDisk : UnverifiedDisk;
    }
    return Unknown;
}

// Keep slow storage/filter drivers off the Explorer UI thread. A timed-out
// worker owns its own path and DLL reference until its I/O actually finishes.
struct Probe { HMODULE module; wchar_t path[pathChars]; };
DWORD WINAPI probeThread(void* data) {
    auto* p = static_cast<Probe*>(data);
    HMODULE module = p->module;
    Kind kind = detect(p->path);
    delete p;
    InterlockedDecrement(&probes);
    FreeLibraryAndExitThread(module, kind);
}

Kind classify(const wchar_t* path) {
    if (!drivePath(path) || wcspbrk(path+3, L"\":/\r\n")) return Unknown;
    if (InterlockedIncrement(&probes) > 4) {
        InterlockedDecrement(&probes);
        return Unknown;
    }
    auto* p = new(std::nothrow) Probe;
    if (p && GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
                                reinterpret_cast<LPCWSTR>(&self), &p->module)) {
        StringCchCopyW(p->path, pathChars, path);
        HANDLE worker = CreateThread(nullptr, 0, probeThread, p, 0, nullptr);
        if (worker) {
            DWORD result = Unknown;
            if (WaitForSingleObject(worker, 100) == WAIT_OBJECT_0) GetExitCodeThread(worker, &result);
            CloseHandle(worker);
            return static_cast<Kind>(result);
        }
        FreeLibrary(p->module);
    }
    delete p;
    InterlockedDecrement(&probes);
    return Unknown;
}

struct Verb { LPCWSTR text, arg, name; };
constexpr Verb run   {L"Run on Amiga",     L"open",  L"AmigaSubsystem.open"};
constexpr Verb runArchive {L"Open Amiga archive", L"open", L"AmigaSubsystem.open"};
constexpr Verb runFlux {L"Open Amiga floppy", L"open", L"AmigaSubsystem.open"};
constexpr Verb browse {L"Browse extracted Amiga files", L"browse", L"AmigaSubsystem.browse"};
constexpr Verb runSlave {L"Run with WHDLoad", L"open", L"AmigaSubsystem.open"};
constexpr Verb runOcs {L"Run on Amiga 500 (OCS)", L"ocs", L"AmigaSubsystem.ocs"};
constexpr Verb mount {L"Mount Amiga disk", L"mount", L"AmigaSubsystem.mount"};
constexpr Verb boot  {L"Autoboot on Amiga", L"boot", L"AmigaSubsystem.boot"};
constexpr Verb eject {L"Eject Amiga disk", L"eject", L"AmigaSubsystem.eject"};
constexpr Verb runAga {L"Run on Amiga 1200 (AGA)", L"aga", L"AmigaSubsystem.aga"};
constexpr Verb runFast {L"Run on accelerated Amiga (AGA, 68060)", L"fast", L"AmigaSubsystem.fast"};
constexpr Verb bootAga {L"Autoboot on Amiga 1200 (AGA)", L"boot-aga", L"AmigaSubsystem.boot-aga"};
constexpr Verb bootFast {L"Autoboot on accelerated Amiga (AGA, 68060)", L"boot-fast", L"AmigaSubsystem.boot-fast"};

HRESULT launch(const Verb& verb, const wchar_t* path) {
    wchar_t exe[pathChars], command[2*pathChars+32];
    DWORD n = GetModuleFileNameW(self, exe, pathChars);
    if (!n || n >= pathChars) return E_FAIL;
    wchar_t* slash = wcsrchr(exe, L'\\');
    if (!slash) return E_FAIL;
    HRESULT hr = StringCchCopyW(slash+1, pathChars-(slash+1-exe), L"AmigaSubsystem.exe");
    if (FAILED(hr)) return hr;
    // Bare X:\ contains no spaces. Quoting it would escape the closing quote.
    hr = StringCchPrintfW(command, _countof(command),
        path[3] ? L"\"%ls\" %ls \"%ls\"" : L"\"%ls\" %ls %ls", exe, verb.arg, path);
    if (FAILED(hr)) return hr;
    STARTUPINFOW si{};
    si.cb = sizeof si;
    PROCESS_INFORMATION process{};
    if (!CreateProcessW(exe, command, nullptr, nullptr, FALSE, 0, nullptr, nullptr, &si, &process))
        return HRESULT_FROM_WIN32(GetLastError());
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return S_OK;
}

class Handler final : public IShellExtInit, public IContextMenu {
    LONG refs = 1;
    wchar_t path[pathChars]{};
    Kind kind = Unknown;
    const Verb* commands[5]{};
    UINT count = 0;
public:
    Handler() { InterlockedIncrement(&objects); }
    ~Handler() { InterlockedDecrement(&objects); }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID id, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (id == IID_IUnknown || id == IID_IShellExtInit) *out = static_cast<IShellExtInit*>(this);
        else if (id == IID_IContextMenu) *out = static_cast<IContextMenu*>(this);
        else return E_NOINTERFACE;
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
    ULONG STDMETHODCALLTYPE Release() override {
        LONG n = InterlockedDecrement(&refs);
        if (!n) delete this;
        return n;
    }
    HRESULT STDMETHODCALLTYPE Initialize(PCIDLIST_ABSOLUTE, IDataObject* data, HKEY) override {
        kind = Unknown;
        count = 0;
        path[0] = 0;
        if (!data) return E_INVALIDARG;
        FORMATETC fmt{CF_HDROP, nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL};
        STGMEDIUM medium{};
        if (FAILED(data->GetData(&fmt, &medium))) {
            // Some Explorer selections expose only Shell item IDs. Resolve
            // exactly one filesystem path and run the same bounded probe.
            IShellItemArray* items = nullptr;
            if (FAILED(SHCreateShellItemArrayFromDataObject(data, IID_PPV_ARGS(&items)))) return S_OK;
            DWORD total = 0;
            IShellItem* item = nullptr;
            if (SUCCEEDED(items->GetCount(&total)) && total == 1 &&
                SUCCEEDED(items->GetItemAt(0, &item))) {
                PWSTR file = nullptr;
                if (SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH, &file))) {
                    if (SUCCEEDED(StringCchCopyW(path, pathChars, file)))
                        kind = classify(path);
                    CoTaskMemFree(file);
                }
                item->Release();
            }
            items->Release();
            return S_OK;
        }
        auto drop = static_cast<HDROP>(medium.hGlobal);
        if (medium.tymed == TYMED_HGLOBAL && drop && DragQueryFileW(drop, 0xffffffff, nullptr, 0) == 1) {
            const UINT n = DragQueryFileW(drop, 0, nullptr, 0);
            if (n >= 3 && n < pathChars && DragQueryFileW(drop, 0, path, pathChars) == n)
                kind = classify(path);
        }
        ReleaseStgMedium(&medium);
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE QueryContextMenu(HMENU menu, UINT index, UINT first, UINT last, UINT flags) override {
        count = 0;
        bool only = (flags & CMF_DEFAULTONLY) != 0;
        const bool makeDefault = kind != MountedDrive && kind != UnverifiedDisk && !(flags & CMF_NODEFAULT);
        if (!menu || first > last || kind == Unknown || (only && !makeDefault)) return S_OK;
        auto add = [&](const Verb& v) {
            if (count < _countof(commands) && count <= last-first && InsertMenuW(menu, index+count, MF_BYPOSITION|MF_STRING,
                                                  first+count, v.text))
                commands[count++] = &v;
        };
        if (kind == MountedDrive) add(eject);
        else {
            const bool image = kind == Floppy || kind == BootableFloppy || kind == HardDisk || kind == UnverifiedDisk;
            // Explorer may request only the default verb for double-click or Enter.
            // A bootable ADF can also have a perfectly readable AmigaDOS volume.
            if (image) add(kind == BootableFloppy ? boot : mount);
            else add(kind == Archive ? runArchive : kind == Slave ? runSlave : kind == Flux ? runFlux : run);
            if (count && makeDefault) SetMenuDefaultItem(menu, first, FALSE);
            if (count && !only && kind == Archive) add(browse);
            if (count && !only && kind == Flux) add(boot);
            if (count && !only && image) {
                if (kind == BootableFloppy) add(mount);
                else if (kind != Floppy || flags & CMF_EXTENDEDVERBS) add(boot);
                if (flags & CMF_EXTENDEDVERBS) add(eject);
            }
            if (count && !only && (flags & CMF_EXTENDEDVERBS)) {
                if (kind == Archive || kind == Slave) add(runOcs);
                add(image || kind == Flux ? bootAga : runAga);
                add(image || kind == Flux ? bootFast : runFast);
            }
        }
        return MAKE_HRESULT(SEVERITY_SUCCESS, FACILITY_NULL, count);
    }
    HRESULT STDMETHODCALLTYPE GetCommandString(UINT_PTR i, UINT type, UINT*, LPSTR out, UINT n) override {
        if (type == GCS_VALIDATEA || type == GCS_VALIDATEW) return i < count ? S_OK : S_FALSE;
        if (i >= count || !out || !n) return E_INVALIDARG;
        const auto& v = *commands[i];
        switch (type) {
            case GCS_VERBW: case GCS_HELPTEXTW:
                return StringCchCopyW(reinterpret_cast<LPWSTR>(out), n, type == GCS_VERBW ? v.name : v.text);
            case GCS_VERBA: case GCS_HELPTEXTA:
                return WideCharToMultiByte(CP_ACP, 0, type == GCS_VERBA ? v.name : v.text,
                    -1, out, n, nullptr, nullptr) ? S_OK : HRESULT_FROM_WIN32(GetLastError());
            default: return E_INVALIDARG;
        }
    }
    HRESULT STDMETHODCALLTYPE InvokeCommand(CMINVOKECOMMANDINFO* ci) override {
        if (!ci || ci->cbSize < sizeof *ci) return E_INVALIDARG;
        LPCWSTR w = ci->cbSize >= sizeof(CMINVOKECOMMANDINFOEX) && (ci->fMask & CMIC_MASK_UNICODE)
            ? reinterpret_cast<CMINVOKECOMMANDINFOEX*>(ci)->lpVerbW : nullptr;
        // The shell rebases only lpVerb to our offset in a merged menu.
        // Zero is a valid offset, but can also accompany a Unicode-only name.
        if (IS_INTRESOURCE(ci->lpVerb) && (ci->lpVerb || IS_INTRESOURCE(w))) {
            const UINT i = LOWORD(ci->lpVerb);
            return i < count ? launch(*commands[i], path) : E_FAIL;
        }
        wchar_t converted[64];
        if (IS_INTRESOURCE(w)) {
            if (!MultiByteToWideChar(CP_ACP, 0, ci->lpVerb, -1, converted, _countof(converted))) return E_FAIL;
            w = converted;
        }
        for (UINT i=0; i<count; ++i)
            if (!_wcsicmp(w, commands[i]->name)) return launch(*commands[i], path);
        return E_FAIL;
    }
};

class Factory final : public IClassFactory {
    LONG refs = 1;
public:
    Factory() { InterlockedIncrement(&objects); }
    ~Factory() { InterlockedDecrement(&objects); }
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (iid != IID_IClassFactory && iid != IID_IUnknown) return E_NOINTERFACE;
        *out = static_cast<IClassFactory*>(this);
        AddRef();
        return S_OK;
    }
    ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
    ULONG STDMETHODCALLTYPE Release() override {
        LONG n = InterlockedDecrement(&refs);
        if (!n) delete this;
        return n;
    }
    HRESULT STDMETHODCALLTYPE CreateInstance(IUnknown* outer, REFIID iid, void** out) override {
        if (!out) return E_POINTER;
        *out = nullptr;
        if (outer) return CLASS_E_NOAGGREGATION;
        auto* obj = new(std::nothrow) Handler;
        if (!obj) return E_OUTOFMEMORY;
        HRESULT hr = obj->QueryInterface(iid, out);
        obj->Release();
        return hr;
    }
    HRESULT STDMETHODCALLTYPE LockServer(BOOL lock) override {
        InterlockedExchangeAdd(&objects, lock ? 1 : -1);
        return S_OK;
    }
};
}

extern "C" BOOL WINAPI DllMain(HMODULE h, DWORD event, void*) {
    if (event == DLL_PROCESS_ATTACH) self = h;
    return TRUE;
}
extern "C" __declspec(dllexport) HRESULT WINAPI DllCanUnloadNow() {
    return InterlockedCompareExchange(&objects, 0, 0) ? S_FALSE : S_OK;
}
extern "C" __declspec(dllexport) HRESULT WINAPI DllGetClassObject(REFCLSID id, REFIID iid, void** out) {
    if (!out) return E_POINTER;
    *out = nullptr;
    if (id != clsid) return CLASS_E_CLASSNOTAVAILABLE;
    auto* factory = new(std::nothrow) Factory;
    if (!factory) return E_OUTOFMEMORY;
    HRESULT hr = factory->QueryInterface(iid, out);
    factory->Release();
    return hr;
}
