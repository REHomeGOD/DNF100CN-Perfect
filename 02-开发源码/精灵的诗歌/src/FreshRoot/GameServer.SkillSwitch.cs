#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // N1361 (15D0450) 的技能字段是 toggle 而非絕對賦值：客戶端已選同一技能時
    // 再發一次會取消選擇。恢復登記必須先發技能 0 清除選擇（冪等），再發保存的
    // 技能。部位表與 N1360 (15D0180) 同格式，發全部 38 個部位的絕對狀態，
    // 未登記部位 flag=0/list=49/slot=FFFF，避免稀疏增量與客戶端殘留不一致。
    private static byte[] SwitchEquipmentPacket(SkillSwitchCN.Loadout current)
    {
        var packet=new List<byte>{38};
        for(byte target=0;target<38;target++)
        {
            var part=current.Parts.FirstOrDefault(p=>p.Target==target);
            packet.Add(part==null ? (byte)0 : (byte)1);
            packet.Add(target);
            packet.Add(part?.List ?? 49);
            Wire.PutU16(packet,part?.Slot ?? ushort.MaxValue);
        }
        return packet.ToArray();
    }

    private static byte[] SwitchSelectionPacket(ushort skill,SkillSwitchCN.Loadout current)
    {
        var packet=new List<byte>();
        Wire.PutU16(packet,skill);
        packet.AddRange(SwitchEquipmentPacket(current));
        return packet.ToArray();
    }

    // 完整恢復客戶端登記。進城/進副本下發、1421 保存回執、角色重建後都走這裡；
    // 清除待恢復標記，之後若再有 N2 mode1 重建會重新置位並在請求尾部再恢復。
    private async Task SendSwitchInventoryAsync(Stream stream,GameSession s,string tag)
    {
        s.SwitchRestorePending=false;
        var view=s.Selected==null ? SkillSwitchCN.Empty : _store.ActiveSwitch(s.Selected);
        await SendAsync(stream,s,0,1361,SwitchSelectionPacket(0,view),tag);
        if(view.Skill!=0)
            await SendAsync(stream,s,0,1361,SwitchSelectionPacket(view.Skill,view),tag+"-skill");
    }

    private async Task SyncSwitchChangesAsync(Stream stream,GameSession s,CharRow before)
    {
        if (s.Selected is not {} selected || selected.Id!=before.Id) return;
        var prior=_store.ActiveSwitch(before);
        var next=_store.ActiveSwitch(selected);
        if (prior.Skill==next.Skill && prior.Parts.SequenceEqual(next.Parts)) return;
        await SendSwitchInventoryAsync(stream,s,"skill-switch-restore");
    }

    // 15D3A65 / 15D3CCC. The UI toggles its selection locally and sends
    // the resulting value. A second click may therefore send skill zero.
    internal static bool PlanSwitchGrowth(CharStore.BladeSongState state,CharRow row) => RefreshBladeSongProgress(state,row,actionMission:15);
    private async Task SetSwitchAsync(Stream stream,GameSession s,byte[] body)
    {
        string error="请在城镇打开 Buff 强化窗口重新选择。";
        CharRow? updated=null;
        if (body.Length==6 && s.Phase=="Town" && CurrentPlayer(s) && s.Selected is {} row)
            updated=_store.SetSwitch(row,BitConverter.ToUInt16(body,0),body[2],body[3],
                BitConverter.ToUInt16(body,4),out error);
        if (updated==null)
        {
            await SendAsync(stream,s,1,1421,Packets.Fail(1),"skill-switch-declined");
            if(CurrentPlayer(s) && s.Phase=="Town")
            {
                await SendSwitchInventoryAsync(stream,s,"skill-switch-restored");
                await ActivityFeedbackAsync(stream,s,error);
            }
            return;
        }
        ApplyTicketRow(s,updated);
        await SendAsync(stream,s,1,1421,Packets.Ack(),"skill-switch-saved");
        // 客戶端本地切換只是預覽；回發權威登記，確保窗口與存檔一致且不被 toggle 反轉。
        await SendSwitchInventoryAsync(stream,s,"skill-switch-applied");
        var current=_store.ActiveSwitch(updated);
        bool skillOnly=body[2]==38;
        if (current.Skill!=0 && current.Parts.Length>0 && (skillOnly || body[3]!=49))
            await RecordGrowthMissionActionAsync(stream,s,15);
        if (skillOnly)
            await ActivityTextAsync(stream,s,current.Skill==0
                ? "Buff 强化已取消技能选择。" : current.Parts.Length==0
                    ? "Buff 强化已选技能，尚未登记换装装备，施放时使用当前穿戴。"
                    : $"Buff 强化已保存技能，已登记 {current.Parts.Length} 个部位。");
        else
            await ActivityTextAsync(stream,s,body[3]==49
                ? "该部位已取消登记，将使用当前穿戴的物品。"
                : $"Buff 强化已登记，共 {current.Parts.Length} 个部位。");
    }
}
