// VI Mod Manager ASI loader.
//
// One x64 DLL with three ways to be used:
//   1. Loaded by name (VIMM.dll) by a compatibility layer, which may also call
//      VIMM_LoadPlugins itself.
//   2. Copied or hard-linked to a DLL name the game already imports
//      (dinput8.dll, version.dll), where it forwards that host's exports to the
//      matching System32 DLL and loads .asi files from its own folder.
//   3. Probe mode: list what it would load and load nothing.
//
// It never injects into another process, patches memory, or touches the network.

#include <windows.h>
#include <objbase.h>

#include <algorithm>
#include <atomic>
#include <cstdio>
#include <cwctype>
#include <string>
#include <vector>

namespace {

constexpr wchar_t kLoaderVersion[] = L"0.2.0";
constexpr char kVersionText[] = "0.2.0";
constexpr wchar_t kIniName[] = L"VIMM.ini";
constexpr wchar_t kLogFolder[] = L"VIMM";
constexpr wchar_t kLogName[] = L"loader.log";
constexpr wchar_t kDefaultOrderFile[] = L"asi-load-order.txt";

HMODULE g_self = nullptr;
std::atomic<bool> g_started{false};
std::atomic<int> g_loaded{0};

SRWLOCK g_resolveLock = SRWLOCK_INIT;

struct ResolvedModule {
    std::wstring name;
    HMODULE module = nullptr;
    bool tried = false;
};

ResolvedModule g_resolved[4];

std::wstring ModulePath()
{
    std::vector<wchar_t> buffer(32768);
    DWORD length = GetModuleFileNameW(g_self, buffer.data(), static_cast<DWORD>(buffer.size()));
    if (length == 0 || length >= buffer.size()) {
        return L".";
    }
    return std::wstring(buffer.data(), length);
}

std::wstring ModuleDir()
{
    std::wstring path = ModulePath();
    size_t slash = path.find_last_of(L"\\/");
    return slash == std::wstring::npos ? L"." : path.substr(0, slash);
}

std::wstring SelfName()
{
    std::wstring path = ModulePath();
    size_t slash = path.find_last_of(L"\\/");
    return slash == std::wstring::npos ? path : path.substr(slash + 1);
}

std::wstring Lower(std::wstring value)
{
    std::transform(value.begin(), value.end(), value.begin(),
        [](wchar_t c) { return static_cast<wchar_t>(towlower(c)); });
    return value;
}

std::wstring Trim(const std::wstring& value)
{
    size_t first = value.find_first_not_of(L" \t\r\n");
    if (first == std::wstring::npos) {
        return L"";
    }
    size_t last = value.find_last_not_of(L" \t\r\n");
    return value.substr(first, last - first + 1);
}

std::string ToUtf8(const std::wstring& value)
{
    if (value.empty()) {
        return {};
    }
    int size = WideCharToMultiByte(CP_UTF8, 0, value.c_str(), static_cast<int>(value.size()),
        nullptr, 0, nullptr, nullptr);
    if (size <= 0) {
        return {};
    }
    std::string result(static_cast<size_t>(size), '\0');
    WideCharToMultiByte(CP_UTF8, 0, value.c_str(), static_cast<int>(value.size()),
        result.data(), size, nullptr, nullptr);
    return result;
}

std::wstring FromUtf8(const std::string& value)
{
    if (value.empty()) {
        return {};
    }
    int size = MultiByteToWideChar(CP_UTF8, 0, value.data(), static_cast<int>(value.size()), nullptr, 0);
    if (size <= 0) {
        return {};
    }
    std::wstring result(static_cast<size_t>(size), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, value.data(), static_cast<int>(value.size()),
        result.data(), size);
    return result;
}

bool EnsureDirectory(const std::wstring& path)
{
    if (CreateDirectoryW(path.c_str(), nullptr)) {
        return true;
    }
    return GetLastError() == ERROR_ALREADY_EXISTS;
}

std::wstring LogPath()
{
    static std::wstring cached;
    static bool resolved = false;
    if (resolved) {
        return cached;
    }
    resolved = true;

    std::wstring candidate = ModuleDir() + L"\\" + kLogFolder;
    if (EnsureDirectory(candidate)) {
        cached = candidate + L"\\" + kLogName;
        HANDLE probe = CreateFileW(cached.c_str(), FILE_APPEND_DATA,
            FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS,
            FILE_ATTRIBUTE_NORMAL, nullptr);
        if (probe != INVALID_HANDLE_VALUE) {
            CloseHandle(probe);
            return cached;
        }
    }

    wchar_t temp[MAX_PATH] = {};
    DWORD length = GetTempPathW(MAX_PATH, temp);
    if (length > 0 && length < MAX_PATH) {
        cached = std::wstring(temp) + L"VIMM-loader.log";
        return cached;
    }

    cached.clear();
    return cached;
}

// Everything the loader owns lives in the VIMM folder. A config beside the DLL is
// still read for installs made by earlier builds.
std::wstring ConfigPath()
{
    const std::wstring dir = ModuleDir();
    std::wstring preferred = dir + L"\\" + kLogFolder + L"\\" + kIniName;
    if (GetFileAttributesW(preferred.c_str()) != INVALID_FILE_ATTRIBUTES) {
        return preferred;
    }

    std::wstring legacy = dir + L"\\" + kIniName;
    if (GetFileAttributesW(legacy.c_str()) != INVALID_FILE_ATTRIBUTES) {
        return legacy;
    }
    return preferred;
}

void Log(const std::wstring& message)
{
    std::wstring path = LogPath();
    std::string line = ToUtf8(message) + "\r\n";
    OutputDebugStringA(line.c_str());
    if (path.empty()) {
        return;
    }

    HANDLE file = CreateFileW(path.c_str(), FILE_APPEND_DATA,
        FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr, OPEN_ALWAYS,
        FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) {
        return;
    }
    DWORD written = 0;
    WriteFile(file, line.data(), static_cast<DWORD>(line.size()), &written, nullptr);
    CloseHandle(file);
}

std::wstring Timestamp()
{
    SYSTEMTIME time;
    GetLocalTime(&time);
    wchar_t buffer[32] = {};
    swprintf_s(buffer, L"%04d-%02d-%02d %02d:%02d:%02d",
        time.wYear, time.wMonth, time.wDay, time.wHour, time.wMinute, time.wSecond);
    return buffer;
}

bool EnvFlag(const wchar_t* name)
{
    wchar_t value[16] = {};
    DWORD length = GetEnvironmentVariableW(name, value, 16);
    if (length == 0 || length >= 16) {
        return false;
    }
    std::wstring lowered = Lower(value);
    return lowered == L"1" || lowered == L"true" || lowered == L"yes" || lowered == L"on";
}

UINT IniInt(const std::wstring& ini, const wchar_t* key, UINT fallback)
{
    if (GetFileAttributesW(ini.c_str()) == INVALID_FILE_ATTRIBUTES) {
        return fallback;
    }
    return GetPrivateProfileIntW(L"loader", key, fallback, ini.c_str());
}

HMODULE SystemModule(const wchar_t* name)
{
    AcquireSRWLockExclusive(&g_resolveLock);
    ResolvedModule* slot = nullptr;
    for (ResolvedModule& entry : g_resolved) {
        if (!entry.name.empty() && Lower(entry.name) == Lower(name)) {
            HMODULE module = entry.module;
            ReleaseSRWLockExclusive(&g_resolveLock);
            return module;
        }
        if (slot == nullptr && entry.name.empty()) {
            slot = &entry;
        }
    }
    if (slot == nullptr) {
        ReleaseSRWLockExclusive(&g_resolveLock);
        return nullptr;
    }

    wchar_t systemDir[MAX_PATH] = {};
    UINT length = GetSystemDirectoryW(systemDir, MAX_PATH);
    if (length == 0 || length >= MAX_PATH) {
        ReleaseSRWLockExclusive(&g_resolveLock);
        return nullptr;
    }

    std::wstring path = std::wstring(systemDir) + L"\\" + name;
    HMODULE module = LoadLibraryW(path.c_str());
    slot->name = name;
    slot->module = module;
    slot->tried = true;
    ReleaseSRWLockExclusive(&g_resolveLock);
    return module;
}

FARPROC ResolveProc(const wchar_t* dll, const char* proc)
{
    HMODULE module = SystemModule(dll);
    return module == nullptr ? nullptr : GetProcAddress(module, proc);
}

// The host name this DLL is deployed under decides which System32 DLL the
// forwarded exports call. A file named VIMM.dll has no forwarded exports of its
// own; it is loaded explicitly, not as a proxy.
const wchar_t* ProxyTarget()
{
    static const std::wstring name = Lower(SelfName());
    if (name == L"version.dll") {
        return L"version.dll";
    }
    if (name == L"winmm.dll") {
        return L"winmm.dll";
    }
    return L"dinput8.dll";
}

std::vector<std::wstring> FindAsiFiles(const std::wstring& dir, int& disabledCount)
{
    std::vector<std::wstring> names;
    disabledCount = 0;

    WIN32_FIND_DATAW data = {};
    HANDLE find = FindFirstFileW((dir + L"\\*.asi").c_str(), &data);
    if (find != INVALID_HANDLE_VALUE) {
        do {
            if ((data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0) {
                names.emplace_back(data.cFileName);
            }
        } while (FindNextFileW(find, &data));
        FindClose(find);
    }

    find = FindFirstFileW((dir + L"\\*.asi.disabled").c_str(), &data);
    if (find != INVALID_HANDLE_VALUE) {
        do {
            if ((data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) == 0) {
                disabledCount++;
            }
        } while (FindNextFileW(find, &data));
        FindClose(find);
    }

    std::sort(names.begin(), names.end(), [](const std::wstring& left, const std::wstring& right) {
        return _wcsicmp(left.c_str(), right.c_str()) < 0;
    });
    return names;
}

std::vector<std::wstring> ReadOrderFile(const std::wstring& path)
{
    std::vector<std::wstring> entries;
    HANDLE file = CreateFileW(path.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr,
        OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) {
        return entries;
    }

    LARGE_INTEGER size = {};
    if (!GetFileSizeEx(file, &size) || size.QuadPart <= 0 || size.QuadPart > 1024 * 1024) {
        CloseHandle(file);
        return entries;
    }

    std::string bytes(static_cast<size_t>(size.QuadPart), '\0');
    DWORD read = 0;
    BOOL ok = ReadFile(file, bytes.data(), static_cast<DWORD>(bytes.size()), &read, nullptr);
    CloseHandle(file);
    if (!ok) {
        return entries;
    }
    bytes.resize(read);
    if (bytes.size() >= 3 && static_cast<unsigned char>(bytes[0]) == 0xEF
        && static_cast<unsigned char>(bytes[1]) == 0xBB
        && static_cast<unsigned char>(bytes[2]) == 0xBF) {
        bytes.erase(0, 3);
    }

    size_t start = 0;
    while (start <= bytes.size()) {
        size_t end = bytes.find('\n', start);
        std::string line = bytes.substr(start, end == std::string::npos ? std::string::npos : end - start);
        std::wstring trimmed = Trim(FromUtf8(line));
        if (!trimmed.empty() && trimmed[0] != L'#') {
            entries.push_back(trimmed);
        }
        if (end == std::string::npos) {
            break;
        }
        start = end + 1;
    }
    return entries;
}

std::vector<std::wstring> OrderFiles(const std::vector<std::wstring>& names,
    const std::wstring& orderPath)
{
    std::vector<std::wstring> ordered;
    std::vector<bool> used(names.size(), false);

    for (const std::wstring& entry : ReadOrderFile(orderPath)) {
        for (size_t i = 0; i < names.size(); i++) {
            if (!used[i] && _wcsicmp(names[i].c_str(), entry.c_str()) == 0) {
                ordered.push_back(names[i]);
                used[i] = true;
                break;
            }
        }
    }

    for (size_t i = 0; i < names.size(); i++) {
        if (!used[i]) {
            ordered.push_back(names[i]);
        }
    }
    return ordered;
}

// The order file lives in the VIMM folder; the older names beside the DLL still work.
std::wstring OrderFilePath(const std::wstring& dir)
{
    const std::wstring folder = dir + L"\\" + kLogFolder;
    const std::wstring candidates[] = {
        folder + L"\\" + kDefaultOrderFile,
        folder + L"\\VIMM-asi-order.txt",
        dir + L"\\" + kDefaultOrderFile,
        dir + L"\\VIMM-asi-order.txt",
    };

    for (const std::wstring& path : candidates) {
        if (GetFileAttributesW(path.c_str()) != INVALID_FILE_ATTRIBUTES) {
            return path;
        }
    }
    return candidates[0];
}

int RunLoader()
{
    if (g_started.exchange(true)) {
        return g_loaded.load();
    }

    const std::wstring dir = ModuleDir();
    const std::wstring ini = ConfigPath();

    const bool probe = EnvFlag(L"VIMM_PROBE") || IniInt(ini, L"probe", 0) != 0;
    const bool safe = EnvFlag(L"VIMM_SAFE_MODE") || IniInt(ini, L"safe_mode", 0) != 0;
    const bool enabled = IniInt(ini, L"enabled", 1) != 0;

    wchar_t processPath[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, processPath, MAX_PATH);

    Log(L"VI Mod Manager ASI loader " + std::wstring(kLoaderVersion));
    Log(L"time=" + Timestamp());
    Log(L"self=" + ModulePath());
    Log(L"config=" + ini);
    Log(L"process=" + std::wstring(processPath));
    Log(L"pid=" + std::to_wstring(GetCurrentProcessId()));
    Log(L"mode=" + std::wstring(!enabled ? L"probe (disabled)"
        : probe ? L"probe" : safe ? L"safe mode" : L"load"));

    int disabledCount = 0;
    std::vector<std::wstring> names = FindAsiFiles(dir, disabledCount);
    Log(L"asi=" + std::to_wstring(names.size()) + L" disabled=" + std::to_wstring(disabledCount));
    if (disabledCount > 0) {
        Log(L"files ending in .asi.disabled are ignored");
    }

    if (!enabled || probe || safe) {
        for (const std::wstring& name : names) {
            Log(L"would load: " + name);
        }
        Log(L"finished without loading any .asi");
        return 0;
    }

    if (names.empty()) {
        Log(L"no .asi files found");
        return 0;
    }

    std::wstring orderFile = OrderFilePath(dir);

    int loaded = 0;
    for (const std::wstring& name : OrderFiles(names, orderFile)) {
        std::wstring full = dir + L"\\" + name;
        SetLastError(ERROR_SUCCESS);
        HMODULE module = LoadLibraryW(full.c_str());
        if (module == nullptr) {
            DWORD error = GetLastError();
            Log(L"failed: " + name + L" error=" + std::to_wstring(error));
            continue;
        }
        loaded++;
        Log(L"loaded: " + name);
    }

    g_loaded.store(loaded);
    Log(L"finished: " + std::to_wstring(loaded) + L" of " + std::to_wstring(names.size()) + L" loaded");
    return loaded;
}

DWORD WINAPI Worker(LPVOID)
{
    const std::wstring ini = ConfigPath();
    UINT delay = IniInt(ini, L"delay_ms", 0);
    if (delay > 0 && delay <= 60000) {
        Sleep(delay);
    }
    RunLoader();
    return 0;
}

} // namespace

extern "C" int VIMM_LoadPlugins(void)
{
    return RunLoader();
}

extern "C" const char* VIMM_Version(void)
{
    return kVersionText;
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) {
        g_self = instance;
        DisableThreadLibraryCalls(instance);
        // Never do file or module work under the loader lock.
        HANDLE thread = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr);
        if (thread != nullptr) {
            CloseHandle(thread);
        }
    }
    return TRUE;
}

// ---- forwarded host exports ------------------------------------------------
// One binary serves as dinput8.dll or version.dll; each stub forwards to the
// same-named System32 DLL. DirectInput8Create and the COM exports matter for
// dinput8 hosts; the version exports matter for version.dll hosts.

extern "C" HRESULT WINAPI DirectInput8Create(HINSTANCE instance, DWORD version,
    const IID& interfaceId, LPVOID* output, LPUNKNOWN outer)
{
    using Fn = HRESULT(WINAPI*)(HINSTANCE, DWORD, const IID&, LPVOID*, LPUNKNOWN);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "DirectInput8Create"));
    return fn == nullptr ? E_FAIL : fn(instance, version, interfaceId, output, outer);
}

extern "C" HRESULT WINAPI DllCanUnloadNow(void)
{
    using Fn = HRESULT(WINAPI*)();
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "DllCanUnloadNow"));
    return fn == nullptr ? S_FALSE : fn();
}

extern "C" HRESULT WINAPI DllGetClassObject(const IID& classId, const IID& interfaceId, LPVOID* output)
{
    using Fn = HRESULT(WINAPI*)(const IID&, const IID&, LPVOID*);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "DllGetClassObject"));
    return fn == nullptr ? CLASS_E_CLASSNOTAVAILABLE : fn(classId, interfaceId, output);
}

extern "C" HRESULT WINAPI DllRegisterServer(void)
{
    using Fn = HRESULT(WINAPI*)();
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "DllRegisterServer"));
    return fn == nullptr ? E_FAIL : fn();
}

extern "C" HRESULT WINAPI DllUnregisterServer(void)
{
    using Fn = HRESULT(WINAPI*)();
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "DllUnregisterServer"));
    return fn == nullptr ? E_FAIL : fn();
}

extern "C" HRESULT WINAPI DllInstall(BOOL install, LPCWSTR commandLine)
{
    using Fn = HRESULT(WINAPI*)(BOOL, LPCWSTR);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "DllInstall"));
    return fn == nullptr ? E_FAIL : fn(install, commandLine);
}

extern "C" DWORD WINAPI GetFileVersionInfoSizeW(LPCWSTR file, LPDWORD handle)
{
    using Fn = DWORD(WINAPI*)(LPCWSTR, LPDWORD);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "GetFileVersionInfoSizeW"));
    return fn == nullptr ? 0 : fn(file, handle);
}

extern "C" DWORD WINAPI GetFileVersionInfoSizeA(LPCSTR file, LPDWORD handle)
{
    using Fn = DWORD(WINAPI*)(LPCSTR, LPDWORD);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "GetFileVersionInfoSizeA"));
    return fn == nullptr ? 0 : fn(file, handle);
}

extern "C" DWORD WINAPI GetFileVersionInfoSizeExW(DWORD flags, LPCWSTR file, LPDWORD handle)
{
    using Fn = DWORD(WINAPI*)(DWORD, LPCWSTR, LPDWORD);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "GetFileVersionInfoSizeExW"));
    return fn == nullptr ? 0 : fn(flags, file, handle);
}

extern "C" DWORD WINAPI GetFileVersionInfoSizeExA(DWORD flags, LPCSTR file, LPDWORD handle)
{
    using Fn = DWORD(WINAPI*)(DWORD, LPCSTR, LPDWORD);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "GetFileVersionInfoSizeExA"));
    return fn == nullptr ? 0 : fn(flags, file, handle);
}

extern "C" BOOL WINAPI GetFileVersionInfoW(LPCWSTR file, DWORD handle, DWORD length, LPVOID data)
{
    using Fn = BOOL(WINAPI*)(LPCWSTR, DWORD, DWORD, LPVOID);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "GetFileVersionInfoW"));
    return fn == nullptr ? FALSE : fn(file, handle, length, data);
}

extern "C" BOOL WINAPI GetFileVersionInfoA(LPCSTR file, DWORD handle, DWORD length, LPVOID data)
{
    using Fn = BOOL(WINAPI*)(LPCSTR, DWORD, DWORD, LPVOID);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "GetFileVersionInfoA"));
    return fn == nullptr ? FALSE : fn(file, handle, length, data);
}

extern "C" BOOL WINAPI GetFileVersionInfoExW(DWORD flags, LPCWSTR file, DWORD handle,
    DWORD length, LPVOID data)
{
    using Fn = BOOL(WINAPI*)(DWORD, LPCWSTR, DWORD, DWORD, LPVOID);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "GetFileVersionInfoExW"));
    return fn == nullptr ? FALSE : fn(flags, file, handle, length, data);
}

extern "C" BOOL WINAPI GetFileVersionInfoExA(DWORD flags, LPCSTR file, DWORD handle,
    DWORD length, LPVOID data)
{
    using Fn = BOOL(WINAPI*)(DWORD, LPCSTR, DWORD, DWORD, LPVOID);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "GetFileVersionInfoExA"));
    return fn == nullptr ? FALSE : fn(flags, file, handle, length, data);
}

extern "C" BOOL WINAPI VerQueryValueW(LPCVOID block, LPCWSTR subBlock, LPVOID* buffer, PUINT length)
{
    using Fn = BOOL(WINAPI*)(LPCVOID, LPCWSTR, LPVOID*, PUINT);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "VerQueryValueW"));
    return fn == nullptr ? FALSE : fn(block, subBlock, buffer, length);
}

extern "C" BOOL WINAPI VerQueryValueA(LPCVOID block, LPCSTR subBlock, LPVOID* buffer, PUINT length)
{
    using Fn = BOOL(WINAPI*)(LPCVOID, LPCSTR, LPVOID*, PUINT);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "VerQueryValueA"));
    return fn == nullptr ? FALSE : fn(block, subBlock, buffer, length);
}

extern "C" DWORD WINAPI VerFindFileW(DWORD flags, LPCWSTR fileName, LPCWSTR winDir,
    LPCWSTR appDir, LPWSTR currentDir, PUINT currentDirLength, LPWSTR destDir,
    PUINT destDirLength)
{
    using Fn = DWORD(WINAPI*)(DWORD, LPCWSTR, LPCWSTR, LPCWSTR, LPWSTR, PUINT, LPWSTR, PUINT);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "VerFindFileW"));
    return fn == nullptr ? 0 : fn(flags, fileName, winDir, appDir, currentDir, currentDirLength,
        destDir, destDirLength);
}

extern "C" DWORD WINAPI VerFindFileA(DWORD flags, LPCSTR fileName, LPCSTR winDir,
    LPCSTR appDir, LPSTR currentDir, PUINT currentDirLength, LPSTR destDir,
    PUINT destDirLength)
{
    using Fn = DWORD(WINAPI*)(DWORD, LPCSTR, LPCSTR, LPCSTR, LPSTR, PUINT, LPSTR, PUINT);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "VerFindFileA"));
    return fn == nullptr ? 0 : fn(flags, fileName, winDir, appDir, currentDir, currentDirLength,
        destDir, destDirLength);
}

extern "C" DWORD WINAPI VerInstallFileW(DWORD flags, LPCWSTR srcFileName,
    LPCWSTR destFileName, LPCWSTR srcDir, LPCWSTR destDir, LPCWSTR currentDir,
    LPWSTR tempFile, PUINT tempFileLength)
{
    using Fn = DWORD(WINAPI*)(DWORD, LPCWSTR, LPCWSTR, LPCWSTR, LPCWSTR, LPCWSTR, LPWSTR, PUINT);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "VerInstallFileW"));
    return fn == nullptr ? 0 : fn(flags, srcFileName, destFileName, srcDir, destDir, currentDir,
        tempFile, tempFileLength);
}

extern "C" DWORD WINAPI VerInstallFileA(DWORD flags, LPCSTR srcFileName,
    LPCSTR destFileName, LPCSTR srcDir, LPCSTR destDir, LPCSTR currentDir,
    LPSTR tempFile, PUINT tempFileLength)
{
    using Fn = DWORD(WINAPI*)(DWORD, LPCSTR, LPCSTR, LPCSTR, LPCSTR, LPCSTR, LPSTR, PUINT);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "VerInstallFileA"));
    return fn == nullptr ? 0 : fn(flags, srcFileName, destFileName, srcDir, destDir, currentDir,
        tempFile, tempFileLength);
}

extern "C" DWORD WINAPI VerLanguageNameW(DWORD language, LPWSTR buffer, DWORD length)
{
    using Fn = DWORD(WINAPI*)(DWORD, LPWSTR, DWORD);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "VerLanguageNameW"));
    return fn == nullptr ? 0 : fn(language, buffer, length);
}

extern "C" DWORD WINAPI VerLanguageNameA(DWORD language, LPSTR buffer, DWORD length)
{
    using Fn = DWORD(WINAPI*)(DWORD, LPSTR, DWORD);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "VerLanguageNameA"));
    return fn == nullptr ? 0 : fn(language, buffer, length);
}

// ---- winmm host ------------------------------------------------------------
// Compatibility layers such as Darner import only the timer API from winmm.
// These forward to the real winmm.dll; GetTime is included because callers
// often resolve it dynamically.

extern "C" UINT WINAPI timeBeginPeriod(UINT period)
{
    using Fn = UINT(WINAPI*)(UINT);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "timeBeginPeriod"));
    return fn == nullptr ? 97u : fn(period);
}

extern "C" UINT WINAPI timeEndPeriod(UINT period)
{
    using Fn = UINT(WINAPI*)(UINT);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "timeEndPeriod"));
    return fn == nullptr ? 97u : fn(period);
}

extern "C" DWORD WINAPI timeGetTime(void)
{
    using Fn = DWORD(WINAPI*)();
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "timeGetTime"));
    return fn == nullptr ? GetTickCount() : fn();
}

extern "C" UINT WINAPI timeGetDevCaps(LPVOID caps, UINT size)
{
    using Fn = UINT(WINAPI*)(LPVOID, UINT);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "timeGetDevCaps"));
    return fn == nullptr ? 97u : fn(caps, size);
}

extern "C" UINT WINAPI timeGetSystemTime(LPVOID time, UINT size)
{
    using Fn = UINT(WINAPI*)(LPVOID, UINT);
    static Fn fn = reinterpret_cast<Fn>(ResolveProc(ProxyTarget(), "timeGetSystemTime"));
    return fn == nullptr ? 97u : fn(time, size);
}
