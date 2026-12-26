using System;

namespace FreshRoot;

public sealed partial class OzmaRun
{
    // [coin limit] applies once per combat map, independently of the
    // per-character sanity gauge. One successful paid rescue uses one.
    private uint _coinRoom;
    private DateTimeOffset _coinEntry;
    private int _spent;

    // 单人重进相同地下城也产生新的 C16 入场时间，C37 和换房不会改它。
    // 多人逐成员进入时间各异，不能据此拆分原有的队伍共用额度。
    private bool SameCoinVisit(uint dungeon,DateTimeOffset entered) =>
        _coinRoom==dungeon && (Admission is not {Paid:>0,Members.Length:1} || _coinEntry==entered);

    internal bool AllowRevival(uint dungeon,DateTimeOffset entered)
    {
        if (entered==default || !IsOzmaDungeon(dungeon))return false;
        if (dungeon is 100000592 or 100000597 or 100000602)return true;
        int cap=dungeon is >=400001551 and <=400001560 ? 10 : 4;
        return !SameCoinVisit(dungeon,entered) || _spent<cap;
    }

    internal void RecordRevival(uint dungeon,DateTimeOffset entered)
    {
        if (entered==default)return;
        if (!SameCoinVisit(dungeon,entered)){_coinRoom=dungeon;_coinEntry=entered;_spent=0;}
        _spent++;
    }
}
