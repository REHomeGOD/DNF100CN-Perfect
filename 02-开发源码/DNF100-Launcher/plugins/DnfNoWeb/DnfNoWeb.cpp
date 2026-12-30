// DnfNoWeb.dll：擋掉客戶端自己開的官網頁面。
//   1. 遊戲內嵌網頁（每天 12 點彈出的官網廣告視窗）：客戶端以 OleCreate 建立，全程式只有這一個用途。
//      回報失敗後，客戶端走它原本就有的「建立失敗」處理，視窗不會出現。
//   2. 用系統瀏覽器開 http/https 網址（小醬油、幸運勇士等圖示）：不開，回報成功。
// 只換 DNF.exe 匯入表裡的函式位址，不改任何程式碼段；遊戲本身的活動視窗不經過這兩條路，不受影響。
#include <windows.h>
#include <algorithm>
#include <shellapi.h>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cwchar>

namespace {
HMODULE g_module;
HANDLE g_log = INVALID_HANDLE_VALUE;

void Log(const char* format, ...) {
    if (g_log == INVALID_HANDLE_VALUE) return;
    char text[512];
    SYSTEMTIME t;
    GetLocalTime(&t);
    int n = snprintf(text, sizeof(text), "%02u:%02u:%02u ", t.wHour, t.wMinute, t.wSecond);
    va_list args;
    va_start(args, format);
    const int body = vsnprintf(text + n, sizeof(text) - n - 2, format, args);
    va_end(args);
    if (body > 0) n = std::min(n + body, static_cast<int>(sizeof(text)) - 3);
    text[n++] = '\r';
    text[n++] = '\n';
    DWORD written;
    WriteFile(g_log, text, n, &written, nullptr);
}

bool IsWeb(const wchar_t* s) {
    return s && (_wcsnicmp(s, L"http://", 7) == 0 || _wcsnicmp(s, L"https://", 8) == 0);
}
// 有的呼叫是「瀏覽器程式 + 網址參數」。
bool HasWeb(const wchar_t* s) { return s && (wcsstr(s, L"http://") || wcsstr(s, L"https://")); }

// 網址的 ? 後面可能帶登入憑證，日誌只記到 ? 之前。
void LogBlocked(const char* what, const wchar_t* url) {
    char text[200] = {};
    int i = 0;
    for (; url && url[i] && url[i] != L'?' && url[i] != L'#' && i < 180; ++i)
        text[i] = url[i] < 128 ? static_cast<char>(url[i]) : '.';
    Log("blocked %s %s", what, text);
}

using ShellExecuteWFn = HINSTANCE(WINAPI*)(HWND, LPCWSTR, LPCWSTR, LPCWSTR, LPCWSTR, INT);
using ShellExecuteExWFn = BOOL(WINAPI*)(SHELLEXECUTEINFOW*);
ShellExecuteWFn g_shellExecute;
ShellExecuteExWFn g_shellExecuteEx;

HINSTANCE WINAPI NoWebShellExecute(HWND w, LPCWSTR verb, LPCWSTR file, LPCWSTR args, LPCWSTR dir, INT show) {
    if (IsWeb(file) || HasWeb(args)) {
        LogBlocked("browser", IsWeb(file) ? file : wcsstr(args, L"http"));
        return reinterpret_cast<HINSTANCE>(static_cast<INT_PTR>(33)); // 大於 32 即成功
    }
    return g_shellExecute(w, verb, file, args, dir, show);
}
BOOL WINAPI NoWebShellExecuteEx(SHELLEXECUTEINFOW* info) {
    if (info && (IsWeb(info->lpFile) || HasWeb(info->lpParameters))) {
        LogBlocked("browser", IsWeb(info->lpFile) ? info->lpFile : wcsstr(info->lpParameters, L"http"));
        info->hInstApp = reinterpret_cast<HINSTANCE>(static_cast<INT_PTR>(33));
        info->hProcess = nullptr;
        return TRUE;
    }
    return g_shellExecuteEx(info);
}
HRESULT WINAPI NoWebOleCreate(const void*, const void*, DWORD, void*, void*, void*, void** object) {
    if (object) *object = nullptr;
    Log("blocked embedded page");
    return E_FAIL;
}

bool Swap(void** slot, void* replacement) {
    DWORD old;
    if (!VirtualProtect(slot, sizeof(*slot), PAGE_READWRITE, &old)) return false;
    InterlockedExchangePointer(slot, replacement);
    DWORD ignored;
    VirtualProtect(slot, sizeof(*slot), old, &ignored);
    return true;
}

// call、slot 是 38.9.12.0（timestamp 628B6D7A）的位置，只在依名稱找不到時備用。
const struct { const char* name; uint32_t call, slot; } kTargets[3] = {
    {"ShellExecuteW", 0x1C2560, 0x5E52AC0},
    {"ShellExecuteExW", 0x23A5FBA, 0x5E52AA0},
    {"OleCreate", 0x4944E58, 0x5E53410},
};
int Hook(int k, void** slot) {
    void* replacement = reinterpret_cast<void*>(&NoWebOleCreate);
    if (k == 0) {
        g_shellExecute = reinterpret_cast<ShellExecuteWFn>(*slot);
        replacement = reinterpret_cast<void*>(&NoWebShellExecute);
    } else if (k == 1) {
        g_shellExecuteEx = reinterpret_cast<ShellExecuteExWFn>(*slot);
        replacement = reinterpret_cast<void*>(&NoWebShellExecuteEx);
    }
    return Swap(slot, replacement) ? 1 << k : 0;
}

// 依名稱在匯入表找位址，換版本的 DNF.exe 也能用；找不到就不動。
int Install(uint8_t* base) {
    const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return 0;
    const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE || nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC) return 0;
    const DWORD image = nt->OptionalHeader.SizeOfImage;
    const DWORD table = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_IMPORT].VirtualAddress;
    int done = 0;
    if (table && table < image) for (auto* d = reinterpret_cast<const IMAGE_IMPORT_DESCRIPTOR*>(base + table); d->Name && d->Name < image; ++d) {
        if (!d->OriginalFirstThunk || d->OriginalFirstThunk >= image || d->FirstThunk >= image) continue;
        const auto* names = reinterpret_cast<const IMAGE_THUNK_DATA64*>(base + d->OriginalFirstThunk);
        void** slots = reinterpret_cast<void**>(base + d->FirstThunk);
        for (int i = 0; names[i].u1.AddressOfData; ++i) {
            if (IMAGE_SNAP_BY_ORDINAL64(names[i].u1.Ordinal) || names[i].u1.AddressOfData >= image) continue;
            const char* name = reinterpret_cast<const IMAGE_IMPORT_BY_NAME*>(base + names[i].u1.AddressOfData)->Name;
            if (!slots[i]) continue;
            for (int k = 0; k < 3; ++k)
                if (strcmp(name, kTargets[k].name) == 0) done |= Hook(k, &slots[i]);
        }
    }
    // 有的 DNF.exe 匯入表被加殼改寫，依名稱找不到：核對呼叫處確實是「call [該位址]」後，用已知位置。
    if (nt->FileHeader.TimeDateStamp != 0x628B6D7A || image <= 0x5E53418) return done;
    for (int k = 0; k < 3; ++k) {
        if (done & 1 << k) continue;
        const uint8_t* call = base + kTargets[k].call;
        int32_t offset;
        memcpy(&offset, call + 2, sizeof(offset));
        if (call[0] != 0xFF || call[1] != 0x15 || kTargets[k].call + 6 + offset != kTargets[k].slot) continue;
        void** slot = reinterpret_cast<void**>(base + kTargets[k].slot);
        if (*slot) done |= Hook(k, slot);
    }
    return done;
}

DWORD WINAPI Boot(void*) {
    wchar_t dir[MAX_PATH * 2] = {}, path[MAX_PATH * 2 + 40];
    GetModuleFileNameW(g_module, dir, MAX_PATH * 2 - 1);
    if (wchar_t* slash = wcsrchr(dir, L'\\')) *slash = 0;
    swprintf_s(path, L"%ls\\dnfnoweb-%lu.log", dir, GetCurrentProcessId());
    g_log = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    int done = 0;
    __try { done = Install(reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr))); }
    __except (EXCEPTION_EXECUTE_HANDLER) { Log("import table unreadable"); }
    Log("installed browser=%d browserEx=%d embedded=%d", done & 1, done >> 1 & 1, done >> 2 & 1);
    return 0;
}

bool HostIsDnf() {
    wchar_t exe[MAX_PATH * 2] = {};
    GetModuleFileNameW(nullptr, exe, MAX_PATH * 2 - 1);
    const wchar_t* name = wcsrchr(exe, L'\\');
    return _wcsicmp(name ? name + 1 : exe, L"DNF.exe") == 0;
}
}

// 登入器用一次性 WH_GETMESSAGE 鉤子載入本 DLL，過程本身不做事。
extern "C" __declspec(dllexport) LRESULT CALLBACK DnfDebugGetMsgHook(int code, WPARAM w, LPARAM l) {
    return CallNextHookEx(nullptr, code, w, l);
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = module;
        DisableThreadLibraryCalls(module);
        if (HostIsDnf()) {
            // 函式位址已換進遊戲，本 DLL 不能再被卸載。
            HMODULE pinned;
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                reinterpret_cast<LPCWSTR>(&Boot), &pinned);
            if (HANDLE thread = CreateThread(nullptr, 0, Boot, nullptr, 0, nullptr)) CloseHandle(thread);
        }
    }
    return TRUE;
}
