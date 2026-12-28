#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // GM 徹底刪除角色。整個帳號須離線：同帳號其他角色在線時，連線裡還留著舊角色名單。
    internal async Task<object?> GmDeleteCharacterAsync(int id, string name)
    {
        if (!await _testCommandGate.WaitAsync(3000)) throw new InvalidDataException("伺服器正在處理操作，請稍後再試。");
        _testCommandContext.Value = true;
        try
        {
            var target = _store.FindCharacter(id)
                ?? throw new InvalidDataException("找不到角色 ID=" + id + "，可能已被刪除，請重新整理。");
            if (_online.Values.Any(s => s.Account == target.AccountId))
                throw new InvalidDataException("帳號 " + target.AccountId + " 正在遊戲中，請先登出再刪除角色。");
            await _partyGate.WaitAsync();
            try
            {
                if (_retainedRaidSeats.ContainsKey(id))
                    throw new InvalidDataException("角色剛從攻堅隊斷線，席位仍在保留，請約 5 分鐘後再試。");
            }
            finally { _partyGate.Release(); }

            // 先確認附檔讀得到，避免主檔刪了、郵件卻清不掉。
            var auction = await EnsureAuctionStateAsync();
            CharRow row;
            bool idFree, cleaned;
            int mails;
            await _auctionLock.WaitAsync();
            try
            {
                if (auction.Pending != null) throw new InvalidDataException("交易資料正在保存，請稍後再試。");
                if (auction.Listings.Any(l => l.SellerCharId == id || l.TopBidderCharId == id))
                    throw new InvalidDataException("角色在拍賣行仍有上架或出價，請先取消或等結束後再刪除。");
                (row, idFree) = _store.GmDeleteCharacter(id, name);
                mails = DropDeletedCharacterReceipts(auction, row);
                cleaned = SaveAuctionState(auction);
            }
            finally { _auctionLock.Release(); }
#if CN100_SHORTCUTS
            foreach (string file in new[] { "shortcut-sale.json", "shortcut-disjoint.json" })
                try
                {
                    string path = Path.Combine(_store.StateDir, file);
                    var values = ReadGearPreferences(path);
                    if (values.Remove(id)) StoreGearPreferences(path, values);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
                {
                    cleaned = false;
                    _log.Write($"DIAG gm-character-delete preferences char={id} file={file} {e.GetType().Name}");
                }
#endif
            bool released = cleaned && idFree;
            if (released) _store.ReleaseDeletedCharacterId(id);
            bool saved = _store.FlushPendingSave();
            _log.Write($"GM character-delete char={id} account={row.AccountId} level={row.Level} mails={mails} idFree={released} saved={saved}");
            try { await RefreshGmGuildAsync(); }
            catch (Exception e) { _log.Write($"DIAG gm-character-delete guild refresh {e.GetType().Name}"); }
            return new
            {
                characterId = id, name = row.Name, accountId = row.AccountId, mailsRemoved = mails, idReleased = released,
                message = $"已刪除 {row.Name}（ID {id}）" + (released ? "，名稱與 ID 都已釋出。" : "，名稱已釋出，ID 不再使用。")
                    + (saved ? "" : " 存檔寫入延遲，請稍後重新整理核對。"),
            };
        }
        finally { _testCommandContext.Value = false; _testCommandGate.Release(); }
    }

    // 回傳清掉的郵件數。呼叫端持有 _auctionLock。
    private static int DropDeletedCharacterReceipts(AuctionState st, CharRow row)
    {
        string key = $"{row.AccountId}/{row.Id}", prefix = key + "/";
        int mails = st.Mails.RemoveAll(m => m.ToCharId == row.Id);
        st.Bids.RemoveAll(b => b.BidderCharId == row.Id);
        st.History.RemoveAll(h => h.CharId == row.Id);
        st.Level100Deliveries?.Remove(key);
        st.StoryCardDeliveries?.RemoveWhere(k => k.StartsWith(prefix, StringComparison.Ordinal));
        foreach (string k in (st.BladeSongDeliveries ?? new()).Keys
                     .Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            st.BladeSongDeliveries!.Remove(k);
        foreach (string k in (st.GmDeliveries ?? new()).Where(d => d.Value.Owner == row.Id).Select(d => d.Key).ToArray())
            st.GmDeliveries!.Remove(k);
        return mails;
    }
}
