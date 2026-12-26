using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace FreshRoot;

// 只记录单机连接上的收发边界。计时不参与入场、扣除和放行判断。
internal sealed class RoomLoadTiming
{
    private readonly long _sent = Stopwatch.GetTimestamp();
    private readonly long _entry;
    private readonly int _grouped;
    private readonly uint _dungeon;
    private readonly uint _map;
    private long _received;

    internal RoomLoadTiming(GameSession session, long entry = 0, int grouped = 0)
    {
        _entry = entry;
        _grouped = grouped;
        _dungeon = session.DungeonId;
        _map = session.MapId;
    }

    internal void Received()
    {
        if (_received == 0) _received = Stopwatch.GetTimestamp();
    }

    internal void LogReady(GameSession session, FileLog log)
    {
        if (_received == 0 || _map != session.MapId || _dungeon != session.DungeonId) return;
        var ready = Stopwatch.GetTimestamp();
        long assemble = _entry == 0 ? 0 : (long)Stopwatch.GetElapsedTime(_entry, _sent).TotalMilliseconds;
        long wait = (long)Stopwatch.GetElapsedTime(_sent, _received).TotalMilliseconds;
        long release = (long)Stopwatch.GetElapsedTime(_received, ready).TotalMilliseconds;
        log.Write($"DIAG room-load dungeon={_dungeon} map={_map} first={_entry != 0} profileBatch={_grouped} prepareMs={assemble} reportMs={wait} readyMs={release}");
    }
}

public sealed partial class GameServer
{
    // 只合并 TCP 写操作，帧头、消息序号和内容仍各自独立。
    private sealed class EntryProfile(GameSession session, int capacity=16384, int count=40) : MemoryStream(capacity)
    {
        internal readonly GameSession Session = session;
        internal readonly List<(ushort Op, int Size, string Tag, ushort Seq)> Events = new(count);
    }

    // 限定为单机无队伍的连续普通通知。沿用首房的逐帧编码、发送锁和逐条日志格式。
    // 不跨条件分支、应答、状态落账或切换阶段打包。
    private static bool CanGroupLocalNotices(Stream stream, GameSession s) =>
        s.IsLoopback && stream is NetworkStream && s.PartyId==0 && s.SpecialRunKind==0;

    private async Task SendLocalNoticesAsync(Stream stream, GameSession s,
        params (ushort Op, byte[] Body, string Tag)[] notices)
    {
        if (!CanGroupLocalNotices(stream,s))
        {
            foreach (var item in notices)
                await SendAsync(stream,s,0,item.Op,item.Body,item.Tag);
            return;
        }
        int capacity=0;
        foreach (var item in notices) capacity=checked(capacity+item.Body.Length+32);
        using var batch=new EntryProfile(s,capacity,notices.Length);
        await s.SendLock.WaitAsync();
        try
        {
            foreach (var item in notices)
                await SendAsync(batch,s,0,item.Op,item.Body,item.Tag);
            _log.LogDungeonProfile(batch.Events);
            await stream.WriteAsync(batch.GetBuffer().AsMemory(0,checked((int)batch.Length)));
        }
        finally { s.SendLock.Release(); }
    }

    private async Task SendTitlePagesAsync(Stream stream, GameSession s)
    {
        if (!CanGroupLocalNotices(stream,s))
        {
            for (int tab=0;tab<5;tab++)
                await SendAsync(stream,s,0,344,Packets.TitleShelf344(s.Selected,tab),$"select-344-{tab}");
            return;
        }
        // CharRow 是不可变记录。先构造本次五页，再一次取得发送锁，页码与条目各自保留。
        var pages=new Packets.TitlePages(s.Selected);
        var frames=new (ushort Op,byte[] Body,string Tag)[5];
        for (int tab=0;tab<frames.Length;tab++)
            frames[tab]=(344,pages.Page(tab),$"select-344-{tab}");
        await SendLocalNoticesAsync(stream,s,frames);
    }

    private async Task<int> SendEntryProfileAsync(Stream stream, GameSession s)
    {
        if (!s.IsLoopback || stream is not NetworkStream || s.PartyId != 0 ||
            s.SpecialRunKind != 0 || s.Altar != null || Ekern.OnRoute(s))
        {
            await SendDungeonProfileAsync(stream, s);
            return 0;
        }

        using var batch = new EntryProfile(s);
        await s.SendLock.WaitAsync();
        try
        {
            await SendDungeonProfileAsync(batch, s);
            await stream.WriteAsync(batch.GetBuffer().AsMemory(0, checked((int)batch.Length)));
        }
        finally
        {
            s.SendLock.Release();
        }
        _log.LogDungeonProfile(batch.Events);
        return batch.Events.Count;
    }
}
