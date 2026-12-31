using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class QuestObjects
{
    internal sealed record Placement(uint Quest, int Count, bool Collection);
    internal sealed record EarlyReport(int Character,DateTimeOffset Entry,uint Route,
        uint Dungeon,uint Map,uint Code,byte[] Body);

    // Only these three object hunts are also the DGN's explicit clear
    // condition. An already completed hunt on a later visit is not evidence
    // that the current scene ran. The altar in 70092 has no such condition.
    internal static bool AllowsClear(GameSession s) => s.SirocoChainQuest switch
    {
        3205 => s.DungeonId==25 && s.MapId==53493 && s.DestroyedQuestObjects.ContainsKey((53493,80458)),
        3210 => s.DungeonId==27 && s.MapId==53508 && s.DestroyedQuestObjects.ContainsKey((53508,80456)),
        3446 => s.DungeonId==146 && s.MapId==53627 && s.DestroyedQuestObjects.ContainsKey((53627,80454)),
        _ => true
    };

    internal static Placement Find(uint dungeon, uint map, uint code) =>
        Rooms.GetValueOrDefault((dungeon, map, code));

    // 原 QST 的物件狩猎或收集来源确实还出现在首领房。击破和延迟演出可能晚于 C46，
    // 例如 3577 的三台 10199 全在终房，5947 的 Thank.act 最后才销毁计数器。
    // 只允许该次剧情末房内已有的目标，仍用 Rooms 的原版位置上限，回城后不再受理。
    internal static bool FinalRoomTarget(uint quest,uint map,uint code) => (quest,map,code) switch
    {
        (3455,70229,18568) or (3519,92200,8824) or (3545,92396,8963) or
        (3577,57857,10197 or 10198 or 10199) or (3646,91907,10624) or
        (3735,76518,16111 or 16112) or (3738,76537,16120) or
        (5947,292105339,109034854) or (5964,59597,109022849) => true,
        _ => false
    };

    // CN100's passive-object C39 starts with the object code and FFFF owner.
    // It has no damage totals. The byte following the variable actor flag is
    // one, where the regular monster report writes zero in a longer layout.
    internal static bool IsObjectReport(byte[] body) =>
        body.Length >= 70 && BitConverter.ToUInt16(body, 4) == ushort.MaxValue &&
        body.AsSpan(6, 30).IndexOfAnyExcept((byte)0) < 0 && body[37] == 1;
}

public sealed partial class GameServer
{
    private static bool TobyRoom(GameSession s) =>
        s.ActiveDungeonRoute is {Quest:3146,Dungeon:3,First:76131} &&
        s.SirocoChainQuest==3146 && s.DungeonId==3 && s.MapId==76131 &&
        !s.SettlementStarted && !s.SettlementPublished;

    // A skipped scene can destroy its single dummy before the room's first
    // C37. Only retain a real C39 for this exact visit, never synthesize one.
    private bool HoldStoryObject(GameSession s,byte[] body)
    {
        if(s.Phase!="DungeonSelect" || s.PlayerDead || s.SettlementStarted || s.SettlementPublished ||
           s.DungeonEnteredAt==default || !QuestObjects.IsObjectReport(body) ||
           !CurrentPlayer(s) || s.ActiveDungeonRoute is not {Quest:>0} route ||
           route.Quest!=s.SirocoChainQuest || route.Dungeon!=s.DungeonId ||
           SirocoQuestChain.CurrentRoom(route,s)==null) return false;
        uint code=BitConverter.ToUInt32(body,0);
        var point=QuestObjects.Find(s.DungeonId,s.MapId,code);
        bool step=point is {Count:1,Collection:false,Quest:3157 or 3205 or 3210 or 3258 or 3425 or 3446 or 3682}
            && (point.Quest==route.Quest || EpicQuests.ParentOf(point.Quest)==route.Quest)
            && s.AcceptedQuests.Contains(point.Quest);
        bool scene=StoryScene.For(route.Quest)?.IsObject(s,code)==true && s.AcceptedQuests.Contains(route.Quest);
        if(!step && !scene) return false;
        if(!s.DestroyedQuestObjects.ContainsKey((s.MapId,code)))
            s.PendingStoryObject ??= new(s.Selected.Id,s.DungeonEnteredAt,route.Quest,s.DungeonId,s.MapId,code,body[..70]);
        return true;
    }

    private async Task ResumeStoryObjectAsync(Stream stream,GameSession s)
    {
        var report=s.PendingStoryObject;
        s.PendingStoryObject=null;
        if(report==null || s.Phase!="Dungeon" || s.PlayerDead || s.SettlementStarted || s.SettlementPublished ||
            !CurrentPlayer(s) || s.Selected.Id!=report.Character || s.DungeonEnteredAt!=report.Entry ||
            s.SirocoChainQuest!=report.Route || s.DungeonId!=report.Dungeon || s.MapId!=report.Map ||
            s.ActiveDungeonRoute is not {} route || route.Quest!=report.Route ||
            route.Dungeon!=s.DungeonId || SirocoQuestChain.CurrentRoom(route,s)==null) return;
        await HandleQuestObjectAsync(stream,s,report.Code,report.Body,held:true);
    }

    private async Task<bool> HandleQuestObjectAsync(Stream stream, GameSession s, uint code, byte[] body, bool held=false)
    {
        if (await HandleTimeRiftObjectAsync(stream,s,code,body)) return true;
        if (await HandlePowerObjectAsync(stream,s,code,body)) return true;
        if (await HandleMermaidQuestAsync(stream,s,code,body)) return true;
        if (await HandleGraveTowerQuestAsync(stream,s,code,body)) return true;
        var point = QuestObjects.Find(s.DungeonId, s.MapId, code);
        if (s.SirocoChainQuest==3146 && code==13099 && QuestObjects.IsObjectReport(body) &&
            (!TobyRoom(s) || !CurrentPlayer(s))) return true;
        if (point == null) return await HandleStorySceneObjectAsync(stream,s,code,body);
        // A scene object is never a monster actor. Do not count a kill, award
        // monster XP, or publish its 32-bit code as a truncated N38 actor.
        var layout = s.ActiveDungeonRoute;
        var before = s.Selected;
        bool finalTarget = layout!=null && layout.Quest==point.Quest && layout.Boss==s.MapId &&
            QuestObjects.FinalRoomTarget(point.Quest,s.MapId,code);
        if (layout == null || layout.Dungeon != s.DungeonId || layout.Quest!=s.SirocoChainQuest ||
            (s.SettlementPublished && point.Quest is not (3258 or 3425) && !finalTarget) ||
            s.Phase!="Dungeon" || s.PlayerDead || !CurrentPlayer(s) || before == null ||
            SirocoQuestChain.CurrentRoom(layout,s)==null ||
            !s.AcceptedQuests.Contains(point.Quest) || !QuestObjects.IsObjectReport(body)) return true;
        uint parent = EpicQuests.ParentOf(point.Quest);
        if (layout.Quest != point.Quest && (parent == 0 || layout.Quest != parent)) return true;
        var key = (s.MapId, code);
        int previous = s.DestroyedQuestObjects.GetValueOrDefault(key);
        // 同房同种物件的正文可以完全相同。只拒绝已经处理过的同序号原包，
        // 不按时间或物件号去重。C37 恢复的单次演出不能借用 C37 的序号。
        if (previous >= point.Count || (!held && GoodsReplay(s,before.Id,39,body))) return true;
        void CountObject()
        {
            if (!held) GoodsReplay(s,before.Id,39,body,true);
            s.DestroyedQuestObjects[key] = previous + 1;
        }

        if (parent != 0)
        {
            var result = _store.FinishObjectStep(before, point.Quest, s.DungeonId, s.DungeonDifficulty, code);
            if (result == null) return true;
            CountObject();
            ApplyTicketRow(s, result.Row);
            await SendAsync(stream, s, 0, 342, QuestCatalog.Completed(result.Row, AccelerationAreaUnlocks(s, result.Row)), "object-step342", compressed:true);
            await SendAsync(stream, s, 0, 21, Packets.QuestList(result.Row.Level, QuestCatalog.Available(result.Row, Activities)), "object-next21");
        }
        else if (point.Collection)
        {
            var drops = _store.GrantQuestCollections(before, s.DungeonId, s.DungeonDifficulty, code, 3);
            // A failed write or a full quest tab may be retried. A valid
            // roll with no drop still consumes the object for this room.
            if (drops.Row == null) return true;
            CountObject();
            if (drops.Updates.Count == 0) return true;
            ApplyTicketRow(s, drops.Row);
            await SendQuestInventoryChangesAsync(stream, s, before, drops.Row);
        }
        else
        {
            var result = _store.RecordEpicHuntKill(before, s.DungeonId, code, s.DungeonDifficulty, 3, false, point.Quest);
            if (result.Row == null) return true;
            CountObject();
            if (result.Changed) ApplyTicketRow(s, result.Row);
            else if (point.Quest is not (3205 or 3210 or 3446)) return true;
        }

        await SendAsync(stream, s, 0, 561, Packets.ActiveQuestList(
            QuestCatalog.EffectiveAccepted(s.Selected, s.AcceptedQuests), s.Selected), "quest-object561");
        _log.Write($"DIAG quest-object quest={point.Quest} dungeon={s.DungeonId} map={s.MapId} code={code} count={previous+1}/{point.Count}");

        // 3205, 3210, 3446 end with a cutscene and no enemy death to trigger
        // the normal clear flow. Its object can be destroyed well after C37.
        if (!s.SettlementStarted && !s.SettlementPublished && layout.Quest == point.Quest &&
            QuestObjects.AllowsClear(s) && StoryFullClear.CanSettle(s) &&
            SirocoQuestChain.IsEndRoom(layout, s.MapId) && Packets.RoomMonsterCount(s.MapId) == 0 &&
            CharStore.QuestRemaining(s.Selected, point.Quest) == 0)
        {
            s.SettlementStarted = true;
            await SendAsync(stream, s, 0, 31, new byte[1], "object-scene-clear31");
        }
        return true;
    }
}
