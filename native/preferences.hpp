// The launcher validates the paths and supplies the last saved options.
// Publish complete files so concurrent launches always see a whole value.
#pragma once
#include <string>

namespace wsa_preferences {
inline void save(const wchar_t* key, const std::string& text) {
    wchar_t path[1024];
    DWORD n=GetEnvironmentVariableW(key,path,1024);
    if (n<4 || n>=1024 || path[1]!=L':' || path[2]!=L'\\') return;
    auto temporary = std::wstring(path) + L"." + std::to_wstring(GetCurrentProcessId()) + L".tmp";
    HANDLE f=CreateFileW(temporary.c_str(),GENERIC_WRITE,0,nullptr,CREATE_NEW,
                         FILE_ATTRIBUTE_NORMAL,nullptr);
    if (f==INVALID_HANDLE_VALUE) return;
    DWORD written=0;
    bool ok=WriteFile(f,text.data(),static_cast<DWORD>(text.size()),&written,nullptr) &&
            written==text.size();
    CloseHandle(f);
    if (!ok || !MoveFileExW(temporary.c_str(),path,MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
        DeleteFileW(temporary.c_str());
}

// Keep in sync with LaunchOptions.Configure. A dash follows the default.
enum Option { turbo, lock, leds, hideFullscreen, sounds, count };
inline std::string read() {
    char text[count+1]{};
    if (GetEnvironmentVariableA("WSA_OPTIONS",text,sizeof text)==count) {
        std::string value(text);
        if (value.find_first_not_of("01-")==std::string::npos) return value;
    }
    return std::string(count,'-');
}
static std::string options=read();
inline bool enabled(Option key) { return options[key]=='1'; }
inline void set(Option key, bool on) {
    options[key]=on ? '1' : '0';
    save(L"WSA_OPTIONS_PATH",options);
}
}
