using System.Linq;
using System.Security.Cryptography;
namespace FreshRoot;

internal static partial class TitleBeadsCN
{
    internal static int Table(long bead) => bead is >=490710808 and <=490710839
        ? Keys[(int)(bead-490710808)] : NativeEnchantmentsCN.Find(bead)?.Table??0;

    internal static bool Target(long title) => title is 400330435 or 400330436;

    private static int Career(int table) => table switch { 10006 or 30006 => 5, 10015 or 30015 => 14, _ => -1 };

    // 1.3 randomtitleenchant.etc 接在原表后面的第五转职技能，顺序即客户端的 sequence。
    private static byte[] Extra(int table) => table switch
    {
        10006 => [..Enumerable.Repeat((byte)100,18), ..Enumerable.Repeat((byte)50,18)],
        10015 => [..Enumerable.Repeat((byte)100,19), ..Enumerable.Repeat((byte)50,17)],
        30006 => [..Enumerable.Repeat((byte)50,18)],
        30015 => [..Enumerable.Repeat((byte)50,17)],
        _ => []
    };

    internal static uint Roll(int table,CharRow row)
    {
        if(NativeEnchantmentsCN.TitleDraw(table) is {} draw)
        {
            // 旧称号的权重有 95000 / 5000，不能截为现行职业大表用的 byte。
            int roll=RandomNumberGenerator.GetInt32(draw.Odds.Sum());
            for(int i=0;i<draw.Odds.Length;i++)
            {
                if(roll<draw.Odds[i])return (uint)table | ((uint)(i+1)<<16);
                roll-=draw.Odds[i];
            }
            throw new System.IO.InvalidDataException("本版称号技能权重不完整。");
        }
        var odds=Weights[table];
        int career=Career(table);
        if (career==row.Job && (CharStore.GetGrowType(row)&15)==5 && ModCareers.Release13(career))
            odds=[..odds,..Extra(table)];
        int n=RandomNumberGenerator.GetInt32(odds.Sum(x=>(int)x));
        for(int i=0;i<odds.Length;i++)
        {
            if (n<odds[i])
                return (uint)table | ((uint)(i+1)<<16);
            n-=odds[i];
        }
        throw new System.IO.InvalidDataException("随机称号权重不完整。");
    }

    // CN100 0366468D -> 00587660 -> 04DF6570. For a worn random
    // title only the current job's available skill earns fame. The three
    // specific skill entries replace the ordinary level entry.
    internal static int Fame(CharRow row,uint packed)
    {
        int table=(int)(packed&65535), seq=(int)(packed>>16);
        if (seq<=0) return 0;
        int rank;
        if(NativeEnchantmentsCN.TitleDraw(table) is {} draw)
        {
            if(draw.Job!=row.Job || seq>draw.Skills.Length || draw.Odds[seq-1]==0)return 0;
            rank=draw.Skills[seq-1];
        }
        else
        {
            if (table%100-1!=row.Job || !SkillRanks.TryGetValue(table,out var ranks) || seq>ranks.Length)return 0;
            rank=ranks[seq-1];
        }
        if(rank==0)return 0;
        int skill=System.Math.Abs(rank);
        byte grow=CharStore.GetGrowType(row);
        int branch=grow&15, stage=System.Math.Max(1,grow>>4);
        if (branch>5) return 0;
        // 038F6F38 -> 03668880 builds the eligible skill list from growth
        // caps, including awakening-only skills. A learned rank is only
        // relevant to the Crusader's Holy Mace switch below.
        if (AwakeningProfiles.Maximum(row.Job,branch,stage,skill) is not >0 &&
            SkillBranches.Get(row.Job,skill,(byte)branch) is not { GrowMax0:>0 }) return 0;
        if (row.Job==4 && branch==1)
        {
            bool mace=CharStore.GetSkills(row).TryGetValue(258,out var value) && value.Level>0;
            if (mace ? skill is 21 or 25 or 45 : skill==258) return 0;
        }
        if ((row.Job,skill) is (4,84) or (14,33) or (3,343))
            return rank>0 ? 240 : 370;
        return rank>0 ? 107 : 130;
    }

    // The CN client looks up [index] then sequence. Its title branch takes
    // precedence over a fixed card. Only project values known to this build.
    internal static bool Valid(long title,uint packed)
    {
        int seq=(int)(packed>>16);
        int table=(int)(packed&65535);
        if (seq<=0 || table==0) return false;
        bool added=NativeEnchantmentsCN.ValidPair(title,table);
        if (NativeEnchantmentsCN.TitleDraw(table) is {} draw)
            return added && seq<=draw.Odds.Length && draw.Odds[seq-1]>0;
        if ((!Target(title) && !added) || !Weights.TryGetValue(table,out var odds)) return false;
        if (seq<=odds.Length) return odds[seq-1]!=0;
        if (!ModCareers.Release13(Career(table))) return false;
        var extra=Extra(table);
        seq-=odds.Length+1;
        return seq<extra.Length && extra[seq]!=0;
    }
}
