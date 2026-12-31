using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private async Task SendLevelUpSkillsAsync(Stream stream, GameSession s)
    {
        if (s.Selected == null) return;
        await SendSkillSnapshotAsync(stream,s,"level-skills19");
    }

    // N19 rebuilds the client's skill pages and drops the "conversion"
    // choice of skill 197, so replay the choice after every full snapshot.
    private async Task SendSkillSnapshotAsync(Stream stream,GameSession s,string tag)
    {
        var row=s.Selected;
        await SendAsync(stream,s,0,19,SkillPacketFor(s),tag);
        if(row!=null)await SendConversionAsync(stream,s,row.Id);
        if(row!=null)await SendSkillSealsAsync(stream,s,row.Id);
    }

    // C439 stores 256 shorts per character. The first two are the conversion
    // choice of skill 197 on page one and two: 1 or 2, anything else is normal.
    internal static (byte First,byte Second) ConversionPages(byte[] values,bool learned)
    {
        if(!learned||values is not {Length:NativeCharacterOptions.Size})return default;
        byte Page(int at)=>BitConverter.ToInt16(values,at) switch{1=>1,2=>2,_=>0};
        return (Page(0),Page(2));
    }
    private (byte First,byte Second) ConversionPages(CharRow row) =>
        _store.PostgresUp||row==null||row.Id is <=0 or >ushort.MaxValue||string.IsNullOrEmpty(row.AccountId) ? default :
        ConversionPages(_store.ReadNativeOptions(row.AccountId).Character(row.Id).Values,
            CharStore.GetSkills(row).GetValueOrDefault(197).Level>0);

    // N2 mode 1 with one user: the last two profile bytes before the
    // character id seed the same per-page choice.
    private void WriteMode1Conversion(byte[] profile,CharRow row)
    {
        if(row==null||profile.Length<28||profile[0]!=1||BitConverter.ToUInt16(profile,1)!=1||
            BitConverter.ToUInt16(profile,26)!=row.Id)return;
        (profile[24],profile[25])=ConversionPages(row);
    }

    private async Task SendConversionAsync(Stream stream,GameSession s,int character)
    {
        if(s.Phase is not ("Town" or "Dungeon")||!CurrentPlayer(s)||s.Selected is not {} row||row.Id!=character)return;
        var (first,second)=ConversionPages(row);
        if((first|second)==0)return;
        var body=new byte[10];
        BitConverter.GetBytes((ushort)character).CopyTo(body,0);
        body[2]=first;body[6]=second;
        await SendAsync(stream,s,0,1937,body,"skills-conversion1937");
    }

    private async Task HandleSkillResetAsync(Stream stream,GameSession s,byte[] body) {
        bool valid=s.Selected!=null&&s.Account==s.Selected.AccountId&&s.Phase=="Town"&&body.Length==2&&body[0]<=1&&body[1]<=1;
        var updated=valid?_store.ResetLearnedSkills(s.Selected,DuelChannel(s)):null;
        if(updated!=null)ApplyTicketRow(s,updated);
        // 自動加點: C483 action=1 重置後客戶端緊跟 C29 批量加點, 先登記待提交任務。
        s.PendingAutoAddQuest=0;
        s.DuelAutoAddUntil=updated!=null&&body[1]==1&&DuelChannel(s)?Environment.TickCount64+30000:0;
        if(updated!=null&&body[1]==1)
        {
            uint quest=CharStore.GetAcceptedQuests(updated)
                .FirstOrDefault(q=>SoulTournament.Chain(q)>0&&SoulTournament.EligibleLesson(updated,q));
            if(quest!=0){s.PendingAutoAddQuest=quest;s.PendingAutoAddUntil=Environment.TickCount64+30000;}
        }
        if(s.Selected!=null)await SendSkillSnapshotAsync(stream,s,"skill483-snapshot19");
        await SendAsync(stream,s,1,483,updated!=null?new byte[]{1,body[0],body[1]}:Packets.BuySkillFail(19),"skill483-reset");
        _log.Write($"DIAG skill483 reset id={s.Selected?.Id} accepted={updated!=null} request={Convert.ToHexString(body)} sp={(s.Selected==null?0:CharStore.AvailableSp(s.Selected,DuelChannel(s)))}");
    }
    private async Task HandleSkillTrainingAsync(Stream stream,GameSession s,byte[] body) {
        async Task Fail(string why)
        {
            _log.Write($"DIAG skill29 rejected {why} duel={DuelChannel(s)} body={Convert.ToHexString(body)}");
            await SendAsync(stream,s,1,29,Packets.BuySkillFail(217),"skill29-fail");
            if (s.Selected != null && s.Authed && s.Selected.AccountId == s.Account)
                await SendLevelUpSkillsAsync(stream,s);
        }
        if(!s.Authed||s.Selected==null||s.Account!=s.Selected.AccountId||s.Phase!="Town"||body.Length<7){await Fail("context/body");return;}
        var row=s.Selected;int tree=body[0],count=body[1];bool duel=DuelChannel(s);
        if((tree!=0&&tree!=1&&tree!=255)||count<1||(body.Length!=3+4*count&&body.Length!=7+4*count)){await Fail("tree/length");return;}
        int mode=body[2+4*count];if(mode!=0&&mode!=1&&mode!=3){await Fail("mode");return;}
        var skills=CharStore.GetSkillsFor(row,duel);var planned=new Dictionary<int,(int Level,int Slot)>(skills);
        // The duel presets (etc/pvpskilltree) predate this skill data: some ranks
        // exceed today's caps and some skills are gone. The client sends them
        // unchecked right after C483 action 1, so fit that one batch instead
        // of refusing it. Manual training keeps the strict checks.
        bool preset=duel&&Environment.TickCount64<=s.DuelAutoAddUntil;s.DuelAutoAddUntil=0;
        var fitted=new Dictionary<int,(long Sp,int Tp)>();
        var changed=new List<(int Slot,int Skill,int Level)>();var used=skills.Values.Select(v=>v.Slot).ToHashSet();
        long spDelta=0;int tpDelta=0;var seen=new HashSet<int>();
        byte grow=CharStore.GetGrowType(row);
        bool discount=AwakeningSp.Enabled(row);
        var autoRanks=discount?AwakeningSp.AutoRanks(row.Job,grow,row.Level)
            :new Dictionary<int,int>();
        var floors=SkillBranches.Initial(grow,row.Level,row.Job).ToDictionary(v=>v[0],v=>v[1]);
        long expires=_store.PremiumExpirations(row.AccountId).GetValueOrDefault((byte)27);
        bool contract=expires>DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        int actorLevel=CharStore.SkillLevel(row,duel),effectiveLevel=actorLevel+(contract?5:0);
        int awakening=FixedSkillLevels.Awakening(row.Job,grow),fixedSecond=FixedSkillLevels.Second(row.Job,grow);
        for(int i=0;i<count;i++) {
            int at=2+4*i,id=body[at]|body[at+1]<<8,refund=body[at+2],n=body[at+3];
            var def=SkillBranches.Get(row.Job,id,grow);
            if(id==FixedSkillLevels.BasicAttack || id==awakening || id==fixedSecond || ExpertJobs.IsSkill(id) ||
                !seen.Add(id)||refund>1||n==0||def==null){if(preset)continue;await Fail("skill/direction");return;}
            skills.TryGetValue(id,out var old);int target=old.Level+(refund==1?-n:n);
            if(preset)
            {
                if(refund==1)continue;
                target=Math.Min(target,SkillCatalog.Cap(def,effectiveLevel));
                long room=def.UsesTp ? CharStore.AvailableTp(row,true)-tpDelta : CharStore.AvailableSp(row,true)-spDelta;
                int fit=old.Level;
                for(;fit<target;fit++)
                {
                    room-=AwakeningSp.Cost(discount,row.Job,id,def,fit+1);
                    if(room<0)break;
                }
                target=fit;
                if(target<=old.Level)continue;
            }
            int floor=Math.Max(floors.TryGetValue(id,out var minimum)?minimum:0,
                autoRanks.GetValueOrDefault(id));
            if(target<floor||target<0||(refund==0&&target>SkillCatalog.Cap(def,effectiveLevel))){await Fail("rank bounds");return;}
            long cost=0;for(int r=Math.Min(target,old.Level)+1;r<=Math.Max(target,old.Level);r++)cost+=AwakeningSp.Cost(discount,row.Job,id,def,r);
            if(refund==1)cost=-cost;
            int slot;
            try { slot=skills.ContainsKey(id)?old.Slot:SkillCatalog.AllocateSlot(used,def.Active); }
            catch(InvalidDataException){if(preset)break;await Fail("skill slots full");return;}
            if(def.UsesTp)tpDelta+=checked((int)cost);else spDelta+=cost;
            fitted[id]=def.UsesTp ? (0,(int)cost) : (cost,0);
            if(target==0){planned.Remove(id);used.Remove(slot);}
            else {planned[id]=(target,slot);used.Add(slot);}
            changed.Add((slot,id,target));
        }
        bool Ready(int id)
        {
            var d=SkillBranches.Get(row.Job,id,grow);
            if(d!=null)for(int i=0;i+1<d.Prereq.Length;i+=2)
                if(!planned.TryGetValue(d.Prereq[i],out var pre) ||
                    FixedSkillLevels.Rank(d.Prereq[i],pre.Level,awakening,actorLevel,contract)<d.Prereq[i+1])return false;
            return true;
        }
        while(preset && changed.FirstOrDefault(c=>!Ready(c.Skill)) is {Skill: >0} drop)
        {
            if(skills.TryGetValue(drop.Skill,out var kept))planned[drop.Skill]=kept;
            else {planned.Remove(drop.Skill);used.Remove(drop.Slot);}
            spDelta-=fitted[drop.Skill].Sp;tpDelta-=fitted[drop.Skill].Tp;
            changed.Remove(drop);
        }
        if(preset)
        {
            _log.Write($"DIAG duel-preset char={row.Id} job={row.Job} grow={grow} asked={count} learned={changed.Count} sp={spDelta} body={Convert.ToHexString(body)}");
            if(changed.Count==0){await Fail("preset empty");return;}
        }
        foreach(var pair in planned) {
            var d=SkillBranches.Get(row.Job,pair.Key,grow);if(d==null)continue;
            for(int i=0;i+1<d.Prereq.Length;i+=2)if(!planned.TryGetValue(d.Prereq[i],out var pre) ||
                FixedSkillLevels.Rank(d.Prereq[i],pre.Level,awakening,actorLevel,contract)<d.Prereq[i+1]) {
                // Validate new ranks and dependents of refunded skills; tolerate unrelated legacy grants.
                if(seen.Contains(pair.Key)||seen.Contains(d.Prereq[i])){await Fail("prerequisite");return;}
            }
        }
        long spent=CharStore.GetSpSpent(row,duel)+spDelta;
        if(spent<0||spent>CharStore.PanelSp(row,actorLevel)+AwakeningSp.Credit(row,planned)||tpDelta>CharStore.AvailableTp(row,duel)){await Fail("points");return;}
        var updated=_store.CommitSkillPlan(row,planned,spent,duel);if(updated==null){await Fail("persist");return;}
        s.Selected=updated;int index=s.Roster.FindIndex(c=>c.Id==row.Id);if(index>=0)s.Roster[index]=updated;
        int sp=(int)CharStore.AvailableSp(updated,duel),tp=CharStore.AvailableTp(updated,duel);
        await SendAsync(stream,s,1,29,Packets.BuySkillAck(tree,sp,tp,changed,mode),"skill29-ack");
        await SendSkillSnapshotAsync(stream,s,"skill29-sync");
        if(s.PendingAutoAddQuest!=0&&Environment.TickCount64<=s.PendingAutoAddUntil)
        {
            uint quest=s.PendingAutoAddQuest;s.PendingAutoAddQuest=0;
            var marked=_store.StoreAutoAllocation(s.Selected,quest);
            if(marked!=null)
            {
                ApplyTicketRow(s,marked);
                await SendAsync(stream,s,0,561,Packets.ActiveQuestList(
                    QuestCatalog.EffectiveAccepted(marked,s.AcceptedQuests),marked),"autoadd-quest561");
                _log.Write($"DIAG duel-autoadd char={marked.Id} quest={quest} remaining={CharStore.QuestRemaining(marked,quest)}");
            }
        }
    }

    // C778 快捷欄排序/自動加點後同步回調(110cn LocalSkillQuickSlotSortPackets):
    // 28 字節結構, 成功回 [1,0,0,0,0], 此前無 handler 落 unknown。
    private async Task HandleQuickSlotSortAsync(Stream stream,GameSession s,byte[] body) {
        bool valid=s.Selected!=null&&s.Account==s.Selected.AccountId&&body.Length==28&&body[21]<=1&&body[27]==0;
        if(valid)await SendSkillSnapshotAsync(stream,s,"quickslot778-sync19");
        await SendAsync(stream,s,1,778,valid?new byte[]{1,0,0,0,0}:new byte[]{0,0,0},"quickslot778-ack");
    }
}

