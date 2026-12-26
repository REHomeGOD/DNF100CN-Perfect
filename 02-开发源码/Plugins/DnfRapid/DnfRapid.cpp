// DnfRapid.dll：按鍵連發（抽自 dof100service console-v4.2 DnfDebug 內輔連發引擎，保留出處）。
// 物理鍵由同目錄 RapidInputHelper.exe 用 Raw Input 讀取、共享記憶體傳入；
// 按住已啟用鍵時每 IntervalMs 補發一次按下 HoldMs→彈起，松開即停。
// 遊戲內窗口：左上「連發」按鈕或 End 開關，點鍵位/總開關/間隔，保存寫回 ini 立即生效。
// 設定 dnfrapid.ini [RapidFire] Enabled / Keys=虛擬鍵碼逗號分隔 / IntervalMs / HoldMs，改完重進遊戲生效。
// 暫停：遊戲非前台、輸入法組字中。合成事件回顯過濾，不自己觸發自己。
#include <windows.h>
#include <imm.h>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cwchar>
#include <algorithm>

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

DWORD WINAPI UiThread(LPVOID);
volatile LONG g_ui_open;
DWORD WINAPI Worker(LPVOID) {
    LoadConfig();
    if (HANDLE u = CreateThread(nullptr, 0, UiThread, nullptr, 0, nullptr)) CloseHandle(u);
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
        bool live = g_enabled && !g_ui_open && !ImeComposing();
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

// ---- 遊戲內連發設定窗口（鍵盤佈局座標借 dof console-v4.2 RapidUi.h，獨立 GDI 繪製）----
HWND g_btn_hwnd, g_panel_hwnd;
bool g_draft[256];
bool g_draft_enabled = true;
int g_draft_interval = 40;
struct UiKey { int vk, x, y, w; const wchar_t* label; };
UiKey g_uikeys[96];
int g_uikey_count;
bool g_uikeys_ready;
const int PW = 690, PH = 410;

bool KeyAllowed(int vk) {
    switch (vk) {
    case VK_ESCAPE: case VK_TAB: case VK_CAPITAL: case VK_RETURN:
    case VK_LSHIFT: case VK_RSHIFT: case VK_LCONTROL: case VK_RCONTROL:
    case VK_LMENU: case VK_RMENU: case VK_SPACE: case VK_BACK:
        return false;
    default: return vk > 7 && vk < 255;
    }
}
void BuildUiKeys() {
    if (g_uikeys_ready) return;
    g_uikeys_ready = true;
    auto add = [&](int vk, const wchar_t* label, int w, int& x, int y) {
        UiKey& k = g_uikeys[g_uikey_count++];
        k.vk = vk; k.x = x; k.y = y; k.w = w; k.label = label; x += w + 3;
    };
    static const wchar_t* fl[12] = {L"F1",L"F2",L"F3",L"F4",L"F5",L"F6",L"F7",L"F8",L"F9",L"F10",L"F11",L"F12"};
    static const wchar_t* dl[10] = {L"1",L"2",L"3",L"4",L"5",L"6",L"7",L"8",L"9",L"0"};
    static const wchar_t* ql[12] = {L"Q",L"W",L"E",L"R",L"T",L"Y",L"U",L"I",L"O",L"P",L"[",L"]"};
    static const wchar_t* al[11] = {L"A",L"S",L"D",L"F",L"G",L"H",L"J",L"K",L"L",L";",L"'"};
    static const wchar_t* zl[10] = {L"Z",L"X",L"C",L"V",L"B",L"N",L"M",L",",L".",L"/"};
    int x, y;
    y = 74; x = 16; add(VK_ESCAPE, L"Esc", 40, x, y); x += 8;
    for (int i = 0; i < 12; ++i) add(VK_F1 + i, fl[i], 32, x, y);
    y = 106; x = 16; add(VK_OEM_3, L"`", 32, x, y);
    for (int i = 0; i < 10; ++i) add('1' + i, dl[i], 32, x, y);
    add(VK_OEM_MINUS, L"-", 32, x, y); add(VK_OEM_PLUS, L"=", 32, x, y);
    x += 6; add(VK_BACK, L"Backspace", 72, x, y);
    y = 138; x = 16; add(VK_TAB, L"Tab", 52, x, y); x += 6;
    const int qv[12] = {'Q','W','E','R','T','Y','U','I','O','P',VK_OEM_4,VK_OEM_6};
    for (int i = 0; i < 12; ++i) add(qv[i], ql[i], 32, x, y);
    x += 6; add(VK_OEM_5, L"\\", 54, x, y);
    y = 170; x = 16; add(VK_CAPITAL, L"Caps", 68, x, y); x += 6;
    const int av[11] = {'A','S','D','F','G','H','J','K','L',VK_OEM_1,VK_OEM_7};
    for (int i = 0; i < 11; ++i) add(av[i], al[i], 32, x, y);
    x += 6; add(VK_RETURN, L"Enter", 82, x, y);
    y = 202; x = 16; add(VK_LSHIFT, L"Shift", 88, x, y); x += 6;
    const int zv[10] = {'Z','X','C','V','B','N','M',VK_OEM_COMMA,VK_OEM_PERIOD,VK_OEM_2};
    for (int i = 0; i < 10; ++i) add(zv[i], zl[i], 32, x, y);
    x += 6; add(VK_RSHIFT, L"Shift", 80, x, y);
    x = 593; add(VK_UP, L"^", 32, x, y);
    y = 234; x = 16;
    add(VK_LCONTROL, L"Ctrl", 56, x, y); add(VK_LMENU, L"Alt", 56, x, y);
    add(VK_SPACE, L"Space", 210, x, y);
    add(VK_RMENU, L"Alt", 56, x, y); add(VK_RCONTROL, L"Ctrl", 56, x, y);
    x = 558; add(VK_LEFT, L"<", 32, x, y); add(VK_DOWN, L"v", 32, x, y); add(VK_RIGHT, L">", 32, x, y);
}
void FillRectC(HDC dc, int x, int y, int w, int h, COLORREF c) {
    RECT r{x, y, x + w, y + h};
    HBRUSH b = CreateSolidBrush(c); FillRect(dc, &r, b); DeleteObject(b);
}
void DrawTextC(HDC dc, int x, int y, int w, int h, const wchar_t* s, COLORREF c, UINT fmt = DT_LEFT) {
    RECT r{x, y, x + w, y + h};
    SetTextColor(dc, c); SetBkMode(dc, TRANSPARENT);
    DrawTextW(dc, s, -1, &r, fmt | DT_SINGLELINE | DT_VCENTER);
}
HWND GameWindow() {
    HWND fg = GetForegroundWindow();
    DWORD pid = 0;
    if (fg) GetWindowThreadProcessId(fg, &pid);
    if (fg && pid == GetCurrentProcessId() && fg != g_btn_hwnd && fg != g_panel_hwnd) return fg;
    return nullptr;
}
void SaveConfig() {
    wchar_t ini[MAX_PATH];
    swprintf_s(ini, L"%ls\\dnfrapid.ini", g_dir);
    wchar_t keys[1024] = {}; size_t used = 0;
    for (int vk = 8; vk < 255; ++vk) if (g_draft[vk]) {
        int n = swprintf_s(keys + used, 1024 - used, used ? L",%d" : L"%d", vk);
        if (n > 0) used += n;
    }
    wchar_t buf[32];
    WritePrivateProfileStringW(L"RapidFire", L"Enabled", g_draft_enabled ? L"1" : L"0", ini);
    WritePrivateProfileStringW(L"RapidFire", L"Keys", keys, ini);
    swprintf_s(buf, L"%d", g_draft_interval);
    WritePrivateProfileStringW(L"RapidFire", L"IntervalMs", buf, ini);
    swprintf_s(buf, L"%d", g_draft_interval / 2);
    WritePrivateProfileStringW(L"RapidFire", L"HoldMs", buf, ini);
    memcpy(g_keys, g_draft, sizeof(g_keys));
    g_enabled = g_draft_enabled;
    g_interval = g_draft_interval;
    g_hold = g_draft_interval / 2;
    Log("rapid settings saved from in-game window");
}
void TogglePanel(bool show) {
    if (show) {
        memcpy(g_draft, g_keys, sizeof(g_draft));
        g_draft_enabled = g_enabled;
        g_draft_interval = g_interval;
        HWND game = GameWindow();
        int x = 200, y = 150;
        if (game) {
            RECT c{}; POINT o{}; GetClientRect(game, &c); ClientToScreen(game, &o);
            x = o.x + std::max(0L, (c.right - PW) / 2);
            y = o.y + std::max(0L, (c.bottom - PH) / 2);
        }
        SetWindowPos(g_panel_hwnd, HWND_TOPMOST, x, y, PW, PH, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        InterlockedExchange(&g_ui_open, 1);
        InvalidateRect(g_panel_hwnd, nullptr, FALSE);
    } else {
        ShowWindow(g_panel_hwnd, SW_HIDE);
        InterlockedExchange(&g_ui_open, 0);
    }
    if (g_btn_hwnd) InvalidateRect(g_btn_hwnd, nullptr, FALSE);
}
void PaintPanel(HDC dc) {
    BuildUiKeys();
    FillRectC(dc, 0, 0, PW, PH, RGB(24, 20, 18));
    FillRectC(dc, 0, 0, PW, 30, RGB(40, 32, 24));
    DrawTextC(dc, 0, 0, PW, 30, L"按鍵連發設定", RGB(240, 200, 110), DT_CENTER);
    DrawTextC(dc, PW - 34, 0, 34, 30, L"X", RGB(240, 200, 110), DT_CENTER);
    wchar_t buf[128];
    swprintf_s(buf, L"總開關：%ls（點此切換）    間隔：%d ms  [-] [+]", g_draft_enabled ? L"開" : L"關", g_draft_interval);
    DrawTextC(dc, 16, 36, PW - 32, 26, buf, g_draft_enabled ? RGB(150, 230, 150) : RGB(200, 120, 120));
    for (int i = 0; i < g_uikey_count; ++i) {
        const UiKey& k = g_uikeys[i];
        bool allowed = KeyAllowed(k.vk);
        bool on = allowed && g_draft[k.vk];
        COLORREF bg = !allowed ? RGB(90, 88, 84) : on ? RGB(244, 226, 128) : RGB(52, 48, 44);
        COLORREF fg = !allowed ? RGB(140, 138, 132) : on ? RGB(45, 35, 10) : RGB(220, 214, 200);
        FillRectC(dc, k.x, k.y, k.w, 26, bg);
        DrawTextC(dc, k.x, k.y, k.w, 26, k.label, fg, DT_CENTER);
    }
    int n = 0;
    for (int vk = 8; vk < 255; ++vk) if (g_draft[vk]) ++n;
    swprintf_s(buf, L"已啟用 %d 個鍵，點鍵位切換，保存後立即生效", n);
    DrawTextC(dc, 16, 276, PW - 32, 24, buf, RGB(240, 200, 110));
    DrawTextC(dc, 16, 302, PW - 32, 24, L"按住啟用鍵連發，松開停止；窗口打開、聊天組字、失焦時暫停", RGB(170, 164, 150));
    const wchar_t* btns[3] = {L"全部關閉", L"保存", L"取消"};
    for (int i = 0; i < 3; ++i) {
        int x = 350 + i * 108;
        FillRectC(dc, x, 344, 100, 36, i == 1 ? RGB(24, 90, 170) : RGB(52, 48, 44));
        DrawTextC(dc, x, 344, 100, 36, btns[i], RGB(240, 230, 210), DT_CENTER);
    }
}
LRESULT CALLBACK PanelProc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_PAINT) {
        PAINTSTRUCT ps; HDC dc = BeginPaint(h, &ps);
        HDC mem = CreateCompatibleDC(dc);
        HBITMAP bmp = CreateCompatibleBitmap(dc, PW, PH);
        HGDIOBJ old = SelectObject(mem, bmp);
        PaintPanel(mem);
        BitBlt(dc, 0, 0, PW, PH, mem, 0, 0, SRCCOPY);
        SelectObject(mem, old); DeleteObject(bmp); DeleteDC(mem);
        EndPaint(h, &ps);
        return 0;
    }
    if (m == WM_ERASEBKGND) return 1;
    if (m == WM_MOUSEACTIVATE) return MA_NOACTIVATE;
    if (m == WM_LBUTTONDOWN) {
        int x = (short)LOWORD(l), y = (short)HIWORD(l);
        if (y < 30) {
            if (x >= PW - 34) TogglePanel(false);
            else { ReleaseCapture(); SendMessageW(h, WM_NCLBUTTONDOWN, HTCAPTION, 0); }
            return 0;
        }
        if (y >= 36 && y < 62) {
            if (x < 240) g_draft_enabled = !g_draft_enabled;
            else if (x >= 430 && x < 490) g_draft_interval = std::max(10, g_draft_interval - 10);
            else if (x >= 490 && x < 550) g_draft_interval = std::min(200, g_draft_interval + 10);
            InvalidateRect(h, nullptr, FALSE);
            return 0;
        }
        BuildUiKeys();
        for (int i = 0; i < g_uikey_count; ++i) {
            const UiKey& k = g_uikeys[i];
            if (x >= k.x && x < k.x + k.w && y >= k.y && y < k.y + 26) {
                if (KeyAllowed(k.vk)) g_draft[k.vk] = !g_draft[k.vk];
                InvalidateRect(h, nullptr, FALSE);
                return 0;
            }
        }
        if (y >= 344 && y < 380) {
            if (x >= 350 && x < 450) memset(g_draft, 0, sizeof(g_draft));
            else if (x >= 458 && x < 558) { SaveConfig(); TogglePanel(false); return 0; }
            else if (x >= 566 && x < 666) { TogglePanel(false); return 0; }
            InvalidateRect(h, nullptr, FALSE);
        }
        return 0;
    }
    return DefWindowProcW(h, m, w, l);
}
POINT g_btn_down;
bool g_btn_dragged;
LRESULT CALLBACK BtnProc(HWND h, UINT m, WPARAM w, LPARAM l) {
    if (m == WM_PAINT) {
        PAINTSTRUCT ps; HDC dc = BeginPaint(h, &ps);
        FillRectC(dc, 0, 0, 72, 30, g_ui_open ? RGB(24, 90, 170) : RGB(40, 32, 24));
        DrawTextC(dc, 0, 0, 72, 30, g_enabled ? L"連發" : L"連發關", RGB(240, 200, 110), DT_CENTER);
        EndPaint(h, &ps);
        return 0;
    }
    if (m == WM_ERASEBKGND) return 1;
    if (m == WM_MOUSEACTIVATE) return MA_NOACTIVATE;
    if (m == WM_LBUTTONDOWN) {
        GetCursorPos(&g_btn_down); g_btn_dragged = false; SetCapture(h);
        return 0;
    }
    if (m == WM_MOUSEMOVE && (w & MK_LBUTTON)) {
        POINT p; GetCursorPos(&p);
        if (abs(p.x - g_btn_down.x) > 4 || abs(p.y - g_btn_down.y) > 4) g_btn_dragged = true;
        if (g_btn_dragged) {
            RECT r; GetWindowRect(h, &r);
            SetWindowPos(h, HWND_TOPMOST, r.left + p.x - g_btn_down.x, r.top + p.y - g_btn_down.y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
            g_btn_down = p;
        }
        return 0;
    }
    if (m == WM_LBUTTONUP) {
        ReleaseCapture();
        if (!g_btn_dragged) TogglePanel(!g_ui_open);
        return 0;
    }
    return DefWindowProcW(h, m, w, l);
}
DWORD WINAPI UiThread(LPVOID) {
    WNDCLASSW wc{};
    wc.lpfnWndProc = BtnProc; wc.hInstance = g_module; wc.lpszClassName = L"DnfRapidBtn";
    RegisterClassW(&wc);
    wc.lpfnWndProc = PanelProc; wc.lpszClassName = L"DnfRapidPanel";
    RegisterClassW(&wc);
    DWORD ex = WS_EX_TOPMOST | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
    g_btn_hwnd = CreateWindowExW(ex, L"DnfRapidBtn", L"", WS_POPUP, 10, 10, 72, 30, nullptr, nullptr, g_module, nullptr);
    g_panel_hwnd = CreateWindowExW(ex, L"DnfRapidPanel", L"", WS_POPUP, 200, 150, PW, PH, nullptr, nullptr, g_module, nullptr);
    bool end_down = false, placed = false;
    MSG msg;
    for (;;) {
        while (PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
            TranslateMessage(&msg); DispatchMessageW(&msg);
        }
        HWND game = GameWindow();
        if (game) {
            if (!placed) {
                RECT c{}; POINT o{}; GetClientRect(game, &c); ClientToScreen(game, &o);
                SetWindowPos(g_btn_hwnd, HWND_TOPMOST, o.x + 10, o.y + 46, 72, 30, SWP_NOACTIVATE | SWP_SHOWWINDOW);
                placed = true;
            } else if (!IsWindowVisible(g_btn_hwnd)) {
                ShowWindow(g_btn_hwnd, SW_SHOWNOACTIVATE);
            }
            bool end_now = (GetAsyncKeyState(VK_END) & 0x8000) != 0;
            if (end_now && !end_down) TogglePanel(!g_ui_open);
            end_down = end_now;
        } else {
            if (IsWindowVisible(g_btn_hwnd)) ShowWindow(g_btn_hwnd, SW_HIDE);
            if (g_ui_open) TogglePanel(false);
            end_down = false;
        }
        Sleep(30);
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
