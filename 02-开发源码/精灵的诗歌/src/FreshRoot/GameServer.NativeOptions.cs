#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

// CN100 38.9.12.0. N173 belongs to the account. The two profile messages
// sent at character selection carry different data from the account table.
internal sealed record NativeCharacterOptions(byte[]? Values = null, byte[]? Bindings = null)
{
    // 技能自身是否關閉（C1904/N2079）。無記錄時保留客戶端原選擇，顯式 false 表示玩家重新開啟。
    // 鍵含職業與技能頁（SkillSealsCN.PageKey | 技能號）。舊存檔缺此欄位時為 null。
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<int,bool>? SkillSeals { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public System.Text.Json.JsonElement Companions { get; init; }

    // C439/032F17A0 -> N376/03035F90. The 256 shorts include unset values.
    internal const int Size = 512;
    // C198/032F1D99 sends a counted string. N440/032F0473 reads < 1400 bytes.
    internal static bool ValidBindings(ReadOnlySpan<byte> text) =>
        text.Length is > 0 and < 0x578 && !text.Contains((byte)0);

    // C198 writes one name, TAB, decimal key, LF per action. Key 134 is
    // the unbound sentinel. A profile with (almost) every action unbound
    // is the poisoned state the client emits after a mid-scene N440 reset
    // (observed 2026-12-23: normal 684-byte save, N440 echo, next save a
    // 751-byte all-134 profile). Never persist or restore such a block:
    // it wipes the client's native defaults. The one assigned line in the
    // observed poisoned block was I96=13, so require a real profile to
    // carry a meaningful number of assigned actions.
    internal static int AssignedBindings(ReadOnlySpan<byte> text)
    {
        int assigned = 0;
        while (!text.IsEmpty)
        {
            int end = text.IndexOf((byte)'\n');
            if (end < 0) break;
            var line = text[..end];
            int tab = line.IndexOf((byte)'\t');
            if (tab > 0 && tab < line.Length - 1 &&
                !line[(tab+1)..].SequenceEqual("134"u8))
                assigned++;
            text = text[(end+1)..];
        }
        return assigned;
    }

    internal static bool UsableBindings(ReadOnlySpan<byte> text) =>
        ValidBindings(text) && AssignedBindings(text) > 1;

    // A truncated final line is skipped by 032F06F3. Do not let a partial
    // save replace a working profile, or echo it as a reset.
    internal static bool CompleteBindingInput(ReadOnlySpan<byte> body)
    {
        if (body.Length < sizeof(int) ||
            BinaryPrimitives.ReadInt32LittleEndian(body) != body.Length - sizeof(int))
            return false;
        var text = body[sizeof(int)..];
        if (!ValidBindings(text)) return false;
        while (!text.IsEmpty)
        {
            int end = text.IndexOf((byte)'\n');
            if (end < 0) return false;
            var line = text[..end];
            int tab = line.IndexOf((byte)'\t');
            if (tab <= 0 || tab == line.Length - 1 || line[(tab+1)..].Contains((byte)'\t'))
                return false;
            text = text[(end+1)..];
        }
        return true;
    }

    // System-settings module (user-supplied pr/system-settings): word98 is
    // the aura-effect visibility switch. 0xFFFF is both "unset" and the
    // client's refresh-request/template marker; it must never overwrite a
    // real choice (0 = hidden) and is normalized to 1 (visible) on send.
    internal const int AuraVisibleOffset = 196; // word98

    internal static bool IsRefreshRequest(ReadOnlySpan<byte> block) =>
        block.Length >= AuraVisibleOffset + 2 &&
        BinaryPrimitives.ReadUInt16LittleEndian(block[AuraVisibleOffset..]) == ushort.MaxValue;

    internal static bool AuraVisible(ReadOnlySpan<byte> block) =>
        block.Length < AuraVisibleOffset + 2 ||
        BinaryPrimitives.ReadUInt16LittleEndian(block[AuraVisibleOffset..]) is 1 or ushort.MaxValue;

    internal static byte[] NormalizeValues(byte[] values)
    {
        if (!IsRefreshRequest(values)) return values;
        var patched = values.ToArray();
        patched[AuraVisibleOffset] = 1;
        patched[AuraVisibleOffset + 1] = 0;
        return patched;
    }

    internal byte[] CharacterMessage() => Values is {Length:Size}
        ? NativeGameOptions.Counted(NormalizeValues(Values)) : S100LogBytes.Select376.ToArray();

    internal byte[] BindingMessage(int job)
    {
        // 0237294E -> 032EB9C0: Creator uses map 1. All other jobs use
        // map 0. Even an empty profile must initialize the correct map.
        byte[] message = UsableBindings(Bindings)
            ? NativeGameOptions.Counted(Bindings!,1) : S100LogBytes.Select440.ToArray();
        message[0] = job == 10 ? (byte)1 : (byte)0;
        return message;
    }
}

internal sealed record NativeGameOptions
{
    internal const int MainSize = 197 * sizeof(short);
    private const int PhraseSize = 60, PageSize = 5 * PhraseSize;
    public byte[]? Main { get; init; }
    public byte[]? FirstPage { get; init; }
    public byte[]? SecondPage { get; init; }
    public uint Flags { get; init; }
    public Dictionary<int,NativeCharacterOptions>? Characters { get; init; }

    internal NativeCharacterOptions Character(int id) =>
        Characters?.GetValueOrDefault(id) ?? new NativeCharacterOptions();

    // Appearance flags (N343 body byte / roster tail offset 36):
    // 0x04 base + awakening-stage bit (1->0x02, 2->0x20, 3->0x40)
    // + 0x08 hide full avatar + 0x10 hide awakening avatar. Account block
    // word1 = reported stage, word55 = full avatar visible,
    // word74 = awakening avatar visible.
    internal static byte SceneFlags(byte growType, ReadOnlySpan<byte> accountBlock)
    {
        int stage = ((growType >> 4) & 7) switch
        {
            3 => 3,
            2 => 2,
            _ => (growType & 0xF) != 0 ? 1 : 0
        };
        bool full = true, awakening = true;
        if (accountBlock.Length >= 4)
        {
            int reported = BinaryPrimitives.ReadUInt16LittleEndian(accountBlock[2..]);
            if (reported < stage) stage = reported;
        }
        if (accountBlock.Length >= 150)
        {
            full = BinaryPrimitives.ReadUInt16LittleEndian(accountBlock[110..]) != 0;
            awakening = BinaryPrimitives.ReadUInt16LittleEndian(accountBlock[148..]) != 0;
        }
        int bits = stage switch { 3 => 0x40, 2 => 0x20, 1 => 0x02, _ => 0 };
        if (!full) bits |= 0x08;
        if (!awakening) bits |= 0x10;
        return (byte)(0x04 | bits);
    }

    internal (byte Flags, bool Aura) AppearanceFor(CharRow row) =>
        (SceneFlags(CharStore.GetGrowType(row),
            Main is {Length:MainSize} ? Main : Array.Empty<byte>()),
         NativeCharacterOptions.AuraVisible(Character(row.Id).Values ?? Array.Empty<byte>()));

    internal static byte[] Counted(byte[] data,int offset=0)
    {
        var msg = new byte[offset+sizeof(int)+data.Length];
        BinaryPrimitives.WriteInt32LittleEndian(msg.AsSpan(offset),data.Length);
        data.CopyTo(msg,offset+sizeof(int));
        return msg;
    }

    // The UI orders texture Low/High/Auto, effects Low/Medium/High/Auto.
    // Do not convert "high" to the same number for both. Other slots remain
    // in the native order, including the 0x7fff marker for unspecified values.
    private static bool ValidMain(ReadOnlySpan<byte> data)
    {
        if (data.Length != MainSize ||
            BinaryPrimitives.ReadUInt16LittleEndian(data[(41*2)..]) is not (<= 2 or 0x7fff) ||
            BinaryPrimitives.ReadUInt16LittleEndian(data[(3*2)..]) is not (<= 3 or 0x7fff))
            return false;
        // A table that is mostly the 0x7fff "unspecified" marker is the
        // poisoned echo of our own former all-0x7fff first-login message,
        // not a real profile (a real one carries only a handful). Saving
        // or restoring it pins every option -- including the skill
        // cooldown-reminder HUD layout words -- to "unspecified", and the
        // reminder icons never appear. Treat it as absent so the client
        // regenerates defaults and uploads a real table via C197.
        int unspecified = 0;
        for (int i = 0; i < data.Length; i += 2)
            if (BinaryPrimitives.ReadUInt16LittleEndian(data[i..]) == 0x7fff) unspecified++;
        return unspecified <= MainSize / 4;
    }

    // Each of the five quick phrases is a terminated local-encoding string.
    // Discard the previous contents of a slot beyond its current terminator.
    private static byte[]? PhrasePage(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != PageSize) return null;
        byte[] page = new byte[PageSize];
        for (int pos=0;pos<PageSize;pos+=PhraseSize)
        {
            var slot=bytes.Slice(pos,PhraseSize);
            int count=slot.IndexOf((byte)0);
            if (count<0) return null;
            slot[..count].CopyTo(page.AsSpan(pos));
        }
        return page;
    }

    // N173 (0305F310) reads three U32-counted blocks, then a U32 bit field.
    // A first login uses the client's own default path at 032EFCC8.
    internal byte[] AccountMessage()
    {
        // No saved profile: send an empty main block so the client takes
        // its own default path (032EFCC8) and uploads the result via
        // C197. Never send an all-0x7fff table: the client echoes it back
        // and every option, cooldown-reminder HUD included, stays pinned
        // to "unspecified" forever.
        bool hasMain = ValidMain(Main);
        byte[] message=new byte[(hasMain ? MainSize : 0)+2*PageSize+16];
        var dst=message.AsSpan();
        BinaryPrimitives.WriteInt32LittleEndian(dst,hasMain ? MainSize : 0);
        if (hasMain)
        {
            Main!.CopyTo(dst[4..]);
            // Partial 0x7fff "unspecified" words (left by the former
            // all-0x7fff first-login table) leave the matching client
            // option controls locked -- observed 2026-12-26: chat-window
            // channel checkboxes would not toggle and guild lines were
            // filed by the stale filter. Real profiles carry 0 in those
            // slots, so normalize on send; the client uploads the result
            // via C197 and it persists.
            for (int i=4;i+1<4+MainSize;i+=2)
                if (BinaryPrimitives.ReadUInt16LittleEndian(dst[i..])==0x7fff)
                    BinaryPrimitives.WriteUInt16LittleEndian(dst[i..],0);
        }
        int pos=4+(hasMain ? MainSize : 0);
        foreach(byte[]? bytes in new[]{FirstPage,SecondPage})
        {
            BinaryPrimitives.WriteInt32LittleEndian(dst[pos..],PageSize);
            if (PhrasePage(bytes) is {} page) page.CopyTo(dst[(pos+4)..]);
            pos+=4+PageSize;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(dst[pos..],Flags);
        return message;
    }

    // Return this instance on duplicate or invalid input. No partial mutation:
    // follow-up saves cannot publish changes rejected by a failed disk write.
    internal NativeGameOptions WithInput(ushort op,int? id,ReadOnlySpan<byte> body)
    {
        if (op==1932)
        {
            // 002C1C70, 002C1F10. Two native choices, each with a "set" bit.
            if (body.Length!=2 || body[0]>1 || body[1]>1) return this;
            uint bit=1u<<body[0];
            uint flags=(Flags & ~bit) | (bit<<16) | (body[1]==1 ? bit : 0u);
            return flags==Flags ? this : this with { Flags=flags };
        }
        int offset=op==368 ? 1 : 0;
        if (body.Length<offset+4 ||
            BinaryPrimitives.ReadInt32LittleEndian(body[offset..])!=body.Length-offset-4) return this;
        var block=body[(offset+4)..];
        if (op==197)
            return !ValidMain(block) || block.SequenceEqual(Main) ? this : this with { Main=block.ToArray() };
        if (op==368)
        {
            if (body[0]>1 || PhrasePage(block) is not {} page) return this;
            if (page.AsSpan().SequenceEqual(body[0]==0 ? FirstPage : SecondPage)) return this;
            return body[0]==0 ? this with { FirstPage=page } : this with { SecondPage=page };
        }
        if (!id.HasValue) return this;
        var old=Character(id.Value);
        NativeCharacterOptions changed;
        if (op==439 && block.Length==NativeCharacterOptions.Size && !block.SequenceEqual(old.Values))
            changed=old with { Values=block.ToArray() };
        else if (op==198 && NativeCharacterOptions.UsableBindings(block) && !block.SequenceEqual(old.Bindings))
            changed=old with { Bindings=block.ToArray() };
        else return this;
        return WithCharacter(id.Value,changed);
    }

    internal NativeGameOptions WithCharacter(int id, NativeCharacterOptions changed)
    {
        var next=Characters==null ? new Dictionary<int,NativeCharacterOptions>() : new(Characters);
        next[id]=changed;
        return this with { Characters=next };
    }
}

public sealed partial class CharStore
{
    internal NativeGameOptions ReadNativeOptions(string account)
    {
        lock(_gate) return _file.NativeOptions?.GetValueOrDefault(account) ?? new NativeGameOptions();
    }

    internal bool SaveNativeOptions(string account, int? character, ushort op,byte[] body) =>
        UpdateNativeOptions(account,character,old=>old.WithInput(op,character,body));

    internal bool UpdateNativeOptions(string account, int? character, Func<NativeGameOptions,NativeGameOptions> change)
    {
        if (PostgresUp || string.IsNullOrEmpty(account)) return false;
        lock(_gate)
        {
            if (character.HasValue
                ? !_file.Characters.Any(r=>r.Id==character.Value && r.AccountId==account)
                : !_file.Accounts.Any(a=>a.Id==account)) return false;
            var old=_file.NativeOptions?.GetValueOrDefault(account) ?? new NativeGameOptions();
            var updated=change(old);
            if (ReferenceEquals(old,updated)) return false;
            var next=_file.Stage();
            next.NativeOptions=_file.NativeOptions==null ? new(StringComparer.Ordinal)
                : new(_file.NativeOptions,StringComparer.Ordinal);
            next.NativeOptions[account]=updated;
            SaveFile(next);
            return true;
        }
    }

    private static void DropCharacterOptions(FileDb next,CharRow row)
    {
        if (next.NativeOptions?.GetValueOrDefault(row.AccountId) is not {Characters:{} slots} old ||
            !slots.ContainsKey(row.Id)) return;
        var kept=new Dictionary<int,NativeCharacterOptions>(slots);
        kept.Remove(row.Id);
        next.NativeOptions=new(next.NativeOptions,StringComparer.Ordinal)
        {
            [row.AccountId]=old with {Characters=kept.Count==0 ? null : kept}
        };
    }
}

public sealed partial class GameServer
{
    private async Task SendAccountOptionsAsync(Stream stream,GameSession s)
    {
        if (_store.PostgresUp || !s.Authed || string.IsNullOrEmpty(s.Account) ||
            s.NativeOptionsAccount==s.Account) return;
        var account=s.Account;
        await SendAsync(stream,s,0,173,_store.ReadNativeOptions(account).AccountMessage(),"account-options173");
        s.NativeOptionsAccount=account;
    }

    private async Task SendCharacterOptionsAsync(Stream stream,GameSession s)
    {
        // Reconnect may skip the roster. Keep account data separate from the
        // per-character table and hotkeys even when all GM activities are off.
        await SendAccountOptionsAsync(stream,s);
        if (!CurrentPlayer(s) || s.Selected is not {} row) return;
        var saved=_store.PostgresUp ? new NativeCharacterOptions()
            : _store.ReadNativeOptions(row.AccountId).Character(row.Id);
        await SendAsync(stream,s,0,376,saved.CharacterMessage(),"select-376");
        await SendAsync(stream,s,0,440,saved.BindingMessage(row.Job),"select-440");
    }

    // The client rebuilds its hotkey table while creating the town
    // scene, wiping what SelectBurst sent, so resend the saved bindings
    // after town entry (and after returning from a dungeon) or they do
    // not stick. ONLY the bindings: native100 sends N173 once at login
    // and N376 once before the skill sync, and never re-sends either
    // mid-scene. Re-sending N173/N376 here (the earlier hotkey fix did)
    // reinitializes the option manager and the character table after
    // the scene is built, which kills the skill cooldown-reminder HUD:
    // Alt+click in the skill window then registers nothing (the saved
    // reminder list, character words 2..91, stayed all-0xffff) and no
    // reminder icons appear above the skill bar. Same family as the
    // N440-echo key-map poisoning below.
    internal async Task RestoreNativeOptionsAsync(Stream stream,GameSession s,string tag)
    {
        if (_store.PostgresUp || !s.Authed || string.IsNullOrEmpty(s.Account) ||
            !CurrentPlayer(s) || s.Selected is not {} row || row.AccountId != s.Account) return;
        var saved=_store.ReadNativeOptions(s.Account).Character(row.Id);
        if (NativeCharacterOptions.UsableBindings(saved.Bindings))
        {
            await SendAsync(stream,s,0,440,saved.BindingMessage(row.Job),tag+"-440");
            _log.Write($"DIAG native-options-restore tag={tag} char={row.Id} bindings={saved.Bindings!.Length}");
        }
        // N343 appearance refresh is safe mid-scene (it is the post-save
        // refresh packet), unlike N173/N376 above.
        await SendAppearanceFlagsAsync(stream,s,tag+"-appearance343");
    }

    // N343: U16 character id + U8 appearance flags. Sent after a real
    // account-settings save and on town entry so aura / awakening-effect
    // switches take effect immediately without relogging.
    private async Task SendAppearanceFlagsAsync(Stream stream,GameSession s,string tag)
    {
        if (!CurrentPlayer(s) || s.Selected is not {} row || row.AccountId != s.Account) return;
        var (flags, _) = _store.ReadNativeOptions(s.Account).AppearanceFor(row);
        await SendAsync(stream,s,0,343,
            new[]{(byte)(row.Id & 0xFF),(byte)((row.Id >> 8) & 0xFF),flags},tag);
        _log.Write($"DIAG native-options-appearance char={row.Id} flags=0x{flags:X2}");
    }

    private async Task SaveNativeOptionsAsync(Stream stream,GameSession s,ushort op,byte[] body)
    {
        if (_store.PostgresUp || !s.Authed || string.IsNullOrEmpty(s.Account)) return;
        if (s.Selected!=null)
        {
            if (!CurrentPlayer(s)) return;
        }
        else if (op is 198 or 439 || s.Phase!="CharacterList" || s.NativeOptionsAccount!=s.Account) return;
        // System-settings timing rules (pr/system-settings): 197/439 only
        // persist once town-ready. During login/character-select the client
        // pushes factory templates; persisting them overwrites the saved
        // aura / awakening-effect choices with defaults.
        if (op is 197 or 439 && s.Phase != "Town")
        {
            _log.Write($"DIAG native-options-deferred op={op} phase={s.Phase} body={body.Length}");
            // 439 template: replay the stored block (only when it differs,
            // to avoid a replay<->resave loop) so the rebuilt client option
            // object picks up the saved aura/effect state.
            if (op == 439 && s.Selected is {} deferredRow && body.Length > sizeof(int))
            {
                var stored = _store.ReadNativeOptions(s.Account).Character(deferredRow.Id);
                if (stored.Values is {Length:NativeCharacterOptions.Size} values &&
                    !values.AsSpan().SequenceEqual(body.AsSpan(sizeof(int))))
                    await SendAsync(stream,s,0,376,stored.CharacterMessage(),"deferred-376");
            }
            return;
        }
        // 439 refresh request (word98=0xFFFF) is not a player choice: never
        // persist it over a real value; reply with the normalized stored
        // block. A real save (word98 0/1) gets no 376 echo -- echoing makes
        // the client tear down the display component twice (crash).
        if (op == 439 && body.Length > sizeof(int) &&
            NativeCharacterOptions.IsRefreshRequest(body.AsSpan(sizeof(int))))
        {
            _log.Write($"DIAG native-options-refresh char={s.Selected?.Id}");
            if (s.Selected is {} refreshRow)
            {
                var stored = _store.ReadNativeOptions(s.Account).Character(refreshRow.Id);
                await SendAsync(stream,s,0,376,stored.CharacterMessage(),"refresh-376");
            }
            return;
        }
        if (op == 198 && !NativeCharacterOptions.CompleteBindingInput(body))
        {
            await ActivityFeedbackAsync(stream,s,"快捷键设置未完整收到，已保留上次设置。请重新保存。");
            return;
        }
        var selected = s.Selected;
        // Word-level diff for the option tables, so a cooldown-reminder
        // Alt+click (character words 2..91) is visible in the log.
        string diff = "";
        if (op is 197 or 439 && body.Length > sizeof(int))
        {
            var before = _store.ReadNativeOptions(s.Account);
            byte[]? old = op == 197 ? before.Main
                : selected == null ? null : before.Character(selected.Id).Values;
            var block = body.AsSpan(sizeof(int));
            var changedWords = new List<int>();
            for (int i = 0; i + 1 < block.Length; i += 2)
            {
                ushort now = BinaryPrimitives.ReadUInt16LittleEndian(block[i..]);
                ushort was = old != null && i + 1 < old.Length
                    ? BinaryPrimitives.ReadUInt16LittleEndian(old.AsSpan(i)) : (ushort)0xffff;
                if (now != was) changedWords.Add(i / 2);
            }
            diff = " diff=[" + string.Join(",", changedWords.Take(40)) + "]";
        }
        bool changed;
        try { changed = _store.SaveNativeOptions(s.Account,selected?.Id,op,body); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write($"settings not committed op={op}, {ex.GetType().Name}");
            if (CurrentPlayer(s)) await ActivityFeedbackAsync(stream,s,"游戏设置未能保存，请确认存档目录可写后再保存。");
            return;
        }
        int assigned = op == 198 && body.Length > sizeof(int)
            ? NativeCharacterOptions.AssignedBindings(body.AsSpan(sizeof(int))) : -1;
        _log.Write($"DIAG native-options-save op={op} char={selected?.Id} body={body.Length} changed={changed} assigned={assigned}{diff}");
        // 197 never gets an ACK (it would trigger a save<->replay loop);
        // refresh appearance instead so effect switches apply immediately.
        if (op == 197) await SendAppearanceFlagsAsync(stream,s,"save-appearance343");
        // Do NOT echo N440 after a save. 110cn's native100 flow never
        // replies to C198; it only restores at login / after town entry.
        // Echoing N440 while the settings window is open reinitializes
        // the client's key map to all-unbound (observed repeatedly
        // 2026-12-23: normal save -> echo -> next save all-134 profile,
        // skill bar wiped). Persist only; the client already holds the
        // bindings it just saved.
    }
}
