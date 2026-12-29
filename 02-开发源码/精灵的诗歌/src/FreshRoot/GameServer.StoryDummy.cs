#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

internal static class StoryDummy
{
    // 剧情终点的隐形占位怪。109012352 的 stay_4.act 一出现就自毁（3265 的 70174），
    // 其余由动作或电影销毁。跳过动画时，死亡回报都可能早于本房的 C37。
    internal static bool Is(uint code) => code is 70215 or 70216 or 70226 or 70227 or 109012352;

    internal sealed record EarlyDeath(int Character,DateTimeOffset Entry,uint Quest,uint Dungeon,uint Map,byte[] Body);
}

public sealed partial class GameServer
{
    // 换房途中收到的占位怪死亡先记下，不当场记功。只认本次路线、当前房间里实际发出的那一只。
    private bool HoldStoryDummy(GameSession s,byte[] body)
    {
        if (s.Phase!="DungeonSelect" || s.SpecialRunKind!=0 || s.PlayerDead || s.SettlementStarted ||
            s.SettlementPublished || s.DungeonEnteredAt==default || !AwakeningTrial.DeathFrame(body) ||
            !CurrentPlayer(s) || s.ActiveDungeonRoute is not {Quest:>0} route ||
            route.Quest!=s.SirocoChainQuest || route.Dungeon!=s.DungeonId ||
            SirocoQuestChain.CurrentRoom(route,s)==null) return false;
        uint actor=BitConverter.ToUInt32(body,0);
        if (!Packets.BaseRoomMonsters(s.MapId).Any(m=>m.Item1==actor && m.Item4==3 && StoryDummy.Is(m.Item2)))
            return false;
        s.PendingStoryDummy = new(s.Selected.Id,s.DungeonEnteredAt,route.Quest,s.DungeonId,s.MapId,body.ToArray());
        return true;
    }

    private async Task ResumeStoryDummyAsync(Stream stream,GameSession s,string remote)
    {
        var early=s.PendingStoryDummy;
        s.PendingStoryDummy=null;
        if (early==null || s.Phase!="Dungeon" || s.PlayerDead || !CurrentPlayer(s) ||
            s.Selected.Id!=early.Character || s.DungeonEnteredAt!=early.Entry ||
            s.SirocoChainQuest!=early.Quest || s.DungeonId!=early.Dungeon || s.MapId!=early.Map) return;
        _log.Write($"DIAG story-dummy-resume id={s.Selected.Id} quest={early.Quest} map={early.Map}");
        await DispatchCoreAsync(stream,s,remote,39,early.Body);
    }
}
