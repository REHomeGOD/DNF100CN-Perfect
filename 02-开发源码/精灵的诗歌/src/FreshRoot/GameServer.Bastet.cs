using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace FreshRoot;

public sealed partial class GameServer
{
    private bool BastetOpen() => Activities.VisibleEventIds().Contains((ushort)2514);
    private string BastetDeny(GameSession s)
    {
        if (!CurrentPlayer(s) || s.Phase!="Town" || s.Town!=107 || s.Area!=0 ||
            s.SpecialRunKind!=0 || s.SpecialRunPartyId!=0 || _parties.Members(s.PartyId).Count>1)
            return "请从异次元遗迹单人进入。";
        if (!BastetOpen()) return "每周地下城活动当前未开启。";
        if (s.Selected.Level<50 || !QuestCatalog.EffectiveCompleted(s.Selected).Contains(8709u))
            return "50 级起在赛丽亚旅馆左下角找事务所的黛娜，先完成「巴斯泰托」。";
        if (_store.BastetUsed(s.Selected,DateTimeOffset.UtcNow)>=3)
            return "本账号本周的 3 次入场机会已用完。";
        return null;
    }

    private async Task SendBastetCountAsync(Stream stream,GameSession s)
    {
        if (CurrentPlayer(s) && BastetOpen())
            await SendAsync(stream,s,0,537,_store.BastetCountPacket(s.Selected,DateTimeOffset.UtcNow),"bastet-entry537");
    }

    // 400000096 is also a Prey room. Never resolve this selection through
    // the single-room fallback. The .dgn lists nine mazes, including repeats.
    private static SirocoQuestChain.Layout ChooseBastetLayout() =>
        WeeklyRift.Layout((byte)Random.Shared.Next(9));

    private static bool BastetActive(GameSession s) =>
        s.BastetToken>0 && s.Selected!=null && s.Account==s.Selected.AccountId &&
        s.DungeonId==WeeklyRift.Dungeon && s.DungeonDifficulty==1 &&
        s.ActiveDungeonRoute is {Dungeon:WeeklyRift.Dungeon} plan &&
        plan.Rooms.Any(r=>r.Id==s.MapId);

    private List<DungeonGroundDrop> BastetGround(GameSession s, uint mob)
    {
        var items=new List<DungeonGroundDrop>();
        if (!BastetActive(s) || s.MapId!=s.ActiveDungeonRoute.Boss) return items;
        // The invisible 499 is destroyed when 500 falls (proc_hide.act).
        // Accept either notification order, with just one award on the visible chest.
        uint rewardMob=(s.MapId,mob) switch
        {
            (400000470,407000476) or (400000475,407000493) or (400000480,407000483) => mob,
            (400000486 or 400000492 or 400000498,407000500) => 407000499,
            _ => 0
        };
        if(rewardMob==0) return items;
        ushort scene=1000;
        foreach(var pair in _store.ClaimBastet(s.Selected,s.BastetToken,rewardMob))
        {
            while (s.GroundDrops.ContainsKey(70000u+scene) || s.GroundDrops.Values.Any(d=>d.Scene==scene)) scene++;
            uint key=70000u+scene;
            var drop=new DungeonGroundDrop(key,scene++,pair.Item,pair.Count,s.MapId);
            s.GroundDrops.Add(key,drop);
            items.Add(drop);
        }
        return items;
    }
}
