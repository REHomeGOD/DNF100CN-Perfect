#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Keep the currently equipped page in the original skills/SP fields so that
    // training, combat, quests and shortcuts continue to read a single source.
    private const string OtherStyleKey="skill_style_other";
    private const string StyleKey="skill_style";
    private const string ChainKey="combo_chains";

    internal static byte StyleIndex(CharRow? row)
    {
        if(row==null || !row.StateJson.Contains("\""+OtherStyleKey+"\"",StringComparison.Ordinal))
            return byte.MaxValue;
        var json=ReadState(row.StateJson);
        var root=json.RootElement;
        return root.TryGetProperty(OtherStyleKey,out var other) && other.ValueKind==JsonValueKind.Object &&
            other.TryGetProperty("skills",out var skills) && skills.ValueKind==JsonValueKind.Array &&
            root.TryGetProperty(StyleKey,out var p) && p.ValueKind==JsonValueKind.Number &&
            p.TryGetByte(out var id) && id<=1 ? id : byte.MaxValue;
    }

    internal static bool MatchesStyle(CharRow row,int page)
    {
        if (page==255) return true;
        byte current=StyleIndex(row);
        return current==byte.MaxValue || page==current;
    }

    private static JsonObject CaptureStyle(CharRow row,bool fresh)
    {
        byte grow=GetGrowType(row);
        var result=new JsonObject { ["level"]=row.Level, ["grow"]=(int)grow, ["job"]=row.Job };
        WriteSkills(result,fresh?StartingSkills(row.Job,grow,row.Level):GetSkills(row),fresh?0:GetSpSpent(row));
        if (!fresh && JsonNode.Parse(row.StateJson)?[CommandKey] is {} commands)
            result[CommandKey]=commands.DeepClone();
        if (!fresh && row.Job==9 && JsonNode.Parse(row.StateJson)?[ChainKey] is {} chains)
            result[ChainKey]=chains.DeepClone();
        return result;
    }

    // Read the inactive page against today's level, career, quest ranks and contracts.
    // Never store a full copy of player state here (inventory and progress are shared).
    internal CharRow? OtherStyle(CharRow row)
    {
        if (StyleIndex(row)>1) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if (root[OtherStyleKey] is not JsonObject other) return null;
        int level=other["level"]!.GetValue<int>();
        int job=other["job"]!.GetValue<int>();
        byte grow=GetGrowType(row),old=checked((byte)other["grow"]!.GetValue<int>());
        if (job!=row.Job || (old&15)!=0 && (old&15)!=(grow&15) || row.Level<level)
        {
            other=CaptureStyle(row,true);
            old=grow;
            level=row.Level;
        }
        root["skills"]=other["skills"]!.DeepClone();
        root["sp_spent"]=other["sp_spent"]!.DeepClone();
        root.Remove(CommandKey);
        if (other[CommandKey] is {} commands) root[CommandKey]=commands.DeepClone();
        // Check the original page ledger before catch-up can grant free ranks.
        root.Remove(ChainKey);
        if (row.Job==9 && other[ChainKey] is {} chains) root[ChainKey]=chains.DeepClone();
        // A new level-85 rank would otherwise inflate the full-price comparison.
        // Reprice only needs this page's learned skills, SP and original career.
        if (row.Level>=100 && (grow>>4)>=2 && (old!=grow || row.Level!=level) && AwakeningSp.Enabled(row))
        {
            var savedPage=other.DeepClone().AsObject();
            savedPage["grow_type"]=old;
            var beforeGrowth=row with { Level=level, StateJson=savedPage.ToJsonString() };
            root["sp_spent"]=AwakeningSp.Reprice(beforeGrowth);
        }
        if ((old>>4)<3 && (grow>>4)==3) {
            byte second=(byte)((grow&15)|32);
            if(old!=second || row.Level!=level) GrantGrowthSkills(root,row.Job,old,level,second,row.Level);
            root["grow_type"]=second;
            var prior=row with {StateJson=root.ToJsonString()};
            if (AwakeningSp.Enabled(prior))root["sp_spent"]=AwakeningSp.Reprice(prior);
            ApplyThirdAwakening(row with {StateJson=root.ToJsonString()},root);
        } else if (old!=grow || row.Level!=level)
            GrantGrowthSkills(root,row.Job,old,level,grow,row.Level);
        var alternate=row with {StateJson=root.ToJsonString()};
        var skills=GetSkills(alternate);
        var expert=GetSkills(row).Where(p=>ExpertJobs.IsSkill(p.Key)).ToArray();
        foreach (int id in skills.Keys.Where(ExpertJobs.IsSkill).ToArray())
            if (!expert.Any(p=>p.Key==id)) skills.Remove(id);
        foreach (var (id,v) in expert)
        {
            int slot=skills.TryGetValue(id,out var existing) ? existing.Slot : v.Slot;
            var used=skills.Where(p=>p.Key!=id).Select(p=>p.Value.Slot).ToHashSet();
            if (used.Contains(slot)) slot=SkillCatalog.AllocateSlot(used,true);
            skills[id]=(v.Level,slot);
        }
        if (skills.Count>byte.MaxValue) return null;
        return alternate with {StateJson=WithSkillsAndSpSpent(alternate.StateJson,skills,GetSpSpent(alternate))};
    }

    internal CharRow? SwitchStyle(CharRow row,byte current)
    {
        if (current>1 || StyleIndex(row)!=current || OtherStyle(row) is not {} next) return null;
        var state=JsonNode.Parse(next.StateJson)!.AsObject();
        state[StyleKey]=1-current;
        state[OtherStyleKey]=CaptureStyle(row,false);
        return CommitCharacterState(row,state.ToJsonString());
    }

    internal CharRow? OpenSkillStyle(CharRow row,ushort? ownedSlot=null)
    {
        if (StyleIndex(row)!=byte.MaxValue) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if(root.ContainsKey(OtherStyleKey) || root.ContainsKey(StyleKey)) return null;
        if (ownedSlot is ushort slot)
        {
            // The earlier ordinary purchase path could put item 821 in the bag.
            var started=DateTimeOffset.UtcNow;
            if (!AllowedBagPosition(row,821,slot)) return null;
            var removed=PrepareBagRemoval(row,[(0u,slot,821L,1L)],out var inventory);
            if (removed==null || WriteDebitedInventory(row,removed,inventory,started) is not {} text) return null;
            root=JsonNode.Parse(text)!.AsObject();
        }
        else
        {
            if (!CashShopCatalog.TryGet(100494,out var offer) || offer is not {Item:821,Count:1,Cera:5800} ||
                GetCera(row)<offer.Cera || GetInventory(row).Any(i=>i.ItemId==821 && i.Count>0)) return null;
            root=JsonNode.Parse(WithCera(row.StateJson,GetCera(row)-(int)offer.Cera))!.AsObject();
        }
        root[StyleKey]=0;
        root[OtherStyleKey]=CaptureStyle(row,true);
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    // 033660E8 reads this byte before the final 17 bytes of the actor record.
    private static void WriteStyleIndex(byte[] template,CharRow? row)
    {
        if (template.Length==637) template[^18]=CharStore.StyleIndex(row);
    }

    private async Task BuySecondStyleAsync(Stream stream,GameSession s,uint product,int quantity,CashShopCatalog.Offer offer)
    {
        var before=s.Selected;
        int balance=before==null?0:CharStore.GetCera(before);
        var after=product==100494 && quantity==1 && before!=null && CurrentPlayer(s) && s.Phase=="Town"
            ? _store.OpenSkillStyle(before) : null;
        if (after==null)
        {
            bool opened=CharStore.StyleIndex(before)<=1;
            bool owned=before!=null && CharStore.GetInventory(before).Any(i=>i.ItemId==821 && i.Count>0);
            ushort error=!opened && !owned && balance<offer.Cera ? (ushort)11 : (ushort)20;
            await SendAsync(stream,s,1,64,Packets.CashShopRejected(error,product),"style-denied64");
            await SendAsync(stream,s,0,53,Packets.CeraWallet53(balance),"style-unchanged53");
            if(CurrentPlayer(s))await ActivityFeedbackAsync(stream,s,opened ? "该角色已永久开通第二套技能，无需重复购买。" :
                owned ? "背包内已有技能类型扩展券，请先在城镇使用。本次未扣点券。" :
                error==11 ? "点券不足，本次未扣点券。" : "请在城镇单独购买一张技能类型扩展券，本次未扣点券。");
            return;
        }
        ApplyTicketRow(s,after);
        await SendAsync(stream,s,1,64,Packets.CashShopPurchased(product,0,0),"style-bought64");
        await SendAsync(stream,s,0,53,Packets.CeraWallet53(CharStore.GetCera(after)),"style-balance53");
        await SendQuestCharacterStateAsync(stream,s);
    }

    private async Task RedeemSecondStyleAsync(Stream stream,GameSession s,ushort slot,uint instance)
    {
        var before=s.Selected;
        var after=before!=null && CurrentPlayer(s) && s.Phase=="Town" ? _store.OpenSkillStyle(before,slot) : null;
        if(after==null || before==null)
        {
            await SendAsync(stream,s,1,44,Packets.Fail(20),"style-item-denied44");
            return;
        }
        ApplyTicketRow(s,after);
        var ack=new List<byte>{1};
        Wire.PutU16(ack,slot);ack.Add(0);Wire.PutU32(ack,instance);Wire.PutU32(ack,821);
        await SendAsync(stream,s,1,44,ack.ToArray(),"style-item44");
        await SendQuestInventoryChangesAsync(stream,s,before,after);
        await SendQuestCharacterStateAsync(stream,s);
    }

    private async Task ChangeSkillStyleAsync(Stream stream,GameSession s,byte[] body)
    {
        // 038CF9E0 transmits the old page. A replay must not toggle back.
        var saved=body.Length==1 && s.Phase=="Town" && CurrentPlayer(s) && s.Selected is {} row
            ? _store.SwitchStyle(row,body[0]) : null;
        if (saved==null)
        {
            await SendAsync(stream,s,1,260,Packets.Fail(19),"style-rejected260");
            return;
        }
        ApplyTicketRow(s,saved);
        await SendAsync(stream,s,1,260,new byte[]{1,CharStore.StyleIndex(saved)},"style-changed260");
        await SendSkillSnapshotAsync(stream,s,"style-both19");
        await SendAsync(stream,s,0,2,TownUserInfo549For(s),"style-appearance2");
    }
}
