using System.Linq;
using System.Security.Cryptography;
namespace FreshRoot;

internal static partial class TitleBeadsCN
{
    internal static int Table(long bead) => bead is >=490710808 and <=490710839
        ? Keys[(int)(bead-490710808)] : 0;

    internal static bool Target(long title) => title is 400330435 or 400330436;

    internal static uint Roll(int table)
    {
        var odds=Weights[table];
        int n=RandomNumberGenerator.GetInt32(odds.Sum(x=>(int)x));
        for(int i=0;i<odds.Length;i++)
        {
            if (n<odds[i])
                return (uint)table | ((uint)(i+1)<<16);
            n-=odds[i];
        }
        throw new System.IO.InvalidDataException("随机称号权重不完整。");
    }

    // The CN client looks up [index] then sequence. Its title branch takes
    // precedence over a fixed card. Only project values known to this build.
    internal static bool Valid(long title,uint packed)
    {
        int seq=(int)(packed>>16);
        return seq>0 && Target(title) && Weights.TryGetValue((int)(packed&65535),out var odds) &&
            seq<=odds.Length && odds[seq-1]!=0;
    }
}
