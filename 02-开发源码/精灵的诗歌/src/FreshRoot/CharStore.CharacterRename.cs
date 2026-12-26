#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 2682290.stk, stackable.chn.str:152064. Automatic use is part of the
    // purchase, not a second inventory grant. An old bag item is not a marker.
    internal const long CharacterRenameCard=2682290;
    private const string PendingNameKey="cash_rename_pending", NextNameKey="cash_rename_after";

    internal static bool PendingCharacterRename(CharRow row)
    {
        if (!row.StateJson.Contains(PendingNameKey,StringComparison.Ordinal)) return false;
        var root=ReadState(row.StateJson).RootElement;
        return root.TryGetProperty(PendingNameKey,out var value) && value.ValueKind==JsonValueKind.True;
    }

    private static bool NameChangeReady(CharRow row,long now)
    {
        var root=ReadState(row.StateJson).RootElement;
        return !root.TryGetProperty(NextNameKey,out var value) ||
            (value.ValueKind==JsonValueKind.Number && value.TryGetInt64(out var after) && now>=after);
    }

    internal static string? CharacterRenameLimit(CharRow row,int quantity,long now)
    {
        if (row.Level<30) return "角色达到30级后才能购买角色更名卡。";
        if (quantity!=1) return "本角色一次只能购买一张角色更名卡。";
        if (ReadState(row.StateJson).RootElement.TryGetProperty(PendingNameKey,out _))
            return "本角色已有一次更名资格，请返回角色选择界面更名。";
        if (!NameChangeReady(row,now)) return "更名后90天内不能再次更名或购买角色更名卡。";
        return null;
    }

    internal bool FormerCharacterNameHeld(string name,long now)
    {
        lock (_gate)
            return _file.FormerCharacterNames?.Any(p=>p.Value>now &&
                string.Equals(p.Key,name,StringComparison.OrdinalIgnoreCase))==true;
    }

    // New name, consumed eligibility, old-name reservation and any cached
    // block display names are published together. Guild, mail and favorites
    // are keyed by character ID. Do not rewrite historical letters.
    internal CharRow? RenameCharacter(CharRow selected,string oldName,string newName)
    {
        if (PostgresUp || selected.Name!=oldName || string.IsNullOrWhiteSpace(newName) ||
            !PendingCharacterRename(selected)) return null;
        lock (_gate)
        {
            int index=_file.Characters.FindIndex(c=>c.Id==selected.Id && c.AccountId==selected.AccountId);
            if (index<0) return null;
            var row=_file.Characters[index];
            long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (row.Name!=oldName || row.Level<30 || !PendingCharacterRename(row) ||
                !NameChangeReady(row,now) || FileCharacterNameTaken(newName)) return null;
            var state=JsonNode.Parse(row.StateJson)!.AsObject();
            if (!state.Remove(PendingNameKey)) return null;
            state[NextNameKey]=now+90L*86400;
            var changed=row with { Name=newName, StateJson=state.ToJsonString() };
            var next=_file.StageRoster();
            next.Characters[index]=changed;
            next.FormerCharacterNames=new();
            if (_file.FormerCharacterNames is {} held)
                foreach (var (name,expiry) in held)
                    if (expiry>now) next.FormerCharacterNames[name]=expiry;
            next.FormerCharacterNames[oldName]=now+180L*86400;

            bool Matches(BlockedAccount block)=>block.Account==row.AccountId && block.Name==oldName;
            foreach (var (owner,social) in _file.SocialAccounts)
                if (social.Blocks is {} blocks && blocks.Any(Matches))
                {
                    if (ReferenceEquals(next.SocialAccounts,_file.SocialAccounts))
                        next.SocialAccounts=new(_file.SocialAccounts);
                    next.SocialAccounts[owner]=social with {
                        Blocks=blocks.Select(b=>Matches(b) ? b with {Name=newName} : b).ToArray() };
                }
            try
            {
                // A live invitation checks both the guest ID and name. Keep that pair
                // in the same transaction as C135 without issuing another invitation.
                SaveFile(next);
                return changed;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }
    }
}

public sealed partial class GameServer
{
    private const string CharacterRenameHint="角色更名卡已生效，请返回角色选择界面选择本角色更名。";

    // 00BF83A8..00BF8408 writes U8 slot / old text / new text / U8.
    // The native caller can end in either 1 or 2. Neither grants permission.
    private async Task CharacterRenameAsync(Stream stream,GameSession s,byte[] body)
    {
        byte error=20;
        if (s.Authed && !string.IsNullOrEmpty(s.Account) && s.Phase=="CharacterList" &&
            s.Selected==null && body.Length>=12 && body[0]<s.Roster.Count && body[^1] is 1 or 2)
        {
            var listed=s.Roster[body[0]];
            int oldSize=BitConverter.ToInt32(body,1);
            if (listed.AccountId==s.Account && oldSize is >=1 and <=CharacterNameBytes &&
                body.Length>=10+oldSize &&
                TryDecodeClientName(body,5,oldSize,CharacterNameBytes,out var oldName) && oldName==listed.Name)
            {
                int newSize=BitConverter.ToInt32(body,5+oldSize);
                if (newSize!=body.Length-10-oldSize ||
                    !TryDecodeClientName(body,9+oldSize,newSize,CharacterNameBytes,out var name))
                    error=1;
                else if (_store.RenameCharacter(listed,oldName,name) is {} updated)
                {
                    s.Roster[body[0]]=updated;
                    // 02FEA628..02FEA640: the client already has the new
                    // name, replaces it locally and clears both flags.
                    await SendAsync(stream,s,1,135,Packets.Ack(),"character-renamed135");
                    return;
                }
            }
        }
        await SendAsync(stream,s,1,135,Packets.Fail(error),"character-rename-rejected135");
    }
}
