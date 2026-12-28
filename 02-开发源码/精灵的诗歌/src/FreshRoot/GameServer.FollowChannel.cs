#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // C798：U8 區、dstr 角色名。回包 0x14467C930 讀 U8 區、dstr 名字、U8 頻道組、U8 頻道，
    // 由客戶端自行切換；失敗時記下錯誤碼並結束等待。
    private static bool ReadFollowTarget(byte[] body,out byte region,out string name)
    {
        region=0; name="";
        if (body.Length<6) return false;
        region=body[0];
        int at=1;
        return NativeSocialText.Read(body,ref at,30,out name) && at==body.Length && name.Length>0;
    }

    private static byte[]? FollowFound(byte region,string name,byte group,byte channel)
    {
        using var ms=new MemoryStream();
        using var w=new BinaryWriter(ms);
        w.Write((byte)1); w.Write(region);
        if (!NativeSocialText.Write(w,name,30)) return null;
        w.Write(group); w.Write(channel);
        return ms.ToArray();
    }

    private async Task FollowChannelAsync(Stream stream,GameSession s,byte[] body)
    {
        byte[]? found=null;
        if (CurrentPlayer(s) && s.Selected is {} viewer && ReadFollowTarget(body,out byte region,out string name))
        {
            var target=_online.Values.Distinct().FirstOrDefault(v=>v!=s && v.Stream!=null && CurrentPlayer(v) &&
                v.Selected!=null && v.Phase is "Town" or "Dungeon" &&
                string.Equals(v.Selected?.Name,name,StringComparison.OrdinalIgnoreCase));
            if (target?.Selected is {} actor && !_store.BlocksSpeaker(actor,viewer) && !_store.BlocksSpeaker(viewer,actor))
            {
                var (group,channel)=ChannelGroupId(target);
                found=FollowFound(region,actor.Name,group,channel);
            }
        }
        await SendAsync(stream,s,1,798,found ?? Packets.Fail(1),found==null ? "follow-channel-none798" : "follow-channel798");
    }
}
