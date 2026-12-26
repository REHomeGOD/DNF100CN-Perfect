#nullable enable
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // The active item reports a wire slot (0365105F and 036826F6).
    // Missing durability means full. Never spill wear to a second weapon.
    internal CharRow? ApplyCombatWear(CharRow row,byte wireSlot,out bool broken)
    {
        broken=false;
        int part=InternalSlotForActorSlot(wireSlot);
        if ((part is <11 or >23 && part!=OffHandSlot) || ActorSlotForEquipSlot(part)!=wireSlot)
            return null;
        var gear=GetEquipment(row).Where(p=>p.EquipSlot==part).ToArray();
        if (gear.Length!=1 || gear[0].ItemId is 0 or >int.MaxValue) return null;
        int item=(int)gear[0].ItemId, key=65536+part;
        int current=GetDurabilityFor(row,item,key);
        if (current<=0) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        if ((root["durability"]??=new JsonObject()) is not JsonObject values) return null;
        values[key.ToString()]=current-1;
        var updated=CommitCharacterState(row,root.ToJsonString());
        broken=updated!=null && current==1;
        return updated;
    }
}

public sealed partial class GameServer
{
    private async Task CombatWearAsync(Stream stream,GameSession s,byte[] body)
    {
        // Keep the introductory tutorial and acceleration protection. Do not
        // use an arrival at a new map, an attack, or a kill as a second roll.
        if (body.Length!=1 || !CurrentPlayer(s) || s.Phase!="Dungeon" || s.DungeonId is 0 or 7115 ||
            s.MapId==0 || s.PlayerDead || s.SettlementStarted || s.SettlementPublished ||
            s.AccelerationRun!=null || s.Selected is not {} row || GoodsReplay(s,row.Id,48,body) ||
            _store.ApplyCombatWear(row,body[0],out bool broken) is not {} updated)
        {
            await SendAsync(stream,s,1,48,Packets.Fail(20),"combat-wear-denied48");
            return;
        }

        // 客户端收到 C48 成功后也会本地减一点。重送时不可再次扣耐久或重回成功。
        GoodsReplay(s,row.Id,48,body,true);
        ApplyTicketRow(s,updated);
        // 02FE2376 reads precisely one slot after success. 02FE2458..246F
        // then takes one point locally. An N14 before C48 would take two.
        await SendAsync(stream,s,1,48,new byte[]{1,body[0]},"combat-wear48");
        if (broken)
        {
            await RepairOnBreakAsync(stream,s);
        }
    }
}
