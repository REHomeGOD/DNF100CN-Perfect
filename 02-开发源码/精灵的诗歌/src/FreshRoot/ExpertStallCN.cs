#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // N525 (030860B0) resolves the scene owner, installs the profession
    // object and gives it a location before presentation. A590 alone only
    // presents an existing local object and closes the placement window.
    private static byte[] ExpertStallScene(ushort owner,byte type,byte machine,uint town,
        uint area,ushort x,ushort y,uint price,System.Text.Json.Nodes.JsonObject? job=null)
    {
        var scene=new List<byte>(26){type};
        Wire.PutU16(scene,owner);
        Wire.PutU32(scene,1);
        scene.Add(machine); // The level hint is one byte of length-prefixed text.
        Wire.PutU32(scene,town);
        Wire.PutU32(scene,area);
        Wire.PutU16(scene,x);
        Wire.PutU16(scene,y);
        Wire.PutU32(scene,price);
        scene.Add(0); // Ordinary local stall.
        // 030861BC..0308625B: 附魔摊须在普通标志位之后写入品级数量及每个品级。
        if (type==3) ExpertJobs.WriteCardGrades(scene,job??throw new ArgumentNullException(nameof(job)));
        return scene.ToArray();
    }

    private async Task CloseExpertStallAsync(Stream stream,GameSession s)
    {
        if (s.ExpertStall is not {} stall) return;
        s.ExpertStall=null;
        // N526 -> 02D4F227 reads only the owner and retires its scene object.
        if (s.Selected is {} selected && selected.Id==stall.Owner && s.Account==selected.AccountId)
            await SendAsync(stream,s,0,526,BitConverter.GetBytes((ushort)stall.Owner),"expert-stall-removed");
    }

    // The local shop is tied to the current role, room and session. Own
    // disassembly / enchantment still use C235 / C593 and their normal costs.
    private async Task HandleExpertStallAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if (op==592)
        {
            // Both close paths send an empty packet with no reply handler.
            if (body.Length==0) await CloseExpertStallAsync(stream,s);
            return;
        }
        byte error=op==591?(byte)18:(byte)20;
        if (s.Phase!="Town" || !CurrentPlayer(s) || s.Selected is not {} row ||
            row.AccountId!=s.Account || ExpertJobs.State(row) is not {} job)
        {
            await SendAsync(stream,s,1,op,Packets.Fail(error),"expert-stall-session");
            return;
        }
        byte profession=ExpertJobs.Current(row);
        int rank=job["level"]?.GetValue<int>()??0;
        int machine=job["machine_level"]?.GetValue<int>()??0;
        int remaining=job["durability"]?.GetValue<int>()??0;
        if (profession is not (1 or 3) || rank<1 || rank>ExpertJobs.DurabilityCaps.Length ||
            machine<1 || machine>rank || remaining<1 || remaining>ExpertJobs.DurabilityCaps[machine-1])
        {
            await CloseExpertStallAsync(stream,s);
            await SendAsync(stream,s,1,op,Packets.Fail(error),"expert-stall-unavailable");
            return;
        }
        byte type=profession==3?(byte)0:(byte)3;
        if (op==590)
        {
            // 02D51684 writes a length-prefixed, zero-terminated level hint
            // followed by price and three shorts. Never set a role's position
            // or machine level from this data. [limit store charge] = 10000.
            if (body.Length is 15 or 16 && body[0]==type &&
                BitConverter.ToUInt32(body,1)==body.Length-15 &&
                (body.Length==15 || body[5] is >=1 and <=11))
            {
                uint price=BitConverter.ToUInt32(body,body.Length-10);
                if (price<=10_000 && s.ExpertStall==null)
                {
                    // 02D5171A / 02D5172A are the clicked shop location.
                    // Do not move the player or use the final option as a coordinate.
                    ushort x=BitConverter.ToUInt16(body,body.Length-6);
                    ushort y=BitConverter.ToUInt16(body,body.Length-4);
                    var scene=ExpertStallScene((ushort)row.Id,type,(byte)machine,s.Town,s.Area,x,y,price,job);
                    s.ExpertStall=(row.Id,profession,s.Town,s.Area,price);
                    await SendAsync(stream,s,1,op,Packets.Ack(),"expert-stall-open");
                    await SendAsync(stream,s,0,525,scene,"expert-stall-scene");
                    return;
                }
            }
        }
        else if (op==591 && body.Length==2 && BitConverter.ToUInt16(body)==(ushort)row.Id &&
            s.ExpertStall is {} stall && stall.Owner==row.Id && stall.Profession==profession &&
            stall.Town==s.Town && stall.Area==s.Area)
        {
            var ack=new List<byte>{1,type};
            if (type==0)
            {
                ack.Add((byte)machine);
                Wire.PutU32(ack,stall.Price);
            }
            else Wire.PutU16(ack,(ushort)row.Id);
            Wire.PutU32(ack,(uint)remaining);
            await SendAsync(stream,s,1,op,ack.ToArray(),"expert-stall-visit-owner");
            return;
        }
        await SendAsync(stream,s,1,op,Packets.Fail(error),"expert-stall-rejected");
    }
}
