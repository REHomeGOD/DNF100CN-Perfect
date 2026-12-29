#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 保留原版 180719 版 322 果汁机。旧编号 2347 只用于读取开关。
    // 保留每种水果原有的十进制槽位，三个选择的顺序不影响配方。
    private static int SummerDrink03(int recipe) => recipe switch
    {
        30=>490008891, 21=>490008892, 120=>490008893, // 草莓
        3=>490008894, 12=>490008895, 102=>490008896, // 金苹果
        300=>490008897, 210=>490008898, 201=>490008899, // 甜瓜
        111=>490008900, // 原版神奇鲜果汁的随机结果只在打开时抽取
        _=>0
    };

    // 客户端有两种果汁窗。NPC 打开的窗口发送 [322][配方][杯数] 共 12 字节，
    // 阳光彩虹窗在末尾多一个失败数，共 16 字节。
    private static (int Recipe,int Count,int Failed) SummerJuiceRequest03(byte[] body)=>body.Length switch
    {
        12=>(BitConverter.ToInt32(body,4),BitConverter.ToInt32(body,8),0),
        16=>(BitConverter.ToInt32(body,4),BitConverter.ToInt32(body,8),BitConverter.ToInt32(body,12)),
        _=>(0,0,-1)
    };

    internal static void SummerJuiceSelfTest03()
    {
        static byte[] Body(params int[] v)
        {
            var bytes=new byte[v.Length*4];
            Buffer.BlockCopy(v,0,bytes,0,bytes.Length);
            return bytes;
        }
        if (SummerJuiceRequest03(Body(322,111,5))!=(111,5,0) ||
            SummerJuiceRequest03(Body(322,30,2,0))!=(30,2,0) ||
            SummerJuiceRequest03(Body(322,30,2,1)).Failed!=1 ||
            SummerJuiceRequest03(Body(322,111)).Failed!=-1 ||
            SummerDrink03(111)!=490008900 || SummerDrink03(999)!=0)
            throw new Exception("summer juice request");
    }

    private async Task<bool> MakeSummerDrink03Async(Stream stream,GameSession s,byte[] body,bool nativeWindow=true)
    {
        var (recipe,count,failed)=SummerJuiceRequest03(body);
        int drink=SummerDrink03(recipe);
        int owner=s.Selected?.Id??0;
        if (owner>0 && GoodsReplay(s,owner,680,body))
        {
            await SendBladeSongReplyAsync(stream,s,680,false,eventId:322);
            return true;
        }
        bool ok=false;
        // 本期只有十种成品，没有后来阳光彩虹的失败代币。拒绝跨档载荷，保留原料。
        if (drink!=0 && count is >=1 and <=1000 && failed==0 && VisibleTogether(322))
        {
            var ingredients=new List<(long Id,int Count,int? Slot)>(3);
            void Use(long fruit,int portions)
            {
                if (portions!=0) ingredients.Add((fruit,checked(portions*count),null));
            }
            Use(490008889,recipe%10);
            Use(490008888,recipe/10%10);
            Use(490008890,recipe/100);
            ok=await FestivalOperationAsync(stream,s,322,(row,old,day)=>
            {
                var now=DateTimeOffset.UtcNow;
                if (day!=FestivalDay(now) || !OnlineWelfare03.MachineAvailable(Activities.Read(),now) ||
                    !VisibleTogether(322) || !GiftCatalog.Contains(490008900)) return null;
                // 从当前角色的可用物品中扣齐三份。扣料和一封成品邮件在同一笔保存中完成。
                var edit=_store.FestivalExchange(row,ingredients.ToArray());
                if (edit==null) return null;
                return new(old,edit,[new("卡妮娜","消暑果汁","果汁已经榨好啦，请收取。",drink,count)]);
            });
        }
        if (!ok)
        {
            if (nativeWindow) await SendBladeSongReplyAsync(stream,s,680,false,eventId:322);
            string reason=!VisibleTogether(322) ? "活动未开启" : s.Phase!="Town" ? "请先回城" :
                drink==0 || count is <1 or >1000 || failed!=0 ? "请重新选择每杯的三份水果" :
                "请检查消耗栏内未锁定的水果数量及邮箱空间";
            if(CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"消暑果汁机 · 未扣水果，"+reason+"。");
        }
        else
        {
            GoodsReplay(s,owner,680,body,true);
            // 原窗成功回执消费两对成品号与数量。没有失败项时第二个物品号是 -1。
            var response=new byte[45];
            response[0]=1;
            BitConverter.GetBytes(322).CopyTo(response,1);
            BitConverter.GetBytes(drink).CopyTo(response,5);
            BitConverter.GetBytes(count).CopyTo(response,9);
            BitConverter.GetBytes(-1).CopyTo(response,13);
            if (nativeWindow) await SendAsync(stream,s,1,680,response,"summer-juice680");
            await ActivityFeedbackAsync(stream,s,$"消暑果汁机 · 已用水果 ×{count*3}，成品 ×{count} 已寄到邮箱。");
        }
        return true;
    }
    // 雲端部署下啟動器按本地 activities.json 安裝果汁機 NPC/窗口，服務端開了
    // 2347 客戶端也可能沒有機器入口。城鎮聊天指令走同一套扣料/郵件邏輯，
    // 不發原生窗口回執，避免沒開窗的客戶端收到陌生 680 包。
    private async Task<bool> TrySummerJuiceChatAsync(Stream stream,GameSession s,byte[] body)
    {
        if (body.Length<12 || body[0] is not (2 or 3) || s.Phase!="Town" || !CurrentPlayer(s)) return false;
        int at=7;
        if (!NativeSocialText.Read(body,ref at,32,out string text) || at!=body.Length) return false;
        if (!text.StartsWith("榨果汁",StringComparison.Ordinal)) return false;
        int recipe=text[3..].Trim() switch
        {
            "" or "神奇" => 111,
            "草莓" => 30,
            "金苹果" or "苹果" => 3,
            "甜瓜" => 300,
            _ => 0
        };
        if (recipe==0)
        {
            await ActivityFeedbackAsync(stream,s,"消暑果汁机 · 输入「榨果汁 草莓/金苹果/甜瓜/神奇」，每杯消耗三份对应水果（神奇为各一份）。");
            return true;
        }
        var request=new byte[16];
        BitConverter.GetBytes(recipe).CopyTo(request,4);
        BitConverter.GetBytes(1).CopyTo(request,8);
        await MakeSummerDrink03Async(stream,s,request,nativeWindow:false);
        return true;
    }
}
