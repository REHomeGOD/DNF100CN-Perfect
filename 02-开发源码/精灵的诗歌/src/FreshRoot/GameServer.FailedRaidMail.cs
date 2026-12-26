#nullable enable
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

internal sealed partial class RaidAdmission
{
    // Paid 也会在免票时赋值。只有首次实扣成功、原名单恰好一人的战局才记录。
    internal long SoloDebitTicks { get; private set; }
    internal bool RetryRecorded { get; set; }
    internal DateTimeOffset RetryFailedAt { get; set; }
}

public sealed partial class CharStore
{
    internal const string FailedRaidMail = "pending_failed_raid_mail";

    internal CharRow? QueueFailedRaidMail(CharRow row,RaidAdmission pass,DateTimeOffset failed)
    {
        if (pass.SoloDebitTicks<=0 || pass.Members.Length!=1 ||
            pass.Members[0]!=(row.Id,row.AccountId) || !RaidTicket(pass.Paid)) return null;
        var root=JsonNode.Parse(row.StateJson)!.AsObject();
        string key=$"{pass.SoloDebitTicks}/{pass.Paid}";
        if (root["last_failed_raid_debit"]?.GetValue<string>()==key) return row;
        var queue=(root[FailedRaidMail]??=new JsonObject()).AsObject();
        queue[key]=new JsonArray(pass.Paid,failed.UtcTicks);
        root["last_failed_raid_debit"]=key;
        return CommitCharacterState(row,root.ToJsonString());
    }
}

public sealed partial class GameServer
{
    // 仅按本团终局判定。普通撤退、单图计时、团员死亡、阶段间休息均不是整团失败。
    // C42、C657、C7 和断线在离场前检查；C72 的普雷防御扣血在撤退后另查。
    private bool RememberFailedRaid(GameSession s,DateTimeOffset now)
    {
        if (s.SpecialRunKind is not (8 or 9 or 10 or 12) || s.SpecialRunMembers!=1 ||
            s.PartyId==0 || s.SpecialRunPartyId!=s.PartyId || s.Selected is not {} row ||
            !CurrentPlayer(s) || ActiveAdmission(s) is not {Members.Length:1,SoloDebitTicks:>0,RetryRecorded:false} pass ||
            pass.Members[0]!=(row.Id,row.AccountId) || RaidAdmission.KindOf(pass.Paid)!=s.SpecialRunKind ||
            pass.Paths is RaidPath.None or RaidPath.PreyNormal or RaidPath.FiendWarSolo) return true;
        switch (s.SpecialRunKind)
        {
            case 8: s.Ozma?.Tick(now); break;
            case 9: s.Prey?.Tick(now); break;
            case 10: s.Sirocco?.Tick(now); break;
            case 12: s.CosmoFiend?.Tick(now); break;
        }
        return SaveFailedRaidReceipt(s,row,s.SpecialRunKind,pass,s.Ozma,s.Prey,s.Sirocco,s.CosmoFiend,now,false);
    }

    // C4 已核原等待者、创建时间、频道和等待期限，并对原战局执行过 Tick。
    // 不重建队伍、不推动原战局。false 要求保留等待，供下一次回原频道尝试。
    private bool RememberDisconnectedFailure(GameSession s,byte kind,RaidAdmission pass,
        OzmaRun? ozma,PreyRun? prey,SiroccoRun? sirocco,CosmoFiendWarRun? war,DateTimeOffset now)
    {
        if (!s.IsLoopback || !CurrentPlayer(s) || s.Stream==null || s.Selected is not {} row ||
            s.Phase!="Town" || s.PartyId!=0 || s.SpecialRunPartyId!=0 || s.SpecialRunKind!=0 ||
            s.Anton!=null || s.Prey!=null || s.Ozma!=null || s.Sirocco!=null || s.CosmoFiend!=null ||
            pass is not {Paid:>0,Members.Length:1} || pass.Members[0]!=(row.Id,row.AccountId) ||
            RaidAdmission.KindOf(pass.Paid)!=kind || !(kind switch {
                8 => IsSpecialChannel(s,109), 9 => IsSpecialChannel(s,114),
                10 => IsSpecialChannel(s,113), 12 => IsSpecialChannel(s,115), _=>false
            })) return false;
        return SaveFailedRaidReceipt(s,row,kind,pass,ozma,prey,sirocco,war,now,true);
    }

    private bool SaveFailedRaidReceipt(GameSession s,CharRow row,byte kind,RaidAdmission pass,
        OzmaRun? ozma,PreyRun? prey,SiroccoRun? sirocco,CosmoFiendWarRun? war,DateTimeOffset now,bool disconnected)
    {
        // 同一张票号可能用于不同战局。必须是原对象的准入，等候到期本身不能作失败凭据。
        DateTimeOffset deadline=kind switch {
            8 when ozma is {Failed:true,Finished:false} && ReferenceEquals(ozma.Admission,pass) => ozma.ExpiresAt,
            9 when prey is {Failed:true,Finished:false} && ReferenceEquals(prey.Admission,pass) =>
                prey.FlightFailedAt==default ? prey.ExpiresAt : prey.FlightFailedAt,
            10 when sirocco is {Failed:true,Finished:false} && ReferenceEquals(sirocco.Admission,pass) => sirocco.ExpiresAt,
            12 when war is {Failed:true,Finished:false} && ReferenceEquals(war.Admission,pass) => war.ExpiresAt,
            _ => default
        };
        if (deadline==default || deadline>now) return !disconnected;
        if (pass.SoloDebitTicks<=0 || pass.RetryRecorded ||
            pass.Paths is RaidPath.None or RaidPath.PreyNormal or RaidPath.FiendWarSolo ||
            kind==9 && prey?.Path is not (PreyRun.Route.Raid or PreyRun.Route.Guide)) return true;
        // 本团实际超时点为准。普雷提前归零记实际体力耗尽时刻。迟到的操作和存储重试
        // 不得把上周早已失败的团登记为本周新票。
        if (now.UtcTicks<pass.SoloDebitTicks) return !disconnected;
        if (pass.RetryFailedAt==default) pass.RetryFailedAt=deadline;
        if (pass.RetryFailedAt.UtcTicks<pass.SoloDebitTicks ||
            CharStore.RaidTicketWeek(pass.RetryFailedAt)!=CharStore.RaidTicketWeek(now)) return true;
        CharRow? saved;
        try { saved=_store.QueueFailedRaidMail(row,pass,pass.RetryFailedAt); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            _log.Write($"DIAG failed-raid-save-refused char={row.Id} error={ex.GetType().Name}");
            return false;
        }
        if (saved==null) return false;
        ApplyTicketRow(s,saved);
        pass.RetryRecorded=true;
        _log.Write($"DIAG failed-raid-mail-pending char={row.Id} kind={kind} ticket={pass.Paid}");
        return true;
    }

    // 先记录角色待寄，再把删除待寄和写信放进同一笔既有邮件事务。无需空背包。
    private async Task DeliverFailedRaidMailAsync(GameSession s,DateTimeOffset now)
    {
        if (s.Phase!="Town" || s.Stream==null || s.Selected is not {} row ||
            !row.StateJson.Contains(CharStore.FailedRaidMail,StringComparison.Ordinal) || !CurrentPlayer(s)) return;
        bool owns=!_testCommandContext.Value;
        if (owns) { await _testCommandGate.WaitAsync(); _testCommandContext.Value=true; }
        try
        {
            if (s.Phase!="Town" || row!=s.Selected || !CurrentPlayer(s)) return;
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            if (root[CharStore.FailedRaidMail] is not JsonObject queue || queue.Count==0) return;
            var state=await EnsureAuctionStateAsync();
            bool sent=false;
            await _auctionLock.WaitAsync();
            try
            {
                if (row!=s.Selected || !CurrentPlayer(s)) return;
                var change=BeginAuctionChange(state);
                foreach (var pair in queue)
                {
                    if (pair.Value is not JsonArray {Count:2} entry ||
                        entry[0] is not JsonValue item || !item.TryGetValue<long>(out var ticket) ||
                        entry[1] is not JsonValue stamp || !stamp.TryGetValue<long>(out var failed) ||
                        failed<=0 || failed>DateTimeOffset.MaxValue.UtcTicks || !CharStore.RaidTicket(ticket)) return;
                    var when=new DateTimeOffset(failed,TimeSpan.Zero);
                    if (CharStore.RaidTicketWeek(when)!=CharStore.RaidTicketWeek(now)) continue;
                    // 九种材料均按周六 6 时清理，未领邮件不能将旧票带入新周。
                    var local=when.ToOffset(TimeSpan.FromHours(8)).AddHours(-6);
                    int days=7-((int)local.DayOfWeek+7-(int)DayOfWeek.Saturday)%7;
                    long until=new DateTimeOffset(local.Date.AddDays(days).AddHours(6),local.Offset).ToUnixTimeSeconds();
                    if (until<=AuctionNow()) continue;
                    var (sender,text)=RaidAdmission.KindOf(ticket) switch
                    {
                        8 => ("艾伦·格兰德","趁奥兹玛的力量还没有彻底恢复， 再去挑战试试吧。"),
                        9 => ("苍雷追随者亚瑟","请收下这个。 希望……能再次借助你的力量。"),
                        10 => ("信奘","趁希洛克的力量还没有完全恢复， 再试一次吧。"),
                        12 => ("天界支援兵","我们还没有放弃！期待冒险家再次为我们带来捷报。"),
                        _ => throw new InvalidDataException("Unknown raid ticket")
                    };
                    var mail=QueueAuctionMail(change.Added,row.Id,row.AccountId,sender,"攻坚战再次挑战道具",
                        text,0,0,[(ticket,1L)]);
                    mail.ExpiresAt=Math.Min(mail.ExpiresAt,until);
                    sent=true;
                }
                root.Remove(CharStore.FailedRaidMail);
                var edit=new CharStore.AuctionEdit(row,row with {StateJson=root.ToJsonString()});
                if (!CommitAuctionChange(state,change,edit)) return;
                ApplyTicketRow(s,edit.After);
            }
            finally { _auctionLock.Release(); }
            if (sent) await AlarmMailboxAsync(row.Id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or
            JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            _log.Write($"DIAG failed-raid-mail-defer char={row.Id} error={ex.GetType().Name}");
        }
        finally { if (owns) { _testCommandContext.Value=false; _testCommandGate.Release(); } }
    }
}