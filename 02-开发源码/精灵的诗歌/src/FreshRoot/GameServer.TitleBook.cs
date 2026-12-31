#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{


    private async Task SyncTitleBookAfterCommandAsync(Stream stream,GameSession s,CharRow? before,ushort op)
    {
        if (s.Selected is not { Level: >=10 } row || s.Phase is not ("Town" or "Dungeon") ||
            !CurrentPlayer(s)) return;
        bool entering=before==null || row.Id!=before.Id;
        bool returned=s.Phase=="Town" && op is 42 or 72;
        if (!entering && !returned && before!.Level==row.Level &&
            ReferenceEquals(row.StateJson,before.StateJson)) return;
        var initial=row;
        bool explicitReceipt=op==34 && !entering && TitleBook.ReceiptChanged(before!,row);
        bool awarded=false,challenge=false,experience=false,progress=false;
        // A level-up from an old title can itself reach another minimum level.
        // Re-evaluate that transition only, not every command or failed request.
        CharRow? prior=entering || returned ? null : before;
        while (true)
        {
            var start=row;
            var ready=TitleBook.Ready(prior,start,out bool changed);
            progress|=changed;
            foreach (var entry in ready)
            {
                if (!BladeSongRestrictions.CanAcceptQuest(row,entry.Quest,BladeSongEventEnded())) continue;
                var result=_store.EarnBookTitle(row,entry,Activities,out bool deposited);
                if (result==null)
                {
                    _log.Write($"DIAG title-book-deferred char={row.Id} quest={entry.Quest} op={op}");
                    continue;
                }
                row=result.Row;
                ApplyTicketRow(s,row);
                awarded=true;
                experience|=result.Experience>0;
                challenge|=entry.Quest is >=7003 and <=7008 or >=8919 and <=8924 or
                    >=8728 and <=8733 or >=7028 and <=7033;
                _log.Write($"DIAG title-book-earned char={row.Id} quest={entry.Quest} op={op} " +
                    $"item={entry.Item} tab={entry.Tab} cell={entry.Cell} deposited={deposited} exp={result.Experience}");
                if (deposited)
                    await SendAsync(stream,s,0,346,Packets.NewBookTitle346(entry),"title-book-earned346");
            }
            if (row.Level<=start.Level) break;
            prior=start;
        }
        // C409 already returned the exact server counter. C31 / C32 and
        // dungeon return have their own complete snapshots.
        if (awarded || explicitReceipt || progress && op is not (31 or 32 or 409 or 42 or 72))
            await SendAsync(stream,s,0,345,Packets.TitleProgress345(row),
                awarded || explicitReceipt ? "title-book-earned345" : "title-book-progress345");
        if (awarded)
        {
            if (experience)
                await SendAsync(stream,s,0,37,Packets.ExpBody((byte)row.Level,CharStore.GetExp(row),
                    (ushort)AvailableSp(s,row.Level)),"title-book-exp37");
            if (row.Level>initial.Level) await SendLevelUpSkillsAsync(stream,s);
            // N346 covers the native animation. Keep the normal quest lookup
            // and offers synchronized too, without removing unrelated C31s.
            await SendQuestSnapshotAsync(stream,s,row,Packets.ActiveQuestList(
                QuestCatalog.EffectiveAccepted(row,s.AcceptedQuests),row),"title-book-active561","title-book-done342");
            await SendAsync(stream,s,0,21,Packets.QuestList(row.Level,QuestCatalog.Available(row,Activities)),
                "title-book-next21");
        }
        if ((awarded || returned) && op!=34 && s.Phase=="Town" &&
            row.StateJson.Contains(TitleBook.MailQueue,StringComparison.Ordinal))
            await FlushAdventureQueueAsync(s,TitleBook.MailQueue);
        if (challenge && s.AdventureOwner==row.Id && CurrentPlayer(s) && s.Selected?.Id==row.Id)
            await SyncAdventureChallengesAsync(stream,s,refreshRoster:true,retry:true);
    }
}
