#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // Shared by C33 (accepted title quest) and C409 (title book only).
    private bool CreditCombatTitle(GameSession s,CharRow row,ushort quest,bool native)
    {
        s.KilledByMap.TryGetValue(s.MapId,out var dead);
        int targets=RoomMonstersFor(s).Count(m=>m.Item2 is not (0 or 56718) && m.Item5!=1 &&
            !Packets.IsExtendedFriend(s.MapId,m.Item1) && dead?.Contains(m.Item1)!=true);
        if(targets<(quest==6536 ? 5 : 1))return false;
        var run=(row.Id,s.DungeonId,s.DungeonEnteredAt);
        if(s.CombatTitleRun!=run) { s.CombatTitleRun=run; s.CombatTitleReports.Clear(); }
        var key=(quest,s.TrialSequence);
        if(s.CombatTitleReports.Contains(key))return true;
        if(_store.RecordCombatTitle(row,quest,native) is not {} saved)return false;
        ApplyTicketRow(s,saved);
        s.CombatTitleReports.Add(key);
        return true;
    }

    // C409: quest dword, word 1, dword 0. The title book reports a matched
    // condition of a title that is not accepted. Counts always come from the
    // server's own records, never from the request.
    private async Task HandleTitleProgressAsync(Stream stream,GameSession s,byte[] body)
    {
        uint id=body.Length>=4 ? BitConverter.ToUInt32(body,0) : 0;
        async Task Reject()
        {
            if(s.TitleRejectLogged!=id)
            {
                s.TitleRejectLogged=id;
                _log.Write($"DIAG title-progress409 rejected char={s.Selected?.Id} quest={id} phase={s.Phase} body={Convert.ToHexString(body)}");
            }
            await SendAsync(stream,s,1,409,[..Packets.Fail(20),..BitConverter.GetBytes(id)],"title-progress-unsupported409");
        }
        bool town=s.Phase=="Town";
        bool fighting=s.Phase=="Dungeon" && s.DungeonId!=0 && s.MapId!=0 && s.DungeonEnteredAt!=default &&
            !s.PlayerDead && !s.SettlementStarted && !s.SettlementPublished &&
            s.SoulTournament is not {Practice:true};
        bool combat=id is >=6533 and <=6536 or 7006;
        if(body.Length!=10 || BitConverter.ToUInt16(body,4)!=1 || BitConverter.ToUInt32(body,6)!=0 ||
            !CurrentPlayer(s) || s.Selected is not {Level: >=10} row || !TitleBook.CanReport(row,id) ||
            !(town || fighting) || id is 6539 or 6584 && !town || combat && !fighting)
        { await Reject(); return; }
        bool completed=CharStore.GetCompletedQuests(row).Contains(id);
        // An accepted title reports the same hit through C33. Count it there only.
        if(combat && !completed && !s.AcceptedQuests.Contains(id) && TitleBook.Remaining(row,id)>0)
        {
            if(!QuestCatalog.CanAccept(row,id,Activities)) { await Reject(); return; }
            if(id==7006)
            {
                if(_store.RecordFiendCounter(s,native:true) is not {} saved) { await Reject(); return; }
                ApplyTicketRow(s,saved);
            }
            else if(!CreditCombatTitle(s,row,(ushort)id,native:true)) { await Reject(); return; }
            row=s.Selected!;
        }
        ushort left=completed ? (ushort)0 : checked((ushort)TitleBook.Remaining(row,id));
        await SendAsync(stream,s,1,409,[1,..BitConverter.GetBytes(id),..BitConverter.GetBytes(left),0,0,0,0],
            id==6539 ? "title-return-progress409" : "title-book-progress409");
    }
}
