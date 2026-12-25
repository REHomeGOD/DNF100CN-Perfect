using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
namespace FreshRoot;
public sealed partial class GameServer
{
    private async Task RestoreTownPartyMembershipAsync(GameSession session)
    {
        if(session.PartyId==0)return;
        await RefreshPartyEndpointsAsync(session,includeHosts:false);
        var members=_parties.Members(session.PartyId);
        if(CurrentPlayer(session)){
            await SendToSessionAsync(session,0,9,NativePartyInfo(session,refresh:true),"appearance-party-restore9");
            session.LastUdpHostSlot=byte.MaxValue;
            await SendPartyHostAsync(session,members);
        }
    }
    private Task RefusePlayerMenuAsync(Stream stream, GameSession session, byte[] body)
    {
        // 0301FE89 一定读菜单号，0302004C 和 03020055 只有 4、13 另读一个 U32。
        byte kind=body.Length>=3 ? body[2] : (byte)0;
        byte[] result=kind is 4 or 13 ? [..Packets.Fail(18),kind,0,0,0,0] : [..Packets.Fail(18),kind];
        return SendAsync(stream,session,1,10,result,"player-menu-rejected10");
    }

    private async Task HandlePlayerMenuAsync(Stream stream, GameSession session, byte[] body)
    {
        // Native46A19B0: target U16, kind U8=15, ten reserved zero bytes.
        // NOTI7 handler3090480 reads target U16/kind U8/context U32/party U16.
        // kind15 then calls469F420 ->4696BA0 to open the pending player menu.
        Task Deny()=>RefusePlayerMenuAsync(stream,session,body);
        if (body.Length!=13 || !CurrentPlayer(session) || session.Phase!="Town") {await Deny();return;}
        if (body[2]==0) {await HandlePartyInviteAsync(session,body);return;}
        if (body[2]==10) {await HandleRaidInviteAsync(session,body);return;}
        if (body[2]!=15 || body.AsSpan(3).IndexOfAnyExcept((byte)0)>=0) {await Deny();return;}
        ushort targetId=BitConverter.ToUInt16(body,0);
        if (!_online.TryGetValue(targetId,out var target) || !CurrentPlayer(target)) {await Deny();return;}
        bool partyMember=SameActiveParty(session,target);
        // Guild-page / directory right-click: the target is usually in
        // another town or area (or the private Seria room), so the
        // nearby-scene SharesTown gate must not block the menu; same
        // channel online is enough (party invite and view-info apply
        // their own eligibility). Same-version reference menu15 also
        // only requires an online usable target.
        if (target.GamePort!=session.GamePort || target.PartyId>=ushort.MaxValue)
        {await Deny();return;}
        _log.Write($"DIAG player-menu15 viewer={session.Selected.Id} target={targetId} sameArea={SharesTown(session,target)} party={target.PartyId}");
        // N2 appearance refresh can rebuild actors and drop their party pointer.
        // Rebind native membership before opening the existing teammate menu.
        if(partyMember)await RestoreTownPartyMembershipAsync(session);
        var reply = new List<byte>();
        Wire.PutU16(reply, targetId);
        reply.Add(15);
        Wire.PutU32(reply, 0);
        Wire.PutU16(reply, target.PartyId == 0 ? ushort.MaxValue : (ushort)target.PartyId);
        await SendAsync(stream, session, 0, 7, reply.ToArray(), $"player-menu7 target={targetId}");
        await SendAsync(stream,session,1,10,Packets.Ack(),"player-menu10");
    }

    // C8 [actor U16, mode3] view-info (guild page / player menu
    // "查看个人信息"): reply N2 Mode3 for the target. Our case 8
    // previously treated every C8 as the character-list request, so
    // the info window never opened.
    private async Task HandleCharacterInfoAsync(Stream stream, GameSession session, byte[] body)
    {
        ushort targetId = BitConverter.ToUInt16(body, 0);
        byte mode = body[2];
        if (mode != 3 || !CurrentPlayer(session)) return;
        if (!_online.TryGetValue(targetId, out var target) || !CurrentPlayer(target) ||
            target.GamePort != session.GamePort || target.Selected == null)
        {
            await ActivityFeedbackAsync(stream, session, "对方已离开当前频道，无法查看信息。");
            _log.Write($"DIAG character-info-unavailable viewer={session.Selected?.Id} target={targetId}");
            return;
        }
        var mode1 = TownUserInfo549For(target);
        var pet = PetInventory.Read(target.Selected).SingleOrDefault(x => x.Slot == 1000);
        var mode3 = Mode3FromMode1(mode1, NativeAdventureLevelFor(target), pet?.Level ?? 0,
            target.Selected.Level > 1);
        if (mode3 == null)
        {
            _log.Write($"DIAG character-info-mode3-failed viewer={session.Selected.Id} target={targetId} mode1={mode1.Length}");
            return;
        }
        _log.Write($"DIAG character-info viewer={session.Selected.Id} target={targetId} mode3={mode3.Length}");
        await SendAsync(stream, session, 0, 2, mode3, $"character-info-mode3 target={targetId}");
    }

    // Native N2 Mode3 (inspect) derived from our proven Mode1 packet,
    // per same-version reference layout: hdr5 + 27B (adventure level
    // U32, 7B, tutorial flag, 15B) + id/exp/stats/mask/equipment rows
    // (identical to Mode1 from the actor id on), then the detail
    // suffix without Mode1's extra 3 bytes after the rune block,
    // skill style, both skill trees, and a 36B tail (pet level,
    // 17B, U32, 8B, U32, U8, U8). Returns null on a malformed Mode1.
    internal static byte[] Mode3FromMode1(byte[] p, int adventureLevel, byte petLevel, bool tutorialDone)
    {
        if (p == null || p.Length < 134 + 26 + 1 + 22 || p[0] != 1) return null;
        int offset = 134;
        for (int i = 0; i < p[133]; i++)
        {
            if (offset >= p.Length) return null;
            int actorSlot = p[offset];
            int rowLen;
            if (actorSlot <= 11) rowLen = 123;
            else if (actorSlot == 26 || actorSlot == 33) rowLen = 119;
            else
            {
                if (offset + 38 >= p.Length) return null;
                int extra = p[offset + 35] * 4;
                if (offset + 38 + extra >= p.Length) return null;
                int n = p[offset + 38 + extra];
                rowLen = 115 + extra + (n > 0 ? 3 * n + 2 : 0);
            }
            offset += rowLen;
        }
        int rowsEnd = offset;
        // Detail suffix: clone title U32, rune count U8, rune U32s,
        // 20B block (name-tag status inside), skill style U8.
        if (rowsEnd + 5 > p.Length) return null;
        int runes = p[rowsEnd + 4];
        int block = rowsEnd + 5 + runes * 4;
        if (block + 21 > p.Length) return null;
        int skillsAt = block + 21;
        int skillCount = p[skillsAt];
        int tailAt = skillsAt + 1 + skillCount * 3;
        if (tailAt + 22 > p.Length) return null;
        var b = new List<byte>();
        b.Add(3); Wire.PutU16(b, 1); b.Add(p[3]); b.Add(p[4]);
        Wire.PutU32(b, (uint)Math.Max(1, adventureLevel));
        b.AddRange(new byte[7]);
        b.Add(tutorialDone ? (byte)1 : p[24]);
        b.AddRange(new byte[15]);
        b.AddRange(p.AsSpan(26, rowsEnd - 26).ToArray());
        b.AddRange(p.AsSpan(rowsEnd, 5 + runes * 4).ToArray());
        // Mode3 detail block is 17B: drop Mode1's extra 3 leading bytes.
        b.AddRange(p.AsSpan(block + 3, 17).ToArray());
        b.Add(p[block + 20]); // skill style
        b.AddRange(p.AsSpan(skillsAt, 1 + skillCount * 3).ToArray());
        b.Add(p[tailAt]); // second skill tree count (0 in our Mode1)
        b.Add(petLevel);
        b.AddRange(new byte[17]); Wire.PutU32(b, 0);
        b.AddRange(new byte[8]); Wire.PutU32(b, 0);
        b.Add(0); b.Add(0);
        return b.ToArray();
    }

    public static string CharacterInfoSelfTest()
    {
        // Synthetic Mode1: header26 + id/exp/statsLen/stats92/mask,
        // one avatar row (123B) + one equipment row (115B), suffix
        // clone/runes(1)/20B/style, 2 skills, 22B tail.
        var p = new List<byte>();
        p.Add(1); Wire.PutU16(p, 1); p.Add(1); p.Add(10);
        p.AddRange(new byte[21]);
        Wire.PutU16(p, 42); p.AddRange(BitConverter.GetBytes(123456UL)); Wire.PutU32(p, 92);
        p.AddRange(new byte[92]); p.Add(0); p.Add(2);
        var avatar = new byte[123]; avatar[0] = 0; p.AddRange(avatar);
        var equip = new byte[115]; equip[0] = 12; p.AddRange(equip);
        Wire.PutU32(p, 777); p.Add(1); Wire.PutU32(p, 555);
        var block = new byte[20]; block[4] = 9; p.AddRange(block);
        p.Add(255);
        p.Add(2); Wire.PutU16(p, 100); p.Add(5); Wire.PutU16(p, 200); p.Add(3);
        p.AddRange(new byte[22]);
        var m3 = Mode3FromMode1(p.ToArray(), 7, 3, true);
        int rowsEnd = 134 + 123 + 115;
        bool ok = m3 != null && m3[0] == 3 && m3[3] == 1 && m3[4] == 10
            && BitConverter.ToUInt32(m3, 5) == 7 && m3[16] == 1
            && BitConverter.ToUInt16(m3, 32) == 42
            && BitConverter.ToUInt64(m3, 34) == 123456
            && BitConverter.ToUInt32(m3, 42) == 92
            && m3[32 + (rowsEnd - 26)] == 0x09 // clone title 777 low byte at suffix
            && m3.Length == 32 + (rowsEnd - 26) + 9 + 17 + 1 + 7 + 1 + 36;
        return $"character-info-selftest {(ok ? "PASS" : "FAIL")} len={m3?.Length}";
    }
}
