using System;
using System.IO;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    // 光剑外观依赖当前角色实际学到的掌握技能。只在资格变化时刷新武器页，
    // 不改已保存的外观，不重发其他皮肤，也不影响同职业的其他角色。
    private Task RefreshCareerWeaponSkinsAsync(Stream stream,GameSession s,CharRow before)
    {
        if (s.Phase!="Town" || !CurrentPlayer(s) || s.Selected is not {} after ||
            before.Id!=after.Id || before.Job!=after.Job || before.AccountId!=after.AccountId ||
            WeaponRules.HasWeaponSkill(before)==WeaponRules.HasWeaponSkill(after)) return Task.CompletedTask;
        return PublishSkinsAsync(stream,s,4);
    }

    private async Task ChangeBranchAsync(Stream stream,GameSession s,byte[] body)
    {
        if(!s.Authed || s.Selected==null || s.Account!=s.Selected.AccountId || s.Phase!="Town" ||
            body.Length!=14 || body[13]==0 || !SkillBranches.HasBranch(s.Selected.Job,body[13]))
        {await SendAsync(stream,s,1,1880,Packets.Fail(7),"class-change-rejected");return;}
        byte branch=body[13],current=CharStore.GetGrowType(s.Selected);
        if(current!=0&&current!=branch){await SendAsync(stream,s,1,1880,Packets.Fail(7),"class-change-existing-branch");return;}
        var before=s.Selected;
        var updated=current==branch?before:_store.SelectBranch(before,branch,BladeSongOpen());
        if(updated==null){await SendAsync(stream,s,1,1880,Packets.Fail(7),"class-change-save-failed");return;}
        s.Selected=updated;int at=s.Roster.FindIndex(c=>c.Id==updated.Id);if(at>=0)s.Roster[at]=updated;
        await SendAsync(stream,s,1,1880,new byte[]{1},"class-change-accepted");
        await SendAsync(stream,s,0,2,UserInfo637For(s,2),"class-change-summary");
        await SendAsync(stream,s,0,2,TownUserInfo549For(s),"class-change-actor");
        await SendAsync(stream,s,0,19,SkillPacketFor(s),"class-change-skills");
        await SendAsync(stream,s,0,21,Packets.QuestList(updated.Level,QuestCatalog.Available(updated, Activities)),"class-change-quests");
        if(current!=branch) await RefreshCareerWeaponSkinsAsync(stream,s,before);
        if (CharStore.PendingGrowthJobMail(s.Selected) && CurrentPlayer(s) && BladeSongOpen())
            await DeliverGrowthJobMailAsync(stream,s,_store.GetBladeSong(s.Account, s.Selected.Id));
    }
}
