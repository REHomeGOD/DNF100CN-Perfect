#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // The local shop is tied to the current role, room and session. Own
    // disassembly / enchantment still use C235 / C593 and their normal costs.
    private async Task HandleExpertStallAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if (op==592)
        {
            // Both close paths send an empty packet with no reply handler.
            if (body.Length==0) s.ExpertStall=null;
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
            s.ExpertStall=null;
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
                    s.ExpertStall=(row.Id,profession,s.Town,s.Area,price);
                    // 03009A6A opens the owner's local object directly.
                    await SendAsync(stream,s,1,op,Packets.Ack(),"expert-stall-open");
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
