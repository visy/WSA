// Exercise the real DLL and real Win32 menus, without registration or Explorer.
#ifndef UNICODE
#define UNICODE
#endif
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>
#include <cstdio>
#include <string>
#include <vector>
#include <cstdint>

namespace {
constexpr CLSID clsid = {0x61C580F8,0x88B3,0x4EA7,{0xA4,0x98,0x61,0x46,0x1D,0xCE,0x9D,0xF8}};
#define CHECK(x) do { if (!(x)) { fprintf(stderr, "Line %d failed: %s (%lu)\n",__LINE__,#x,GetLastError()); exit(1); } } while (0)
using Path = std::wstring;

struct Drop final : IDataObject {
    Path path;
    bool multi, ids;
    Drop(Path p, bool m, bool i=false) : path(p), multi(m), ids(i) {}
    HRESULT STDMETHODCALLTYPE QueryInterface(REFIID, void**) override { return E_NOINTERFACE; }
    ULONG STDMETHODCALLTYPE AddRef() override { return 1; }
    ULONG STDMETHODCALLTYPE Release() override { return 1; }
    HRESULT STDMETHODCALLTYPE GetData(FORMATETC* fmt, STGMEDIUM* data) override {
        if (ids) {
            if (fmt->cfFormat != RegisterClipboardFormatW(CFSTR_SHELLIDLIST)) return DV_E_FORMATETC;
            auto* absolute = ILCreateFromPathW(path.c_str());
            if (!absolute) return E_FAIL;
            PCUITEMID_CHILD leaf = ILFindLastID(absolute);
            auto* directory = ILCloneFull(absolute);
            CHECK(directory && ILRemoveLastID(directory));
            const UINT head = sizeof(CIDA) + sizeof(UINT);
            const UINT folder = ILGetSize(directory), file = ILGetSize(leaf);
            HGLOBAL glob = GlobalAlloc(GHND, head+folder+file);
            CHECK(glob);
            auto* block = static_cast<CIDA*>(GlobalLock(glob));
            block->cidl=1;
            block->aoffset[0]=head;
            block->aoffset[1]=head+folder;
            memcpy(reinterpret_cast<BYTE*>(block)+head, directory, folder);
            memcpy(reinterpret_cast<BYTE*>(block)+head+folder, leaf, file);
            GlobalUnlock(glob);
            ILFree(directory);
            ILFree(absolute);
            *data = {};
            data->tymed = TYMED_HGLOBAL;
            data->hGlobal = glob;
            return S_OK;
        }
        if (fmt->cfFormat != CF_HDROP) return DV_E_FORMATETC;
        size_t bytes = (path.size() + 1) * sizeof(wchar_t);
        HGLOBAL glob = GlobalAlloc(GHND, sizeof(DROPFILES) + bytes*(multi ? 2 : 1) + sizeof(wchar_t));
        if (!glob) return E_OUTOFMEMORY;
        auto* drop = static_cast<DROPFILES*>(GlobalLock(glob));
        drop->pFiles = sizeof(DROPFILES);
        drop->fWide = TRUE;
        auto* p = reinterpret_cast<BYTE*>(drop+1);
        memcpy(p, path.c_str(), bytes);
        if (multi) memcpy(p+bytes, path.c_str(), bytes);
        GlobalUnlock(glob);
        *data = {};
        data->tymed = TYMED_HGLOBAL;
        data->hGlobal = glob;
        return S_OK;
    }
    HRESULT STDMETHODCALLTYPE GetDataHere(FORMATETC*,STGMEDIUM*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE QueryGetData(FORMATETC*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE GetCanonicalFormatEtc(FORMATETC*,FORMATETC*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE SetData(FORMATETC*,STGMEDIUM*,BOOL) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE EnumFormatEtc(DWORD,IEnumFORMATETC**) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE DAdvise(FORMATETC*,DWORD,IAdviseSink*,DWORD*) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE DUnadvise(DWORD) override { return E_NOTIMPL; }
    HRESULT STDMETHODCALLTYPE EnumDAdvise(IEnumSTATDATA**) override { return E_NOTIMPL; }
};

void save(const Path& file, const void* src, DWORD n) {
    HANDLE h = CreateFileW(file.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, 0, nullptr);
    CHECK(h != INVALID_HANDLE_VALUE);
    DWORD done;
    CHECK(WriteFile(h, src, n, &done, nullptr) && done == n);
    CloseHandle(h);
}

void erase(const Path& file) {
    for (int i=0; i<100; ++i) {
        if (DeleteFileW(file.c_str())) return;
        Sleep(10);
    }
    CHECK(false);
}
}

int wmain(int argc, wchar_t** argv) {
    wchar_t image[4096];
    CHECK(GetModuleFileNameW(nullptr, image, _countof(image)));
    Path parent = Path(image).substr(0, Path(image).find_last_of(L'\\') + 1);
    // Inside the disposable test directory this executable doubles as the host.
    if (argc == 3 && !_wcsicmp(wcsrchr(image, L'\\'), L"\\AmigaSubsystem.exe")) {
        Path payload = Path(argv[1]) + L" " + argv[2];
        save(parent+L"dispatch.log", payload.c_str(), DWORD(payload.size()*sizeof(wchar_t)));
        return 0;
    }
    CHECK(argc == 1 && SUCCEEDED(CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED)));
    Path temp = parent+L"Offline tests "+std::to_wstring(GetCurrentProcessId())+L"\\";
    CHECK(CreateDirectoryW(temp.c_str(), nullptr));
    const Path dll = temp+L"AmigaShell.dll", mock = temp+L"AmigaSubsystem.exe";
    CHECK(CopyFileW((parent+L"AmigaShell.dll").c_str(), dll.c_str(), TRUE));
    CHECK(CopyFileW(image, mock.c_str(), TRUE));
    HMODULE h = LoadLibraryW(dll.c_str());
    CHECK(h);
    auto address = GetProcAddress(h, "DllGetClassObject");
    decltype(&DllGetClassObject) getClass;
    memcpy(&getClass, &address, sizeof getClass);
    address = GetProcAddress(h, "DllCanUnloadNow");
    decltype(&DllCanUnloadNow) canUnload;
    memcpy(&canUnload, &address, sizeof canUnload);
    CHECK(getClass && canUnload && canUnload() == S_OK);
    IClassFactory* cf = nullptr;
    CHECK(getClass(CLSID_NULL, IID_PPV_ARGS(&cf)) == CLASS_E_CLASSNOTAVAILABLE);
    CHECK(getClass(clsid, IID_PPV_ARGS(&cf)) == S_OK && canUnload() == S_FALSE);
    IShellExtInit* init = nullptr;
    CHECK(cf->CreateInstance(nullptr, IID_PPV_ARGS(&init)) == S_OK);
    cf->Release();
    IContextMenu* cm = nullptr;
    CHECK(init->QueryInterface(IID_PPV_ARGS(&cm)) == S_OK);
    int cases = 0;
    auto test = [&](Path name, UINT flags, std::vector<std::string> verbs, UINT last=12, bool multi=false,
                    bool ids=false, bool keepDefault=false) {
        ++cases;
        Drop obj(name, multi, ids);
        CHECK(init->Initialize(nullptr, &obj, nullptr) == S_OK);
        HMENU menu = CreatePopupMenu();
        CHECK(menu && AppendMenuW(menu, MF_STRING, 2, L"Existing") && SetMenuDefaultItem(menu, 2, FALSE));
        HRESULT result = cm->QueryContextMenu(menu, 0, 10, last, flags);
        if (result != HRESULT(verbs.size())) fwprintf(stderr, L"case %d: %ls (%ld verbs)\n", cases, name.c_str(), result);
        CHECK(result == HRESULT(verbs.size()));
        CHECK(GetMenuItemCount(menu) == int(1+verbs.size()));
        CHECK(GetMenuDefaultItem(menu, FALSE, 0) == ((verbs.empty() || keepDefault || (flags & CMF_NODEFAULT)) ? 2u : 10u));
        for (size_t i=0; i < verbs.size(); ++i) {
            char verb[64];
            wchar_t help[64], label[64];
            CHECK(GetMenuItemID(menu, int(i)) == 10+i);
            CHECK(cm->GetCommandString(i, GCS_VERBA, nullptr, verb, _countof(verb)) == S_OK);
            CHECK(verb == std::string("AmigaSubsystem.")+verbs[i]);
            CHECK(cm->GetCommandString(i, GCS_HELPTEXTW, nullptr, reinterpret_cast<LPSTR>(help), _countof(help)) == S_OK);
            CHECK(GetMenuStringW(menu, UINT(i), label, _countof(label), MF_BYPOSITION) && !wcscmp(label, help));
        }
        CHECK(cm->GetCommandString(verbs.size(), GCS_VALIDATEW, nullptr, nullptr, 0) == S_FALSE);
        DestroyMenu(menu);
    };
    int dispatches = 0;
    auto dispatched = [&](const Path& expected) {
        const Path log = temp+L"dispatch.log";
        for (int i=0; i<250; ++i) {
            HANDLE file = CreateFileW(log.c_str(), GENERIC_READ, 0, nullptr, OPEN_EXISTING, 0, nullptr);
            if (file != INVALID_HANDLE_VALUE) {
                wchar_t payload[4096]; DWORD n;
                CHECK(ReadFile(file, payload, sizeof payload, &n, nullptr));
                CloseHandle(file);
                erase(log);
                CHECK(Path(payload, n/sizeof(wchar_t)) == expected);
                ++dispatches;
                return;
            }
            Sleep(10);
        }
        CHECK(false);
    };
    std::vector<Path> files;
    auto fixture = [&](const Path& name, const std::vector<uint32_t>& words) {
        std::vector<DWORD> packed;
        for (auto v : words) packed.push_back(_byteswap_ulong(v));
        files.push_back(temp+name);
        save(files.back(), packed.data(), DWORD(packed.size()*4));
        return files.back();
    };
    std::vector<uint32_t> hunk = {1011,0,1,0,0,1,1001,1,0x70004e75,1010};
    auto app = fixture(L"HiP & \u00c4", hunk);
    test(app, CMF_DEFAULTONLY, {"open"});
    test(app, CMF_DEFAULTONLY, {"open"}, 12, false, true);
    CMINVOKECOMMANDINFO cmd{};
    cmd.cbSize = sizeof cmd;
    CHECK(cm->InvokeCommand(&cmd) == S_OK);
    dispatched(L"open "+app);
    cmd.lpVerb = "open"; // Don't hijack the generic Windows verb.
    CHECK(cm->InvokeCommand(&cmd) == E_FAIL);
    test(app, CMF_DEFAULTONLY|CMF_NODEFAULT, {});
    test(app, CMF_NODEFAULT, {"open"});
    test(app, CMF_EXTENDEDVERBS, {"open","aga","fast"}, 15);
    test(app, CMF_NORMAL, {}, 12, true);
    test(fixture(L"ProTracker.v2", hunk), CMF_NORMAL, {"open"});
    test(fixture(L"HiP & \u00c4.info", {0xe3100001}), CMF_NORMAL, {"open"});
    test(fixture(L"Missing.info", {0xe3100001}), CMF_NORMAL, {});
    test(fixture(L"BadHeader", {1011,0,1,0,9,1,1001,1,0x70004e75}), CMF_NORMAL, {});
    test(fixture(L"Truncated", {1011,0,1,0,0,3,1001,3,0x70004e75}), CMF_NORMAL, {});
    test(fixture(L"Not Amiga.txt", {0x01020304}), CMF_NORMAL, {});
    test(fixture(L"Extended", {1011,0,1,0,0,0xc0000001,2,1001,1,0x70004e75,1010}), CMF_NORMAL, {"open"});
    test(L"\\\\invalid.invalid\\share\\Example.adf", CMF_NORMAL, {});
    test(parent.substr(0,3), CMF_NORMAL, {});
    std::vector<uint32_t> disk(256);
    disk[0] = 0x444f5301;
    auto data = fixture(L"Data.ADF", disk);
    test(data, CMF_DEFAULTONLY, {"mount"});
    test(data, CMF_NORMAL, {"mount"});
    test(data, CMF_EXTENDEDVERBS, {"mount","boot","eject","boot-aga","boot-fast"}, 15);
    test(data, CMF_EXTENDEDVERBS, {"mount", "boot", "eject"});
    CMINVOKECOMMANDINFOEX wide{};
    wide.cbSize = sizeof wide;
    wide.fMask = CMIC_MASK_UNICODE;
    wide.lpVerbW = L"AmigaSubsystem.eject";
    CHECK(cm->InvokeCommand(reinterpret_cast<CMINVOKECOMMANDINFO*>(&wide)) == S_OK);
    dispatched(L"eject "+data);
    disk[1] = ~disk[0];
    auto dosBoot = fixture(L"Boot.adf", disk);
    test(dosBoot, CMF_DEFAULTONLY, {"boot"});
    cmd.lpVerb = MAKEINTRESOURCEA(0);
    CHECK(cm->InvokeCommand(&cmd) == S_OK);
    dispatched(L"boot "+dosBoot);
    test(dosBoot, CMF_NORMAL, {"boot", "mount"});
    test(dosBoot, CMF_NODEFAULT, {"boot", "mount"});
    disk[0] = 0x41424344;
    auto other = fixture(L"Unknown.hdf",disk);
    test(other, CMF_DEFAULTONLY, {});
    test(other, CMF_NORMAL, {"mount", "boot"},12,false,false,true);
    test(fixture(L"Short.adf",disk), CMF_DEFAULTONLY, {});
    disk[0] = 0x89484446; disk[1] = 0x0d0a1a0a;
    test(fixture(L"Science.hdf",disk), CMF_NORMAL, {});
    disk[0] = 0x52454449; disk[1] = 0x53303031;
    test(fixture(L"Database.rdb",disk), CMF_NORMAL, {});
    disk[0] = 0x41424344;
    disk.resize(901120/4);
    auto game = fixture(L"Game.adf", disk);
    // Explorer rebases lpVerb to this handler's offset, but can leave
    // lpVerbW at the original merged-menu offset.
    auto invoke = [&](UINT offset, LPCWSTR verbW) {
        wide.lpVerb = MAKEINTRESOURCEA(offset);
        wide.lpVerbW = verbW;
        return cm->InvokeCommand(reinterpret_cast<CMINVOKECOMMANDINFO*>(&wide));
    };
    test(game, CMF_DEFAULTONLY, {"boot"});
    CHECK(invoke(0, MAKEINTRESOURCEW(44)) == S_OK);
    dispatched(L"boot "+game);
    test(game, CMF_NORMAL, {"boot", "mount"});
    CHECK(invoke(0, MAKEINTRESOURCEW(135)) == S_OK);
    dispatched(L"boot "+game);
    CHECK(invoke(1, MAKEINTRESOURCEW(136)) == S_OK);
    dispatched(L"mount "+game);
    CHECK(invoke(1, L"AmigaSubsystem.boot") == S_OK);
    dispatched(L"mount "+game);
    CHECK(invoke(2, MAKEINTRESOURCEW(1)) == E_FAIL);
    CHECK(invoke(0, L"AmigaSubsystem.mount") == S_OK);
    dispatched(L"mount "+game);
    test(game, CMF_EXTENDEDVERBS, {"boot","mount","eject","boot-aga","boot-fast"}, 15);
    CHECK(invoke(3, MAKEINTRESOURCEW(138)) == S_OK);
    dispatched(L"boot-aga "+game);
    CHECK(invoke(4, MAKEINTRESOURCEW(139)) == S_OK);
    dispatched(L"boot-fast "+game);
    test(game, CMF_EXTENDEDVERBS, {"boot"}, 10);
    disk[0] = 0x5541452d; disk[1] = 0x31414446; // UAE-1ADF
    test(fixture(L"Extended.adf", disk), CMF_DEFAULTONLY, {"boot"});
    test(fixture(L"Blank.adf", std::vector<uint32_t>(901120/4)), CMF_DEFAULTONLY, {"mount"});
    disk[0] = 0x5244534b;
    test(fixture(L"Disk.hdf", disk), CMF_NORMAL, {"mount", "boot"});
    test(fixture(L"Disk.RDB", disk), CMF_NORMAL, {"mount", "boot"});
    test(fixture(L"Disk.hdz", disk), CMF_NORMAL, {});
    test(fixture(L"BadFlux.scp", disk), CMF_NORMAL, {});
    disk[0] = 0x53435000;
    auto flux = fixture(L"DPaint (Program).SCP", disk);
    test(flux, CMF_DEFAULTONLY, {"open"});
    test(flux, CMF_EXTENDEDVERBS, {"open", "boot", "boot-aga", "boot-fast"}, 13);
    wide.lpVerbW = nullptr;
    wide.lpVerb = MAKEINTRESOURCEA(1);
    CHECK(cm->InvokeCommand(reinterpret_cast<CMINVOKECOMMANDINFO*>(&wide)) == S_OK);
    dispatched(L"boot "+flux);
    test(fixture(L"NotAGame.slave", hunk), CMF_NORMAL, {});
    auto slave = fixture(L"Launch.Slave", {1011,0,1,0,0,4,1001,4,0x70ff4e75,
        0x5748444c,0x4f414453,0x00110030,1010});
    test(slave, CMF_EXTENDEDVERBS, {"open", "ocs", "aga", "fast"}, 15);
    test(fixture(L"Launch.info", {0xe3100001}), CMF_NORMAL, {"open"});
    test(fixture(L"NotArchive.lha", disk), CMF_NORMAL, {});
    BYTE header[26] = {23,0,'-','l','h','0','-'};
    header[21] = 1;
    header[22] = 'a';
    for (int i=2; i<25; ++i) header[1] += header[i];
    files.push_back(temp+L"Archive.LHA");
    save(files.back(), header, sizeof header);
    test(files.back(), CMF_DEFAULTONLY, {"open"});
    test(files.back(), CMF_NORMAL, {"open", "browse"});
    test(files.back(), CMF_EXTENDEDVERBS, {"open","browse","ocs","aga","fast"}, 15);
    cmd.lpVerb = "AmigaSubsystem.browse";
    CHECK(cm->InvokeCommand(&cmd) == S_OK);
    dispatched(L"browse "+files.back());
    cm->Release();
    init->Release();
    CHECK(canUnload() == S_OK && FreeLibrary(h));
    CoUninitialize();
    for (const auto& file : files) erase(file);
    erase(dll);
    erase(mock);
    CHECK(RemoveDirectoryW(temp.c_str()));
    printf("Explorer DLL passed %d menu checks, COM lifetime and %d real process dispatches. No registration.\n", cases, dispatches);
    return 0;
}
