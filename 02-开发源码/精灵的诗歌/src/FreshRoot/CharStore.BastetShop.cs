#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // All three chn_weekdengeon_*.shp files list the same eight offers.
    // The limit belongs to the STK, so a different vendor cannot renew it.
    private static (int Price,int Limit) BastetOffer(uint item) => item switch
    {
        490013625 or 490013626 or 490013627 => (40,1),
        490013628 => (5,10),
        490014378 or 490014379 or 490014380 => (20,3),
        490014381 => (20,1),
        _ => default
    };

    internal static bool BastetWeekly(long item) => item is
        >=490013625 and <=490013628 or 490013631 or >=490013633 and <=490013635 or
        >=490014378 and <=490014381 or 490014383;

    internal NpcBuyResult? BuyBastetGoods(CharRow row,uint town,uint area,uint npc,uint shop,
        uint item,uint quantity,DateTimeOffset now)
    {
        var offer=BastetOffer(item);
        if(PostgresUp || quantity==0 || quantity>offer.Limit || row.Level<1) return null;
        lock(_gate)
        {
            if(!ActivitySwitches.Enabled(2514) || !_file.Characters.Contains(row)) return null;
            bool vendor=(npc,shop) switch
            {
                (400001083,400000093) => GameServer.WeekDungeonInnLocation(town,area),
                (400001082,400000094) => GameServer.WeekDungeonInnLocation(town,area) &&
                    !AccountCompletedQuests(row).Contains(8710u),
                (400001081,400000095) => town==107 && area==0 && row.Level>=50 &&
                    AccountCompletedQuests(row).Contains(8709u),
                _ => false
            };
            if(!vendor) return null;
            string week=DungeonCountsWeek(now);
            AdventureAccount? account=null;
            var payment=new List<(uint,int,long,long)>();
            if(!PlanLandMaterial(row,490013621,(long)quantity*offer.Price,payment) ||
               PrepareBagRemoval(row,payment,out var bag) is not {} root) return null;
            if(item==490014381)
            {
                // The guide stone box alone has a character purchase limit.
                if(root["bastet_guide_week"]?.GetValue<string>()==week) return null;
                root["bastet_guide_week"]=week;
            }
            else
            {
                account=AdventureData(row.AccountId);
                var totals=new Dictionary<long,ShopCounter>(account.PalacePurchases??new());
                int used=totals.TryGetValue(item,out var seen) && seen.Period==week ? seen.Used : 0;
                if(used<0 || used+quantity>offer.Limit) return null;
                totals[item]=new(week,used+(int)quantity);
                account=account with {PalacePurchases=totals};
            }
            if(!PlaceInBag(row,bag,item,quantity,out var grant) || LockedInBag(row,grant.Slot) ||
               WriteReceivedItems(row,root.ToJsonString(),bag,newGrant:true) is not {} state ||
               !ActivitySwitches.Enabled(2514) || DungeonCountsWeek(DateTimeOffset.UtcNow)!=week) return null;
            var saved=account==null ? CommitCharacterState(row,state) :
                CommitTeamAndCharacter(row,account,state,row.Level);
            return saved==null ? null : new(saved,grant.Slot,item,grant.Count);
        }
    }
}
