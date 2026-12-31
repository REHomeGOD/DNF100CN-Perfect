#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// C1904 和 N2079 是技能自身的 ON/OFF。C439 的指令锁、C331 的指令编辑均独立。
internal static class SkillSealsCN
{
    internal const int Slots = 5, Size = Slots * 4;

    // CN100 明文逐技能 [seal enable] 1。部分主动技能也允许关闭附带效果。
    internal static bool CanSeal(int job, int id) => job switch
    {
        0 => id is 10 or 36 or 76 or 89 or 105 or 244 or 248 or 334,
        1 => id is 45 or 65,
        2 => id is 63 or 66,
        3 => id is 32 or 91 or 167 or 195 or 331,
        4 => id is 24 or 108 or 109,
        5 => id is 63 or 247,
        6 => id is 73 or 98 or 118,
        7 => id is 65 or 110 or 228 or 232,
        8 => id is 35 or 157,
        11 => id is 33 or 38 or 64 or 75 or 96,
        12 => id is 8 or 11 or 39 or 82 or 143,
        13 => id is 57 or 73,
        14 => id is 17 or 62 or 80 or 90 or 284 or 285,
        _ => false
    };

    // 未开第二页时 StyleIndex 为 255，开通后原页仍是 0。
    internal static int PageKey(CharRow row) => (row.Job << 17) | (CharStore.StyleIndex(row)==1 ? 1 << 16 : 0);

    // 03A7495D..03A74A51 按技能号升序写五个槽。空尾没有重置其它技能的含义。
    internal static Dictionary<int,bool>? Read(int job, ReadOnlySpan<byte> body)
    {
        // 後面只可能是封包補零。
        if (body.Length is <Size or >32 || body[Size..].IndexOfAnyExcept((byte)0)>=0) return null;
        body=body[..Size];
        var values = new Dictionary<int,bool>();
        int previous = 0;
        for (int offset=0; offset<Size; offset+=4)
        {
            int id=BinaryPrimitives.ReadUInt16LittleEndian(body[offset..]);
            if (id==0) return body[offset..].IndexOfAnyExcept((byte)0)<0 ? values : null;
            if (id<=previous || !CanSeal(job,id) || body[offset+2]>1 || body[offset+3]!=0) return null;
            values[id]=body[offset+2]!=0;
            previous=id;
        }
        return values;
    }
}

public sealed partial class CharStore
{
    internal void SaveSkillSeals(CharRow row, int page, Dictionary<int,bool> changes)
    {
        UpdateNativeOptions(row.AccountId,row.Id,old =>
        {
            var character=old.Character(row.Id);
            var next=character.SkillSeals==null ? new Dictionary<int,bool>() : new(character.SkillSeals);
            // 舊版 skill_switches（無分頁）首次寫入新欄位時併入當前頁，不丟玩家既有開關。
            if (next.Count==0)
                foreach (var (id,disabled) in SkillSwitches(row))
                    if (SkillSealsCN.CanSeal(row.Job,id)) next[page | id]=disabled;
            bool changed=false;
            foreach (var (id,disabled) in changes)
            {
                int key=page | id;
                if (next.TryGetValue(key,out var saved) && saved==disabled) continue;
                next[key]=disabled;
                changed=true;
            }
            return changed ? old.WithCharacter(row.Id,character with { SkillSeals=next }) : old;
        });
    }
}

public sealed partial class GameServer
{
    // 儲存比下發嚴格：進城快照時 Phase 尚未切到 Town，下發不能因此跳過
    // （舊 skill_switches 下發無 Phase 限制）；C1904 只在城鎮/選圖/副本收。
    private bool CanUseSkillSeals(GameSession s,bool sending=false) =>
        CurrentPlayer(s) && !DuelChannel(s) && s.EmpireFight is not { ActiveRole:1 } &&
        s.DungeonId!=CareerPreview.Dungeon &&
        (sending || s.Phase is "Town" or "Dungeon" or "DungeonSelect");

    private async Task SaveSkillSealsAsync(Stream stream, GameSession s, byte[] body)
    {
        if (!CanUseSkillSeals(s) || s.Selected is not {} row ||
            SkillSealsCN.Read(row.Job,body) is not {Count:>0} entries) return;

        // 客户端定时发送本次技能管理器记住的多项开关，换页不会清掉旧条目。
        // 去掉本次随带的未改条目，防止另一页修改一个技能时顺带改到其余技能。
        int page=SkillSealsCN.PageKey(row);
        var ranks=CharStore.GetSkills(row);
        // 未学习的请求不能占用去重记录，否则学会后的第一次关闭会被当成重送。
        entries=entries.Where(kv=>ranks.GetValueOrDefault(kv.Key).Level>0).ToDictionary();
        if (entries.Count==0) return;
        var changes=new Dictionary<int,bool>(entries);
        if (s.LastSkillSeals is {} last && last.Character==row.Id)
        {
            bool same=last.Entries.Count==entries.Count &&
                entries.All(p=>last.Entries.TryGetValue(p.Key,out bool value) && value==p.Value);
            if (same && last.Page==page) return;
            if (!same || entries.Count>1)
                foreach (var (id,value) in last.Entries)
                    if (changes.TryGetValue(id,out bool current) && current==value) changes.Remove(id);
        }
        try
        {
            if (changes.Count!=0) _store.SaveSkillSeals(row,page,changes);
            s.LastSkillSeals=(row.Id,page,entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write($"skill seals not committed op=1904, {ex.GetType().Name}");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"技能开关未能保存，请确认存档目录可写后再设置。");
        }
        // 角色已在本地生效。这里回放旧表会盖掉玩家紧接着点的下一次开关。
    }

    private async Task SendSkillSealsAsync(Stream stream, GameSession s, int owner)
    {
        if (!CanUseSkillSeals(s,sending:true) || s.Selected is not {} row || row.Id!=owner) return;
        int page=SkillSealsCN.PageKey(row);
        var saved=_store.ReadNativeOptions(row.AccountId).Character(owner).SkillSeals;
        if (saved is not { Count:>0 })
        {
            // 尚未遷移的舊存檔：skill_switches 無分頁，照舊行為套用到當前頁。
            var legacy=CharStore.SkillSwitches(row).Where(p=>SkillSealsCN.CanSeal(row.Job,p.Key)).ToList();
            if (legacy.Count==0) return;
            saved=legacy.ToDictionary(p=>page | p.Key,p=>p.Value);
        }
        // 03077C90 只操作当前页，0 表示明确重新开启。未记录项沿用原有选择。
        var ids=CharStore.GetSkills(row).Where(pair=>pair.Value.Level>0 &&
            SkillSealsCN.CanSeal(row.Job,pair.Key) && saved.ContainsKey(page | pair.Key))
            .Select(pair=>pair.Key).Order();
        foreach (var group in ids.Chunk(SkillSealsCN.Slots))
        {
            if (s.Selected!=row || !CanUseSkillSeals(s,sending:true)) return;
            var notice=new byte[SkillSealsCN.Size];
            for (int i=0; i<group.Length; i++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(notice.AsSpan(i*4),(ushort)group[i]);
                notice[i*4+2]=saved[page | group[i]] ? (byte)1 : (byte)0;
            }
            await SendAsync(stream,s,0,2079,notice,"skill-seals2079");
        }
    }

    // C332 不帶內容。03028140 成功後自行重建指令視窗（原 CharStore.SkillSwitches.cs）。
    private async Task ResetSkillCommandsAsync(Stream stream,GameSession s,byte[] body)
    {
        var before=s.Selected;
        var updated=before!=null && body.AsSpan().IndexOfAnyExcept((byte)0)<0 && !DuelChannel(s) &&
            CurrentPlayer(s) && s.Phase is ("Town" or "Dungeon") ? _store.SaveSkillCommands(before,[0]) : null;
        if (updated!=null && updated!=before) ApplyTicketRow(s,updated);
        await SendAsync(stream,s,1,332,updated==null ? Packets.Fail(250) : Packets.Ack(),
            updated==null ? "skill-command-reset-rejected332" : "skill-command-reset332");
    }
}

