#nullable enable
using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // Duel (PvP) record stored per character. Grade is the native u8
    // after job/grow/level in NOTI2 mode 0: 0=10级 .. 9=1级, 10=1段 ..
    // 19=10段, 20=至尊1 .. 29=至尊10, 30=达人, 31=名人, 32=小霸王,
    // 33=霸王, 34=斗神 (the classic pvp_grade range; GM tools cap at 34).
    // Win point gain rides NOTI37 at offset 21 (delta only, see
    // DuelWinPointGainDelta); wins/losses answer CMD375.
    // Existing characters without the fields read as 0 and are not
    // retroactively changed; new characters start at 至尊1/5000/100.
    internal static readonly string[] DuelGradeNames =
    {
        "10级","9级","8级","7级","6级","5级","4级","3级","2级","1级",
        "1段","2段","3段","4段","5段","6段","7段","8段","9段","10段",
        "至尊1","至尊2","至尊3","至尊4","至尊5","至尊6","至尊7","至尊8","至尊9","至尊10",
        "达人","名人","小霸王","霸王","斗神"
    };
    internal const int DuelGradeSupreme1 = 20;
    internal const int DuelNewWinPoint = 5000;
    internal const int DuelNewWins = 100;

    internal sealed record DuelRecord(int Grade, int WinPoint, int Wins, int Losses);

    internal static DuelRecord GetDuel(CharRow? row)
    {
        if(row==null) return new(0,0,0,0);
        try
        {
            using var doc=JsonDocument.Parse(row.StateJson);
            int Read(string key,int max) =>
                doc.RootElement.TryGetProperty(key,out var v) &&
                v.ValueKind==JsonValueKind.Number && v.TryGetInt32(out int n)
                    ? Math.Clamp(n,0,max) : 0;
            return new(Read("duel_grade",34),Read("duel_win_point",999_999_999),
                Read("duel_wins",999_999_999),Read("duel_losses",999_999_999));
        }
        catch { return new(0,0,0,0); }
    }

    internal static string WithDuel(string state,int grade,int winPoint,int wins)
    {
        if(grade is <0 or >34) throw new InvalidDataException("决斗等级应在 0 至 34 之间。");
        if(winPoint is <0 or >999_999_999) throw new InvalidDataException("决斗胜点超出范围。");
        if(wins is <0 or >999_999_999) throw new InvalidDataException("决斗胜场超出范围。");
        var root=JsonNode.Parse(state)!.AsObject();
        root["duel_grade"]=grade;
        root["duel_win_point"]=winPoint;
        root["duel_wins"]=wins;
        return root.ToJsonString();
    }

    internal CharRow? SetDuel(string accountId,int charId,int grade,int winPoint,int wins) =>
        MutateState(accountId,charId,st=>WithDuel(st,grade,winPoint,wins));

    // NOTI37 offset 21 is the win points gained by that packet: the
    // client accumulates it and announces 获得X点决斗胜点. Sending the
    // wallet total on every kill/settlement/mastery packet therefore
    // re-announced (and client-side re-added) the whole balance, e.g.
    // 获得4970点 while farming after the 4745 hand-in deducted 30.
    // Only the first sync of a session (client wallet starts at 0) and
    // a real increase may carry a value; unchanged or decreased
    // totals (4745 deduction, GM lowering) carry 0 and take effect on
    // the client at the next relog sync.
    internal static int DuelWinPointGainDelta(int? syncedClientTotal,int total) =>
        syncedClientTotal==null ? Math.Clamp(total,0,999_999_999)
        : Math.Clamp(total-syncedClientTotal.Value,0,999_999_999);

    public static string DuelDataSelfTest()
    {
        if(DuelGradeNames.Length!=35 || DuelGradeNames[DuelGradeSupreme1]!="至尊1" ||
           DuelGradeNames[0]!="10级" || DuelGradeNames[34]!="斗神")
            return "duel-data-selftest FAIL grade-names";
        var fresh=new CharRow(1,"selftest",0,"test",1,0,NewState(0));
        var duel=GetDuel(fresh);
        if(duel is not {Grade:DuelGradeSupreme1,WinPoint:DuelNewWinPoint,Wins:DuelNewWins,Losses:0})
            return "duel-data-selftest FAIL new-character";
        // Existing characters without duel fields stay at zero.
        var legacy=new CharRow(2,"selftest",0,"old",100,0,"{\"job\":0,\"level\":100}");
        if(GetDuel(legacy) is not {Grade:0,WinPoint:0,Wins:0})
            return "duel-data-selftest FAIL legacy";
        string edited=WithDuel(legacy.StateJson,34,12345,678);
        if(GetDuel(legacy with {StateJson=edited}) is not {Grade:34,WinPoint:12345,Wins:678})
            return "duel-data-selftest FAIL edit";
        try { WithDuel(legacy.StateJson,35,0,0); return "duel-data-selftest FAIL range"; }
        catch(InvalidDataException) { }
        // NOTI37 win-point gain offset and CMD375 wins offset.
        var exp=Packets.ExpBody(100,0,0,DuelNewWinPoint);
        if(exp.Length!=91 || BitConverter.ToInt32(exp,21)!=DuelNewWinPoint)
            return "duel-data-selftest FAIL exp37-winpoint";
        // Gain delta: first session sync carries the total once, then
        // farming packets (same total) carry 0 so no 获得胜点 prompt;
        // a real increase carries only the difference and a deduction
        // (5000 -> 4970) carries 0, never the 4970 total again.
        if(DuelWinPointGainDelta(null,4970)!=4970 ||
           DuelWinPointGainDelta(4970,4970)!=0 ||
           DuelWinPointGainDelta(4970,5000)!=30 ||
           DuelWinPointGainDelta(5000,4970)!=0 ||
           BitConverter.ToInt32(Packets.ExpBody(100,0,0,DuelWinPointGainDelta(4970,4970)),21)!=0)
            return "duel-data-selftest FAIL exp37-winpoint-gain";
        var score=Packets.DuelScore(1,2,true,duel);
        if(score.Length!=63 || score[0]!=1 ||
           BitConverter.ToInt32(score,7)!=DuelNewWins ||
           BitConverter.ToInt32(score,34)!=0)
            return "duel-data-selftest FAIL score375";
        // 決鬥任務 4742（9級）/4744（8級）：真實段位或單人旗標任一
        // 達標即完成。0=10級未達、1=9級只完成4742、2=8級與至尊1
        // 兩者皆完成；舊存檔無 duel_grade 欄位視為10級未完成。
        CharRow QuestRow(string extra) => new(3,"selftest",0,"quest",100,0,
            "{\"job\":0,\"level\":100,\"accepted_quests\":[4742,4744],"
            +"\"completed_quests\":[4740,4741,4743]"+extra+"}");
        if(QuestRemaining(QuestRow(",\"duel_grade\":0"),4742)!=1 ||
           QuestRemaining(QuestRow(",\"duel_grade\":0"),4744)!=1 ||
           QuestRemaining(QuestRow(""),4742)!=1)
            return "duel-data-selftest FAIL quest-grade10";
        if(QuestRemaining(QuestRow(",\"duel_grade\":1"),4742)!=0 ||
           QuestRemaining(QuestRow(",\"duel_grade\":1"),4744)!=1)
            return "duel-data-selftest FAIL quest-grade9";
        if(QuestRemaining(QuestRow(",\"duel_grade\":2"),4742)!=0 ||
           QuestRemaining(QuestRow(",\"duel_grade\":2"),4744)!=0 ||
           QuestRemaining(QuestRow(",\"duel_grade\":20"),4742)!=0 ||
           QuestRemaining(QuestRow(",\"duel_grade\":20"),4744)!=0)
            return "duel-data-selftest FAIL quest-grade8-supreme";
        if(QuestRemaining(QuestRow(",\"duel_grade\":0,\"solo_duel_grade\":1"),4742)!=0 ||
           QuestRemaining(QuestRow(",\"duel_grade\":0,\"solo_duel_grade\":1"),4744)!=1 ||
           QuestRemaining(QuestRow(",\"duel_grade\":0,\"solo_duel_grade\":2"),4744)!=0)
            return "duel-data-selftest FAIL quest-solo-grade";
        // 4745 交付30決鬥勝點: 真實勝點即客戶端道具2計數, 與單人
        // 保留獎章合計達30可交付; 勝點5000不應卡未完成, 29仍未達。
        CharRow MedalRow(string extra) => new(4,"selftest",0,"medal",100,0,
            "{\"job\":0,\"level\":100,\"accepted_quests\":[4745],"
            +"\"completed_quests\":[4740,4741,4742,4743,4744]"+extra+"}");
        if(QuestRemaining(MedalRow(",\"duel_win_point\":5000"),4745)!=0 ||
           QuestRemaining(MedalRow(",\"duel_win_point\":30"),4745)!=0 ||
           QuestRemaining(MedalRow(",\"duel_win_point\":29"),4745)!=1 ||
           QuestRemaining(MedalRow(""),4745)!=1 ||
           QuestRemaining(MedalRow(",\"duel_win_point\":15,\"duel_4745\":{\"2\":15}"),4745)!=0 ||
           QuestRemaining(MedalRow(",\"duel_win_point\":14,\"duel_4745\":{\"2\":15}"),4745)!=1)
            return "duel-data-selftest FAIL quest-winpoint";
        return "duel-data-selftest PASS grade/winpoint/wins/quest-grade/winpoint-gain";
    }
}
