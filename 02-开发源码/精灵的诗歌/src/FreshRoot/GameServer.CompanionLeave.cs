#if CN100_SHORTCUTS
#nullable enable
using System.IO;
using System.Buffers.Binary;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // ActiveCompanionRoster additionally checks the owner, the actual N9 party
    // number, the MOD and the current session. Use the town phase and the
    // released trip, not prior-dungeon settlement flags which can survive C42.
    private CompanionFormation? EditableCompanionRoster(GameSession s) =>
        CanEditCompanions(s) && s.CompanionTrip==null ? ActiveCompanionRoster(s) : null;

    // C13 is a leave by the sender. The word is not a target character id.
    // With a single human owner leaving, dismiss the projection, not the saved lineup.
    private async Task HandleCompanionLeaveAsync(Stream stream,GameSession s,byte[] body)
    {
        await _partyGate.WaitAsync();
        try
        {
            if (body.Length!=4 || BinaryPrimitives.ReadUInt32LittleEndian(body)>1 ||
                EditableCompanionRoster(s)==null)
            {
                await SendAsync(stream,s,1,13,Packets.Fail(20),"companion-leave-rejected13");
                return;
            }
            await SendAsync(stream,s,1,13,Packets.Ack(),"companion-leave13");
            await DismissCompanionGroupAsync(s);
        }
        finally { _partyGate.Release(); }
    }

    // 04693400..04693448 sends the selected party object's zero-based slot.
    // 014D332A..014D335B can also send C14 from an automatic countdown.
    // Never let a loading or dungeon timeout edit the saved formation.
    private async Task HandleCompanionKickAsync(Stream stream,GameSession s,byte[] body)
    {
        await _partyGate.WaitAsync();
        try
        {
            if (s.TownAvatarRefreshPending || EditableCompanionRoster(s) is not {} previous ||
                s.Selected is not {} owner)
            {
                await SendAsync(stream,s,1,14,Packets.Fail(19),"companion-kick-unavailable14");
                return;
            }
            // Slot zero is the human leader. An empty seat cannot name a character.
            if (body.Length!=1 || body[0]==0 || body[0]>previous.Members.Length)
            {
                await SendAsync(stream,s,1,14,Packets.Fail(4),"companion-kick-slot14");
                return;
            }
            var current=_store.ReadCompanions(owner);
            if (current==null || !previous.Matches(s,current))
            {
                await SendAsync(stream,s,1,14,Packets.Fail(19),"companion-kick-outdated14");
                return;
            }
            int removed=body[0]-1;
            int[] kept=previous.Members.Where((_,i)=>i!=removed).ToArray();
            var next=kept.Length==0 ? null : PlanCompanionGroup(s,kept);
            if ((kept.Length!=0 && next==null) ||
                _store.SaveCompanions(owner,current.Revision,kept,kept.Length!=0)==null)
            {
                await SendAsync(stream,s,1,14,Packets.Fail(19),"companion-kick-conflict14");
                return;
            }

            // The commit preserves the known roster, progress and custom names.
            // Reuse the ordinary town path, including N9 removal on the final kick.
            if (next!=null) s.CompanionGroup=next;
            await SendAsync(stream,s,1,14,Packets.Ack(),"companion-kick14");
            if (next==null)
                await DismissCompanionGroupAsync(s);
            else
                await SyncCompanionTownAsync(s,previous);
        }
        finally { _partyGate.Release(); }
    }
}
#endif
