// LiuliIsle - minimal host for the "Windows 11 Taskbar Styler" module.
// This DLL stands in for Windhawk's engine only as far as the taskbar style module needs:
// it provides the settings API, a MinHook based hooking backend, and start/stop/reload entry points.
// Build: see build-native.ps1 in this folder.

#include <windows.h>
#include <stdarg.h>

extern "C" {
#include "MinHook.h"
}

#define LIULI_EXPORT extern "C" __declspec(dllexport)
#define MAX_SETTINGS 2048
#define MAX_KEY 160

struct SettingEntry {
    WCHAR key[MAX_KEY];
    LPWSTR value;
};

static HMODULE g_self = nullptr;
static HMODULE g_mod = nullptr;
static SRWLOCK g_settingsLock = SRWLOCK_INIT;
static SRWLOCK g_lifecycleLock = SRWLOCK_INIT;
static SRWLOCK g_logLock = SRWLOCK_INIT;
static SettingEntry g_entries[MAX_SETTINGS];
static int g_entryCount = 0;
static bool g_configLoaded = false;
static bool g_mhReady = false;
static bool g_modStarted = false;
static bool g_logTruncated = false;
static volatile LONG g_debugLog = 0;

typedef BOOL (__cdecl *WhModInitFn)();
typedef void (__cdecl *WhModAfterInitFn)();
typedef void (__cdecl *WhModUninitFn)();
typedef void (__cdecl *WhModSettingsChangedFn)();
static WhModInitFn g_WhModInit = nullptr;
static WhModAfterInitFn g_WhModAfterInit = nullptr;
static WhModUninitFn g_WhModUninit = nullptr;
static WhModSettingsChangedFn g_WhModSettingsChanged = nullptr;

static DWORD g_modInitThread = 0;
static void* g_hookTargets[32];
static int g_hookCount = 0;

static void GetBaseDir(WCHAR* out, int cap) {
    if (cap <= 0) return;
    out[0] = 0;
    WCHAR path[1024];
    DWORD n = GetModuleFileNameW(g_self, path, 1024);
    if (n == 0 || n >= 1024) return;
    WCHAR* slash = wcsrchr(path, L'\\');
    if (!slash) return;
    *slash = 0;
    if (wcslen(path) >= (size_t)cap) path[cap - 1] = 0;
    wcscpy(out, path);
}

static void AppendLog(const WCHAR* tag, const WCHAR* msg) {
    WCHAR dir[1024];
    GetBaseDir(dir, 1024);
    if (!dir[0]) return;
    WCHAR path[1120];
    wsprintfW(path, L"%s\\taskbar.log", dir);

    AcquireSRWLockExclusive(&g_logLock);
    HANDLE h = CreateFileW(path,
        g_logTruncated ? FILE_APPEND_DATA : GENERIC_WRITE,
        FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE, nullptr,
        g_logTruncated ? OPEN_ALWAYS : CREATE_ALWAYS,
        FILE_ATTRIBUTE_NORMAL, nullptr);
    g_logTruncated = true;
    if (h != INVALID_HANDLE_VALUE) {
        if (GetFileSize(h, nullptr) == 0) {
            static const unsigned char bom[2] = { 0xFF, 0xFE };
            DWORD written = 0;
            WriteFile(h, bom, 2, &written, nullptr);
        } else {
            SetFilePointer(h, 0, nullptr, FILE_END);
        }
        WCHAR line[1400];
        wsprintfW(line, L"[%lu:%lu] %s: %s\r\n", GetTickCount(), GetCurrentThreadId(), tag, msg);
        int len = (int)wcslen(line);
        int bytes = len * 2;
        DWORD written = 0;
        WriteFile(h, line, (DWORD)bytes, &written, nullptr);
        CloseHandle(h);
    }
    ReleaseSRWLockExclusive(&g_logLock);
}

static void LogFmt(const WCHAR* tag, const WCHAR* fmt, ...) {
    WCHAR buf[1024];
    va_list args;
    va_start(args, fmt);
    wvsprintfW(buf, fmt, args);
    va_end(args);
    AppendLog(tag, buf);
}

// Minimal formatter good enough for the module's setting names ("controlStyles[%d].styles[%d]" etc.).
static void FormatKey(WCHAR* out, int cap, const WCHAR* fmt, va_list args) {
    int oi = 0;
    if (cap <= 0) return;
    for (const WCHAR* p = fmt; *p && oi < cap - 1; ++p) {
        if (*p != L'%') {
            out[oi++] = *p;
            continue;
        }
        ++p;
        if (!*p) break;
        if (*p == L'%') {
            out[oi++] = L'%';
            continue;
        }
        // Skip flags/width/precision and length modifiers we don't care about.
        while (*p && *p != L'd' && *p != L'i' && *p != L'u' && *p != L's') ++p;
        if (!*p) break;
        if (*p == L'd' || *p == L'i' || *p == L'u') {
            int v = va_arg(args, int);
            WCHAR digits[24];
            int di = 0;
            unsigned int uv;
            if (*p != L'u' && v < 0) {
                if (oi < cap - 1) out[oi++] = L'-';
                uv = (unsigned int)(-(v + 1)) + 1U;
            } else {
                uv = (unsigned int)v;
            }
            do {
                digits[di++] = (WCHAR)(L'0' + (uv % 10));
                uv /= 10;
            } while (uv && di < 24);
            while (di > 0 && oi < cap - 1) out[oi++] = digits[--di];
        } else if (*p == L's') {
            const WCHAR* s = va_arg(args, const WCHAR*);
            if (!s) s = L"";
            while (*s && oi < cap - 1) out[oi++] = *s++;
        }
    }
    out[oi] = 0;
}

static void TrimRight(WCHAR* s) {
    int n = (int)wcslen(s);
    while (n > 0 && (s[n - 1] == L' ' || s[n - 1] == L'\t' || s[n - 1] == L'\r' || s[n - 1] == L'\n')) s[--n] = 0;
}

static WCHAR* TrimLeft(WCHAR* s) {
    while (*s == L' ' || *s == L'\t' || *s == L'\r' || *s == L'\n') ++s;
    return s;
}

static LPWSTR ReadUtf8File(const WCHAR* path, DWORD* outChars) {
    *outChars = 0;
    HANDLE h = CreateFileW(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (h == INVALID_HANDLE_VALUE) return nullptr;
    DWORD size = GetFileSize(h, nullptr);
    if (size == INVALID_FILE_SIZE || size > 4 * 1024 * 1024) { CloseHandle(h); return nullptr; }
    char* raw = (char*)HeapAlloc(GetProcessHeap(), 0, size + 1);
    if (!raw) { CloseHandle(h); return nullptr; }
    DWORD read = 0;
    BOOL ok = ReadFile(h, raw, size, &read, nullptr);
    CloseHandle(h);
    if (!ok) { HeapFree(GetProcessHeap(), 0, raw); return nullptr; }
    raw[read] = 0;
    DWORD off = 0;
    if (read >= 3 && (unsigned char)raw[0] == 0xEF && (unsigned char)raw[1] == 0xBB && (unsigned char)raw[2] == 0xBF) off = 3;
    int wlen = MultiByteToWideChar(CP_UTF8, 0, raw + off, (int)(read - off), nullptr, 0);
    if (wlen < 0) wlen = 0;
    WCHAR* wbuf = (WCHAR*)HeapAlloc(GetProcessHeap(), 0, (size_t)(wlen + 1) * sizeof(WCHAR));
    if (!wbuf) { HeapFree(GetProcessHeap(), 0, raw); return nullptr; }
    if (wlen > 0) MultiByteToWideChar(CP_UTF8, 0, raw + off, (int)(read - off), wbuf, wlen);
    wbuf[wlen] = 0;
    HeapFree(GetProcessHeap(), 0, raw);
    *outChars = (DWORD)wlen;
    return wbuf;
}

static void LoadConfig() {
    WCHAR dir[1024];
    GetBaseDir(dir, 1024);
    WCHAR path[1120];
    wsprintfW(path, L"%s\\taskbar.ini", dir);

    DWORD chars = 0;
    LPWSTR text = ReadUtf8File(path, &chars);
    if (!text) LogFmt(L"ini", L"config not found or unreadable: %s", path);

    AcquireSRWLockExclusive(&g_settingsLock);
    for (int i = 0; i < g_entryCount; ++i) {
        if (g_entries[i].value) HeapFree(GetProcessHeap(), 0, g_entries[i].value);
        g_entries[i].value = nullptr;
    }
    g_entryCount = 0;
    LONG dbg = 0;

    if (text) {
        WCHAR* p = text;
        while (*p) {
            WCHAR* line = p;
            while (*p && *p != L'\n' && *p != L'\r') ++p;
            WCHAR saved = *p;
            *p = 0;
            if (saved == L'\r' && p[1] == L'\n') { ++p; }
            if (*p == L'\n' || *p == L'\r') ++p;

            WCHAR* t = TrimLeft(line);
            TrimRight(t);
            if (*t && *t != L'#' && *t != L';') {
                WCHAR* eq = wcschr(t, L'=');
                if (eq) {
                    *eq = 0;
                    WCHAR* k = TrimLeft(t);
                    TrimRight(k);
                    WCHAR* v = TrimLeft(eq + 1);
                    TrimRight(v);
                    if (*k && g_entryCount < MAX_SETTINGS) {
                        SettingEntry& e = g_entries[g_entryCount];
                        wcsncpy(e.key, k, MAX_KEY - 1);
                        e.key[MAX_KEY - 1] = 0;
                        size_t vl = wcslen(v);
                        e.value = (LPWSTR)HeapAlloc(GetProcessHeap(), 0, (vl + 1) * sizeof(WCHAR));
                        if (e.value) {
                            wcscpy(e.value, v);
                            ++g_entryCount;
                        }
                        if (wcscmp(e.key, L"debugLog") == 0 && wcscmp(v, L"1") == 0) dbg = 1;
                    }
                }
            }
            if (saved == 0) break;
        }
        HeapFree(GetProcessHeap(), 0, text);
    }
    g_configLoaded = true;
    InterlockedExchange(&g_debugLog, dbg);
    int count = g_entryCount;
    ReleaseSRWLockExclusive(&g_settingsLock);
    LogFmt(L"ini", L"loaded %d settings from %s", count, path);
}

static bool LookupSetting(const WCHAR* key, LPWSTR out, int outCap) {
    bool found = false;
    AcquireSRWLockShared(&g_settingsLock);
    for (int i = 0; i < g_entryCount; ++i) {
        if (wcscmp(g_entries[i].key, key) == 0) {
            wcsncpy(out, g_entries[i].value, outCap - 1);
            out[outCap - 1] = 0;
            found = true;
            break;
        }
    }
    ReleaseSRWLockShared(&g_settingsLock);
    return found;
}

// ---------------------------------------------------------------------------
// Windhawk module API (the 12 imports of the taskbar style module)
// ---------------------------------------------------------------------------

LIULI_EXPORT BOOL __cdecl InternalWh_IsLogEnabled(void* mod) {
    (void)mod;
    return g_debugLog ? TRUE : FALSE;
}

LIULI_EXPORT void __cdecl InternalWh_Log(void* mod, PCWSTR format, va_list args) {
    (void)mod;
    if (!g_debugLog || !format) return;
    WCHAR buf[1024];
    wvsprintfW(buf, format, args);
    AppendLog(L"mod", buf);
}

LIULI_EXPORT size_t __cdecl InternalWh_GetBinaryValue(void* mod, PCWSTR valueName, void* buffer, size_t bufferSize) {
    (void)mod;
    if (valueName && wcscmp(valueName, L"statsTimerLastTime") == 0 && buffer && bufferSize >= sizeof(ULONGLONG)) {
        // Disables the module's anonymous usage-stats timer.
        *(ULONGLONG*)buffer = 0xFFFFFFFFFFFFFFFFULL;
        return sizeof(ULONGLONG);
    }
    return 0;
}

LIULI_EXPORT BOOL __cdecl InternalWh_SetBinaryValue(void* mod, PCWSTR valueName, const void* buffer, size_t bufferSize) {
    (void)mod; (void)valueName; (void)buffer; (void)bufferSize;
    return TRUE;
}

LIULI_EXPORT size_t __cdecl InternalWh_GetModStoragePath(void* mod, PWSTR pathBuffer, size_t bufferChars) {
    (void)mod;
    if (pathBuffer && bufferChars > 0) pathBuffer[0] = 0;
    return 0;
}

LIULI_EXPORT int __cdecl InternalWh_GetIntSetting(void* mod, PCWSTR valueName, va_list args) {
    (void)mod;
    if (!valueName) return 0;
    WCHAR key[512];
    FormatKey(key, 512, valueName, args);
    WCHAR val[256];
    if (!LookupSetting(key, val, 256) || !val[0]) return 0;
    return (int)wcstol(val, nullptr, 10);
}

LIULI_EXPORT PCWSTR __cdecl InternalWh_GetStringSetting(void* mod, PCWSTR valueName, va_list args) {
    (void)mod;
    WCHAR key[512];
    key[0] = 0;
    if (valueName) FormatKey(key, 512, valueName, args);
    WCHAR val[8192];
    if (!key[0] || !LookupSetting(key, val, 8192)) val[0] = 0;
    size_t n = wcslen(val);
    LPWSTR out = (LPWSTR)HeapAlloc(GetProcessHeap(), 0, (n + 1) * sizeof(WCHAR));
    if (!out) return nullptr;
    wcscpy(out, val);
    return out;
}

LIULI_EXPORT void __cdecl InternalWh_FreeStringSetting(void* mod, PCWSTR string) {
    (void)mod;
    if (string) HeapFree(GetProcessHeap(), 0, (LPVOID)string);
}

LIULI_EXPORT BOOL __cdecl InternalWh_SetFunctionHook(void* mod, void* targetFunction, void* hookFunction, void** originalFunction) {
    (void)mod;
    if (!targetFunction || !hookFunction) return FALSE;
    MH_STATUS st = MH_CreateHook(targetFunction, hookFunction, originalFunction);
    if (st == MH_OK || st == MH_ERROR_ALREADY_CREATED) {
        bool known = false;
        for (int i = 0; i < g_hookCount; ++i) {
            if (g_hookTargets[i] == targetFunction) { known = true; break; }
        }
        if (!known && g_hookCount < 32) g_hookTargets[g_hookCount++] = targetFunction;
        if (st == MH_ERROR_ALREADY_CREATED) st = MH_OK;
    }
    if (g_debugLog) LogFmt(L"hook", L"create %p -> %p = %d", targetFunction, hookFunction, (int)st);
    return st == MH_OK ? TRUE : FALSE;
}

LIULI_EXPORT BOOL __cdecl InternalWh_ApplyHookOperations(void* mod) {
    (void)mod;
    MH_STATUS st = MH_EnableHook(MH_ALL_HOOKS);
    if (g_debugLog) LogFmt(L"hook", L"apply = %d", (int)st);
    return st == MH_OK ? TRUE : FALSE;
}

LIULI_EXPORT const void* __cdecl InternalWh_GetUrlContent(void* mod, PCWSTR url, const void* options) {
    (void)mod; (void)url; (void)options;
    return nullptr;
}

LIULI_EXPORT void __cdecl InternalWh_FreeUrlContent(void* mod, const void* content) {
    (void)mod; (void)content;
}

// ---------------------------------------------------------------------------
// Lifecycle entry points (called from LiuliIsle via CreateRemoteThread)
// ---------------------------------------------------------------------------

static bool EnsureModLoaded() {
    if (g_mod) return true;
    WCHAR dir[1024];
    GetBaseDir(dir, 1024);
    WCHAR path[1120];

    wsprintfW(path, L"%s\\libunwind.whl", dir);
    HMODULE hUnwind = LoadLibraryW(path);
    if (g_debugLog) LogFmt(L"load", L"libunwind.whl = %p (err %lu)", hUnwind, hUnwind ? 0UL : GetLastError());

    wsprintfW(path, L"%s\\libc++.whl", dir);
    HMODULE hCxx = LoadLibraryW(path);
    if (g_debugLog) LogFmt(L"load", L"libc++.whl = %p (err %lu)", hCxx, hCxx ? 0UL : GetLastError());

    wsprintfW(path, L"%s\\taskbar-styler.dll", dir);
    g_mod = LoadLibraryExW(path, nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!g_mod) {
        LogFmt(L"load", L"taskbar-styler.dll failed: %s (err %lu)", path, GetLastError());
        return false;
    }
    g_WhModInit = (WhModInitFn)GetProcAddress(g_mod, "_Z10Wh_ModInitv");
    g_WhModAfterInit = (WhModAfterInitFn)GetProcAddress(g_mod, "_Z15Wh_ModAfterInitv");
    g_WhModUninit = (WhModUninitFn)GetProcAddress(g_mod, "_Z12Wh_ModUninitv");
    g_WhModSettingsChanged = (WhModSettingsChangedFn)GetProcAddress(g_mod, "_Z21Wh_ModSettingsChangedv");
    if (!g_WhModInit || !g_WhModAfterInit || !g_WhModUninit || !g_WhModSettingsChanged) {
        LogFmt(L"load", L"missing exports (init=%p after=%p uninit=%p changed=%p)",
               g_WhModInit, g_WhModAfterInit, g_WhModUninit, g_WhModSettingsChanged);
        return false;
    }
    LogFmt(L"load", L"taskbar-styler.dll loaded at %p", g_mod);
    return true;
}

LIULI_EXPORT DWORD WINAPI LiuliTaskbar_Start(LPVOID) {
    AcquireSRWLockExclusive(&g_lifecycleLock);
    if (g_modStarted) {
        ReleaseSRWLockExclusive(&g_lifecycleLock);
        return 1;
    }
    g_modInitThread = GetCurrentThreadId();
    LogFmt(L"start", L"starting (pid %lu)", GetCurrentProcessId());
    LoadConfig();
    if (!g_mhReady) {
        MH_STATUS st = MH_Initialize();
        if (st != MH_OK && st != MH_ERROR_ALREADY_INITIALIZED) {
            LogFmt(L"start", L"MH_Initialize failed: %d", (int)st);
            ReleaseSRWLockExclusive(&g_lifecycleLock);
            return 0;
        }
        g_mhReady = true;
    }
    if (!EnsureModLoaded()) {
        ReleaseSRWLockExclusive(&g_lifecycleLock);
        return 0;
    }
    BOOL ok = g_WhModInit();
    if (!ok) {
        LogFmt(L"start", L"Wh_ModInit returned FALSE");
        ReleaseSRWLockExclusive(&g_lifecycleLock);
        return 0;
    }
    MH_STATUS st = MH_EnableHook(MH_ALL_HOOKS);
    LogFmt(L"start", L"hooks enabled = %d", (int)st);
    g_WhModAfterInit();
    g_modStarted = true;
    LogFmt(L"start", L"started");
    ReleaseSRWLockExclusive(&g_lifecycleLock);
    return 1;
}

LIULI_EXPORT DWORD WINAPI LiuliTaskbar_Reload(LPVOID) {
    AcquireSRWLockExclusive(&g_lifecycleLock);
    if (!g_modStarted || !g_WhModSettingsChanged) {
        ReleaseSRWLockExclusive(&g_lifecycleLock);
        return 0;
    }
    LoadConfig();
    g_WhModSettingsChanged();
    LogFmt(L"reload", L"settings reloaded");
    ReleaseSRWLockExclusive(&g_lifecycleLock);
    return 1;
}

LIULI_EXPORT DWORD WINAPI LiuliTaskbar_Stop(LPVOID) {
    AcquireSRWLockExclusive(&g_lifecycleLock);
    if (!g_modStarted) {
        ReleaseSRWLockExclusive(&g_lifecycleLock);
        return 1;
    }
    LogFmt(L"stop", L"stopping");
    if (g_WhModUninit) g_WhModUninit();
    int removed = 0;
    for (int i = 0; i < g_hookCount; ++i) {
        void* target = g_hookTargets[i];
        MH_STATUS ds = MH_DisableHook(target);
        MH_STATUS rs = MH_RemoveHook(target);
        if (g_debugLog) LogFmt(L"stop", L"hook %p disable=%d remove=%d", target, (int)ds, (int)rs);
        if (rs == MH_OK) ++removed;
    }
    g_hookCount = 0;
    LogFmt(L"stop", L"hooks removed: %d", removed);
    g_modStarted = false;
    ReleaseSRWLockExclusive(&g_lifecycleLock);
    return 1;
}

BOOL APIENTRY DllMain(HMODULE hModule, DWORD reason, LPVOID reserved) {
    (void)reserved;
    if (reason == DLL_PROCESS_ATTACH) {
        g_self = hModule;
        DisableThreadLibraryCalls(hModule);
    }
    return TRUE;
}
