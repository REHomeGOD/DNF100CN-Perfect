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
    // 在暫存資料夾建立獨立存檔，走實際的打孔、鑲嵌、搬移與分解流程，不碰正式 state。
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

            // 取本職業能分解的款式：高級（自帶孔）與稀有（需打孔）各一件，另取稀有上衣確認白金孔。
            var items=AvatarSocketsCN.Data.Value.Items;
            long Pick(int grade,int part,bool rare,int holes)=>items.Where(i=>i.Value.Rare==rare &&
                i.Value.Sockets.Length==holes && GiftCatalog.AvatarSlot(i.Key)==part &&
                AvatarCraftCatalog.Find(0,i.Key)?.Grade==grade).Select(i=>i.Key).OrderBy(i=>i).First();
            long high=Pick(2,0,false,2),rareHat=Pick(3,0,true,2),coat=Pick(3,3,true,3);
            const long day=86400;
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            const int red=2500018,blue=2510020,plat=2540006;
            string state=WithAvatarInventory(row.StateJson,[(0,high,3,now-10,1,0),(1,rareHat,3,now-20,1,0),
                (2,coat,3,now-30,1,0),(3,high,2,now-day,1,0),(4,high,3,now-40,1,0)]);
            state=WithInventory(state,[(70,7421,5),(289,red,5),(290,blue,3),(291,plat,1)]);
            row=store.CommitCharacterState(row,state)!;
            checks.Add(("setup",row!=null && GetAvatarInventory(row).Count==5));

            long Count(CharRow r,int slot)=>GetInventory(r).FirstOrDefault(i=>i.Slot==slot).Count;
            var seen=VisibleSockets(row!);
            checks.Add(("factory",seen.ContainsKey(0) && !seen.ContainsKey(1) && !seen.ContainsKey(2) && !seen.ContainsKey(3)));

            // 打孔
            string error;
            checks.Add(("drill-refuse",store.DrillAvatar(row!,0,(uint)high,70,out error)==null &&
                store.DrillAvatar(row!,3,(uint)high,70,out error)==null &&
                store.DrillAvatar(row!,1,(uint)coat,70,out error)==null &&
                store.DrillAvatar(row!,1,(uint)rareHat,289,out error)==null));
            var drilled=store.DrillAvatar(row!,1,(uint)rareHat,70,out error);
            checks.Add(("drill",drilled!=null && Count(drilled.Row,70)==4 && VisibleSockets(drilled.Row).ContainsKey(1)));
            if (drilled==null) return "avatar-selftest FAIL drill "+error;
            checks.Add(("drill-once",store.DrillAvatar(drilled.Row,1,(uint)rareHat,70,out error)==null));
            row=store.DrillAvatar(drilled.Row,2,(uint)coat,70,out error)!.Row;
            checks.Add(("coat",VisibleSockets(row)[2].Types.SequenceEqual(new ushort[]{16,4,4})));

            // 鑲嵌
            (ushort,uint,byte)[] E(params (int Slot,int Item,int Socket)[] rows)=>
                rows.Select(r=>((ushort)r.Slot,(uint)r.Item,(byte)r.Socket)).ToArray();
            checks.Add(("inlay-refuse",store.InlayAvatar(row,1,0,(uint)high,E((290,blue,0)),out error)==null &&
                store.InlayAvatar(row,1,0,(uint)high,E((289,red,2)),out error)==null &&
                store.InlayAvatar(row,1,0,(uint)high,E((289,red,0),(289,red,0)),out error)==null &&
                store.InlayAvatar(row,1,0,(uint)high,E((290,red,0)),out error)==null &&
                store.InlayAvatar(row,1,3,(uint)high,E((289,red,0)),out error)==null &&
                store.InlayAvatar(row,3,0,(uint)high,E((289,red,0)),out error)==null &&
                store.InlayAvatar(row,1,2,(uint)coat,E((289,red,0)),out error)==null));
            checks.Add(("inlay-unchanged",Count(row,289)==5 && Count(row,290)==3));
            var platinum=store.InlayAvatar(row,1,2,(uint)coat,E((291,plat,0)),out error);
            checks.Add(("platinum",platinum!=null && Count(platinum.Row,291)==0));
            row=platinum?.Row ?? row;
            var both=store.InlayAvatar(row,1,1,(uint)rareHat,E((289,red,0),(289,red,1)),out error);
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
            var wornEdit=store.InlayAvatar(row,3,0,(uint)rareHat,E((289,red,1)),out error);
            checks.Add(("same-emblem",wornEdit==null && Count(row,289)==3));
            var wornNew=store.InlayAvatar(row,3,0,(uint)rareHat,E((289,red,0)),out error);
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
            var wornInlay=store.InlayAvatar(row,3,0,(uint)high,E((289,red,1)),out error);
            row=wornInlay?.Row ?? row;
            checks.Add(("inlay-worn",wornInlay is {Worn:true} && Count(row,289)==2 && VisibleSockets(row)[WornTint].Emblems[1]==red));

            // 多件合成不能吃掉已鑲的徽章；鎖定的裝扮不能鑲；分解會清掉該格記錄
            var one=store.InlayAvatar(row,1,4,(uint)high,E((289,red,0)),out error);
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

            // 重新載入存檔後仍在
            store.FlushPendingSave();
            var again=new CharStore(new AppConfig(),new FileLog(dir),dir).FindCharacter(row.Id);
            checks.Add(("reload",again!=null && VisibleSockets(again).TryGetValue(WornTint,out var kept) && kept.Emblems[1]==red));
        }
        catch (Exception ex) { checks.Add((ex.ToString(),false)); }
        finally { try { Directory.Delete(dir,true); } catch (IOException) { } }
        var failed=checks.Where(c=>!c.Ok).Select(c=>c.Name).ToArray();
        return failed.Length==0 ? $"avatar-selftest PASS checks={checks.Count}" : "avatar-selftest FAIL "+string.Join(",",failed);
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
