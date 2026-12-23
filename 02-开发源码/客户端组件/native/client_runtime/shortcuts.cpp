// 100CN 典藏内辅 · 快捷键格式 4. Win32 settings stay on the worker. Game text uses the frame queue.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include "shortcut_host.h"
#define US100_CLIENT_API_CONSUMER
#include "us100_client_api.h"
#include <d3d9.h>
#include "wide_view.h"
#include <bcrypt.h>
#pragma comment(lib,"bcrypt.lib")
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <wchar.h>
#include <algorithm>
#include <array>
#include <charconv>
#include <string>
#include <vector>

namespace {
HWND previous = nullptr;
ULONGLONG nextPress = 0;

bool Down(int key) { return (GetAsyncKeyState(key) & 0x8000) != 0; }

bool GameReady(HWND window)
{
    if (!window || window != GetForegroundWindow() || !IsWindowVisible(window) ||
        IsIconic(window) || !IsWindowEnabled(window)) return false;
    DWORD pid = 0;
    DWORD thread = GetWindowThreadProcessId(window, &pid);
    if (!thread || pid != GetCurrentProcessId()) return false;
    GUITHREADINFO gui{ sizeof(gui) };
    if (!GetGUIThreadInfo(thread, &gui) || gui.hwndMenuOwner || gui.hwndMoveSize ||
        (gui.hwndCapture && gui.hwndCapture != window) || (gui.flags & GUI_INMENUMODE) ||
        (gui.hwndCaret && IsWindowVisible(gui.hwndCaret))) return false;
    wchar_t cls[64]{};
    if (gui.hwndFocus && IsWindowVisible(gui.hwndFocus) && GetClassNameW(gui.hwndFocus, cls, 64) &&
        (!_wcsicmp(cls, L"Edit") || !_wcsnicmp(cls, L"RichEdit", 8))) return false;
    RECT r{};
    return GetClientRect(window, &r) && r.right >= 480 && r.bottom >= 320;
}

// Small no-activate, click-through notice. Never draw on the game surface.
constexpr wchar_t tipClass[] = L"CN100ShortcutsNoticeV1";
HWND tip = nullptr;
HWND tipOwner = nullptr;
HINSTANCE module = nullptr;
ULONGLONG hideAt = 0;
wchar_t tipText[160]{};
bool warning = false;
int scale = 96;
int Px(int n) { return MulDiv(n, scale, 96); }

LRESULT CALLBACK TipProc(HWND h, UINT msg, WPARAM wp, LPARAM lp)
{
    if (msg == WM_NCHITTEST) return HTTRANSPARENT;
    if (msg == WM_MOUSEACTIVATE) return MA_NOACTIVATE;
    if (msg == WM_ERASEBKGND) return 1;
    if (msg != WM_PAINT) return DefWindowProcW(h, msg, wp, lp);
    PAINTSTRUCT ps{};
    HDC dc = BeginPaint(h, &ps);
    RECT box{};
    GetClientRect(h, &box);
    HBRUSH bg = CreateSolidBrush(RGB(22, 27, 36));
    HBRUSH mark = CreateSolidBrush(warning ? RGB(246, 173, 83) : RGB(81, 215, 171));
    FillRect(dc, &box, bg);
    RECT edge{ 0, 0, Px(4), box.bottom };
    FillRect(dc, &edge, mark);
    HFONT font = CreateFontW(-Px(16), 0, 0, 0, FW_MEDIUM, FALSE, FALSE, FALSE,
        DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
        DEFAULT_PITCH | FF_DONTCARE, L"Microsoft YaHei UI");
    auto old = SelectObject(dc, font);
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, RGB(246, 248, 251));
    InflateRect(&box, -Px(12), 0);
    if (box.bottom > Px(40)) {
        RECT lines = box;
        UINT flags = DT_CENTER | DT_WORDBREAK | DT_NOPREFIX;
        DrawTextW(dc, tipText, -1, &lines, flags | DT_CALCRECT);
        box.top = std::max(0L, (box.bottom - lines.bottom) / 2);
        DrawTextW(dc, tipText, -1, &box, flags);
    } else {
        DrawTextW(dc, tipText, -1, &box, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
    }
    SelectObject(dc, old);
    DeleteObject(font);
    DeleteObject(mark);
    DeleteObject(bg);
    EndPaint(h, &ps);
    return 0;
}

void PumpTip(HWND active)
{
    if (!tip) return;
    MSG m{};
    while (PeekMessageW(&m, tip, 0, 0, PM_REMOVE)) DispatchMessageW(&m);
    if (tipOwner && (active != tipOwner || GetTickCount64() >= hideAt)) {
        ShowWindow(tip, SW_HIDE);
        tipOwner = nullptr;
    }
}

void Notify(HWND owner, const wchar_t* text, bool caution = true)
{
    if (!owner || GetForegroundWindow() != owner) return;
    RECT area{};
    POINT pt{};
    if (!GetClientRect(owner, &area) || !ClientToScreen(owner, &pt)) return;
    if (!tip) {
        WNDCLASSW wc{};
        wc.lpfnWndProc = TipProc;
        wc.hInstance = module;
        wc.lpszClassName = tipClass;
        if (!RegisterClassW(&wc) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) return;
        tip = CreateWindowExW(WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT | WS_EX_LAYERED,
            tipClass, L"", WS_POPUP | WS_DISABLED, 0, 0, 0, 0, nullptr, nullptr, module, nullptr);
        if (!tip) return;
        SetLayeredWindowAttributes(tip, 0, 238, LWA_ALPHA);
    }
    tipOwner = owner;
    warning = caution;
    wcsncpy_s(tipText, text, _TRUNCATE);
    scale = (int)GetDpiForWindow(owner);
    if (scale <= 0 || Px(410) > area.right) scale = 96;
    const bool wide = wcslen(tipText) > 23;
    const int width = wide ? std::min(int(area.right)-20, Px(640)) : Px(410);
    const int height = Px(wide ? 62 : 40);
    hideAt = GetTickCount64() + 1900;
    SetWindowPos(tip, HWND_TOPMOST, pt.x + (area.right - width) / 2,
        pt.y + area.bottom - Px(105) - height, width, height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    InvalidateRect(tip, nullptr, FALSE);
    UpdateWindow(tip);
}

// Flat responses are produced by GameServer.Shortcuts.cs. Only accept fixed
// ASCII status names and a 32-character hexadecimal plan identifier.
bool Field(const char* json, const char* prefix, char* out, size_t cap)
{
    const char* value = strstr(json, prefix);
    if (!value) return false;
    value += strlen(prefix);
    size_t n = strspn(value, "abcdefghijklmnopqrstuvwxyz0123456789");
    if (n == 0 || n >= cap || value[n] != '"') return false;
    memcpy(out, value, n);
    out[n] = 0;
    return true;
}

unsigned Number(const char* json, const char* prefix)
{
    const char* value = strstr(json, prefix);
    return value ? strtoul(value + strlen(prefix), nullptr, 10) : 0;
}

// A stack can contain more than one item. Never substitute the legacy drop
// count for units, or claim zero gold when an older server omits the totals.
bool PickupTotal(const char* json, const char* prefix, unsigned long long& total)
{
    const char* p = strstr(json, prefix);
    if (!p) return false;
    p += strlen(prefix);
    auto parsed = std::from_chars(p, p + strlen(p), total);
    return parsed.ec == std::errc() && (*parsed.ptr == ',' || *parsed.ptr == '}');
}

#include "shortcut_notices.h"
#include "wide_client.h"

// CN 38.9.12.0. The existing frame queue presents the game's level-acceleration
// choice only. The window owns all three controls, saves and network requests.
// C7 retains the original connection. N1 updates the directory label but
// this build normally refreshes the scene's channel type only on a new login.
// Synchronize just that UI property after the local server has returned to
// the public roster. No character selection, connection or click is issued.
namespace RosterChannel {
volatile LONG stage = 0, staleType = 0;
unsigned previous = 0;
ULONGLONG expires = 0, checkAfter = 0;
HWND window = nullptr;
DWORD owner = 0;
using Scene = void* (__fastcall*)();
using Getter = int (__fastcall*)(void*);
using SetType = void (__fastcall*)(void*,int);

void __cdecl Sync(const void*,void*) {
    if (InterlockedCompareExchange(&stage,2,1)!=1) return;
    LONG done = 0;
    InterlockedExchange(&staleType,0);
    __try {
        const auto api=GameNotice::runtime;
        if (api && !InterlockedCompareExchange(&GameNotice::stopping,0,0) &&
            GetTickCount64()<=expires && GetCurrentThreadId()==owner && GetForegroundWindow()==window) {
            const auto base=reinterpret_cast<ULONG_PTR>(api->moduleBase());
            void* scene = base && base==reinterpret_cast<ULONG_PTR>(GetModuleHandleW(nullptr))
                ? reinterpret_cast<Scene>(base+0x02FE0AF0)() : nullptr;
            if (scene && reinterpret_cast<Getter>(base+0x03601800)(scene)==0) {
                int current=reinterpret_cast<Getter>(base+0x02FE0C20)(scene);
                if (previous && current==static_cast<int>(previous))
                    reinterpret_cast<SetType>(base+0x0360B8F0)(scene,22);
                if (current==static_cast<int>(previous) && previous!=0) done=3;
                else if (current==23 || current==45 || current==50 || current==67 || current==68 || current==76 || current==78)
                    InterlockedExchange(&staleType,current);
            }
        }
    } __except (EXCEPTION_EXECUTE_HANDLER) { done=4; }
    InterlockedExchange(&stage,done);
}

void Poll(const ShortcutHostV1& host) {
    const auto status=InterlockedCompareExchange(&stage,0,0);
    if (!GameNotice::runtime || status==4 || status==1 || status==2) return;
    if (status==3) {
        host.log("[roster] public channel confirmed");
        InterlockedExchange(&stage,0);
    }
    const auto now=GetTickCount64();
    if (now<checkAfter) return;
    const auto stale=InterlockedCompareExchange(&staleType,0,0);
    checkAfter=now+(stale ? 150 : 350);
    previous=0;
    char reply[512]{};
    if (stale && host.request("{\"operation\":\"convenience-shortcut\",\"payload\":{\"action\":\"roster-channel\"}}",reply,sizeof(reply)) ||
        strstr(reply,"\"success\":true") && Number(reply,"\"channel\":")==22 &&
        Number(reply,"\"previous\":")==static_cast<unsigned>(stale)) previous=static_cast<unsigned>(stale);
    expires=now+350;
    window=host.foreground;
    owner=GetWindowThreadProcessId(window,nullptr);
    if (!owner) return;
    InterlockedExchange(&stage,1);
    if (GameNotice::runtime->enqueue(Sync,nullptr)!=US100_OK) InterlockedExchange(&stage,0);
}
} // namespace RosterChannel

namespace GrowthChoice {
enum Phase : LONG { Idle, Queued, Running, Shown, Failed, Disabled };
volatile LONG phase = Idle;
struct Request { HWND window; DWORD owner; uint32_t character; ULONGLONG deadline; unsigned offer; bool initial; };
volatile LONG pending = 0;
unsigned shownOffer = 0;
Request request{};
ULONGLONG nextCheck = 0;

// On the game thread only. Require a stable offer over two frames, as N1605
// and N1606 can arrive on opposite sides of a town or character transition.
uint32_t offeredTo = 0;
bool displayed = false;
ULONGLONG retryAfter = 0;
using Instance = void* (__fastcall*)();
using SceneType = int (__fastcall*)(void*);
using Visible = bool (__fastcall*)(void*, int);
using Present = void (__fastcall*)(void*, int, void*, void*);

LONG PresentChoice() {
    const auto api = GameNotice::runtime;
    Us100ClientObjects objects{};
    objects.size = sizeof(objects);
    const auto now = GetTickCount64();
    if (!api || InterlockedCompareExchange(&GameNotice::stopping,0,0) ||
        now > request.deadline || GetCurrentThreadId() != request.owner ||
        request.window != GetForegroundWindow() || api->objects(&objects) != US100_OK ||
        !objects.charId || objects.charId != request.character) return Idle;
    const auto base = reinterpret_cast<ULONG_PTR>(api->moduleBase());
    if (!base || base != reinterpret_cast<ULONG_PTR>(GetModuleHandleW(nullptr))) return Idle;

    // 014E4FE0 returns the static manager. Observe only the normal N1605 and
    // N1606 flags, the preference and the outstanding C1593 flag. No writes.
    const auto* manager = reinterpret_cast<const BYTE*>(base + 0x08D4F000);
    const auto* account = manager + 0x3C;
    if (!account[0] || !account[1] || !account[2] || !account[12] ||
        *reinterpret_cast<const int*>(manager + 0x34) != 0 || manager[0x4C]) {
        InterlockedExchange(&pending,0);
        return Idle;
    }
    InterlockedExchange(&pending,1);
    if (!request.offer) return Idle;
    if (offeredTo != objects.charId || shownOffer != request.offer) {
        offeredTo = objects.charId;
        shownOffer = request.offer;
        displayed = false;
        retryAfter = now + 600;
        return Idle;
    }
    if (displayed || now < retryAfter) return Idle;
    void* scene = reinterpret_cast<Instance>(base + 0x02FE0AF0)();
    if (!scene || reinterpret_cast<SceneType>(base + 0x03601800)(scene) != 1 ||
        !reinterpret_cast<Instance>(base + 0x03A779A0)()) return Idle;
    void* root = *reinterpret_cast<void* const*>(base + GameNotice::uiRootRva);
    if (!root) return Idle;
    constexpr int choice = 0x20D;
    auto visible = reinterpret_cast<Visible>(base + 0x0435E1B0);
    if (visible(root,choice)) { displayed = true; return Idle; }
    if (visible(root,0x20E) || visible(root,0x20F)) return Idle;

    // The native event form of 0x20D accepts the first level. Only the
    // server's active, unconverted level-one offer can request this variant.
    // The normal form is unchanged for all other levels. No input is sent.
    static BYTE eventOffer = 1;
    reinterpret_cast<Present>(base + 0x04366160)(root,choice,nullptr,request.initial ? &eventOffer : nullptr);
    displayed = visible(root,choice);
    retryAfter = now + 5000;
    return displayed ? Shown : Idle;
}

void __cdecl OnFrame(const void*, void*) {
    if (InterlockedCompareExchange(&phase,Running,Queued) != Queued) return;
    LONG result = Failed;
    __try { result = PresentChoice(); }
    __except (EXCEPTION_EXECUTE_HANDLER) { result = Failed; }
    InterlockedExchange(&phase,result);
}

void Poll(const ShortcutHostV1& host) {
    if (!GameNotice::runtime) return;
    const auto prior = InterlockedCompareExchange(&phase,Idle,Shown);
    if (prior == Failed) {
        InterlockedExchange(&phase,Disabled);
        host.log("[growth] native choice unavailable, stopped");
        return;
    }
    if (prior == Shown) host.log("[growth] native choice visible");
    if (prior != Idle || !host.character) return;
    const auto now = GetTickCount64();
    if (now < nextCheck) return;
    nextCheck = now + 800;
    const auto owner = GetWindowThreadProcessId(host.foreground,nullptr);
    if (!owner) return;
    unsigned offer = 0;
    bool initial = false;
    if (InterlockedCompareExchange(&pending,0,0)) {
        char query[160]{}, reply[512]{};
        sprintf_s(query,"{\"operation\":\"convenience-shortcut\",\"payload\":{\"action\":\"growth-offer\",\"cid\":%u}}",host.character);
        if (host.request(query,reply,sizeof(reply)) && strstr(reply,"\"success\":true") &&
            Number(reply,"\"cid\":") == host.character) {
            offer = Number(reply,"\"offer\":");
            initial = Number(reply,"\"initial\":") == 1;
        }
    }
    request = {host.foreground,owner,host.character,now+700,offer,initial};
    InterlockedExchange(&phase,Queued);
    if (GameNotice::runtime->enqueue(OnFrame,nullptr) != US100_OK) InterlockedExchange(&phase,Idle);
}
} // namespace GrowthChoice

void Report(const ShortcutHostV1& host, const char* action, const char* status, const char* reply)
{
    unsigned count = Number(reply, "\"count\":");
    unsigned gold = Number(reply, "\"gold\":");
    unsigned skipped = Number(reply, "\"skipped\":");
    char log[180]{};
    bool pickup = !strcmp(action,"pickup");
    unsigned long long items = 0, credited = 0;
    bool hasTotals = pickup && !strcmp(status,"picked") &&
        PickupTotal(reply, "\"items\":", items) && PickupTotal(reply, "\"gold\":", credited);
    if (hasTotals) sprintf_s(log, "[shortcuts] pickup picked count=%u items=%llu gold=%llu skipped=%u",
        count, items, credited, skipped);
    else sprintf_s(log, "[shortcuts] %s %s count=%u gold=%u skipped=%u", action, status, count, gold, skipped);
    host.log(log);
    if (!strcmp(status, "moved")) return;
    wchar_t message[140]{};
    const bool clearRoom = !strcmp(action, "clearroom");
    const bool nativeMessage = pickup || clearRoom || !strcmp(action, "sell") || !strcmp(action, "disjoint");
    auto result = [&](const wchar_t* text, bool caution = true) {
        if (nativeMessage) GameNotice::Post(host,text,caution);
        else Notify(host.foreground,text,caution);
    };
    if (clearRoom) {
        if (!strcmp(status, "cleared") && count) {
            if (skipped) swprintf_s(message, L"本房间击杀 %u 个敌人，另有 %u 个需按副本机制处理。", count, skipped);
            else swprintf_s(message, L"本房间击杀 %u 个敌人。", count);
            result(message, skipped > 0);
            return;
        }
        static const struct { const char* code; const wchar_t* text; } errors[] = {
            {"disabled", L"一键清图需要先在 MOD 管理中启用 100CN典藏MOD"},
            {"solo", L"一键清图只支持本机单人游玩"},
            {"noenemies", L"本房间没有可清理的敌人"},
            {"mechanism", L"当前目标受副本机制保护，请按原玩法处理"},
            {"finished", L"已进入结算，不能再清图"},
            {"version", L"一键清图需要配套的 1.1 内辅和服务端"},
            {"invalid", L"一键清图需要配套的 1.1 内辅和服务端"}
        };
        for (const auto& item : errors) {
            if (!strcmp(status, item.code)) { result(item.text); return; }
        }
    }
    if (pickup && !strcmp(status, "picked")) {
        if (!hasTotals) {
            swprintf_s(message, L"已拾取 %u 份掉落，服务端未返回物品和金币明细。", count);
        } else if (skipped) {
            swprintf_s(message, L"本次拾取物品 %llu 个，金币 %llu。还有 %u 份未拾取。", items, credited, skipped);
        } else if (!items && !credited) {
            swprintf_s(message, L"本次未获得物品或金币。");
        } else {
            swprintf_s(message, L"拾取成功！物品 %llu 个，金币 %llu。", items, credited);
        }
        result(message, skipped > 0 || !hasTotals || (!items && !credited));
        return;
    }
    if (!strcmp(action, "sell") && !strcmp(status, "sold") && count && gold) {
        swprintf_s(message, L"出售成功！%u 件装备，获得 %u 金币。", count, gold);
        result(message, false);
        return;
    }
    if (!strcmp(action, "disjoint")) {
        if (!strcmp(status, "disjointed") && count) {
            swprintf_s(message, L"分解成功！%u 件装备，无色小晶块 %u，有色小晶块 %u，其他材料 %u。", count,
                Number(reply,"\"clear\":"), Number(reply,"\"colored\":"), Number(reply,"\"other\":"));
            result(message, false);
            return;
        }
        static const struct { const char* code; const wchar_t* text; } errors[] = {
            {"town", L"请回到城镇，等背包加载完成再分解"},
            {"nothing", L"背包里没有符合所选品质的可分解装备"},
            {"noselection", L"未选择分解品质，请在典藏内辅中设置"},
            {"preferences", L"无法读取角色的分解设置，已取消分解"},
            {"protected", L"背包有无法识别的记录，已取消分解"},
            {"refused", L"未分解，请检查材料栏空间和背包变化"},
            {"version", L"分解需配套的内辅 0.3 服务端"},
            {"invalid", L"分解需配套的内辅 0.3 服务端"}
        };
        for (const auto& item : errors) {
            if (!strcmp(status, item.code)) { result(item.text); return; }
        }
    }
    static const struct { const char* code; const wchar_t* text; } messages[] = {
        {"character", L"请只登录一个本机角色，等角色载入后再按"},
        {"empty", L"当前房间没有可拾取的掉落"},
        {"town", L"请回到城镇，等背包加载完成再出售"},
        {"dungeon", L"请在副本房间加载完成且角色存活时使用"},
        {"nothing", L"背包里没有符合所选品质的可售装备"},
        {"noselection", L"未选择出售品质，请在典藏内辅中设置"},
        {"preferences", L"无法读取角色的品质设置，已取消出售"},
        {"version", L"请使用配套的内辅插件和服务端，已取消出售"},
        {"protected", L"背包有无法识别的记录，已取消出售"},
        {"refused", L"出售未完成，请检查金币上限和背包"},
        {"changed", L"角色、房间或背包已变化，请重新按键"},
        {"busy", L"上一项操作还在处理，请稍后再按"},
        {"native", L"本房间需要走原来的出口"},
        {"monsters", L"请先清完当前房间的怪物"},
        {"finished", L"已进入结算，不能继续过图"},
        {"wall", L"这个方向没有可通行的相邻出口"},
        {"offline", L"未连接快捷助手，请使用配套服务端和启动器"},
        {"unknown", L"未收到结果，请先查看背包和当前房间"}
    };
    for (const auto& item : messages) {
        if (!strcmp(status, item.code)) { result(item.text); return; }
    }
    result(L"快捷助手未能处理这次操作");
}

unsigned long long NowMs()
{
    FILETIME t{};
    GetSystemTimeAsFileTime(&t);
    ULARGE_INTEGER ticks{};
    ticks.LowPart = t.dwLowDateTime;
    ticks.HighPart = t.dwHighDateTime;
    return (ticks.QuadPart - 116444736000000000ULL) / 10000ULL;
}

#include "shortcut_keys.h"
#include "shortcut_settings.h"

void Execute(const ShortcutHostV1& host, const char* action)
{
    const auto pressed = NowMs();
    bool disjoint = !strcmp(action, "disjoint");
    bool clearRoom = !strcmp(action, "clearroom");
    unsigned version = clearRoom ? 4u : disjoint ? 3u : 2u;
    char request[320]{}, reply[1024]{}, status[32]{}, ticket[33]{};
    for (int step = 0; step < 2; ++step) {
        char plan[64]{};
        if (step) {
            if (!GameReady(host.foreground) || NowMs() - pressed > 1000) return;
            sprintf_s(plan, ",\"ticket\":\"%s\"", ticket);
        }
        sprintf_s(request, "{\"operation\":\"convenience-shortcut\",\"payload\":"
            "{\"action\":\"%s\",\"v\":%u,\"pressed\":%llu,\"cid\":%u%s}}", action, version, pressed, host.character, plan);
        if (!host.request(request, reply, sizeof(reply)) || !strstr(reply, "\"success\":true") ||
            !Field(reply, "\"status\":\"", status, sizeof(status))) {
            Report(host, action, step ? "unknown" : "offline", "");
            return;
        }
        if (disjoint && !step && !strcmp(status, "choosequalities")) {
            if (GameReady(host.foreground)) Settings::Show(host, Settings::DisjointTab);
            return;
        }
        if (strcmp(status, "ready")) {
            Report(host, action, status, reply);
            return;
        }
        if ((disjoint || clearRoom || !strcmp(action, "sell")) && Number(reply, "\"v\":") != version) {
            Report(host, action, "version", "");
            return;
        }
        if (step || !Field(reply, "\"ticket\":\"", ticket, sizeof(ticket)) ||
            strspn(ticket, "0123456789abcdef") != 32 || Number(reply, "\"cid\":") != host.character) {
            Report(host, action, "changed", "");
            return;
        }
    }
}
} // namespace

extern "C" __declspec(dllexport) void __cdecl US100ShortcutsTick(const ShortcutHostV1* host)
{
    if (!host) {
        InterlockedExchange(&GameNotice::stopping,1);
        Settings::Shutdown();
        if (tip) { DestroyWindow(tip); tip = nullptr; UnregisterClassW(tipClass, module); }
        return;
    }
    if (host->size != sizeof(*host) || !host->log || !host->request) return;
    static bool loaded = false;
    if (!loaded) {
        loaded = true;
        GameNotice::Initialize(*host);
        WideClient::Initialize(*host);
        if (!LoadKeys()) {
            keyFileError = true;
            keys[Sell].enabled = keys[Disjoint].enabled = keys[ClearRoom].enabled = false;
            host->log("[shortcuts] invalid key file, sale, disassembly and room clear disabled");
        }
    }
    PumpTip(host->foreground);
    GameNotice::Poll(*host);
    WideClient::Poll(*host);
    if (Settings::Pump(*host)) return;
    if (!GameReady(host->foreground)) { previous = nullptr; return; }
    RosterChannel::Poll(*host);
    GrowthChoice::Poll(*host);
    int action = ReadShortcut(host->foreground);
    if (action == OpenPanel) { Settings::Show(*host); return; }
    ULONGLONG now = GetTickCount64();
    if (action > OpenPanel && now >= nextPress) {
        nextPress = now + 400;
        Execute(*host, actions[action]);
    }
}

BOOL WINAPI DllMain(HINSTANCE instance, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH) module = instance;
    return TRUE;
}
