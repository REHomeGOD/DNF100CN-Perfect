#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 在暫存資料夾建立獨立存檔，走實際的鑲嵌、搬移、分解與裝扮預設流程，不碰正式 state。
    internal static string AvatarSocketSelfTest()
    {
        var checks=new List<(string Name,bool Ok)>();
        string dir=Path.Combine(Path.GetTempPath(),"avatar-selftest-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store=new CharStore(new AppConfig(),new FileLog(dir),dir);
            store.CreateAccount("selftest","selftest");
            var row=store.CreateCharacter("selftest","selftest",0,0)!;
            row=store.FindCharacter(row.Id)!;

            // 取本職業能分解的款式：高級、稀有各一件，另取稀有上衣確認白金孔。
            var items=AvatarSocketsCN.Data.Value.Items;
            long Pick(int grade,int part,int holes)=>items.Where(i=>i.Value.Sockets.Length==holes && GiftCatalog.AvatarSlot(i.Key)==part &&
                AvatarCraftCatalog.Find(0,i.Key)?.Grade==grade).Select(i=>i.Key).OrderBy(i=>i).First();
            long high=Pick(2,0,2),rareHat=Pick(3,0,2),coat=Pick(3,3,3);
            const long day=86400;
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            const int red=2500018,blue=2510020,plat=2540006;
            string state=WithAvatarInventory(row.StateJson,[(0,high,3,now-10,1,0),(1,rareHat,3,now-20,1,0),
                (2,coat,3,now-30,1,0),(3,high,2,now-day,1,0),(4,high,3,now-40,1,0)]);
            state=WithInventory(state,[(70,WardrobeWindowTicket,5),(289,red,5),(290,blue,3),(291,plat,1)]);
            row=store.CommitCharacterState(row,state)!;
            checks.Add(("setup",row!=null && GetAvatarInventory(row).Count==5));

            long Count(CharRow r,int slot)=>GetInventory(r).FirstOrDefault(i=>i.Slot==slot).Count;
            var seen=VisibleSockets(row!);
            checks.Add(("factory",seen.ContainsKey(0) && seen.ContainsKey(1) && seen.ContainsKey(2) && !seen.ContainsKey(3)));

            // 使用者回報的暗黑圣魂长发：稀有永久款自帶兩個紅色孔
            checks.Add(("rare-55425",SocketOf(new(),0,55425,3,1) is {} hair && hair.Types.SequenceEqual(new ushort[]{1,1}) &&
                SocketOf(new(),0,55425,2,1)==null));
            string error;
            checks.Add(("coat",VisibleSockets(row!)[2].Types.SequenceEqual(new ushort[]{16,4,4})));

            // 鑲嵌
            (ushort,uint,byte)[] E(params (int Slot,int Item,int Socket)[] rows)=>
                rows.Select(r=>((ushort)r.Slot,(uint)r.Item,(byte)r.Socket)).ToArray();
            checks.Add(("inlay-refuse",store.InlayAvatar(row!,1,0,(uint)high,E((290,blue,0)),out error)==null &&
                store.InlayAvatar(row!,1,0,(uint)high,E((289,red,2)),out error)==null &&
                store.InlayAvatar(row!,1,0,(uint)high,E((289,red,0),(289,red,0)),out error)==null &&
                store.InlayAvatar(row!,1,0,(uint)high,E((290,red,0)),out error)==null &&
                store.InlayAvatar(row!,1,3,(uint)high,E((289,red,0)),out error)==null &&
                store.InlayAvatar(row!,3,0,(uint)high,E((289,red,0)),out error)==null &&
                store.InlayAvatar(row!,1,2,(uint)coat,E((289,red,0)),out error)==null));
            checks.Add(("inlay-unchanged",Count(row,289)==5 && Count(row,290)==3));
            var platinum=store.InlayAvatar(row!,1,2,(uint)coat,E((291,plat,0)),out error);
            checks.Add(("platinum",platinum!=null && Count(platinum.Row,291)==0));
            row=platinum?.Row ?? row;
            var both=store.InlayAvatar(row!,1,1,(uint)rareHat,E((289,red,0),(289,red,1)),out error);
            checks.Add(("inlay",both!=null && Count(both.Row,289)==3));
            if (both==null) return "avatar-selftest FAIL inlay "+error;
            row=both.Row;

            // 封包：依客戶端讀法逐欄解析 N14 list1／list3 與 N2 mode1
            var packet=AvatarTintRows.Bag(Packets.UpdateAvatar14(1,rareHat,3,now-20,0,now),row);
            checks.Add(("wire-bag",SocketBlob(packet,156,out int end) is {} b1 && end==packet.Length && BlobIs(b1,1,red,1,red)));
            packet=AvatarTintRows.Bag(Packets.UpdateAvatar14(0,high,3,now-10,0,now),row);
            checks.Add(("wire-empty",SocketBlob(packet,156,out end) is {} b2 && end==packet.Length && BlobIs(b2,1,-1,1,-1)));
            packet=AvatarTintRows.Bag(Packets.UpdateAvatar14(3,high,2,now-day,0,now),row);
            checks.Add(("wire-limited",packet.Length==168));
            var dyed=AvatarTintRows.Bag(Packets.UpdateAvatar14(1,rareHat,3,now-20,0,now),
                new Dictionary<int,AvatarTint>{[1]=new(rareHat,3,now-20,7)},VisibleSockets(row));
            checks.Add(("wire-dye",dyed.Length==202 && BitConverter.ToUInt32(dyed,156)==30 &&
                BitConverter.ToUInt32(dyed,190)==4 && BitConverter.ToUInt16(dyed,194)==7 && BitConverter.ToUInt32(dyed,198)==0));

            // 裝扮欄內移動、穿上、穿戴中鑲嵌、交換、脫下：徽章都要跟著同一件
            var moved=store.MoveAvatar(row,1,1,(uint)rareHat,1,20,uint.MaxValue,1);
            row=moved?.Row ?? row;
            checks.Add(("move",moved!=null && VisibleSockets(row).TryGetValue(20,out var m) && m.Filled && !AvatarSocketRows(row).ContainsKey(1)));
            var wear=store.MoveAvatar(row,1,20,(uint)rareHat,3,0,uint.MaxValue,1);
            row=wear?.Row ?? row;
            checks.Add(("wear",wear!=null && VisibleSockets(row).TryGetValue(WornTint,out var w) && w.Filled && !AvatarSocketRows(row).ContainsKey(20)));
            var wornEdit=store.InlayAvatar(row!,3,0,(uint)rareHat,E((289,red,1)),out error);
            checks.Add(("same-emblem",wornEdit==null && Count(row,289)==3));
            var wornNew=store.InlayAvatar(row!,3,0,(uint)rareHat,E((289,red,0)),out error);
            checks.Add(("same-emblem2",wornNew==null));

            var gear=GetEquipment(row).Select(e=>(e.EquipSlot,e.ItemId)).ToList();
            var template=new byte[600];template[0]=1;
            var plain=Packets.Mode1WithEquipment(gear,template,GetWornAvatars(row));
            var actor=AvatarTintRows.Actor(plain,row);
            checks.Add(("wire-actor",plain.Length+30==actor.Length && actor[134]==0 &&
                BitConverter.ToUInt32(actor,135)==rareHat && BitConverter.ToUInt32(actor,164)==30 &&
                BlobIs(actor.AsSpan(168,30).ToArray(),1,red,1,red) &&
                actor.AsSpan(198).SequenceEqual(plain.AsSpan(168))));
            var list3=AvatarTintRows.Worn(Packets.WornUpdate14(0,0,rareHat,null,null,(3,now-20,0)),row,0);
            checks.Add(("wire-worn",list3[0]==3 && SocketBlob(list3,156,out end) is {} b3 && end==list3.Length && BlobIs(b3,1,red,1,red)));

            var swap=store.MoveAvatar(row,1,0,(uint)high,3,0,(uint)rareHat,1);
            row=swap?.Row ?? row;
            checks.Add(("swap",swap!=null && VisibleSockets(row).TryGetValue(0,out var back) && back.Item==rareHat && back.Filled &&
                VisibleSockets(row).TryGetValue(WornTint,out var on) && on.Item==high && !on.Filled));
            var wornInlay=store.InlayAvatar(row!,3,0,(uint)high,E((289,red,1)),out error);
            row=wornInlay?.Row ?? row;
            checks.Add(("inlay-worn",wornInlay is {Worn:true} && Count(row,289)==2 && VisibleSockets(row)[WornTint].Emblems[1]==red));

            // 多件合成不能吃掉已鑲的徽章；鎖定的裝扮不能鑲；分解會清掉該格記錄
            var one=store.InlayAvatar(row!,1,4,(uint)high,E((289,red,0)),out error);
            checks.Add(("inlay-default",one!=null));
            row=one?.Row ?? row;
            var root=JsonNode.Parse(row.StateJson)!.AsObject();
            root["avatar_locks"]=new JsonObject{["0"]=1};
            checks.Add(("locked",store.InlayAvatar(row with {StateJson=root.ToJsonString()},1,0,(uint)rareHat,E((289,red,0)),out error)==null));
            var gone=store.DisjointAvatar(row,0,(uint)rareHat,out error);
            checks.Add(("disjoint",gone!=null && !AvatarSocketRows(gone.Row).ContainsKey(0) &&
                AvatarSocketRows(gone.Row).ContainsKey(4) && GetAvatarInventory(gone.Row).All(a=>a.Slot!=0)));
            if (gone==null) checks.Add(("disjoint:"+error,false));
            else
            {
                row=gone.Row;
                var materials=WithInventory(WithAvatarInventory(row.StateJson,[..GetAvatarInventory(row),(6,high,3,now-50,1,0)]),
                    [..GetInventory(row),(71,21,2)]);
                row=store.CommitCharacterState(row,materials)!;
                bool blocked=store.CraftAvatar(row,71,21,[4,6],[high,high],0,0,-1,out error)==null && error.Contains("徽章");
                checks.Add(("craft-keeps-emblem",blocked));
            }

            // C201：本機封包結構
            var body=new List<byte>{1};
            Wire.PutU16(body,1);Wire.PutU32(body,(uint)rareHat);body.Add(1);
            Wire.PutU16(body,289);Wire.PutU32(body,red);body.Add(1);
            byte[] raw=body.ToArray();
            checks.Add(("read",AvatarSocketsCN.ReadInlay(raw,out byte l,out ushort sl,out uint it,out var rs) && l==1 && sl==1 &&
                it==rareHat && rs.Length==1 && rs[0]==((ushort)289,(uint)red,(byte)1)));
            checks.Add(("read-bad",!AvatarSocketsCN.ReadInlay(raw.AsSpan(0,raw.Length-1),out _,out _,out _,out _) &&
                !AvatarSocketsCN.ReadInlay(raw.Append((byte)9).ToArray(),out _,out _,out _,out _) &&
                !AvatarSocketsCN.ReadInlay([0x31,..raw.Skip(1)],out _,out _,out _,out _)));

            WindowChecks(store,ref row,rareHat,checks);

            // 重新載入存檔後仍在
            store.FlushPendingSave();
            var again=new CharStore(new AppConfig(),new FileLog(dir),dir).FindCharacter(row.Id);
            checks.Add(("reload",again!=null && ReadWindows(again)?.Order.Length==3 && AvatarSocketRows(again).Values.Any(k=>k.Item==high && k.Emblems[1]==red)));
        }
        catch (Exception ex) { checks.Add((ex.ToString(),false)); }
        finally { try { Directory.Delete(dir,true); } catch (IOException) { } }
        var failed=checks.Where(c=>!c.Ok).Select(c=>c.Name).ToArray();
        return failed.Length==0 ? $"avatar-selftest PASS checks={checks.Count}" : "avatar-selftest FAIL "+string.Join(",",failed);
    }

    private static void WindowChecks(CharStore store,ref CharRow row,long other,List<(string,bool)> checks)
    {
        // 沒有預設資料時，除了目前穿戴之外與原本固定封包相同
        checks.Add(("window-base",AvatarWindows1585(null).SequenceEqual(S100LogBytes.Select1585.ToArray())));
        checks.Add(("window-limit",AvatarWindowLimit(row,1)!=null));
        var more=store.ExpandAvatarWindow(row,70,out _);
        checks.Add(("window-expand",more!=null && ReadWindows(more)!.Order.Length==3 &&
            GetInventory(more).First(i=>i.Slot==70).Count==4));
        if (more==null) return;
        row=more;
        checks.Add(("window-cooldown",store.ExpandAvatarWindow(row,70,out _)==null && store.ExpandAvatarWindow(row,71,out _)==null));
        var named=store.RenameAvatarWindow(row,1,"测试");
        checks.Add(("window-name",named!=null && store.RenameAvatarWindow(row,1,"一二三四五六七八九")==null &&
            DecodeWindowName([1,4,0,0,0,0xB2,0xE2,0xCA,0xD4])=="测试" && DecodeWindowName([1,5,0,0,0,0xB2,0xE2,0xCA,0xD4])==null));
        row=named ?? row;
        checks.Add(("window-read",WindowsParse(AvatarWindows1585(row),out var list) && list.Count==3 && list[0].Count==1 &&
            list[1].Count==0 && list[0][0].Actor==0 && BitConverter.ToUInt16(list[0][0].Sockets,0)==1));

        // 套用空的第 2 套會整套脫下；再穿一件、套回第 1 套，原來那件和徽章要回來
        var first=GetWornAvatars(row).Single();
        string emblems=SocketText(VisibleSockets(row),WornTint,first.ItemId);
        var totals=WardrobeTotals(row).ToArray();
        checks.Add(("window-same",store.ApplyAvatarWindow(row,0,out _)==null && store.ApplyAvatarWindow(row,3,out _)==null));
        var empty=store.ApplyAvatarWindow(row,1,out string why);
        checks.Add(("window-empty:"+why,empty is {Switched:true} && empty.Actors.SequenceEqual(new[]{0}) &&
            GetWornAvatars(empty.Row).Count==0 && WardrobeTotals(empty.Row).SequenceEqual(totals)));
        if (empty==null) return;
        row=empty.Row;
        checks.Add(("window-stored",WindowsParse(AvatarWindows1585(row),out list) && list[0].Count==1 && list[1].Count==0 &&
            Convert.ToHexString(list[0][0].Sockets)==emblems));
        var pick=GetAvatarInventory(row).First(a=>a.Period==3 && GiftCatalog.AvatarSlot(a.ItemId)==3);
        row=store.MoveAvatar(row,1,(ushort)pick.Slot,(uint)pick.ItemId,3,3,uint.MaxValue,1)?.Row ?? row;
        var again=store.ApplyAvatarWindow(row,0,out why);
        checks.Add(("window-return:"+why,again is {Switched:true} && again.Actors.OrderBy(a=>a).SequenceEqual(new[]{0,3}) &&
            GetWornAvatars(again.Row).Single()==first && SocketText(VisibleSockets(again.Row),WornTint,first.ItemId)==emblems &&
            WardrobeTotals(again.Row).SequenceEqual(totals)));
        if (again==null) return;
        row=again.Row;

        // 預設裡的裝扮已不在：先更新預覽，不換裝也不遺失其他裝扮
        var sold=row with {StateJson=WithAvatarInventory(row.StateJson,GetAvatarInventory(row).Where(a=>a.ItemId!=pick.ItemId).ToList())};
        sold=store.CommitCharacterState(row,sold.StateJson)!;
        var trimmed=store.ApplyAvatarWindow(sold,1,out _);
        checks.Add(("window-missing",trimmed is {Switched:false} && GetWornAvatars(trimmed.Row).Single()==first &&
            ReadWindows(trimmed.Row)!.Order[1].Items.Length==0));
        row=trimmed?.Row ?? sold;
        var swapped=store.SwapAvatarWindows(row,0,2);
        checks.Add(("window-order",swapped!=null && AvatarWindows1585(swapped)[0]==0 && ReadWindows(swapped)!.Order[2].Id==0 &&
            WindowsParse([0,1,..ActiveWindow1587(swapped)],out list) && list[0].Count==1));
        row=swapped ?? row;
    }

    // 依客戶端 1412B0DE0 的讀取順序解析，必須剛好讀完。
    private static bool WindowsParse(byte[] body,out List<List<(byte Actor,byte[] Sockets)>> windows)
    {
        windows=new();
        int at=2;
        for (int i=0;i<body[1];i++)
        {
            at+=5+BitConverter.ToInt32(body,at+1);
            int n=body[at++];
            var items=new List<(byte,byte[])>();
            for (int k=0;k<n;k++,at+=47) items.Add((body[at],body[(at+17)..(at+47)]));
            windows.Add(items);
        }
        return at==body.Length;
    }

    // 客戶端讀法：U32 長度＋孔位、U32 長度＋染色、U32 尾欄，必須剛好讀完。
    private static byte[]? SocketBlob(byte[] packet,int at,out int end)
    {
        end=-1;
        int size=BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(at));
        if (size!=30) return null;
        var blob=packet.AsSpan(at+4,size).ToArray();
        at+=4+size;
        int color=BinaryPrimitives.ReadInt32LittleEndian(packet.AsSpan(at));
        if (color is not (0 or 4)) return null;
        end=at+4+color+4;
        return blob;
    }

    private static bool BlobIs(byte[] blob,int type0,int emblem0,int type1,int emblem1)=>
        BitConverter.ToUInt16(blob,0)==type0 && BitConverter.ToInt32(blob,2)==emblem0 &&
        BitConverter.ToUInt16(blob,6)==type1 && BitConverter.ToInt32(blob,8)==emblem1 &&
        blob.AsSpan(12).IndexOfAnyExcept((byte)0)<0;
}
