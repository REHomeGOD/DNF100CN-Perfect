#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

// FIX-0026 / 005-A. A [title] has a separate client objective and a fixed
// collection slot. It need not be present in the regular accepted quest list.
internal static partial class TitleBook
{
    private const string RecentKey="title_book_recent";

    private static int ActionCount(JsonElement state,uint id) =>
        state.TryGetProperty("title_actions",out var actions) && actions.ValueKind==JsonValueKind.Object &&
        actions.TryGetProperty(id.ToString(),out var stored) && stored.ValueKind==JsonValueKind.Number &&
        stored.TryGetInt32(out int n) && n>0 ? n : 0;

    // CanReport: ours in TitleBook.cs is equivalent; duplicate removed in 026 port.

    // N345 replays these oldest first. 02CE1640 pushes each new distinct
    // quest to the front. Never infer old completion dates from a sorted list.
    internal static void RememberReceipt(JsonObject root,uint id,ICollection<uint> done)
    {
        if (FindEntry(id)==null || !done.Contains(id)) return;
        var recent=new List<uint>(4);
        if (root[RecentKey] is JsonArray old)
            foreach (var entry in old)
                if (entry is JsonValue value && value.TryGetValue<uint>(out var other) &&
                    other!=id && FindEntry(other)!=null && done.Contains(other) && !recent.Contains(other))
                    recent.Add(other);
        recent.Add(id);
        root[RecentKey]=JsonSerializer.SerializeToNode(recent.TakeLast(4).ToArray());
    }

    internal static IEnumerable<uint> Recent(CharRow row,HashSet<uint> done)
    {
        var state=CharStore.BookState(row);
        if (!state.TryGetProperty(RecentKey,out var list) || list.ValueKind!=JsonValueKind.Array) yield break;
        foreach (var entry in list.EnumerateArray())
            if (entry.ValueKind==JsonValueKind.Number && entry.TryGetUInt32(out uint id) &&
                FindEntry(id)!=null && done.Contains(id)) yield return id;
    }

    // The client initializes untouched objectives from the native script.
    // A zero triplet means "completed", not merely "ready for hand-in".
    internal static IEnumerable<(uint Quest,ushort Left)> Progress(CharRow row,HashSet<uint> done)
    {
        List<(int Slot,long ItemId,long Count)>? inventory=null;
        foreach (var entry in Entries)
        {
            uint id=entry.Quest;
            if (done.Contains(id)) { yield return (id,0); continue; }
            if (!Rules.TryGetValue(id,out var goal) || row.Level<goal.MinLevel) continue;
            if (goal.Count>0)
            {
                int n=ActionCount(CharStore.BookState(row),id);
                if (n>0) yield return (id,checked((ushort)Math.Max(1,goal.Count-n)));
                continue;
            }
            if (goal.Items!=null) inventory??=CharStore.GetInventory(row);
            uint left=ObservedRemaining(row,id,inventory);
            if (left>0) yield return (id,checked((ushort)left));
        }
    }

    // Character state is immutable. A changed walk position, currency, XP,
    // unrelated kill or skill packet must not evaluate the whole book.
    private static bool Changed(JsonElement oldState,JsonElement newState,string key)
    {
        bool had=oldState.TryGetProperty(key,out var oldValue);
        bool has=newState.TryGetProperty(key,out var newValue);
        return had!=has || has && !JsonElement.DeepEquals(oldValue,newValue);
    }

    internal static bool ReceiptChanged(CharRow before,CharRow row)=>
        Changed(CharStore.BookState(before),CharStore.BookState(row),RecentKey);

    internal static List<Entry> Ready(CharRow? previous,CharRow row,out bool progress)
    {
        progress=false;
        bool all=previous==null || previous.Id!=row.Id || previous.Level!=row.Level;
        var state=CharStore.BookState(row);
        var prior=all ? default : CharStore.BookState(previous!);
        bool actions=all || Changed(prior,state,"title_actions");
        bool history=all || Changed(prior,state,"completed_quests");
        bool gear=all || Changed(prior,state,"equipment");
        bool inventory=all || Changed(prior,state,"inventory");
        bool avatars=all || Changed(prior,state,"worn_avatars") || Changed(prior,state,"avatar_inventory");
        bool pets=all || Changed(prior,state,"pet_inventory");
        bool stage=all || Changed(prior,state,"grow_type");
        if (!(actions || history || gear || inventory || avatars || pets || stage)) return [];
        var ready=new List<Entry>();
        // Only committed title actions change this field. An ordinary debit,
        // gold pickup or stack rearrangement does not reset the client vector.
        progress=actions && !all;
        HashSet<uint>? done=null;
        List<uint>? active=null;
        bool Free(uint id) => !(done??=CharStore.GetCompletedQuests(row).ToHashSet()).Contains(id) &&
            !(active??=CharStore.GetAcceptedQuests(row)).Contains(id);

        if (actions && state.TryGetProperty("title_actions",out var list) && list.ValueKind==JsonValueKind.Object)
            foreach (var entry in list.EnumerateObject())
            {
                if (!uint.TryParse(entry.Name,out uint id) || !Rules.TryGetValue(id,out var goal) ||
                    goal.Count<=0 || row.Level<goal.MinLevel || ActionCount(state,id)<goal.Count ||
                    !all && ActionCount(prior,id)>=goal.Count || !Free(id)) continue;
                if (FindEntry(id) is {} cell) ready.Add(cell);
            }
        if (history)
            foreach (var (id,requirement) in History)
                if (row.Level>=requirement.Minimum && Free(id) && done!.Contains(requirement.Prior) &&
                    FindEntry(id) is {} cell) ready.Add(cell);

        if (!(gear || inventory || avatars || pets || stage)) return ready;
        List<(int Slot,long ItemId,long Count)>? bag=null,oldBag=null;
        foreach (var (id,goal) in Rules)
        {
            if (row.Level<goal.MinLevel || goal.Count>0 ||
                !(gear && goal.Worn!=null || inventory && goal.Items!=null ||
                  avatars && (id==6582 || goal.Avatars>0) || pets && goal.Pets>0 ||
                  stage && goal.Awakening>0)) continue;
            bool unclaimed=Free(id);
            if (done!.Contains(id)) continue;
            if (goal.Items!=null)
            {
                bag??=CharStore.GetInventory(row);
                if (!all && !progress) oldBag??=CharStore.GetInventory(previous!);
            }
            uint remaining=ObservedRemaining(row,id,bag);
            if (!all && !progress && remaining!=ObservedRemaining(previous!,id,oldBag)) progress=true;
            if (unclaimed && remaining==0 && FindEntry(id) is {} cell) ready.Add(cell);
        }
        return ready;
    }
}

public sealed partial class CharStore
{
    internal static JsonElement BookState(CharRow row)=>ReadState(row.StateJson).RootElement;

    // Validate again against the current character before each award. No
    // virtual C31, inventory material debit, or quest slot is involved.
    internal QuestCompletion? EarnBookTitle(CharRow row,TitleBook.Entry entry,ActivityControl activities,
        out bool deposited)
    {
        deposited=false;
        uint id=entry.Quest;
        if (TitleBook.FindEntry(id)!=entry || !TitleBook.Handles(id) ||
            GetAcceptedQuests(row).Contains(id) || !PastQuests.CanAcceptKnownQuest(row,id) ||
            !QuestCatalog.CanAccept(row,id,activities) ||
            !QuestCatalog.RestoredEligible(row,id) || TitleBook.Remaining(row,id)!=0 ||
            QuestRewards.Resolve(row,id,ushort.MaxValue) is not {} reward || reward.Gold!=0 ||
            !TitleBook.CorrectReward(id,reward.Items) || reward.Items[0].Item!=entry.Item ||
            !TitleBook.FitsPage(entry.Tab,entry.Cell,entry.Item) || ReadShelf(row) is not {} shelf)
            return null;
        var done=GetCompletedQuests(row);
        if (done.Contains(id)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if ((root["completed_quests"]??=new JsonArray()) is not JsonArray completed ||
            completed.Count!=done.Count) return null;
        var slot=ShelfBase(entry.Tab)+entry.Cell;
        // A previously owned physical copy can be in the event page, backpack,
        // equipped or in personal storage. Acknowledge the earned achievement
        // without minting or relocating a second item.
        bool owned=shelf.ContainsValue(entry.Item) || GetInventory(row).Any(i=>i.ItemId==entry.Item) ||
            GetEquipment(row).Any(i=>i.ItemId==entry.Item) ||
            GetPersonalCargo(row).Any(i=>i.ItemId==entry.Item);
        if (!owned)
        {
            if ((root[ShelfKey]??=new JsonObject()) is not JsonObject slots ||
                slots.ContainsKey(slot.ToString()) || LockedForCraft(root,slot)) return null;
            slots[slot.ToString()]=entry.Item;
            shelf.Add(slot,entry.Item);
        }
        done.Add(id);
        completed.Add(id);
        if (!TitleBook.PlanSectionMail(root,id,done)) return null;
        // Twelve historical [clear quest] entries have nonzero native EXP.
        // Preserve normal level-up and max-level adventure credit atomically.
        uint exp=GrowthContractExp(row,reward.Exp,quest:true);
        int level=row.Level;
        string next=root.ToJsonString();
        if (exp!=0 && level<100)
        {
            var gain=AddExpToState(next,exp);
            level=gain.Level;
            next=WithExpAndLevel(next,gain.TotalExp,level);
        }
        var planned=row with {StateJson=next,Level=level};
        if (ReadShelf(planned) is not {} actual || actual.Count!=shelf.Count ||
            !actual.OrderBy(x=>x.Key).SequenceEqual(shelf.OrderBy(x=>x.Key)) ||
            !GetCompletedQuests(planned).SequenceEqual(done)) return null;
        var saved=CommitQuestAndAdventure(row,next,level,exp,id,0);
        if (saved==null) return null;
        deposited=!owned;
        return new QuestCompletion(saved,row.Level>=100 ? 0u : exp);
    }
}

public static partial class Packets
{
    // DNF.exe 03052910, 03052A2B..03052A7F, 03052C35..03052C72.
    internal static byte[] TitleProgress345(CharRow? row)
    {
        if (row==null) return new byte[20];
        var done=CharStore.GetCompletedQuests(row).ToHashSet();
        var progress=TitleBook.Progress(row,done).ToArray();
        var bytes=new List<byte>(20+10*progress.Length);
        Wire.PutU32(bytes,(uint)progress.Length);
        foreach (var (id,left) in progress)
        {
            Wire.PutU32(bytes,id);
            Wire.PutU16(bytes,left);
            Wire.PutU32(bytes,0);
        }
        var recent=TitleBook.Recent(row,done).Distinct().TakeLast(4).ToArray();
        for (int i=0;i<4;i++) Wire.PutU32(bytes,i<recent.Length ? recent[i] : 0u);
        return bytes.ToArray();
    }

    // DNF.exe 030524E0, 03052537..0305255B. A new fixed-slot item only.
    internal static byte[] NewBookTitle346(TitleBook.Entry entry)
    {
        var bytes=new List<byte>(18);
        Wire.PutU32(bytes,entry.Quest);
        Wire.PutU32(bytes,(uint)entry.Tab);
        Wire.PutU32(bytes,(uint)entry.Cell);
        Wire.PutU32(bytes,entry.Item);
        Wire.PutU16(bytes,0);
        return bytes.ToArray();
    }
}
