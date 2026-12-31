// DnfVending.dll：讓 DNF100 認得兩台新的黑鑽售貨機。
// 客戶端把「售貨機 NPC → 獎池編號」寫死在程式裡（NPC 80、81/88、112 對應 1、2、3 號獎池），
// 其他 NPC 不會切換獎池。這裡換掉那一小段，多認 NPC 9051 → 4 號（寵物蛋）、9052 → 5 號（寵物寶珠）。
// 點擊處理另有一份寫死的「點了直接開」NPC 名單（80、81、88、112 等），不在名單內的售貨機按了沒反應，
// 所以把名單比對中的 5 個位元組改成跳到上面那段的空位，多認這兩隻。
// 只改這兩處；內容和預期不同（別的 DNF.exe 版本）就完全不動。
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
//   edx = 80→0、81/88→1、112→2、9051→3、9052→4，其他 NPC 跳到原本的「不切換」出口
//   rbx = NPC 編號的位址，rax = 售貨機視窗；3、4 號另外補上「請投幣」的提示文字編號
const uint8_t kNew[0x8B] = {
    0x8B, 0x08, 0x31, 0xD2, 0x83, 0xF9, 0x50, 0x74, 0x29, 0xFF, 0xC2, 0x83, 0xF9, 0x51, 0x74, 0x22,
    0x83, 0xF9, 0x58, 0x74, 0x1D, 0xFF, 0xC2, 0x83, 0xF9, 0x70, 0x74, 0x16, 0xFF, 0xC2, 0x81, 0xF9,
    0x5B, 0x23, 0x00, 0x00, 0x74, 0x0C, 0xFF, 0xC2, 0x81, 0xF9, 0x5C, 0x23, 0x00, 0x00, 0x74, 0x02,
    0xEB, 0x64, 0x48, 0x89, 0xC3, 0x52, 0x48, 0x83, 0xEC, 0x28, 0x48, 0x8B, 0x0D, 0xB9, 0x55, 0x66,
    0x05, 0xE8, 0x0C, 0xD3, 0xC2, 0x00, 0x48, 0x83, 0xC4, 0x28, 0x5A, 0x83, 0xFA, 0x03, 0x72, 0x0A,
    0xC7, 0x80, 0x00, 0x03, 0x00, 0x00, 0x88, 0x53, 0x00, 0x00, 0xEB, 0x2F, 0x8D, 0x88, 0xA5, 0xDC,
    0xFF, 0xFF, 0x83, 0xF9, 0x01, 0x0F, 0x86, 0xE6, 0x20, 0xFF, 0xFF, 0x2D, 0x11, 0x27, 0x00, 0x00,
    0xE9, 0xFC, 0x1E, 0xFF, 0xFF, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC,
    0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC, 0xCC,
};
static_assert(sizeof(kOld) == sizeof(kNew), "patch size");

// 點擊名單：eax = NPC 編號。kNew 位移 0x5C 起的 25 個位元組：
//   9051、9052 → 直接互動（0x371EB7F）；其他補做被蓋掉的 sub eax,2711h，回到 0x371E99F 照原本比對
constexpr uint32_t kClick = 0x371E99A;
const uint8_t kClickOld[23] = {
    0x2D, 0x11, 0x27, 0x00, 0x00, 0x74, 0x5D, 0x83, 0xE8, 0x01, 0x74, 0x3B,
    0x3D, 0x18, 0x27, 0x00, 0x00, 0x0F, 0x85, 0x69, 0x01, 0x00, 0x00,
};
const uint8_t kClickNew[5] = {0xE9, 0xEB, 0xE0, 0x00, 0x00};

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

const char* Install(uint8_t* base) {
    const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return "unsupported DNF.exe build";
    const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE || nt->FileHeader.TimeDateStamp != kTimestamp ||
        nt->OptionalHeader.SizeOfImage < kSite + sizeof(kOld)) return "unsupported DNF.exe build";
    uint8_t* site = base + kSite;
    uint8_t* click = base + kClick;
    if (memcmp(site, kNew, sizeof(kNew)) == 0 && memcmp(click, kClickNew, sizeof(kClickNew)) == 0) return "installed vending=1 click=1";
    if (memcmp(site, kOld, sizeof(kOld)) != 0 || memcmp(click, kClickOld, sizeof(kClickOld)) != 0) return "unexpected code, not installed";
    // 先寫被跳到的那段，再接上點擊名單。
    if (!Write(site, kNew, sizeof(kNew))) return "protect failed, not installed";
    if (!Write(click, kClickNew, sizeof(kClickNew))) return "installed vending=1 click=0";
    return "installed vending=1 click=1";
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
