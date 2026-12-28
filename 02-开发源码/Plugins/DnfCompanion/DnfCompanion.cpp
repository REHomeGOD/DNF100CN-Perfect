// DnfCompanion.dll - remote companion-link bridge for DNF.exe 38.9.12.0 (timestamp 0x628B6D7A).
//
// The original us100_shortcuts.dll asks the local server over a Windows named pipe
// ("companion-link") and, when the server confirms the lineup, marks each AI party
// member as a local member inside DNF.exe.  On the cloud server that pipe does not
// exist, so the party HUD shows the red computer icon and dungeon AI does not follow.
//
// The server hands every AI companion a character number reserved from 65534 downward
// (CharStore.ReserveCompanionNumbers), while real characters on this server have small
// ids.  That lets this DLL recognise AI members directly from the party in DNF.exe
// memory, with no server round trip, and perform exactly the same client calls the
// shortcuts plugin performs after a successful companion-link reply:
//   bind : 0x144343000(link, slot, member)  -> sets 20A5D0=1, 20A5D8=1, 20A5E1=0, 20A5EC=0
//          then 0x144B868F0(obj, slot) if the slot mapping still points at the slot
//   sync : 0x143A92BF0(party, slot, scene, map) in dungeons (scene 3)
// Everything runs on the game's main thread (WH_GETMESSAGE hook), only after the
// module timestamp and the code bytes of every called function were verified.

#include <windows.h>
#include <stdint.h>
#include <stdio.h>

static const DWORD kExpectedTimestamp = 0x628B6D7A;
static const uint16_t kCompanionIdMin = 0xF000;   // AI numbers are reserved from 65534 downward

static HMODULE g_self = nullptr;
static uintptr_t g_base = 0;
static HHOOK g_hook = nullptr;
static DWORD g_hookThread = 0;
static ULONGLONG g_armedAt = 0;
static DWORD g_mainThread = 0;
static HWND g_mainWindow = nullptr;
static CRITICAL_SECTION g_logLock;
static wchar_t g_logPath[MAX_PATH];
static bool g_ready = false;
static bool g_disabled = false;

static void Log(const char* fmt, ...) {
    EnterCriticalSection(&g_logLock);
    FILE* f = _wfopen(g_logPath, L"ab");
    if (f) {
        SYSTEMTIME st; GetLocalTime(&st);
        fprintf(f, "%04d-%02d-%02d %02d:%02d:%02d.%03d ", st.wYear, st.wMonth, st.wDay,
                st.wHour, st.wMinute, st.wSecond, st.wMilliseconds);
        va_list ap; va_start(ap, fmt);
        vfprintf(f, fmt, ap);
        va_end(ap);
        fputc('\n', f);
        fclose(f);
    }
    LeaveCriticalSection(&g_logLock);
}

static bool Readable(uintptr_t p, size_t n) {
    if (p < 0x10000 || p + n < p) return false;
    uintptr_t cur = p, end = p + n;
    while (cur < end) {
        MEMORY_BASIC_INFORMATION mbi;
        if (!VirtualQuery((LPCVOID)cur, &mbi, sizeof(mbi))) return false;
        if (mbi.State != MEM_COMMIT) return false;
        DWORD pr = mbi.Protect & 0xff;
        if (mbi.Protect & PAGE_GUARD) return false;
        if (!(pr == PAGE_READONLY || pr == PAGE_READWRITE || pr == PAGE_WRITECOPY ||
              pr == PAGE_EXECUTE_READ || pr == PAGE_EXECUTE_READWRITE || pr == PAGE_EXECUTE_WRITECOPY))
            return false;
        uintptr_t rend = (uintptr_t)mbi.BaseAddress + mbi.RegionSize;
        if (rend <= cur) return false;
        cur = rend;
    }
    return true;
}

template <typename T> static bool Read(uintptr_t p, T& out) {
    if (!Readable(p, sizeof(T))) return false;
    memcpy(&out, (const void*)p, sizeof(T));
    return true;
}

struct Sig { uintptr_t rva; uint8_t bytes[12]; };
static const Sig kSigs[] = {
    {0x4343000, {0x4d,0x85,0xc0,0x0f,0x84,0xd0,0x00,0x00,0x00,0x48,0x89,0x6c}}, // bind local member
    {0x43445d0, {0x48,0x89,0x5c,0x24,0x08,0x57,0x48,0x83,0xec,0x20,0x48,0x63}}, // slot state
    {0x4b86480, {0x48,0x8d,0x05,0x29,0xec,0x05,0x05,0xc3,0xcc,0xcc,0xcc,0xcc}}, // slot table
    {0x4b868f0, {0x83,0xfa,0x07,0x77,0x3b,0x53,0x48,0x83,0xec,0x20,0x48,0x89}}, // clear slot mapping
    {0x3a92bf0, {0x48,0x89,0x5c,0x24,0x08,0x48,0x89,0x6c,0x24,0x10,0x48,0x89}}, // scene/map sync
    {0x3a8f270, {0x83,0xfa,0x07,0x77,0x09,0x48,0x63,0xc2,0x48,0x8b,0x44,0xc1}}, // party member
    {0x3a8ebc0, {0x40,0x53,0x48,0x83,0xec,0x20,0x48,0x8b,0xd9,0x48,0x8b,0x0d}}, // local slot index
    {0x2fe0af0, {0xe9,0x8b,0x55,0x61,0x00,0xcc,0xcc,0xcc,0xcc,0xcc,0xcc,0xcc}}, // game singleton
    {0x3601800, {0x40,0x53,0x48,0x83,0xec,0x20,0x48,0x8b,0xd9,0x48,0x8b,0x0d}}, // scene
};

typedef void (*BindFn)(void* link, int slot, void* member);
typedef int (*SlotStateFn)(void* link, int slot);
typedef uintptr_t (*SlotTableFn)();
typedef void (*ClearSlotFn)(void* table, int slot);
typedef void (*SyncFn)(void* party, int slot, int scene, int map);
typedef void* (*MemberFn)(void* party, int index);
typedef int (*LocalIndexFn)(void* party);
typedef void* (*SingletonFn)();
typedef int (*SceneFn)(void* singleton);

struct Snap {
    uintptr_t party, link, table;
    uintptr_t members[8];
    uint32_t ids[8];
    uint32_t scene, map, bindMask, syncMask;
    int count;
};

// Mirrors us100_shortcuts.dll snapshot at 0x18002a420. Returns false when the party
// is not in a state where the original plugin would act.
static const char* g_why = "";
#define FAIL(reason) do { g_why = reason; return false; } while (0)

static bool TakeSnapshot(Snap& s) {
    memset(&s, 0, sizeof(s));
    g_why = "ok";
    uintptr_t b = g_base;
    if (!Read(b + 0x8d91fc8, s.party) || !Read(b + 0x8d92018, s.link)) FAIL("globals");
    if (!s.party || !s.link) FAIL("party/link null");
    uint32_t a0; uintptr_t p60, p68;
    if (!Read(s.party + 0xa0, a0) || a0 != 0) FAIL("party+a0");
    if (!Read(s.party + 0x60, p60) || !p60) FAIL("party+60");
    if (!Read(s.party + 0x68, p68) || !p68) FAIL("party+68");
    uintptr_t vtable;
    if (!Read(s.link, vtable) || !vtable) FAIL("vtable null");
    uintptr_t vt100, vt108;
    if (!Read(vtable + 0x100, vt100) || vt100 != b + 0x4343000) FAIL("vtable+100");
    if (!Read(vtable + 0x108, vt108) || vt108 != b + 0x43430e0) FAIL("vtable+108");
    void* single = ((SingletonFn)(b + 0x2fe0af0))();
    if (!single || !Readable((uintptr_t)single, 8)) FAIL("singleton");
    int scene = ((SceneFn)(b + 0x3601800))(single);
    s.scene = (uint32_t)scene;
    if (scene != 1 && scene != 3) FAIL("scene");
    if (((LocalIndexFn)(b + 0x3a8ebc0))((void*)s.party) != 0) FAIL("owner not slot0");
    s.table = ((SlotTableFn)(b + 0x4b86480))();
    uint32_t t30;
    if (!s.table || !Read(s.table + 0x30, t30) || t30 != 0) FAIL("table+30");
    if (scene == 3) {
        uint32_t p180;
        if (!Read(s.party + 0x180, p180) || p180 != 3) FAIL("dungeon p180");
        if (!Read(s.party + 0x184, s.map) || s.map == 0) FAIL("dungeon map0");
    }
    for (int i = 0; i < 8; i++) {
        uintptr_t m = 0;
        if (!Readable(s.party + 0x60 + (uintptr_t)i * 8, 8)) FAIL("seat read");
        m = (uintptr_t)((MemberFn)(g_base + 0x3a8f270))((void*)s.party, i);
        if (!m) {
            // empty seat: remaining seats must be empty too (checked by contiguity below)
            s.members[i] = 0;
            continue;
        }
        if (i >= 4) FAIL("seat>=4");
        if (i != 0 && s.members[i - 1] == 0) FAIL("seat gap");
        if (!Readable(m, 0x48)) FAIL("member unreadable");
        s.members[i] = m;
        uint16_t id;
        if (!Read(m + 0x40, id) || id == 0 || id == 0xffff) FAIL("member id");
        s.ids[i] = id;
        s.count = i + 1;
        if (i == 0) continue;
        for (int j = 0; j < i; j++)
            if (s.members[j] == m || s.ids[j] == id) FAIL("duplicate member");
        uint32_t m44;
        if (!Read(m + 0x44, m44) || m44 != 0) FAIL("member+44");
        int32_t tv;
        if (!Read(s.table + (uintptr_t)i * 4, tv)) FAIL("table read");
        bool needBind = false;
        if (tv != -1) {
            if (tv != i) FAIL("table[slot]!=slot");
            uintptr_t inner;
            if (!Read(s.table + 0x20, inner) || !inner) FAIL("inner null");
            int32_t iv;
            if (!Read(inner + 0x874, iv)) FAIL("inner874 read");
            // 0x18002a65e: inner+0x874 == slot fails the whole snapshot; otherwise bind.
            if (iv == i) FAIL("inner874==slot");
            needBind = true;
        } else {
            uint8_t d0, d8, e1; int32_t ec;
            if (!Read(s.link + 0x20a5d0 + i, d0) || !Read(s.link + 0x20a5d8 + i, d8) ||
                !Read(s.link + 0x20a5e1 + i, e1) || !Read(s.link + 0x20a5ec + (uintptr_t)i * 4, ec))
                FAIL("link flags or slot scene unreadable");
            if (!(d0 == 1 && d8 == 1 && e1 == 0 && ec == 0)) needBind = true;
        }
        if (needBind) s.bindMask |= 1u << i;
        if (scene == 3) {
            uint32_t s180, s184;
            if (!Read(s.party + 0x180 + (uintptr_t)i * 8, s180) || !Read(s.party + 0x184 + (uintptr_t)i * 8, s184))
                FAIL("link flags or slot scene unreadable");
            if (s180 != 3 || s184 != s.map) s.syncMask |= 1u << i;
        }
    }
    if (!s.members[0] || !s.members[1]) FAIL("no members");
    return true;
}

static bool SameLineup(const Snap& a, const Snap& c) {
    if (a.party != c.party || a.link != c.link || a.table != c.table || a.scene != c.scene || a.map != c.map)
        return false;
    for (int i = 0; i < 4; i++)
        if (a.members[i] != c.members[i] || a.ids[i] != c.ids[i]) return false;
    return true;
}

static uint32_t g_lastSig = 0;
static ULONGLONG g_lastTick = 0;
static int g_failStreak = 0;

static bool g_tickLogged = false;
static char g_lastState[768] = {};
static ULONGLONG g_lastStateLog = 0;

// Raw party view used only for diagnostics, independent of the snapshot checks.
static void DescribeState(char* out, size_t n, const char* why) {
    uintptr_t b = g_base, party = 0, link = 0;
    Read(b + 0x8d91fc8, party);
    Read(b + 0x8d92018, link);   // the link object itself (not its vtable)
    uint32_t ids[8]; int cnt = 0; uint32_t p44[8] = {};
    for (int i = 0; i < 8; i++) {
        ids[i] = 0;
        uintptr_t m = 0;
        if (party) Read(party + 0x60 + (uintptr_t)i * 8, m);
        if (m) { uint16_t id = 0; Read(m + 0x40, id); ids[i] = id; Read(m + 0x44, p44[i]); cnt++; }
    }
    uint32_t a0 = 0, s180 = 0, s184 = 0;
    if (party) { Read(party + 0xa0, a0); Read(party + 0x180, s180); Read(party + 0x184, s184); }
    int scene = -1;
    void* single = ((SingletonFn)(b + 0x2fe0af0))();
    if (single && Readable((uintptr_t)single, 8)) scene = ((SceneFn)(b + 0x3601800))(single);
    char flags[160] = {};
    if (link) {
        int off = 0;
        for (int i = 0; i < 4; i++) {
            uint8_t d0 = 0, d8 = 0, e1 = 0; int32_t ec = 0;
            Read(link + 0x20a5d0 + i, d0); Read(link + 0x20a5d8 + i, d8);
            Read(link + 0x20a5e1 + i, e1); Read(link + 0x20a5ec + (uintptr_t)i * 4, ec);
            off += snprintf(flags + off, sizeof(flags) - off, "%s%u/%u/%u/%d", i ? "," : "", d0, d8, e1, ec);
        }
    }
    uintptr_t table = ((SlotTableFn)(b + 0x4b86480))();
    int32_t tv[4] = {0,0,0,0}; uint32_t t30 = 0; int32_t iv = 0; uintptr_t inner = 0;
    if (table) {
        for (int i = 0; i < 4; i++) Read(table + (uintptr_t)i * 4, tv[i]);
        Read(table + 0x30, t30);
        if (Read(table + 0x20, inner) && inner) Read(inner + 0x874, iv);
    }
    snprintf(out, n, "why=%s party=%llX link=%llX scene=%d a0=%u p180=%u p184=%u seats=%d slots=[%u,%u,%u,%u,%u] p44=[%u,%u,%u,%u] flags(d0/d8/e1/ec)=[%s] table=[%d,%d,%d,%d] t30=%u inner874=%d",
        why, (unsigned long long)party, (unsigned long long)link, scene, a0, s180, s184, cnt,
        ids[0], ids[1], ids[2], ids[3], ids[4], p44[1], p44[2], p44[3], p44[4], flags,
        tv[0], tv[1], tv[2], tv[3], t30, iv);
}

static void LogStateChange(const char* why) {
    char buf[768];
    DescribeState(buf, sizeof(buf), why);
    if (strcmp(buf, g_lastState) == 0) return;
    ULONGLONG now = GetTickCount64();
    if (g_lastStateLog && now - g_lastStateLog < 1000) return;  // retried next tick
    g_lastStateLog = now;
    strncpy(g_lastState, buf, sizeof(g_lastState) - 1);
    Log("state %s", buf);
}

static void Tick() {
    if (!g_ready || g_disabled) return;
    ULONGLONG now = GetTickCount64();
    if (now - g_lastTick < 250) return;
    g_lastTick = now;
    if (!g_tickLogged) {
        g_tickLogged = true;
        Log("tick active thread=%lu hwnd=%p", GetCurrentThreadId(), g_mainWindow);
    }

    Snap s;
    if (!TakeSnapshot(s)) { LogStateChange(g_why); return; }

    // Only act on an AI companion party: owner is a real character, every other
    // occupied seat (1..3) is an AI number, and seats above 3 are empty.
    if (s.ids[0] >= kCompanionIdMin) { LogStateChange("owner id looks like AI"); return; }
    int ai = 0;
    for (int i = 1; i < 8; i++) {
        if (!s.members[i]) continue;
        if (i > 3 || s.ids[i] < kCompanionIdMin) { LogStateChange("party has a non-AI member"); return; }
        ai++;
    }
    if (ai == 0) { LogStateChange("no AI members"); return; }
    // Original 1.2 companion-link only approves a dungeon action when the client
    // map equals the server's original map id. On companion alias maps the client
    // holds the alias, so the original plugin never binds or syncs there.
    if (s.scene == 3 && s.map >= 460000000u && s.map < 470000000u) {
        LogStateChange("alias map, skip dungeon sync");
        return;
    }
    LogStateChange("AI party");

    uint32_t acted = 0;
    for (int slot = 1; slot <= 3; slot++) {
        if (!s.members[slot]) break;
        uint32_t bit = 1u << slot;
        if (!((s.bindMask | s.syncMask) & bit)) continue;
        Snap t;
        if (!TakeSnapshot(t) || !SameLineup(s, t)) return;
        if (t.bindMask & bit) {
            ((BindFn)(g_base + 0x4343000))((void*)s.link, slot, (void*)s.members[slot]);
            int st = ((SlotStateFn)(g_base + 0x43445d0))((void*)s.link, slot);
            uint8_t d0 = 0, d8 = 0; int32_t ec = -1;
            Read(s.link + 0x20a5d0 + slot, d0);
            Read(s.link + 0x20a5d8 + slot, d8);
            Read(s.link + 0x20a5ec + (uintptr_t)slot * 4, ec);
            bool ok = st == 0 && d0 == 1 && d8 == 1 && ec == 0;
            if (ok) {
                Snap u;
                if (!TakeSnapshot(u) || !SameLineup(s, u)) { ok = false; }
                else {
                    int32_t tv;
                    if (Read(s.table + (uintptr_t)slot * 4, tv) && tv == slot)
                        ((ClearSlotFn)(g_base + 0x4b868f0))((void*)s.table, slot);
                    st = ((SlotStateFn)(g_base + 0x43445d0))((void*)s.link, slot);
                    ok = st == 0;
                }
            }
            Log("bind slot=%d id=%u scene=%u map=%u -> %s (state=%d d0=%u d8=%u ec=%d)", slot, s.ids[slot],
                s.scene, s.map, ok ? "ok" : "failed", st, d0, d8, ec);
            acted |= bit;
            if (!ok) {
                if (++g_failStreak >= 20) { g_disabled = true; Log("too many failed binds, companion bridge disabled"); }
                return;
            }
            g_failStreak = 0;
        }
        if (s.syncMask & bit) {
            Snap u;
            if (!TakeSnapshot(u) || !SameLineup(s, u)) return;
            if (u.syncMask & bit) {
                if (u.bindMask & bit) return;
                ((SyncFn)(g_base + 0x3a92bf0))((void*)s.party, slot, (int)s.scene, (int)s.map);
                Log("sync slot=%d id=%u scene=%u map=%u", slot, s.ids[slot], s.scene, s.map);
                acted |= bit;
            }
        }
    }
    if (acted) {
        Snap v;
        bool ok = TakeSnapshot(v);
        uint32_t sig = ok ? ((v.bindMask | v.syncMask) & 0xe) : 0xff;
        if (sig != g_lastSig) {
            g_lastSig = sig;
            Log("after: snapshot=%d pending bind=0x%x sync=0x%x ids=[%u,%u,%u,%u]", ok ? 1 : 0,
                ok ? v.bindMask : 0, ok ? v.syncMask : 0, s.ids[0], s.ids[1], s.ids[2], s.ids[3]);
        }
    }
}

static void SafeTick();
static LRESULT CALLBACK GetMsgProc(int code, WPARAM wParam, LPARAM lParam) {
    if (code >= 0 && g_ready) SafeTick();
    return CallNextHookEx(g_hook, code, wParam, lParam);
}

static BOOL CALLBACK FindMainWindow(HWND h, LPARAM lp) {
    DWORD pid = 0;
    DWORD tid = GetWindowThreadProcessId(h, &pid);
    if (pid != GetCurrentProcessId() || !IsWindowVisible(h)) return TRUE;
    if (GetWindow(h, GW_OWNER) != nullptr) return TRUE;
    wchar_t cls[64] = {};
    GetClassNameW(h, cls, 64);
    *(HWND*)lp = h;
    g_mainThread = tid;
    return FALSE;
}

static bool VerifyImage() {
    HMODULE exe = GetModuleHandleW(nullptr);
    if (!exe) return false;
    g_base = (uintptr_t)exe;
    IMAGE_DOS_HEADER* dos = (IMAGE_DOS_HEADER*)exe;
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return false;
    IMAGE_NT_HEADERS64* nt = (IMAGE_NT_HEADERS64*)(g_base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE || nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC) return false;
    if (nt->FileHeader.TimeDateStamp != kExpectedTimestamp) {
        Log("DNF.exe timestamp 0x%08lX != 0x%08lX, companion bridge not installed", nt->FileHeader.TimeDateStamp, kExpectedTimestamp);
        return false;
    }
    for (const Sig& sg : kSigs) {
        if (!Readable(g_base + sg.rva, sizeof(sg.bytes)) || memcmp((void*)(g_base + sg.rva), sg.bytes, sizeof(sg.bytes)) != 0) {
            Log("code signature mismatch at RVA 0x%llX, companion bridge not installed", (unsigned long long)sg.rva);
            return false;
        }
    }
    return true;
}

static const UINT_PTR kTimerId = 0x444E434D; // 'DNCM'
static volatile LONG g_inTick = 0;

static void SafeTick() {
    if (InterlockedCompareExchange(&g_inTick, 1, 0) != 0) return;
    Tick();
    InterlockedExchange(&g_inTick, 0);
}

static volatile LONG64 g_lastTimerFire = 0;

// TIMERPROC runs on the thread that owns hwnd when it dispatches WM_TIMER.
// It does not replace the window procedure (DnfIme.dll subclasses that window).
static VOID CALLBACK CompanionTimer(HWND, UINT, UINT_PTR id, DWORD) {
    if (id != kTimerId) return;
    InterlockedExchange64(&g_lastTimerFire, (LONG64)GetTickCount64());
    SafeTick();
}

// The game window handle is stored by DNF.exe at RVA 0x938C1D0 (same global the
// IME plugin uses for 38.9.12.0).
static HWND GameWindow() {
    uintptr_t h = 0;
    if (!Read(g_base + 0x938C1D0, h) || !h) return nullptr;
    DWORD pid = 0;
    GetWindowThreadProcessId((HWND)h, &pid);
    if (pid != GetCurrentProcessId()) return nullptr;
    return (HWND)h;
}

static DWORD WINAPI Worker(LPVOID) {
    wchar_t exe[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    const wchar_t* name = wcsrchr(exe, L'\\');
    name = name ? name + 1 : exe;
    if (_wcsicmp(name, L"DNF.exe") != 0) return 0;

    GetModuleFileNameW(g_self, g_logPath, MAX_PATH);
    wchar_t* slash = wcsrchr(g_logPath, L'\\');
    if (slash) swprintf(slash + 1, 40, L"dnfcompanion-%lu.log", GetCurrentProcessId());
    Log("DnfCompanion loaded pid=%lu", GetCurrentProcessId());

    g_base = (uintptr_t)GetModuleHandleW(nullptr);
    Sleep(3000);
    bool verified = false;
    HWND armed = nullptr;
    for (;;) {
        HWND hwnd = GameWindow();
        if (hwnd && !verified) {
            verified = VerifyImage();
            if (!verified) return 0;
        }
        if (hwnd && verified) {
            DWORD tid = GetWindowThreadProcessId(hwnd, nullptr);
            bool needArm = hwnd != armed;
            // Re-arm if the timer stopped firing for a while.
            ULONGLONG last = (ULONGLONG)InterlockedCompareExchange64(&g_lastTimerFire, 0, 0);
            if (armed && last && GetTickCount64() - last > 5000) needArm = true;
            if (armed && !last && GetTickCount64() - g_armedAt > 5000) needArm = true;
            if (needArm) {
                UINT_PTR t = SetTimer(hwnd, kTimerId, 250, CompanionTimer);
                if (t) {
                    armed = hwnd;
                    g_armedAt = GetTickCount64();
                    g_mainWindow = hwnd;
                    g_mainThread = tid;
                    if (!g_hook || tid != g_hookThread) {
                        if (g_hook) UnhookWindowsHookEx(g_hook);
                        g_hook = SetWindowsHookExW(WH_GETMESSAGE, GetMsgProc, g_self, tid);
                        g_hookThread = tid;
                    }
                    g_ready = true;
                    Log("companion bridge installed: base=0x%llX hwnd=%p windowThread=%lu timer=%llu hook=%p",
                        (unsigned long long)g_base, hwnd, tid, (unsigned long long)t, g_hook);
                } else {
                    Log("SetTimer failed hwnd=%p err=%lu", hwnd, GetLastError());
                }
            }
            if (armed) PostMessageW(armed, WM_NULL, 0, 0);
        }
        Sleep(1000);
    }
    return 0;
}

static bool HostIsDnf() {
    wchar_t exe[MAX_PATH] = {};
    GetModuleFileNameW(nullptr, exe, MAX_PATH);
    const wchar_t* name = wcsrchr(exe, L'\\');
    return _wcsicmp(name ? name + 1 : exe, L"DNF.exe") == 0;
}

static volatile LONG g_started = 0;

// Starts the bridge once, only inside DNF.exe. Pins the module so the DLL stays
// loaded after the launcher removes its temporary injection hook.
static void StartOnce() {
    if (!HostIsDnf()) return;
    if (InterlockedCompareExchange(&g_started, 1, 0) != 0) return;
    HMODULE pinned = nullptr;
    GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
        (LPCWSTR)&StartOnce, &pinned);
    HANDLE t = CreateThread(nullptr, 0, Worker, nullptr, 0, nullptr);
    if (t) CloseHandle(t);
}

// The launcher loads this DLL into its own process only to obtain this export for
// SetWindowsHookEx(WH_GETMESSAGE). Inside DNF.exe the hook runs on the game's main
// thread; it makes sure the bridge is started and drives the tick there.
extern "C" __declspec(dllexport) LRESULT CALLBACK DnfDebugGetMsgHook(int code, WPARAM wParam, LPARAM lParam) {
    if (g_started == 0) StartOnce();
    if (code >= 0 && g_ready && GetCurrentThreadId() == g_mainThread) SafeTick();
    return CallNextHookEx(nullptr, code, wParam, lParam);
}

BOOL WINAPI DllMain(HINSTANCE h, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_self = h;
        DisableThreadLibraryCalls(h);
        InitializeCriticalSection(&g_logLock);
        // Loaded into DNF100-Launcher.exe: do nothing. Inside DNF.exe: start the bridge.
        StartOnce();
    }
    return TRUE;
}
