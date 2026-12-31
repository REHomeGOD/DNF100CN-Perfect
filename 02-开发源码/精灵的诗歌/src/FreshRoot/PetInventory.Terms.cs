#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace FreshRoot;

internal static partial class SkillSwitchCN
{
    // 离线收件或同一次操作跨过期限时，无须等到下一帧。新宠可以复用原槽、编号和序号。
    // 换位时先写宠物再移动登记，只比较实例，不能先按旧槽过滤。
    internal static void RemoveEndedPet(JsonObject root,PetItem[] current)
    {
        if(root[Key] is not JsonObject entry || entry[nameof(Loadout.Parts)] is not JsonArray parts ||
            parts.Count is 0 or >25 || root["pet_inventory"] is not JsonArray before)return;
        try
        {
            var data=entry.Deserialize<Loadout>();
            if(data?.Parts==null || data.Parts.Length!=parts.Count || data.Parts.Any(p=>p==null))return;
            int index=Array.FindIndex(data.Parts,p=>p.Target==26);
            if(index<0)return;
            var part=data.Parts[index];
            var old=before.Deserialize<PetItem[]>()?.FirstOrDefault(p=>p is {Expires:true} &&
                p.Item==part.Item && p.Serial==part.Mark);
            if(old==null || current.Any(p=>p.Serial==old.Serial && p.Item==old.Item && p.PetUntil==old.PetUntil))return;
            parts.RemoveAt(index);
        }
        catch(JsonException){return;}
    }
}

public sealed partial class CharStore
{
    // 发放、成长、换位都走相同的 pet_inventory。只清理由本版记下确切期限的实例。
    internal CharRow? RefreshPetTerms(CharRow expected,long now,out bool wornChanged)
    {
        wornChanged=false;
        var view=ReadState(expected.StateJson);
        long deadline=Volatile.Read(ref view.NextPetDeadline);
        if(deadline>now)return expected;
        if(deadline==0 && !expected.StateJson.Contains("\"PetUntil\"",StringComparison.Ordinal))
        {
            Volatile.Write(ref view.NextPetDeadline,long.MaxValue);
            return expected;
        }
        var all=AllPetItems(expected);
        if(deadline==0)
        {
            deadline=all.Where(p=>p.Expires).Select(p=>p.PetUntil).DefaultIfEmpty(long.MaxValue).Min();
            Volatile.Write(ref view.NextPetDeadline,deadline);
            if(deadline>now)return expected;
        }
        wornChanged=all.Any(p=>p.Slot is 1000 or 1001 && p.Expires && p.PetUntil<=now);
        if(all.Select(p=>p.Slot).Distinct().Count()!=all.Count)return null;
        if(all.RemoveAll(p=>p.Expires && p.PetUntil<=now)==0)return expected;
        string state;
        try { state=PetInventory.Write(expected.StateJson,all); }
        catch(InvalidDataException){return null;}
        return CommitCharacterState(expected,state);
    }
}

public sealed partial class GameServer
{
    private async Task RefreshPetTermsAsync(Stream stream,GameSession s,long now)
    {
        if(s.Selected is not {} before || !CurrentPlayer(s))return;
        var after=_store.RefreshPetTerms(before,now,out bool wornChanged);
        if(after==null || ReferenceEquals(before,after))return;
        ApplyTicketRow(s,after);
        // 到期只刪實例。重發存活寵物的 N105 會清除客戶端正在計時的飼料加成。
        await SendPetsAsync(stream,s,sendDetails:false);
        if(wornChanged)
        {
            await SendAsync(stream,s,0,2,UserInfo637For(s,2),"pet-term-scene2");
            await SendPetQuestsAsync(stream,s);
        }
        if(SkillSwitchCN.Has(before))
            await SendSwitchInventoryAsync(stream,s,"pet-term-switch1361");
        if(s.Phase=="Town")
            await SendAsync(stream,s,0,2,TownUserInfo549For(s),"pet-term-town2");
    }
}
