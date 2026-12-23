#nullable enable
using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace FreshRoot;

// P5 兼容适配层：B（S9A4）原有的 Guild.Solo 聊天指令与 19 个老公会 opcode。
// 数据模型和主处理逻辑已切换为 poemtry-of-elves 的权威实现（Guilds.cs / CharStore.GuildClient.cs / GameServer.Guild.cs）。
public sealed partial class GameServer
{
    private sealed record GuildIntent(int Character, string Name, string Action, long Deadline);
    private readonly ConditionalWeakTable<GameSession, GuildIntent> _guildIntents = new();

    private void PrepareGuild(GameSession s, string text, string action)
    {
        _guildIntents.Remove(s);
        _guildIntents.Add(s, new(s.Selected!.Id, text, action, Environment.TickCount64 + 60000));
    }

    private string? PendingGuild(GameSession s, string action, bool finish = true)
    {
        _guildIntents.TryGetValue(s, out var value);
        if (finish) _guildIntents.Remove(s);
        return value != null && value.Character == s.Selected?.Id && value.Action == action && value.Deadline >= Environment.TickCount64
            ? value.Name : null;
    }

    private static bool GuildHall(GameSession s) => s.Phase == "Town" && s.Town == 8 && s.Area == 0;

    private async Task GuildLoginAsync(Stream stream, GameSession s)
    {
        _guildIntents.Remove(s);
        if (!CurrentPlayer(s) || s.Selected is not { } row) return;
        _store.EnsureCharacterDefaultGuild(row.Id);
        PublishSelectedGuildMembership(s, "town-guild");
        if (_store.GuildMembership(row.Id) == null)
        {
            if (GuildCN.Solo && row.Level >= GuildCN.Minimum)
                await ActivityTextAsync(stream, s, "公会 · 城镇普通聊天输入“创建公会 会名”，确认后扣 30 万金币。输入“公会帮助”查看说明。");
            return;
        }
        await RestoreGuildInTownAsync(stream, s);
    }

    private Task GuildVisitAsync(Stream stream, GameSession s) => Task.CompletedTask;

    private Task GuildClearAsync(Stream stream, GameSession s, int level, uint experience) => Task.CompletedTask;

    private async Task GuildUseAsync(Stream stream, GameSession s, ushort op, byte[] body, ushort slot, int code)
    {
        await SendAsync(stream, s, 1, op, op == 44 ? Packets.Fail(20) : Packets.CeraPackageFailed510(4), "guild-legacy-item");
        await ActivityFeedbackAsync(stream, s, "公会药剂/礼盒已随公会模型切换停用，原有公会硬币与贡献计划已并入公会大厅内容。");
    }

    private async Task<bool> TryGuildAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (op is 4 or 6 or 13 or 30 or 158 or 735) _guildIntents.Remove(s);
        if (op == 17)
        {
            if (await TryGuildLegacyChatAsync(stream, s, body)) return true;
            if (s.Selected == null || s.Account == null || body.Length < 11) return false;
            byte kind = body[0];
            if (kind == 6)
            {
                await HandleGuildChatAsync(stream, s, body);
                return true;
            }
            if (kind == 3)
            {
                uint len = BitConverter.ToUInt32(body, 7);
                if (len >= 4096 || 11 + len > body.Length) return false;
                string text;
                try { text = GuildChatEncoding.GetString(body, 11, (int)len); }
                catch { return false; }
                if (!text.StartsWith("/公会捐献", StringComparison.Ordinal) && !text.StartsWith("/公会扩容", StringComparison.Ordinal))
                    return false;
                await HandleGuildChatAsync(stream, s, body);
                return true;
            }
            return false;
        }
        // B 原有公会商店入口（守护精灵 400001061 / 商店 241）：新模型改由公会大厅内容购买(op753)承载。
        if (op == 21 && body.Length >= 12 && (BitConverter.ToInt32(body, 8) == GuildCN.Shop ||
            body.Length >= 16 && BitConverter.ToInt32(body, 12) == GuildCN.Merchant))
        {
            await SendAsync(stream, s, 1, 21, new byte[] { 0, 4, 0 }, "guild-legacy-shop21");
            await ActivityFeedbackAsync(stream, s, "公会商店已并入公会大厅守护石内容购买。");
            return true;
        }
        if (op == 160 && body.Length >= 2 && s.Selected is { } owner)
        {
            ushort slot = BitConverter.ToUInt16(body, 0);
            long code = CharStore.GetInventory(owner).FirstOrDefault(x => x.Slot == slot).ItemId;
            if (GuildCN.Box(code))
            {
                await GuildUseAsync(stream, s, op, body, slot, (int)code);
                return true;
            }
            return false;
        }
        // B 老协议独有的 4 个视图 opcode，按 A 模型数据回包。
        if (op is 74 or 139 or 141 or 1448)
        {
            await HandleLegacyGuildViewAsync(stream, s, op, body);
            return true;
        }
        if (op is 67 or 68 or 73 or 126 or 140 or 151 or 152 or 153 or 154 or 155 or 156 or 158 or 224
            or 247 or 248 or 249 or 261 or 265 or 303 or 339 or 346 or 348 or 349 or 350 or 351 or 352
            or 365 or 731 or 732 or 733 or 734 or 735 or 736 or 737 or 753 or 1445 or 1446 or 1447 or 1761 or 1762)
        {
            _guildIntents.Remove(s);
            await HandleClientGuildAsync(stream, s, op, body);
            return true;
        }
        return false;
    }

    private async Task HandleLegacyGuildViewAsync(Stream stream, GameSession s, ushort op, byte[] body)
    {
        if (!CurrentPlayer(s) || s.Phase != "Town" || s.Selected is not { } row)
        {
            await SendAsync(stream, s, 1, op, Packets.Fail(106), "guild-legacy-view-not-town");
            return;
        }
        var g = _store.GuildMembership(row.Id);
        if (g == null)
        {
            await SendAsync(stream, s, 1, op, GuildClientPackets.Rejected(0), "guild-legacy-view-noguild");
            return;
        }
        switch (op)
        {
            case 74:
                if (body.Length != 0 && (body.Length != 4 || BitConverter.ToInt32(body, 0) != g.Id))
                {
                    await SendAsync(stream, s, 1, op, GuildClientPackets.Rejected(0), "guild-legacy-view74-bad");
                    return;
                }
                await SendGuildInfoAsync(stream, s, g, g.GradeOf(row.Id), "guild-legacy-view74");
                return;
            case 139:
            case 141:
                if (body.Length > 8)
                {
                    await SendAsync(stream, s, 1, op, Packets.Fail(106), "guild-legacy-members-bad");
                    return;
                }
                await SendAsync(stream, s, 1, op, GuildClientPackets.Members(g,
                    id => _store.FindCharacter(id),
                    id => OnlineGuildSessions(g).FirstOrDefault(x => x.Selected?.Id == id) != null ? ChannelOp1For(s)[7] : (byte)255,
                    op == 141, row.Id, ChannelOp1For(s)[7], op), "guild-legacy-members" + op);
                return;
            case 1448:
                foreach (var page in GuildClientPackets.MemberGradePages(g, id => _store.FindCharacter(id), row.Id, ChannelOp1For(s)[7], op))
                    await SendAsync(stream, s, 1, page.Opcode, page.Body, "guild-legacy-grades" + page.Opcode);
                return;
        }
    }

    private async Task<bool> TryGuildLegacyChatAsync(Stream stream, GameSession s, byte[] body)
    {
        if (body.Length < 11 || body[0] is not (2 or 3) || s.Phase != "Town" || !CurrentPlayer(s) || s.Selected is not { } row)
            return false;
        int at = 7;
        if (!NativeSocialText.Read(body, ref at, 154, out string line) || at != body.Length) return false;
        var parts = line.Trim().Split(' ', 2, StringSplitOptions.TrimEntries);
        string cmd = parts[0];
        string arg = parts.Length == 2 ? parts[1] : "";
        Task Tell(string message) => ActivityTextAsync(stream, s, message);
        switch (cmd)
        {
            case "公会帮助":
                await Tell(GuildCN.Solo ? "满 10 级，准备 30 万金币，输入“创建公会 会名”，再输入“确认建会 会名”。" : "满 100 级、名望 7743，准备 30 万金币找博肯创建。");
                await Tell("公会加入 会名｜公会信息｜公会成员｜公会公告 内容｜公会留言 内容｜公会发言 内容");
                await Tell("公会转让 角色名｜公会移除 角色名｜退出公会｜解散公会 会名｜取消建会");
                await Tell("公会捐款 金额｜公会晋阶｜公会商店");
                return true;
            case "取消建会":
                _guildIntents.Remove(s); await Tell("已取消。"); return true;
            case "创建公会":
            {
                _guildIntents.Remove(s);
                if (!CharStore.IsValidGuildName(arg)) { await Tell("名称请用 2 至 8 个汉字或 2 至 16 个字母、数字。"); return true; }
                if (_store.GuildMembership(row.Id) != null) { await Tell("本角色已加入公会。"); return true; }
                if (_store.FindGuildByName(arg) != null) { await Tell("公会名称已使用。"); return true; }
                if (CharStore.GetGold(row) < GuildCN.Cost) { await Tell("建会需要 30 万金币，余额不足。"); return true; }
                PrepareGuild(s, arg, "创建");
                await Tell($"创建“{arg}”需 30 万金币。60 秒内输入“确认建会 {arg}”或“取消建会”。");
                return true;
            }
            case "确认建会":
            {
                if (PendingGuild(s, "创建") != arg) { await Tell("请重新输入“创建公会 会名”，核对名称和费用。"); return true; }
                try
                {
                    var created = _store.CreateGuildClient(row, arg, "");
                    ApplyGuildTicket(s, created.Row);
                    var g = created.Guild;
                    await SendAsync(stream, s, 0, 71, GuildClientPackets.Created71(g), "guild-chat-create71");
                    await SendGuildInfoAsync(stream, s, g, 1, "guild-chat-create", hall: false);
                    await SendGuildActor2Async(s, "guild-chat-create-actor2");
                    await SendGuildBagAsync(stream, s, "guild-chat-create-bag");
                    await SendAsync(stream, s, 0, 1819, GuildClientPackets.Hall(g), "guild-chat-create1819");
                    await Tell($"已创建 {g.Name}，扣除 30 万金币。");
                }
                catch (GuildOpException ex) { await Tell(ex.Message); }
                return true;
            }
            case "公会成员":
            {
                var g = _store.GuildMembership(row.Id);
                if (g == null) { await Tell("请先加入公会。"); return true; }
                foreach (var kv in g.Members)
                {
                    var ch = _store.FindCharacter(kv.Key);
                    await Tell($"{(kv.Key == g.Master ? "会长" : "会员")} {kv.Value.Name}，{ch?.Level ?? 1} 级，贡献 {kv.Value.Contribution}。{kv.Value.Memo}");
                }
                return true;
            }
            case "解散公会":
            case "退出公会":
            {
                _guildIntents.Remove(s);
                bool destroy = cmd == "解散公会";
                var g = _store.GuildMembership(row.Id);
                if (g == null) { await Tell("请先加入公会。"); return true; }
                if (destroy && arg != g.Name) { await Tell("请核对所在公会的名称。"); return true; }
                if (destroy != (g.Master == row.Id)) { await Tell("会长需先转让或解散公会。普通会员请使用“退出公会”。"); return true; }
                PrepareGuild(s, g.Name, cmd);
                await Tell($"60 秒内输入“{(destroy ? "确认解散" : "确认退会")} {g.Name}”继续。");
                return true;
            }
            case "确认解散":
            case "确认退会":
            {
                bool destroy = cmd == "确认解散";
                var pending = PendingGuild(s, destroy ? "解散公会" : "退出公会");
                var g = _store.GuildMembership(row.Id);
                if (pending != arg || g?.Name != arg) { await Tell("确认已失效，请重新核对公会名。"); return true; }
                try
                {
                    if (destroy)
                    {
                        var r = _store.DissolveGuild(row);
                        ApplyGuildTicket(s, r.Row);
                        foreach (var online in OnlineGuildSessions(r.Guild).ToArray())
                        {
                            if (online == s) continue;
                            await SendToSessionAsync(online, 0, 151, Array.Empty<byte>(), "guild-chat-dissolve151");
                            await SendGuildActor2Async(online, "guild-chat-dissolve-actor2");
                        }
                        await SendAsync(stream, s, 0, 151, Array.Empty<byte>(), "guild-chat-dissolve-self151");
                        await SendGuildActor2Async(s, "guild-chat-dissolve-self-actor2");
                        await Tell("公会已解散。");
                    }
                    else
                    {
                        var r = _store.LeaveOrKickGuild(row, false, row.Id, row.Name);
                        ApplyGuildTicket(s, r.Row);
                        await SendAsync(stream, s, 1, 153, GuildClientPackets.Seceded(r.Kind, r.Guild.Name, r.TargetName), "guild-chat-leave153");
                        await SendAsync(stream, s, 0, 151, Array.Empty<byte>(), "guild-chat-leave151");
                        await SendGuildActor2Async(s, "guild-chat-leave-actor2");
                        foreach (var online in OnlineGuildSessions(r.Guild).ToArray())
                        {
                            await SendToSessionAsync(online, 0, 59, GuildClientPackets.MemberLeft(r.Guild, r.TargetId, r.TargetName, r.Kind), "guild-chat-leave59");
                            await SendGuildInfoToSessionAsync(online, r.Guild, r.Guild.GradeOf(online.Selected!.Id), "guild-chat-leave-info");
                        }
                        await Tell("已退出公会。");
                    }
                }
                catch (GuildOpException ex) { await Tell(ex.Message); }
                return true;
            }
            case "公会商店":
                await Tell("前往公会大厅，点击守护石或守护精灵使用公会内容购买。"); return true;
        }
        switch (cmd)
        {
            case "公会加入":
            {
                try
                {
                    var res = _store.ApplyGuild(row, arg, "");
                    ApplyGuildTicket(s, res.Row);
                    var g = res.Guild;
                    if (res.Joined)
                    {
                        await SendAsync(stream, s, 0, 58, GuildClientPackets.MemberJoined(g, row.Id, row.Name), "guild-chat-join58");
                        await SendGuildActor2Async(s, "guild-chat-join-actor2");
                        await SendGuildInfoAsync(stream, s, g, 4, "guild-chat-join");
                        foreach (var online in OnlineGuildSessions(g).ToArray())
                        {
                            if (online == s) continue;
                            await SendToSessionAsync(online, 0, 58, GuildClientPackets.MemberJoined(g, row.Id, row.Name), "guild-chat-join-peer58");
                            await SendGuildInfoToSessionAsync(online, g, g.GradeOf(online.Selected!.Id), "guild-chat-join-peer");
                        }
                        await Tell($"已加入 {g.Name}。");
                    }
                    else await Tell($"已向 {g.Name} 提交入会申请。");
                }
                catch (GuildOpException ex) { await Tell(ex.Message); }
                return true;
            }
            case "公会信息":
            {
                var g = _store.GuildMembership(row.Id);
                if (g == null) { await Tell("请先加入公会。"); return true; }
                await Tell($"{g.Name} · {g.Members.Count} 人，会长 {CharStore.MasterNameOf(g)}。经验 {g.Experience}，资金 {g.Funds}，晶体 {g.GuildCrystal}，公会点 {g.GuildPoints}。");
                if (g.Notice.Length != 0) await Tell("公会公告 · " + g.Notice);
                return true;
            }
            case "公会公告":
            {
                try
                {
                    var r = _store.SetGuildNotice(row, arg);
                    ApplyGuildTicket(s, r.Row);
                    var notice = GuildClientPackets.Notice(arg);
                    foreach (var online in OnlineGuildSessions(r.Guild))
                        await SendToSessionAsync(online, 0, 141, notice, "guild-chat-notice141");
                    await Tell("公会公告已更新。");
                }
                catch (GuildOpException ex) { await Tell(ex.Message); }
                return true;
            }
            case "公会留言":
            {
                try
                {
                    var r = _store.SetGuildMemo(row, arg);
                    ApplyGuildTicket(s, r.Row);
                    var memo = GuildClientPackets.Memo(r.Name, arg);
                    foreach (var online in OnlineGuildSessions(r.Guild))
                        await SendToSessionAsync(online, 0, 197, memo, "guild-chat-memo197");
                    await Tell("个人留言已更新。");
                }
                catch (GuildOpException ex) { await Tell(ex.Message); }
                return true;
            }
            case "公会发言":
            {
                var g = _store.GuildMembership(row.Id);
                if (g == null) { await Tell("请先加入公会。"); return true; }
                if (string.IsNullOrWhiteSpace(arg) || arg.Length >= 256 || arg.Any(char.IsControl)) { await Tell("请填写要说的话。"); return true; }
                var packet = GuildClientPackets.GuildChat65(row.Name, arg);
                foreach (var online in OnlineGuildSessions(g))
                    await SendToSessionAsync(online, 0, 65, packet, "guild-chat-speech65");
                return true;
            }
            case "公会转让":
            {
                try
                {
                    var r = _store.GuildMembership(row.Id);
                    if (r == null) { await Tell("请先加入公会。"); return true; }
                    var member = r.Members.FirstOrDefault(kv => kv.Value.Name == arg);
                    if (member.Key == 0) { await Tell("请选择本公会的另一名角色。"); return true; }
                    var res = _store.DelegateGuildMaster(row, member.Key, member.Value.Name);
                    ApplyGuildTicket(s, res.Row);
                    var g = res.Guild;
                    await SendAsync(stream, s, 1, 155, GuildClientPackets.Accepted(), "guild-chat-delegate155");
                    foreach (var online in OnlineGuildSessions(g).ToArray())
                    {
                        bool isNewMaster = online.Selected?.Id == member.Key;
                        bool isOldMaster = online.Selected?.Id == row.Id;
                        if (isNewMaster) await SendToSessionAsync(online, 0, 150, Array.Empty<byte>(), "guild-chat-delegate150");
                        await SendToSessionAsync(online, 0, 149, GuildClientPackets.Delegated(res.TargetName), "guild-chat-delegate149");
                        if (isNewMaster) await SendToSessionAsync(online, 0, 140, new byte[] { 1 }, "guild-chat-delegate140-new");
                        else if (isOldMaster) await SendToSessionAsync(online, 0, 140, new byte[] { 2 }, "guild-chat-delegate140-old");
                        if (isNewMaster || isOldMaster) await SendGuildActor2Async(online, "guild-chat-delegate-actor2");
                        await SendGuildInfoToSessionAsync(online, g, g.GradeOf(online.Selected!.Id), "guild-chat-delegate-info");
                    }
                    await Tell($"已转让给 {res.TargetName}。");
                }
                catch (GuildOpException ex) { await Tell(ex.Message); }
                return true;
            }
            case "公会移除":
            {
                try
                {
                    var r = _store.GuildMembership(row.Id);
                    if (r == null) { await Tell("请先加入公会。"); return true; }
                    var member = r.Members.FirstOrDefault(kv => kv.Value.Name == arg);
                    if (member.Key == 0) { await Tell("请选择本公会的另一名角色。"); return true; }
                    var res = _store.LeaveOrKickGuild(row, true, member.Key, member.Value.Name);
                    ApplyGuildTicket(s, res.Row);
                    await SendAsync(stream, s, 1, 153, GuildClientPackets.Seceded(res.Kind, res.Guild.Name, res.TargetName), "guild-chat-kick153");
                    var target = FindOnlineCharacter(res.TargetId);
                    if (target != null)
                    {
                        await SendToSessionAsync(target, 0, 151, Array.Empty<byte>(), "guild-chat-kick-target151");
                        await SendGuildActor2Async(target, "guild-chat-kick-target-actor2");
                    }
                    foreach (var online in OnlineGuildSessions(res.Guild))
                    {
                        await SendToSessionAsync(online, 0, 59, GuildClientPackets.MemberLeft(res.Guild, res.TargetId, res.TargetName, res.Kind), "guild-chat-kick59");
                        await SendGuildInfoToSessionAsync(online, res.Guild, res.Guild.GradeOf(online.Selected!.Id), "guild-chat-kick-info");
                    }
                    await Tell($"已移除 {res.TargetName}。");
                }
                catch (GuildOpException ex) { await Tell(ex.Message); }
                return true;
            }
            case "公会捐款":
            {
                if (!int.TryParse(arg, out int amount))
                {
                    await Tell("用法：公会捐款 金额。金额须为正整数，单次最多1000万金币，且为1000的整数倍。");
                    return true;
                }
                try
                {
                    var r = _store.DonateGuild(row, amount);
                    ApplyGuildTicket(s, r.Row);
                    await SendAsync(stream, s, 0, 70, GuildClientPackets.Info(r.Guild, r.Guild.GradeOf(row.Id), row.Id), "guild-chat-donate70");
                    await SendGuildBagAsync(stream, s, "guild-chat-donate-bag");
                    await Tell($"捐款 {amount} 金币，公会资金 {r.Guild.Funds}。");
                }
                catch (GuildOpException ex) { await Tell(ex.Message); }
                return true;
            }
            case "公会晋阶":
            {
                if (!GuildHall(s)) { await Tell("请先到公会大厅的公会守护石旁。"); return true; }
                try
                {
                    var r = _store.UpgradeGuildGuardian(row, 400001060);
                    ApplyGuildTicket(s, r.Row);
                    await SendAsync(stream, s, 0, 70, GuildClientPackets.Info(r.Guild, r.Guild.GradeOf(row.Id), row.Id), "guild-chat-guardian70");
                    await SendAsync(stream, s, 0, 1819, GuildClientPackets.Hall(r.Guild), "guild-chat-guardian1819");
                    await Tell("守护石开始升级。");
                }
                catch (GuildOpException ex) { await Tell(ex.Message); }
                return true;
            }
            case "公会协作":
                await Tell("协作目标已随公会系统切换为守护石成长，请使用公会大厅守护石。");
                return true;
            case "公会领奖":
                await Tell("公会奖励请查看公会大厅守护石与公会仓库。");
                return true;
            default:
                return false;
        }
    }
}
