using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

// SP／TP 技能书。点数写进与工作台相同的 gm_sp／gm_tp 加成栏，
// 因此洗点、升级、决斗页都会照常计入。
internal static class SkillBooks
{
    internal const int MaxSp = 50000, MaxTp = 200;
    internal enum Kind { Sp, Tp, TpReset }

    internal static (Kind Kind,int Points)? Find(long item) => item switch
    {
        1031 => (Kind.Sp,5),
        1038 => (Kind.Sp,20),
        1204 => (Kind.Tp,1),
        1205 => (Kind.Tp,5),
        1206 or 1253 => (Kind.TpReset,0),
        _ => null
    };
}

public sealed partial class CharStore
{
    // 成功回传新存档；否则回传原因，书不扣。
    internal (CharRow? Row,string Reason) UseSkillBook(CharRow row,int slot,long item)
    {
        if (LockedInBag(row,slot) || !AllowedBagPosition(row,item,slot)) return (null,"请先解除道具锁");
        var (state,reason) = SkillBookState(row,slot,item);
        return state == null ? (null,reason) : (CommitCharacterState(row,state),"");
    }

    private static (string? State,string Reason) SkillBookState(CharRow row,int slot,long item)
    {
        if (SkillBooks.Find(item) is not { } book) return (null,"不是技能书");
        if (book.Kind != SkillBooks.Kind.Sp && row.Level < 50) return (null,"TP 自 50 级开放");
        var root = PrepareBagRemoval(row,[(0u,slot,item,1L)],out var inv);
        if (root == null) return (null,"道具状态已变化");
        switch (book.Kind)
        {
            case SkillBooks.Kind.Sp:
                if (PanelSp(row,row.Level)+book.Points > SkillBooks.MaxSp) return (null,"SP 已达上限");
                root["gm_sp"] = PanelBonus(row,"gm_sp")+book.Points;
                break;
            case SkillBooks.Kind.Tp:
                if (PanelBonus(row,"gm_tp")+book.Points > SkillBooks.MaxTp) return (null,"TP 加成已达上限");
                root["gm_tp"] = PanelBonus(row,"gm_tp")+book.Points;
                break;
            default:
                var skills = GetSkills(row);
                byte grow = GetGrowType(row);
                var free = StartingSkills(row.Job,grow,row.Level);
                bool changed = false;
                foreach (var (id,skill) in skills.ToArray())
                {
                    if (SkillBranches.Get(row.Job,id,grow)?.UsesTp != true) continue;
                    int floor = free.GetValueOrDefault(id).Level;
                    if (skill.Level <= floor) continue;
                    if (floor == 0) skills.Remove(id); else skills[id] = (floor,skill.Slot);
                    changed = true;
                }
                if (!changed) return (null,"目前没有已加点的 TP 技能");
                WriteSkills(root,skills,GetSpSpent(row));
                break;
        }
        return (WithInventory(root.ToJsonString(),inv),"");
    }

    internal static string SkillBookSelfTest()
    {
        int cases = 0;
        void Check(bool ok,string what)
        {
            if (!ok) throw new InvalidOperationException("skill-book-selftest FAIL "+what);
            cases++;
        }
        CharRow Make(int job,int grow,int level,long item,int count,Action<JsonObject>? edit = null)
        {
            var root = new JsonObject { ["level"]=level,["job"]=job,["grow_type"]=grow };
            edit?.Invoke(root);
            return new CharRow(1,"book",0,"book",level,job,
                WithInventory(root.ToJsonString(),[(65,item,count)]));
        }
        long Left(CharRow r,long item) => GetInventory(r).Where(i=>i.ItemId==item).Sum(i=>i.Count);
        foreach (var (item,sp,tp) in new[]{(1031L,5,0),(1038L,20,0),(1204L,0,1),(1205L,0,5)})
        foreach (int level in new[]{50,86,95,100})
        {
            var row = Make(0,1,level,item,2);
            for (int used=1;used<=2;used++)
            {
                long spBefore = AvailableSp(row),duelBefore = AvailableSp(row,true); int tpBefore = AvailableTp(row);
                var (state,reason) = SkillBookState(row,65,item);
                Check(state != null,$"use {item} {level} {reason}");
                row = row with { StateJson=state! };
                Check(AvailableSp(row)-spBefore==sp && AvailableSp(row,true)-duelBefore==sp && AvailableTp(row)-tpBefore==tp,$"points {item} {level}");
                Check(Left(row,item)==2-used,$"count {item}");
            }
            Check(SkillBookState(row,65,item).State==null,"empty");
        }
        Check(SkillBookState(Make(0,1,49,1204,1),65,1204).State==null,"tp-level");
        Check(SkillBookState(Make(0,1,100,1038,1,r=>r["gm_sp"]=SkillBooks.MaxSp-(int)TotalSpForLevel(100)-19),65,1038).State==null,"sp-cap");
        Check(SkillBookState(Make(0,1,100,1205,1,r=>r["gm_tp"]=196),65,1205).State==null,"tp-cap");
        foreach (long reset in new[]{1206L,1253L})
        for (int job=0;job<=15;job++)
        {
            if (!SkillBranches.HasBranch(job,1)) continue;
            var bare = Make(job,1,100,reset,1);
            var skills = StartingSkills(job,1,100);
            int tp = SkillBranches.Ids(job).FirstOrDefault(id=>SkillBranches.Get(job,id,1)?.UsesTp==true && !skills.ContainsKey(id));
            if (tp == 0) continue;
            var root = JsonNode.Parse(bare.StateJson)!.AsObject();
            WriteSkills(root,skills,123);
            var clean = bare with { StateJson=root.ToJsonString() };
            Check(SkillBookState(clean,65,reset).State==null,$"reset-nothing {job}");
            skills[tp]=(1,255);
            WriteSkills(root,skills,123);
            var spent = bare with { StateJson=root.ToJsonString() };
            Check(AvailableTp(spent)<AvailableTp(clean),$"tp-spent {job}");
            var after = SkillBookState(spent,65,reset).State;
            Check(after != null,$"reset {job}");
            var done = spent with { StateJson=after! };
            Check(AvailableTp(done)==AvailableTp(clean) && !GetSkills(done).ContainsKey(tp) && GetSpSpent(done)==123 && Left(done,reset)==0,$"reset-result {job}");
        }
        Check(Convert.ToHexString(GameServer.SkillBookAck(30,3,0,0,1038))=="010300FF0000000000000000","ack30");
        Check(GameServer.SkillBookAck(44,3,1,7,1038).Length==12,"ack44");
        return $"skill-book-selftest PASS cases={cases}";
    }
}

public sealed partial class GameServer
{
    // C30 成功读 2/1/4/2/2。类别 255 不套用属性或复活币，点数由随后的 N37／N19 更新。
    internal static byte[] SkillBookAck(ushort command,ushort slot,byte list,uint instance,long item)
    {
        var ack = new List<byte> { 1 };
        Wire.PutU16(ack,slot);
        ack.Add(command==30 ? byte.MaxValue : list);
        Wire.PutU32(ack,command==30 ? 0u : instance);
        Wire.PutU32(ack,command==30 ? 0u : (uint)item);
        return ack.ToArray();
    }

    private async Task<bool> UseSkillBookAsync(Stream stream,GameSession s,ushort slot,byte list,uint instance,long item,ushort command=44)
    {
        if (SkillBooks.Find(item) is not { } book) return false;
        var before = s.Selected!;
        var (after,reason) = s.Phase=="Town" && CurrentPlayer(s)
            ? _store.UseSkillBook(before,slot,item) : (null,"请回到城镇使用");
        if (after == null)
        {
            await SendAsync(stream,s,1,command,Packets.Fail(20),"skill-book-rejected"+command);
            await ActivityFeedbackAsync(stream,s,$"技能书未使用：{reason}。书已保留。");
            return true;
        }
        ApplyTicketRow(s,after);
        await SendAsync(stream,s,1,command,SkillBookAck(command,slot,list,instance,item),"skill-book"+command);
        long left = CharStore.GetInventory(after).FirstOrDefault(i=>i.Slot==slot && i.ItemId==item).Count;
        await SendAsync(stream,s,0,14,Packets.UpdateItem14(slot,left>0 ? item : uint.MaxValue,left,
            CharStore.GetUnsealed(after),CharStore.GetDurability(after)),"skill-book14");
        await SendAdventureLevelAsync(stream,s);
        await ActivityTextAsync(stream,s,book.Kind switch
        {
            SkillBooks.Kind.Sp => $"技能书 · SP +{book.Points}。",
            SkillBooks.Kind.Tp => $"技能书 · TP +{book.Points}。",
            _ => "TP 初始化完成，已用的 TP 全部返还。"
        });
        _log.Write($"DIAG skill-book id={after.Id} item={item} left={left} sp={CharStore.AvailableSp(after)} tp={CharStore.AvailableTp(after)}");
        return true;
    }
}
