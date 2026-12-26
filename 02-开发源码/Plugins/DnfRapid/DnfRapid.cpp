// DnfRapid.dll：按鍵連發（抽自 dof100service console-v4.2 DnfDebug 內輔連發引擎，保留出處）。
// 物理鍵由同目錄 RapidInputHelper.exe 用 Raw Input 讀取、共享記憶體傳入；
// 按住已啟用鍵時每 IntervalMs 補發一次按下 HoldMs→彈起，松開即停。
// 設定 dnfrapid.ini [RapidFire] Enabled / Keys=虛擬鍵碼逗號分隔 / IntervalMs / HoldMs，改完重進遊戲生效。
// 暫停：遊戲非前台、輸入法組字中。合成事件回顯過濾，不自己觸發自己。
#include <windows.h>
#include <imm.h>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cwchar>

namespace {
#pragma pack(push, 1)
struct RapidShared {
    volatile LONG magic, seq, heartbeat;
    volatile LONG state[256];
    volatile LONG events[256];
};
#pragma pack(pop)
constexpr LONG kMagic = 0x52494431;

HMODULE g_module;
wchar_t g_dir[MAX_PATH];
bool g_enabled = true;
bool g_keys[256];
int g_interval = 40, g_hold = 20;
volatile LONG g_phys[256];
RapidShared* g_shared;
HANDLE g_map;
LONG g_seq_seen;
DWORD g_echo_tick[256];
bool g_echo_down[256];

void Log(const char* text) {
    wchar_t path[MAX_PATH];
    swprintf_s(path, L"%ls\\dnfrapid-%lu.log", g_dir, GetCurrentProcessId());
    HANDLE f = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ, nullptr, OPEN_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (f == INVALID_HANDLE_VALUE) return;
    char line[512];
    int n = sprintf_s(line, "%s\r\n", text);
    DWORD w; WriteFile(f, line, n, &w, nullptr);
    CloseHandle(f);
}

void LoadConfig() {
    wchar_t ini[MAX_PATH];
    swprintf_s(ini, L"%ls\\dnfrapid.ini", g_dir);
    g_enabled = GetPrivateProfileIntW(L"RapidFire", L"Enabled", 1, ini) != 0;
    g_interval = GetPrivateProfileIntW(L"RapidFire", L"IntervalMs", 40, ini);
    g_hold = GetPrivateProfileIntW(L"RapidFire", L"HoldMs", 20, ini);
    if (g_interval < 10) g_interval = 10;
    if (g_hold < 5) g_hold = 5;
    if (g_hold >= g_interval) g_hold = g_interval / 2;
    wchar_t keys[1024] = {};
    GetPrivateProfileStringW(L"RapidFire", L"Keys", L"88", keys, 1024, ini); // 預設 X
    for (wchar_t* p = keys; *p;) {
        long vk = wcstol(p, &p, 10);
        if (vk > 7 && vk < 255) g_keys[vk] = true;
        while (*p == L',' || *p == L' ') ++p;
        if (!*p) break;
    }
    char buf[256];
    sprintf_s(buf, "rapid config enabled=%d interval=%d hold=%d", g_enabled, g_interval, g_hold);
    Log(buf);
}

bool IsEcho(unsigned vk, bool down) {
    return g_echo_down[vk] == down && (int)(GetTickCount() - g_echo_tick[vk]) < 120;
}

void PollShared() {
    if (!g_shared) {
        wchar_t name[64];
        swprintf_s(name, L"Local\\DNF100RapidInputV1-%lu", GetCurrentProcessId());
        g_map = OpenFileMappingW(FILE_MAP_READ, FALSE, name);
        if (g_map) g_shared = (RapidShared*)MapViewOfFile(g_map, FILE_MAP_READ, 0, 0, sizeof(RapidShared));
        if (!g_shared) return;
    }
    if (g_shared->magic != kMagic) return;
    LONG cur = g_shared->seq;
    if (g_seq_seen == 0) { g_seq_seen = cur; return; }
    LONG n = cur - g_seq_seen;
    if (n > 256) n = 256;
    for (LONG s = cur - n + 1; s <= cur; ++s) {
        LONG ev = g_shared->events[(s - 1) & 255];
        unsigned vk = ev & 0xFF;
        bool down = (ev & 0x100) != 0;
        if (vk >= 256 || IsEcho(vk, down)) continue;
        InterlockedExchange(&g_phys[vk], down ? 1 : 0);
    }
    g_seq_seen = cur;
    if ((LONG)(GetTickCount() - (DWORD)g_shared->heartbeat) > 3000)
        for (int vk = 0; vk < 256; ++vk) InterlockedExchange(&g_phys[vk], 0);
}

bool ExtKey(int vk) {
    switch (vk) {
    case VK_LEFT: case VK_RIGHT: case VK_UP: case VK_DOWN:
    case VK_HOME: case VK_END: case VK_PRIOR: case VK_NEXT:
    case VK_INSERT: case VK_DELETE: case VK_DIVIDE: case VK_NUMLOCK:
    case VK_RCONTROL: case VK_RMENU: return true;
    default: return false;
    }
}

void SendKey(int vk, bool down) {
    INPUT in{};
    in.type = INPUT_KEYBOARD;
    in.ki.wVk = (WORD)vk;
    in.ki.wScan = (WORD)MapVirtualKeyW(vk, MAPVK_VK_TO_VSC);
    DWORD f = down ? 0 : KEYEVENTF_KEYUP;
    if (in.ki.wScan && ExtKey(vk)) f |= KEYEVENTF_EXTENDEDKEY;
    in.ki.dwFlags = f;
    g_echo_down[vk] = down;
    g_echo_tick[vk] = GetTickCount();
    SendInput(1, &in, sizeof(in));
}

bool ImeComposing() {
    HWND fg = GetForegroundWindow();
    if (!fg) return false;
    DWORD pid = 0;
    GetWindowThreadProcessId(fg, &pid);
    if (pid != GetCurrentProcessId()) return true; // 非前台也暫停
    HIMC h = ImmGetContext(fg);
    if (!h) return false;
    LONG len = ImmGetCompositionStringW(h, GCS_COMPSTR, nullptr, 0);
    ImmReleaseContext(fg, h);
    return len > 0;
}

DWORD WINAPI Worker(LPVOID) {
    LoadConfig();
    // 拉起同目錄助手
    wchar_t exe[MAX_PATH], cmd[MAX_PATH + 64];
    swprintf_s(exe, L"%ls\\RapidInputHelper.exe", g_dir);
    swprintf_s(cmd, L"\"%ls\" --parent %lu", exe, GetCurrentProcessId());
    STARTUPINFOW si{sizeof(si)};
    PROCESS_INFORMATION pi{};
    if (CreateProcessW(exe, cmd, nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, g_dir, &si, &pi)) {
        CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
        Log("rapid helper launched");
    } else {
        Log("rapid helper launch FAILED (missing RapidInputHelper.exe?)");
    }
    static DWORD next_at[256], release_at[256];
    static bool synth_down[256], seen_up[256];
    for (;;) {
        Sleep(4);
        PollShared();
        bool live = g_enabled && !ImeComposing();
        DWORD now = GetTickCount();
        for (int vk = 8; vk < 255; ++vk) {
            if (!g_keys[vk]) continue;
            bool phys = g_phys[vk] != 0;
            if (!phys) seen_up[vk] = true;
            if (!live || !phys || !seen_up[vk]) {
                if (synth_down[vk]) { SendKey(vk, false); synth_down[vk] = false; }
                if (!phys) { next_at[vk] = 0; release_at[vk] = 0; }
                continue;
            }
            if (synth_down[vk] && (int)(now - release_at[vk]) >= 0) {
                SendKey(vk, false);
                synth_down[vk] = false;
                next_at[vk] = now + (g_interval - g_hold);
            } else if (!synth_down[vk] && next_at[vk] && (int)(now - next_at[vk]) >= 0) {
                SendKey(vk, true);
                synth_down[vk] = true;
                release_at[vk] = now + g_hold;
            } else if (!next_at[vk]) {
                next_at[vk] = now + g_interval; // 第一次物理按下先正常生效
            }
        }
    }
    return 0;
}

bool HostIsDnf() {
    wchar_t exe[MAX_PATH * 2] = {};
    GetModuleFileNameW(nullptr, exe, MAX_PATH * 2 - 1);
    const wchar_t* name = wcsrchr(exe, L'\\');
    return _wcsicmp(name ? name + 1 : exe, L"DNF.exe") == 0;
}
} // namespace

extern "C" __declspec(dllexport) LRESULT CALLBACK DnfDebugGetMsgHook(int code, WPARAM w, LPARAM l) {
    return CallNextHookEx(nullptr, code, w, l);
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = module;
        DisableThreadLibraryCalls(module);
        GetModuleFileNameW(module, g_dir, MAX_PATH);
        wchar_t* slash = wcsrchr(g_dir, L'\\');
        if (slash) *slash = 0;
        if (HostIsDnf()) {
            HMODULE pinned;
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                reinterpret_cast<LPCWSTR>(&Worker), &pinned);
            if (HANDLE t = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr)) CloseHandle(t);
        }
    }
    return TRUE;
}
