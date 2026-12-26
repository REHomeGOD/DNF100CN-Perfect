#nullable enable
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace FreshRoot;

public sealed partial class GameServer
{
    // 仅使用本版 Jewel_Craft 组合规则与角色本次进图的公开数据。
    // 服务端经验、智慧掉落、引导石、凯丽折扣由 GameServer.ElfBonuses 负责。
    // 装备防御、暴击、冷却、技能攻击和独立/物魔攻击都从战斗附魔读取。
    // 其余属性按原有角色字段下发。资源未应用时不解锁配方。
    private static bool NativeJewelBonus03(int buff) => buff switch
    {
        1355 or 1358 or 1359 or 1373 or 1396 => HasJewelResources03(),
        1367 or 1374 or 1375 or 1378 => HasJewelResources03() && JewelSkillCards03.Installed,
        1356 or 1357 or 1361 or 1362 or 1363 or 1370 or 1371 or 1372 or 1377 or 1379 => true,
        _ => false
    };

    private static bool ReadyJewelRecipe03(Ring ring)
    {
        if (JewelBits03(ring)==0 || ring.Set is <11 or >45) return false;
        var effects=ring.Gems.Append(ring.Set).Select(id=>FestivalRules.Effects.Single(x=>x.Id==id)).ToArray();
        return SupportsElfRing(effects);
    }

    // 每个角色只缓存已发资料对应的场次和搭配。到期撤销重新拿真实装备和已学等级，
    // 绝不对上一次下发的数值相减，避免角色在期间学习、换装或升级后被回滚。
    private sealed record JewelView03(long Entry,int Set,JewelLayer03? Layer=null,JewelLayer03? Follower=null,int Boosts=0);

    private Ring? PrepareJewelBattle03(GameSession s,IReadOnlyList<(int EquipSlot,uint ItemId)> equipment,
        List<(int Skill,int Level)>? skills,Dictionary<int,CharStore.CraftState> craft)
    {
        if (s.Selected is not {} row || s.Phase is not ("DungeonSelect" or "Dungeon") ||
            !CurrentPlayer(s) || s.DungeonId==0 || s.DungeonEnteredAt==default) return null;
        // 只有完整角色资料才更新场次。单格 N14 同样附上战斗卡，不确认全身已同步。
        var clock=skills==null ? null : Clock03(s,row.Id);
        var ring=CurrentElfRing(s);
        if (clock!=null) clock.BattleJewel=null;
        if (ring==null || !ReadyJewelRecipe03(ring) ||
            ApplyJewelEnchant03(row,ring,equipment,craft) is not {} layer)
        {
            if (clock!=null && s.ElfRing is {} bound && s.ElfRingAccount==row.AccountId &&
                bound.Set is >=11 and <=45 && bound.Active(DateTimeOffset.UtcNow.ToUnixTimeSeconds()) &&
                ReadyJewelRecipe03(bound))
                clock.BattleJewel=new(s.DungeonEnteredAt.UtcTicks,0);
            return null;
        }

        // 本人跳过 N2 的技能列表，其他角色会按此表重建基础等级。
        // 四组临时技能加级只由战斗附魔的等级区间生效，保留 N2 和 N19 的原始技能页。

        // 依据 1184~1191 的原物品名称与 EquipmentCraftCatalog.Books 中的类型。
        // 12 体力，29 精神，41 智力，45 力量。33 仅普通武器强化。
        int amp=ring.Set switch {12=>1,29=>2,41=>4,45=>3,_=>0};
        int boosts=0;
        if (amp!=0 || ring.Set==33)
        {
            var life=CharStore.GetDurability(row);
            foreach (var (slot,item) in equipment)
            {
                if (slot is <11 or 17 or >23 || item==0 || CharStore.WornSlotForEquipment(item)!=slot ||
                    ring.Set==33 && slot!=11) continue;
                int key=65536+slot;
                // A broken piece cannot carry a temporary boost, just as for the enchantment and ABG.
                if (life.TryGetValue(key,out int left) && left<=0 && RepairCatalog.MaxDurability((int)item)>0)
                    continue;
                var prior=craft.GetValueOrDefault(key)??new CharStore.CraftState(item);
                if (prior.Item!=item || prior.GrowthUntil!=0 || prior.Upgrade<0 ||
                    prior.Type is <0 or >4) continue;
                if (amp!=0 && prior.Upgrade<10)
                    craft[key]=prior with {Upgrade=10,Type=amp,Value=0};
                if (ring.Set==33 && prior.Type==0 && prior.Upgrade<12)
                    craft[key]=prior with {Upgrade=12};
                if (craft.TryGetValue(key,out var adjusted) && adjusted.Upgrade!=prior.Upgrade)
                    boosts|=1<<slot;
            }
        }
        if (ring.Set==15) ProjectJewelForge03(s,craft);
        if (clock!=null) clock.BattleJewel=new(s.DungeonEnteredAt.UtcTicks,ring.Set,layer,Boosts:boosts);
        return ring;
    }

    private static void ApplyJewelSpeeds03(byte[] profile,Ring? ring)
    {
        if (profile.Length<132 || ring==null) return;
        var stats=profile.AsSpan(40,92);
        // CharacterStats.BuildStatsBlock 的 MP 恢复使用十分位。
        if (ring.Gems.Contains(5))
        {
            int current=BinaryPrimitives.ReadUInt16LittleEndian(stats[66..]);
            BinaryPrimitives.WriteUInt16LittleEndian(stats[66..],
                (ushort)Math.Min(ushort.MaxValue,current+360));
        }
        var (move,attack,cast)=ring.Set switch
        {
            11=>(50,100,100),13=>(80,80,80),26=>(100,50,50),_=>(0,0,0)
        };
        int extra=ring.Gems.Contains(7) ? 20 : 0;
        if (extra==0 && move==0 && attack==0 && cast==0) return;
        static ulong Add(ulong baseValue,int percent) => (baseValue*(ulong)(100+percent)+50)/100;
        static void Raise16(Span<byte> data,int percent) =>
            BinaryPrimitives.WriteUInt16LittleEndian(data,(ushort)Math.Min((ulong)ushort.MaxValue,
                Add(BinaryPrimitives.ReadUInt16LittleEndian(data),percent)));
        BinaryPrimitives.WriteUInt32LittleEndian(stats[68..],(uint)Math.Min((ulong)uint.MaxValue,
            Add(BinaryPrimitives.ReadUInt32LittleEndian(stats[68..]),move+extra)));
        Raise16(stats[72..],attack+extra);
        Raise16(stats[74..],cast+extra);
    }

    // 组合 20 独有的 village_move_speed。城镇资料和副本资料各自从原始面板重新取值。
    private bool HasTownJewel03(GameSession s) =>
        s.Phase=="Town" && s.Selected is {} row && s.Account==row.AccountId &&
        CanWearJewel03(row) && CurrentElfRing(s) is { Set:20,Effect.Buff:1368 };

    private void ApplyTownJewel03(GameSession s,byte[] profile)
    {
        if (s.Phase!="Town" || s.Selected is not {} row || profile.Length<132 || !CurrentPlayer(s)) return;
        if (!HasTownJewel03(s))
        {
            if (_clocks03.TryGetValue(s,out var existing) && existing.Character==row.Id)
                existing.TownJewel=false;
            return;
        }
        // Mode1Dynamic 的统计块位于 40，MoveSpeed 为块内 68 的四字节十分位。
        var field=profile.AsSpan(40+68,4);
        ulong normal=BinaryPrimitives.ReadUInt32LittleEndian(field);
        BinaryPrimitives.WriteUInt32LittleEndian(field,(uint)Math.Min((ulong)uint.MaxValue,(normal*3+1)/2));
        Clock03(s,row.Id).TownJewel=true;
    }

    private async Task RefreshTownJewel03Async(Stream stream,GameSession s,ActivityClock03 clock)
    {
        if (s.Phase!="Town" || s.Selected is not {} row || row.Id!=clock.Character ||
            row.AccountId!=s.Account || !CurrentPlayer(s) || clock.TownJewel==HasTownJewel03(s)) return;
        // 换搭配、停用、失效时以当前角色面板重发，不把旧速度从新装备上减掉。
        await SendAsync(stream,s,0,2,TownUserInfo549For(s),"jewel-town-speed");
    }

    private async Task RefreshJewelBattle03Async(Stream stream,GameSession s,ActivityClock03 clock,int lifeChanges=0)
    {
        if (clock.BattleJewel is not {} previous) return;
        if (s.Selected is not {} row || row.Id!=clock.Character || s.Phase=="Town" ||
            s.DungeonEnteredAt==default || s.DungeonEnteredAt.UtcTicks!=previous.Entry || s.DungeonId==0)
        {
            clock.BattleJewel=null;
            return;
        }
        if (s.Phase!="Dungeon" || s.PlayerDead || !CurrentPlayer(s)) return;
        var active=CurrentElfRing(s);
        if (active!=null && !ReadyJewelRecipe03(row,active)) active=null;
        var follower=CrowFollowerLayer(s,active);
        if (active==null && previous.Set==0 && previous.Follower==follower)
        {
            if (follower!=null) return;
            if (s.ElfRing is not {} bound || bound.Set is <11 or >45 ||
                !bound.Active(DateTimeOffset.UtcNow.ToUnixTimeSeconds())) clock.BattleJewel=null;
            return;
        }
        if (active!=null && previous.Set==active.Set && previous.Layer==JewelLayerFor03(row) &&
            previous.Follower==follower &&
            (lifeChanges==0 || active.Set is not (12 or 29 or 33 or 41 or 45))) return;
        uint party=s.PartyId;
        var dungeon=s.DungeonId;
        var map=s.MapId;
        byte[] body=DungeonUserInfo549For(s);
        await SendAsync(stream,s,0,2,body,"jewel-battle-refresh");
        // Repairs already included the repaired positions in N14. A C48 break only sent an acknowledgement.
        await SyncJewelWorn03Async(stream,s,alreadySent:lifeChanges==0 ? 0 : lifeChanges & ~BrokenWearMask03(row));
        if (party==0 || !CurrentPlayer(s) || s.Phase!="Dungeon" || s.Selected?.Id!=row.Id ||
            s.PartyId!=party || s.DungeonId!=dungeon || s.MapId!=map ||
            s.DungeonEnteredAt.UtcTicks!=previous.Entry) return;
        foreach (var member in _parties.Members(party))
        {
            if (member.Item2==(uint)row.Id || !_online.TryGetValue((int)member.Item2,out var peer) ||
                peer.Account!=member.Item1 || !CurrentPlayer(peer) || peer.Stream==null ||
                peer.PartyId!=party || peer.GamePort!=s.GamePort || peer.Phase!="Dungeon" ||
                peer.DungeonId!=dungeon || peer.MapId!=map) continue;
            await SendToSessionAsync(peer,0,2,body,"jewel-battle-peer");
        }
    }
}
