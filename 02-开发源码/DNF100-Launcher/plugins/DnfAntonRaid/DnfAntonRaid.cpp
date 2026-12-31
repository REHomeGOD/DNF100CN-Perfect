// DnfAntonRaid.dll：安徒恩攻堅客戶端三位元組修復。
//   1. 單人（或人數不足）團長按「開始」時，客戶端原本不送 C2S 658，改一個位元組讓它送。
//   2. 攻堅模式選擇彈窗（Popup 498）的標題圖、肖像圖改用安徒恩專用圖格 89 / 90
//      （需搭配含這兩格的 ImagePacks2，否則可能無圖）。
// 只改記憶體裡的三個位元組，不改 DNF.exe 檔案。版本或位元組對不上就整組跳過，
// 不寫入任何一處，不影響遊戲啟動。來源：1.6 anton_raid_repair.h，已用現行
// /opt/pvf/DNF.exe（timestamp 0x628B6D7A）逐位元組核對。
#include <windows.h>
#include <algorithm>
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

// 只認這個版本的 DNF.exe。SizeOfImage 兩種都收（0xB945000 為現行檔實測值，
// 0xB943000 為 1.6 來源所列的另一種），但三處位元組窗口必須全對才寫入，
// 所以就算大小相同、內容不同，也不會誤改。
constexpr uint32_t kStamp = 0x628B6D7A;
constexpr uint32_t kImageSizeA = 0x0B945000;
constexpr uint32_t kImageSizeB = 0x0B943000;

// 函式開頭簽名，確認 RVA 0x2A59CF0 真的是送 C2S 658 的那個函式。
constexpr uint32_t kFuncRva = 0x02A59CF0;
constexpr uint8_t kFuncPrologue[16] = {
    0x48, 0x89, 0x5C, 0x24, 0x10, 0x48, 0x89, 0x74,
    0x24, 0x18, 0x57, 0x48, 0x83, 0xEC, 0x20, 0x48};

struct Site {
    const char* name;
    uint32_t windowRva;   // 簽名窗口起點
    const uint8_t* orig;  // 原始窗口
    const uint8_t* patched;
    size_t len;
    size_t patchAt;       // 窗口內要改的那一個位元組
};

// cmp byte ptr [rdi+0x110], 1 / ja 送出658處。值 > 門檻才直接送出，
// 值 <= 門檻走後面的組隊檢查（單人在那裡被擋）。門檻 1 -> 0 後，
// 值 >= 1 直接送出；值 0 仍走原檢查。
constexpr uint8_t kSoloOrig[13] = {0x80, 0xBF, 0x10, 0x01, 0x00, 0x00, 0x01,
                                   0x0F, 0x87, 0x9A, 0x00, 0x00, 0x00};
constexpr uint8_t kSoloPatched[13] = {0x80, 0xBF, 0x10, 0x01, 0x00, 0x00, 0x00,
                                      0x0F, 0x87, 0x9A, 0x00, 0x00, 0x00};
// mov edx, 0x16（標題圖格 22）-> 0x59（89）
constexpr uint8_t kTitleOrig[20] = {0x48, 0x8B, 0x4C, 0x24, 0x48, 0x48, 0x85, 0xC9,
                                    0x74, 0x0A, 0xBA, 0x16, 0x00, 0x00, 0x00, 0xE8,
                                    0x9B, 0xF9, 0x9E, 0x02};
constexpr uint8_t kTitlePatched[20] = {0x48, 0x8B, 0x4C, 0x24, 0x48, 0x48, 0x85, 0xC9,
                                       0x74, 0x0A, 0xBA, 0x59, 0x00, 0x00, 0x00, 0xE8,
                                       0x9B, 0xF9, 0x9E, 0x02};
// mov edx, 0x1A（肖像圖格 26）-> 0x5A（90）
constexpr uint8_t kPortraitOrig[20] = {0x48, 0x8B, 0x4C, 0x24, 0x38, 0x48, 0x85, 0xC9,
                                       0x74, 0x0A, 0xBA, 0x1A, 0x00, 0x00, 0x00, 0xE8,
                                       0x29, 0xF9, 0x9E, 0x02};
constexpr uint8_t kPortraitPatched[20] = {0x48, 0x8B, 0x4C, 0x24, 0x38, 0x48, 0x85, 0xC9,
                                          0x74, 0x0A, 0xBA, 0x5A, 0x00, 0x00, 0x00, 0xE8,
                                          0x29, 0xF9, 0x9E, 0x02};

constexpr Site kSites[3] = {
    {"solo-start", 0x02A59DC2, kSoloOrig, kSoloPatched, sizeof(kSoloOrig), 6},
    {"popup498-title", 0x02036791, kTitleOrig, kTitlePatched, sizeof(kTitleOrig), 11},
    {"popup498-portrait", 0x02036803, kPortraitOrig, kPortraitPatched, sizeof(kPortraitOrig), 11},
};

enum class Verdict { kApplied, kWrongVersion, kMismatch, kWriteFailed };

// 回傳 SizeOfImage，版本不符回傳 0。
uint32_t CheckImage(const uint8_t* base) {
    const auto* dos = reinterpret_cast<const IMAGE_DOS_HEADER*>(base);
    if (dos->e_magic != IMAGE_DOS_SIGNATURE) return 0;
    if (dos->e_lfanew < 0x40 || dos->e_lfanew > 0x1000) return 0;
    const auto* nt = reinterpret_cast<const IMAGE_NT_HEADERS64*>(base + dos->e_lfanew);
    if (nt->Signature != IMAGE_NT_SIGNATURE) return 0;
    if (nt->FileHeader.Machine != IMAGE_FILE_MACHINE_AMD64) return 0;
    if (nt->FileHeader.TimeDateStamp != kStamp) return 0;
    if (nt->OptionalHeader.Magic != IMAGE_NT_OPTIONAL_HDR64_MAGIC) return 0;
    const uint32_t size = nt->OptionalHeader.SizeOfImage;
    if (size != kImageSizeA && size != kImageSizeB) return 0;
    if (kFuncRva + sizeof(kFuncPrologue) > size) return 0;
    for (const Site& s : kSites)
        if (s.windowRva + s.len > size) return 0;
    return size;
}

// 寫一個位元組；寫之前在保護開啟後再核對一次現值，對不上就不寫。
bool WriteByte(uint8_t* at, uint8_t from, uint8_t to) {
    if (*at == to) return true;
    if (*at != from) return false;
    DWORD old;
    if (!VirtualProtect(at, 1, PAGE_EXECUTE_READWRITE, &old)) return false;
    bool ok = false;
    if (*at == from) {
        *at = to;
        FlushInstructionCache(GetCurrentProcess(), at, 1);
        ok = true;
    } else if (*at == to) {
        ok = true;
    }
    DWORD ignored;
    VirtualProtect(at, 1, old, &ignored);  // 還原失敗不影響已寫入的位元組
    return ok;
}

Verdict Apply(uint8_t* base) {
    if (!CheckImage(base)) return Verdict::kWrongVersion;
    if (memcmp(base + kFuncRva, kFuncPrologue, sizeof(kFuncPrologue)) != 0)
        return Verdict::kMismatch;
    // 先全部核對，三處都對（原始或已改過）才開始寫；任一處對不上，整組不寫。
    bool needWrite[3];
    for (int i = 0; i < 3; ++i) {
        const Site& s = kSites[i];
        const uint8_t* window = base + s.windowRva;
        if (memcmp(window, s.patched, s.len) == 0) {
            needWrite[i] = false;
        } else if (memcmp(window, s.orig, s.len) == 0) {
            needWrite[i] = true;
        } else {
            Log("mismatch at %s rva=0x%X, nothing written", s.name, s.windowRva + (uint32_t)s.patchAt);
            return Verdict::kMismatch;
        }
    }
    // 只寫要改的那一個位元組；中途失敗就把已寫的還原，不留半套。
    for (int i = 0; i < 3; ++i) {
        if (!needWrite[i]) continue;
        const Site& s = kSites[i];
        if (WriteByte(base + s.windowRva + s.patchAt, s.orig[s.patchAt], s.patched[s.patchAt]))
            continue;
        Log("write failed at %s, rolling back", s.name);
        for (int j = 0; j < i; ++j) {
            if (!needWrite[j]) continue;
            const Site& r = kSites[j];
            WriteByte(base + r.windowRva + r.patchAt, r.patched[r.patchAt], r.orig[r.patchAt]);
        }
        return Verdict::kWriteFailed;
    }
    return Verdict::kApplied;
}

DWORD WINAPI Boot(void*) {
    wchar_t dir[MAX_PATH * 2] = {}, path[MAX_PATH * 2 + 40];
    GetModuleFileNameW(g_module, dir, MAX_PATH * 2 - 1);
    if (wchar_t* slash = wcsrchr(dir, L'\\')) *slash = 0;
    swprintf_s(path, L"%ls\\dnfantonraid-%lu.log", dir, GetCurrentProcessId());
    g_log = CreateFileW(path, FILE_APPEND_DATA, FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
        nullptr, CREATE_ALWAYS, FILE_ATTRIBUTE_NORMAL, nullptr);
    uint8_t* base = reinterpret_cast<uint8_t*>(GetModuleHandleW(nullptr));
    // 插件載入時程式碼段可能還沒解開，簽名對不上先等一下再試；
    // 版本不符（timestamp / 大小）不會變好，立刻跳過。最多等 60 秒，
    // 之後放棄，遊戲照常跑，只是沒有這三處修復。
    Verdict v = Verdict::kMismatch;
    for (int attempt = 0; attempt < 120; ++attempt) {
        v = Apply(base);
        if (v != Verdict::kMismatch) break;
        Sleep(500);
    }
    switch (v) {
        case Verdict::kApplied:
            Log("installed anton=1 (solo-start + popup498 frames 89/90)");
            break;
        case Verdict::kWrongVersion:
            Log("skipped anton=0 unsupported DNF.exe build");
            break;
        case Verdict::kMismatch:
            Log("skipped anton=0 signature mismatch, nothing written");
            break;
        case Verdict::kWriteFailed:
            Log("skipped anton=0 write failed, rolled back");
            break;
    }
    return 0;
}

bool HostIsDnf() {
    wchar_t exe[MAX_PATH * 2] = {};
    GetModuleFileNameW(nullptr, exe, MAX_PATH * 2 - 1);
    const wchar_t* name = wcsrchr(exe, L'\\');
    return _wcsicmp(name ? name + 1 : exe, L"DNF.exe") == 0;
}
}  // namespace

// 登入器用一次性 WH_GETMESSAGE 鉤子載入本 DLL，過程本身不做事。
extern "C" __declspec(dllexport) LRESULT CALLBACK DnfDebugGetMsgHook(int code, WPARAM w, LPARAM l) {
    return CallNextHookEx(nullptr, code, w, l);
}

BOOL WINAPI DllMain(HINSTANCE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = module;
        DisableThreadLibraryCalls(module);
        if (HostIsDnf()) {
            // 改過的位元組在遊戲記憶體裡，本 DLL 不能再被卸載；遊戲結束即還原。
            HMODULE pinned;
            GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_PIN,
                reinterpret_cast<LPCWSTR>(&Boot), &pinned);
            if (HANDLE thread = CreateThread(nullptr, 0, Boot, nullptr, 0, nullptr)) CloseHandle(thread);
        }
    }
    return TRUE;
}
