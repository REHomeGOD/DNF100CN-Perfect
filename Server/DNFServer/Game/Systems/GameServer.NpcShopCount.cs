using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
	// Source of truth: poemtry-of-elves GameServer.MedalDaphne.HandleShopPurchaseCountAsync
	private async Task HandleShopPurchaseCountAsync(Stream stream, GameSession s, byte[] body)
	{
		if (s.Selected == null || body.Length is not (4 or 8) || (body.Length == 8 && BitConverter.ToUInt32(body, 4) != 0))
		{
			await SendAsync(stream, s, 1, 707, new byte[] { 0, 0, 0 }, "shop-count-bad707");
			return;
		}
		uint npc = BitConverter.ToUInt32(body, 0);
		var counts = _store.GetNpcShopPurchaseCounts(s.Selected, npc, DateTimeOffset.UtcNow);
		await SendAsync(stream, s, 1, 707, Packets.ShopPurchaseCounts707(counts), "shop-count-ok707");
		_log.Write($"DIAG shop-count707 char={s.Selected.Id} npc={npc} rows=[{string.Join(",", counts.Select(c => $"{c.Group}:{c.Product}={c.Purchased}"))}]");
	}
}
