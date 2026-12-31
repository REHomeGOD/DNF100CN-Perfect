#nullable enable
using System;
using System.Linq;
using System.Threading;

namespace FreshRoot;

// us100_careers.dll 依此判断当前角色能否使用协战师和蓝拳使者的战斗表现。
// 1.3 原版只支持全服一人在线，这里改为按账号查找各自的角色，互不影响。
// 只读取状态，不修改角色或存档。DLL 每 850 毫秒续期，4.5 秒没有回复即停用。
public sealed partial class GameServer
{
    private static int _careerSerial;

    // knight5 是 1.6 版 us100_careers.dll 新增的栏位，旧版会忽略。
    private static object CareerChanged(int gunner, int priest) =>
        new { status = "changed", v = 1, captions = gunner | (priest << 1), knight5 = ImperialKnight.Enabled ? 1 : 0 };

    private bool CareerOwner(GameSession s) =>
        s.Stream != null && !s.ExitHandled && !s.Closing && CurrentPlayer(s);

    private GameSession? CareerSession(string account, int cid = 0)
    {
        var mine = _online.Values.Where(s => s.Account == account && CareerOwner(s) &&
            (cid == 0 || s.Selected?.Id == cid)).Take(2).ToArray();
        return mine.Length == 1 ? mine[0] : null;
    }

    internal int CareerCharacter(string account) => CareerSession(account)?.Selected?.Id ?? 0;

    private static bool CareerTrial(GameSession s) =>
        s.DungeonId == CareerPreview.Dungeon && s.MapId == CareerPreview.Room && s.Phase == "Dungeon";

    private static bool CareerTrialLoading(GameSession s) =>
        s.DungeonId == CareerPreview.Dungeon && s.Phase == "DungeonSelect" && (s.Selected?.Job is 5 or 14 || ImperialKnight.Role(s.Selected));

    // 序号只在换角色、重新进城或进出试玩时更换。续期期间必须保持不变。
    private static uint CareerSelection(GameSession s, int cid, bool trial)
    {
        lock (s.CareerGate)
        {
            var now = (cid, Volatile.Read(ref s.RelayVisit), trial);
            if (s.CareerSerial == 0 || s.CareerSeen != now)
            {
                s.CareerSeen = now;
                s.CareerSerial = (uint)(Interlocked.Increment(ref _careerSerial) & int.MaxValue);
                if (s.CareerSerial == 0) s.CareerSerial = 1;
            }
            return s.CareerSerial;
        }
    }

    internal object CareerState(string account, int cid)
    {
        if (cid < 0) return new { status = "invalid" };
        if (!ModCatalog.CollectionEnabled) return new { status = "disabled" };
        int gunner = SkillBranches.HasBranch(5, 5) ? 1 : 0, priest = SkillBranches.HasBranch(14, 5) ? 1 : 0;
        // 建角画面只需要名称。
        if (cid == 0 || CareerSession(account, cid) is not {} s || CareerTrialLoading(s) || s.Selected is not {} row)
            return CareerChanged(gunner, priest);

        int branch = CharStore.GetGrowType(row) & 15;
        bool trial = CareerTrial(s), dead = s.PlayerDead;
        bool solo = s.SpecialRunMembers <= 1;
        if (solo && s.PartyId != 0)
        {
            var party = _parties.Members(s.PartyId);
            solo = party.Count == 1 && party[0].Item1 == s.Account && party[0].Item2 == cid;
        }
        var entered = s.DungeonEnteredAt;
        uint visit = s.Phase is "DungeonSelect" or "Dungeon" && entered != default
            ? (uint)(entered.ToUnixTimeMilliseconds() & int.MaxValue) | 1u : 0u; // 留在有符号整数范围内
        bool ready = !dead && (trial || branch == 5) &&
            (row.Job == 5 && gunner == 1 || row.Job == 14 && priest == 1 ||
             ImperialKnight.Is(row.Job, branch) && ImperialKnight.Enabled && (!trial || solo));
        uint selection = ready ? CareerSelection(s, cid, trial) : 0;
        // 读取途中换了角色或场景时，不能把前后两个状态拼在一起。
        if (!CareerOwner(s) || s.Selected?.Id != cid || CareerTrial(s) != trial || CareerTrialLoading(s))
            return CareerChanged(gunner, priest);

        if (ready)
        {
            var seen = (selection, visit, solo);
            bool fresh;
            lock (s.CareerGate) { fresh = s.CareerLogged != seen; s.CareerLogged = seen; }
            if (fresh) _log.Write($"DIAG career-state char={cid} job={row.Job} grow={CharStore.GetGrowType(row)} selection={selection} visit={visit} dungeon={s.DungeonId} trial={trial} solo={solo}");
        }
        return new
        {
            status = "careers", v = 1, cid, job = row.Job, branch, gunner5 = gunner, priest5 = priest,
            knight5 = ImperialKnight.Enabled ? 1 : 0,
            trial = trial ? 1 : 0, solo = solo ? 1 : 0, visit, dead = dead ? 1 : 0, selection
        };
    }

    // 只为两职业留下施放记录，用来对照技能无效或闪退的时间点。
    private void LogCareerCast(GameSession s, CharRow row, int skill, int bytes, string result)
    {
        if (!ModCareers.Supported(row.Job, CharStore.GetGrowType(row) & 15) && !ImperialKnight.Role(row)) return;
        _log.Write($"DIAG career-cast38 char={row.Id} job={row.Job} grow={CharStore.GetGrowType(row)} skill={skill} bytes={bytes} map={s.MapId} result={result}");
    }

    internal static string CareerStateSelfTest()
    {
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException("career-state-selftest FAIL " + name); }
        var s = new GameSession();
        uint first = CareerSelection(s, 7, false);
        Check(first != 0 && CareerSelection(s, 7, false) == first, "stable");
        uint trial = CareerSelection(s, 7, true);
        Check(trial != first && CareerSelection(s, 7, true) == trial, "trial");
        Interlocked.Increment(ref s.RelayVisit);
        Check(CareerSelection(s, 7, true) != trial, "visit");
        Check(CareerSelection(new GameSession(), 7, true) != CareerSelection(s, 7, true), "session");
        s.DungeonId = CareerPreview.Dungeon; s.MapId = CareerPreview.Room; s.Phase = "Dungeon";
        Check(CareerTrial(s) && !CareerTrialLoading(s), "trial-room");
        // 职业专属技能与基础职业技能不能同时开放。
        foreach (var (job, off, on) in new[] { (5, new[] {12,13,14,27,30,33,37,56,342}, 196), (14, new[] {2,5,8,9,11,12,23}, 172) })
        {
            if (!SkillBranches.HasBranch(job, 5)) continue;
            foreach (int id in off) Check((SkillBranches.Get(job, id, 5)?.GrowMax0 ?? 0) == 0, $"cap-{job}-{id}");
            var start = SkillBranches.Initial(5, 15, job);
            Check(start.Any(v => v[0] == on && v[1] == 1), $"initial-{job}-{on}");
        }
        return "career-state-selftest PASS careers=" + (SkillBranches.HasBranch(5, 5) && SkillBranches.HasBranch(14, 5));
    }
}
