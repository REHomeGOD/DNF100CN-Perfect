// DnfVending.dll：讓 DNF100 認得三台新的黑鑽售貨機。
// 客戶端把「售貨機 NPC → 獎池編號」寫死在程式裡（NPC 80、81/88、112 對應 1、2、3 號獎池），
// 其他 NPC 不會切換獎池。這裡換掉那一小段，多認 NPC 9051 → 4 號（寵物蛋）、9052 → 5 號（寵物寶珠）、
// 9053 → 6 號（下架禮包）。
// 點擊處理另有一份寫死的「點了直接開」NPC 名單（80、81、88、112 等），不在名單內的售貨機按了沒反應，
// 所以把名單比對中的 5 個位元組改成跳到上面那段的空位，多認這三隻。
// 6 號獎池在客戶端裡寫死成舊活動機台（換標題、換投幣提示、不開背包），把那 10 個比對值改掉，讓它和 4、5 號一樣。
// 6 號機的獎品清單只列目前職業能用的禮包（建清單的迴圈加一道判斷，不符就跳過）。
// 另外修正商城閃退：點「內含自選盒」的禮包時，預覽視窗只有 10 格，自選項目超過 10 個會寫到格子外面，
// 客戶端就當掉；改成放滿 10 格就停（InstallPreviewLimit）。購買與開盒不受影響。
// 有 94 件下裝引用了 Skill/AbilityDatas.dat 裡沒有的技能加成編號（510、99510），客戶端一讀到就拋例外結束；
// 改成查不到就當作沒有這項加成（InstallMissingCase）。
// 客戶端自己判定資料越界而結束時不會留下錯誤位址，這裡補記呼叫位置到本插件日誌（InstallCrashNotes）。
// 內容和預期不同（別的 DNF.exe 版本）就完全不動。
#ifndef NOMINMAX
#define NOMINMAX
#endif
#include <windows.h>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cwchar>

namespace {
constexpr uint32_t kTimestamp = 0x628B6D7A;  // 38.9.12.0
constexpr uint32_t kSite = 0x372CA2E;

// 原本的對應（逐一比對 NPC 編號）。
const uint8_t kOld[0x8B] = {
    0x83, 0x38, 0x50, 0x49, 0x8B, 0x07, 0x48, 0x8B, 0x90, 0x08, 0x08, 0x00, 0x00, 0x49, 0x8B, 0xCF,
    0x75, 0x15, 0xFF, 0xD2, 0x48, 0x8B, 0xD8, 0x48, 0x8B, 0x0D, 0xDC, 0x55, 0x66, 0x05, 0xE8, 0x2F,
    0xD3, 0xC2, 0x00, 0x33, 0xD2, 0xEB, 0x64, 0xFF, 0xD2, 0x83, 0x38, 0x51, 0x49, 0x8B, 0x07, 0x48,
    0x8B, 0x90, 0x08, 0x08, 0x00, 0x00, 0x49, 0x8B, 0xCF, 0x75, 0x15, 0xFF, 0xD2, 0x48, 0x8B, 0xD8,
    0x48, 0x8B, 0x0D, 0xB3, 0x55, 0x66, 0x05, 0xE8, 0x06, 0xD3, 0xC2, 0x00, 0x8B, 0xD6, 0xEB, 0x3B,
    0xFF, 0xD2, 0x83, 0x38, 0x58, 0x49, 0x8B, 0x07, 0x48, 0x8B, 0x90, 0x08, 0x08, 0x00, 0x00, 0x49,
    0x8B, 0xCF, 0x74, 0xD7, 0xFF, 0xD2, 0x83, 0x38, 0x70, 0x75, 0x2B, 0x49, 0x8B, 0x07, 0x49, 0x8B,
    0xCF, 0xFF, 0x90, 0x08, 0x08, 0x00, 0x00, 0x48, 0x8B, 0xD8, 0x48, 0x8B, 0x0D, 0x79, 0x55, 0x66,
    0x05, 0xE8, 0xCC, 0xD2, 0xC2, 0x00, 0xBA, 0x02, 0x00, 0x00, 0x00,
};
// 新的對應，暫存器用法與結尾接點和原本相同：
//   edx = 80→0、81/88→1、112→2、9051→3、9052→4、9053→5，其他 NPC 跳到原本的「不切換」出口
//   rbx = NPC 編號的位址，rax = 售貨機視窗；3 以上另外補上「請投幣」的提示文字編號
const uint8_t kNew[0x8B] = {
    0x8B, 0x08, 0x31, 0xD2, 0x83, 0xF9, 0x50, 0x74, 0x29, 0xFF, 0xC2, 0x83, 0xF9, 0x51, 0x74, 0x22,
    0x83, 0xF9, 0x58, 0x74, 0x1D, 0xFF, 0xC2, 0x83, 0xF9, 0x70, 0x74, 0x16, 0x81, 0xE9, 0x5B, 0x23,
    0x00, 0x00, 0x8D, 0x51, 0x03, 0x83, 0xF9, 0x02, 0x90, 0x90, 0x90, 0x90, 0x90, 0x90, 0x76, 0x02,
    0xEB, 0x64, 0x48, 0x89, 0xC3, 0x52, 0x48, 0x83, 0xEC, 0x28, 0x48, 0x8B, 0x0D, 0xB9, 0x55, 0x66,
    0x05, 0xE8, 0x0C, 0xD3, 0xC2, 0x00, 0x48, 0x83, 0xC4, 0x28, 0x5A, 0x83, 0xFA, 0x03, 0x72, 0x0A,
    0xC7, 0x80, 0x00, 0x03, 0x00, 0x00, 0x88, 0x53, 0x00, 0x00, 0xEB, 0x2F, 0x8D, 0x88, 0xA5, 0xDC,
    0xFF, 0xFF, 0x83, 0xF9, 0x02, 0x0F, 0x86, 0xE6, 0x20, 0xFF, 0xFF, 0x2D, 0x11, 0x27, 0x00, 0x00,
    0xE9, 0xFC, 0x1E, 0xFF, 0xFF, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC,
    0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC,
};
static_assert(sizeof(kOld) == sizeof(kNew), "patch size");

// 點擊名單：eax = NPC 編號。kNew 位移 0x5C 起的 25 個位元組：
//   9051～9053 → 直接互動（0x371EB7F）；其他補做被蓋掉的 sub eax,2711h，回到 0x371E99F 照原本比對
constexpr uint32_t kClick = 0x371E99A;
const uint8_t kClickOld[23] = {
    0x2D, 0x11, 0x27, 0x00, 0x00, 0x74, 0x5D, 0x83, 0xE8, 0x01, 0x74, 0x3B,
    0x3D, 0x18, 0x27, 0x00, 0x00, 0x0F, 0x85, 0x69, 0x01, 0x00, 0x00,
};
const uint8_t kClickNew[5] = {0xE9, 0xEB, 0xE0, 0x00, 0x00};

// 售貨機視窗裡「編號 == 5（6 號獎池）」的特別處理：cmp 指令的比對值 5 → 7Fh（不會出現的編號）。
struct Slot6 { uint32_t at; uint8_t size; uint8_t code[7]; };
const Slot6 kSlot6[] = {
    {0x43BCC0D, 7, {0x83, 0xBE, 0x0C, 0x03, 0x00, 0x00, 0x05}},
    {0x43BCD85, 7, {0x83, 0xBE, 0x0C, 0x03, 0x00, 0x00, 0x05}},
    {0x43BC453, 3, {0x83, 0xF9, 0x05}}, {0x43BCC8C, 3, {0x83, 0xF9, 0x05}}, {0x43BD3EB, 3, {0x83, 0xF9, 0x05}},
    {0x43BD4E6, 3, {0x83, 0xFA, 0x05}}, {0x43BD72D, 3, {0x83, 0xF9, 0x05}}, {0x43BD820, 3, {0x83, 0xF8, 0x05}},
    {0x43BDA88, 3, {0x83, 0xF9, 0x05}}, {0x43BDF8B, 3, {0x83, 0xF9, 0x05}},
};
const uint8_t kNever = 0x7F;

// 建獎品清單的迴圈：每件獎品建立圖示前先問 AllowPrize，不能用就跳到迴圈尾端。
constexpr uint32_t kPrize = 0x43BC8A4;      // mov edx,[r14+r8+8] / lea rcx,[rbp+10h]
constexpr uint32_t kPrizeNext = 0x43BC8AD;
constexpr uint32_t kPrizeSkip = 0x43BCA7F;  // inc rsi / add r14,0Ch / cmp rsi,r13
constexpr uint32_t kCave = 0x372CAA3;       // kNew 尾端剩下的空位，放 14 位元組的絕對跳轉
constexpr uint32_t kMyCharacter = 0x3A779A0;
constexpr uint32_t kJobSlot = 0xFA0;        // 角色虛擬函式表：取職業編號
const uint8_t kPrizeOld[9] = {0x43, 0x8B, 0x54, 0x06, 0x08, 0x48, 0x8D, 0x4D, 0x10};
const uint8_t kPrizeSkipOld[7] = {0x48, 0xFF, 0xC6, 0x49, 0x83, 0xC6, 0x0C};
const uint8_t kMyCharacterOld[3] = {0x48, 0x8B, 0x0D};

#include "GiftJobs.inc"

uint8_t* g_base;

// 查不到職業或不是禮包機的獎品，一律照原本顯示。
bool AllowPrize(uint32_t item) {
    size_t lo = 0, hi = sizeof(kGiftJobs) / sizeof(kGiftJobs[0]);
    while (lo < hi) {
        size_t mid = (lo + hi) / 2;
        if (kGiftJobs[mid].item < item) lo = mid + 1; else hi = mid;
    }
    if (lo == sizeof(kGiftJobs) / sizeof(kGiftJobs[0]) || kGiftJobs[lo].item != item) return true;
    void* me = reinterpret_cast<void* (*)()>(g_base + kMyCharacter)();
    if (!me) return true;
    int job = (*reinterpret_cast<int (***)(void*)>(me))[kJobSlot / 8](me);
    if (job < 0 || job > 15 || job == 9 || job == 10) return true;
    return (kGiftJobs[lo].jobs >> job & 1) != 0;
}

// 商城禮包預覽視窗：每放一項就換下一格，原本不檢查格數（視窗 +458h 起共 10 格，每格 10h）。
// 換掉的 22 個位元組是重複的範圍檢查（同一輪迴圈開頭 0x1FFA96E 已經查過）。
constexpr uint32_t kPreview = 0x1FFA9A6;
const uint8_t kPreviewOld[22] = {
    0x48, 0x85, 0xF6, 0x74, 0x05, 0x48, 0x8B, 0x06, 0xEB, 0x02, 0x33, 0xC0,
    0x48, 0x3B, 0x78, 0x10, 0x0F, 0x83, 0xC0, 0x00, 0x00, 0x00,
};
const uint8_t kPreviewNew[22] = {
    0x49, 0x8D, 0x84, 0x24, 0xF8, 0x04, 0x00, 0x00,        // lea rax,[r12+4F8h]（第 10 格之後）
    0x4C, 0x3B, 0xF0,                                      // cmp r14,rax
    0x73, 0x37,                                            // jae 0x1FFA9EA（迴圈正常出口）
    0x0F, 0x1F, 0x84, 0x00, 0x00, 0x00, 0x00, 0x00, 0x90,  // nop
};

// 客戶端執行庫的「參數錯誤」入口：不會回來的版本，與會回來的版本。
constexpr uint32_t kInvalidCore = 0x5A89E2C, kInvalidAbort = 0x5A89EFC, kInvalidWatson = 0x5A89F2C;
const uint8_t kInvalidAbortOld[20] = {
    0x48, 0x83, 0xEC, 0x38, 0x48, 0x83, 0x64, 0x24, 0x20, 0x00, 0x45, 0x33, 0xC9, 0x45, 0x33, 0xC0,
    0x33, 0xD2, 0x33, 0xC9,
};

HMODULE g_module;
HANDLE g_log = INVALID_HANDLE_VALUE;

void Log(const char* text) {
    if (g_log == INVALID_HANDLE_VALUE) return;
    char line[256];
    int n = snprintf(line, sizeof(line), "%s\r\n", text);
    DWORD done;
    if (n > 0) WriteFile(g_log, line, static_cast<DWORD>(n), &done, nullptr);
}

bool Write(uint8_t* site, const uint8_t* code, size_t size) {
    DWORD old, ignored;
    if (!VirtualProtect(site, size, PAGE_EXECUTE_READWRITE, &old)) return false;
    memcpy(site, code, size);
    VirtualProtect(site, size, old, &ignored);
    FlushInstructionCache(GetCurrentProcess(), site, size);
    return true;
}

void Put(uint8_t*& at, const void* bytes, size_t size) { memcpy(at, bytes, size); at += size; }
void PutAddress(uint8_t*& at, const void* address) { memcpy(at, &address, 8); at += 8; }

bool InstallJobFilter(uint8_t* base) {
    if (memcmp(base + kPrize, kPrizeOld, sizeof(kPrizeOld)) != 0 ||
        memcmp(base + kPrizeSkip, kPrizeSkipOld, sizeof(kPrizeSkipOld)) != 0 ||
        memcmp(base + kMyCharacter, kMyCharacterOld, sizeof(kMyCharacterOld)) != 0) return false;
    auto* code = static_cast<uint8_t*>(VirtualAlloc(nullptr, 4096, MEM_COMMIT | MEM_RESERVE, PAGE_READWRITE));
    if (!code) return false;
    g_base = base;
    uint8_t* at = code;
    const uint8_t head[] = {
        0x48, 0x83, 0xEC, 0x30,              // sub rsp,30h
        0x43, 0x8B, 0x54, 0x06, 0x08,        // mov edx,[r14+r8+8]
        0x89, 0x54, 0x24, 0x20,              // mov [rsp+20h],edx
        0x43, 0x8B, 0x0C, 0x06,              // mov ecx,[r14+r8]
        0x48, 0xB8 };                        // mov rax,AllowPrize
    Put(at, head, sizeof(head));
    PutAddress(at, reinterpret_cast<const void*>(&AllowPrize));
    const uint8_t tail[] = {
        0xFF, 0xD0,                          // call rax
        0x8B, 0x54, 0x24, 0x20,              // mov edx,[rsp+20h]
        0x48, 0x83, 0xC4, 0x30,              // add rsp,30h
        0x84, 0xC0,                          // test al,al
        0x74, 0x12,                          // jz skip
        0x48, 0x8D, 0x4D, 0x10,              // lea rcx,[rbp+10h]
        0xFF, 0x25, 0, 0, 0, 0 };            // jmp [next]
    Put(at, tail, sizeof(tail));
    PutAddress(at, base + kPrizeNext);
    const uint8_t skip[] = {0xFF, 0x25, 0, 0, 0, 0};
    Put(at, skip, sizeof(skip));             // skip: jmp [kPrizeSkip]
    PutAddress(at, base + kPrizeSkip);
    DWORD old;
    if (!VirtualProtect(code, 4096, PAGE_EXECUTE_READ, &old)) return false;
    FlushInstructionCache(GetCurrentProcess(), code, 4096);
    uint8_t jump[14] = {0xFF, 0x25, 0, 0, 0, 0};
    memcpy(jump + 6, &code, 8);
    if (!Write(base + kCave, jump, sizeof(jump))) return false;
    uint8_t hook[5] = {0xE9};
    int32_t distance = static_cast<int32_t>(static_cast<int64_t>(kCave) - (kPrize + 5));
    memcpy(hook + 1, &distance, 4);
    return Write(base + kPrize, hook, sizeof(hook));
}

bool InstallPreviewLimit(uint8_t* base) {
    return memcmp(base + kPreview, kPreviewOld, sizeof(kPreviewOld)) == 0 &&
        Write(base + kPreview, kPreviewNew, sizeof(kPreviewNew));
}

// 查技能加成表：jne／jl 原本跳到拋例外的 0x4CB92EC，改跳到正常返回的 0x4CB92DC。
constexpr uint32_t kCase = 0x4CB92B3;
const uint8_t kCaseOld[7] = {0x75, 0x37, 0x3B, 0x79, 0x20, 0x7C, 0x32};
const uint8_t kCaseNew[7] = {0x75, 0x27, 0x3B, 0x79, 0x20, 0x7C, 0x22};

bool InstallMissingCase(uint8_t* base) {
    return memcmp(base + kCase, kCaseOld, sizeof(kCaseOld)) == 0 && Write(base + kCase, kCaseNew, sizeof(kCaseNew));
}

void LogStack(const char* title, uint32_t code, void* const* frames, int count) {
    char line[250];
    int n = snprintf(line, sizeof(line), "%s code=%08lX", title, static_cast<unsigned long>(code));
    for (int i = 0; i < count && n > 0 && n < 225; i++) {
        uint64_t rva = static_cast<uint64_t>(static_cast<uint8_t*>(frames[i]) - g_base);
        if (rva < 0x10000000) n += snprintf(line + n, sizeof(line) - n, " %llX", static_cast<unsigned long long>(rva));
    }
    Log(line);
}

// 取代客戶端的 _invalid_parameter_noinfo_noreturn：先記下是哪裡呼叫的，再照原本流程走。
void InvalidAbort() {
    void* frames[24];
    LogStack("client invalid parameter", 0xC0000417, frames, CaptureStackBackTrace(1, 24, frames, nullptr));
    reinterpret_cast<void (*)(void*, void*, void*, unsigned, uintptr_t)>(g_base + kInvalidCore)(nullptr, nullptr, nullptr, 0, 0);
    reinterpret_cast<void (*)(void*, void*, void*, unsigned, uintptr_t)>(g_base + kInvalidWatson)(nullptr, nullptr, nullptr, 0, 0);
}

// 只記錄，不處理。存取違規已由客戶端核心記在 client.log。
LONG CALLBACK NoteException(EXCEPTION_POINTERS* info) {
    static LONG count;
    const DWORD code = info->ExceptionRecord->ExceptionCode;
    if (code != EXCEPTION_STACK_OVERFLOW && code != EXCEPTION_INT_DIVIDE_BY_ZERO && code != EXCEPTION_ILLEGAL_INSTRUCTION &&
        code != 0xE06D7363 && code != 0xC0000374) return EXCEPTION_CONTINUE_SEARCH;
    if (InterlockedIncrement(&count) > 40) return EXCEPTION_CONTINUE_SEARCH;
    void* frames[24] = {info->ExceptionRecord->ExceptionAddress};
    int n = 1;
    if (code != EXCEPTION_STACK_OVERFLOW) n += CaptureStackBackTrace(1, 23, frames + 1, nullptr);
    LogStack("client exception", code, frames, n);
    return EXCEPTION_CONTINUE_SEARCH;
}

bool InstallCrashNotes(uint8_t* base) {
    g_base = base;
    AddVectoredExceptionHandler(0, NoteException);
    if (memcmp(base + kInvalidAbort, kInvalidAbortOld, sizeof(kInvalidAbortOld)) != 0) return false;
    uint8_t jump[14] = {0xFF, 0x25, 0, 0, 0, 0};
    void (*target)() = &InvalidAbort;
    memcpy(jump + 6, &target, 8);
    return Write(base + kInvalidAbort, jump, sizeof(jump));
}

const char* Install(uint8_t* base) {
    const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return "unsupported DNF.exe build";
    const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE || nt->FileHeader.TimeDateStamp != kTimestamp ||
        nt->OptionalHeader.SizeOfImage < kSite + sizeof(kOld)) return "unsupported DNF.exe build";
    uint8_t* site = base + kSite;
    uint8_t* click = base + kClick;
    if (memcmp(click, kClickNew, sizeof(kClickNew)) == 0) return "already installed";
    if (memcmp(site, kOld, sizeof(kOld)) != 0 || memcmp(click, kClickOld, sizeof(kClickOld)) != 0) return "unexpected code, not installed";
    for (const Slot6& p : kSlot6)
        if (memcmp(base + p.at, p.code, p.size) != 0) return "unexpected window code, not installed";
    // 先寫被跳到的那段，再接上點擊名單。
    if (!Write(site, kNew, sizeof(kNew))) return "protect failed, not installed";
    if (!Write(click, kClickNew, sizeof(kClickNew))) return "installed vending=1 click=0";
    for (const Slot6& p : kSlot6)
        if (!Write(base + p.at + p.size - 1, &kNever, 1)) return "installed vending=1 click=1 slot6=0";
    return InstallJobFilter(base) ? "installed vending=1 click=1 slot6=1 jobs=1" : "installed vending=1 click=1 slot6=1 jobs=0";
}

DWORD WINAPI Boot(void*) {
    wchar_t dir[MAX_PATH * 2] = {}, path[MAX_PATH * 2 + 40];
    GetModuleFileNameW(g_module, dir, MAX_PATH * 2 - 1);
    if (wchar_t* slash = wcsrchr(dir, L'\\')) *slash = 0;
    swprintf_s(path, L"%ls\\dnfvending-%lu.log", dir, GetCurrentProcessId());
    g_log = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    const char* result = "module unreadable";
    __try { result = Install(reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr))); }
    __except (EXCEPTION_EXECUTE_HANDLER) { }
    Log(result);
    if (strncmp(result, "installed", 9) == 0) {
        bool preview = false, missing = false, notes = false;
        __try {
            uint8_t* base = reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr));
            preview = InstallPreviewLimit(base);
            missing = InstallMissingCase(base);
            notes = InstallCrashNotes(base);
        }
        __except (EXCEPTION_EXECUTE_HANDLER) { }
        Log(preview ? "shop preview limit=1" : "shop preview limit=0");
        Log(missing ? "avatar missing case=1" : "avatar missing case=0");
        Log(notes ? "crash notes=1" : "crash notes=0");
    }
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
            // 日誌與狀態留在本 DLL，不讓它被卸載。
            HMODULE pinned;
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                reinterpret_cast<LPCWSTR>(&Boot), &pinned);
            if (HANDLE thread = CreateThread(nullptr, 0, Boot, nullptr, 0, nullptr)) CloseHandle(thread);
        }
    }
    return TRUE;
}
