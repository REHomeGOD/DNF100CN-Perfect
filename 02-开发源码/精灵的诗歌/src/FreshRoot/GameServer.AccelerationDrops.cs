using System;
using System.Collections.Generic;
using System.Linq;

namespace FreshRoot;

public static partial class DungeonRewards
{
    // levelacceleration.etc 的 [nonjobgrow item drop]，武器按基础职业 0..15。
    private static readonly Dictionary<uint,(int[] Weapons,int[] Common)> StartingGear = new()
    {
        [9507] = ([101030479,102040172,104010183,106020134,108000147,104010183,109000150,102040172,106020134,101010372,106020134,101030479,101010372,114000041,108000147,116000008],
                  [100060156,100110145,100160109,100210131,100260137,100310580,100310839,100320648]),
        [9502] = ([101030286,102040173,104010184,106020135,108000148,104010184,109000151,102040173,106020135,101010373,106020135,101030286,101010373,114000042,108000148,116000044],
                  [100060157,100110146,100160110,100210132,100260138,100310581,100310840,100320649]),
    };

    // [levelup reward drop item dungeon] 指定穿戴等级与客户端装备格。未列武器的图不能补武器。
    private static readonly Dictionary<uint,(int Level,int[] Slots)> AccelerationGear = new()
    {
        [9503] = (20,[12,14,15,16,17,18,19,20,21]),
        [9504] = (20,[14,15,16,17,18,19,20,21]),
        [9511] = (25,[12,14,15,16,17,18,19,20,21]),
        [9512] = (30,[12,14,15,16,17,18,19,20,21]),
        [9513] = (30,[14,15,16,17,18,19,20,21]),
        [9514] = (35,[12,14,15,16,17,18,19,20,21]),
        [9533] = (35,[14,15,16,17,18,19,20,21]),
        [9534] = (40,[12,14,15,16,17,18,19,20,21]),
        [9531] = (40,[14,15,16,17,18,19,20,21]),
        [9532] = (45,[12,14,15,16,17,18,19,20,21]),
        [9561] = (45,[14,15,16,17,18,19,20,21]),
        [9562] = (45,[14,15,16,17,18,19,20,21]),
        [9563] = (50,[12,14,15,16,17,18,19,20,21]),
        [9575] = (50,[14,15,16,17,18,19,20,21]),
        [9576] = (50,[14,15,16,17,18,19,20,21]),
        [9577] = (55,[12,14,15,16,17,18,19,20,21]),
        [9578] = (55,[14,15,16,17,18,19,20,21]),
        [9565] = (60,[12,14,15,16,17,18,19,20,21,22]),
        [9566] = (60,[14,15,16,17,18,19,20,21,22]),
        [9572] = (60,[14,15,16,17,18,19,20,21,22]),
        [9573] = (65,[12,14,15,16,17,18,19,20,21,22]),
        [9574] = (70,[12,14,15,16,17,18,19,20,21,22,23]),
        [9524] = (70,[14,15,16,17,18,19,20,21,22,23]),
        [9525] = (70,[14,15,16,17,18,19,20,21,22,23]),
        [9526] = (75,[12,14,15,16,17,18,19,20,21,22,23]),
        [9551] = (75,[14,15,16,17,18,19,20,21,22,23]),
        [9552] = (75,[14,15,16,17,18,19,20,21,22,23]),
        [9553] = (80,[12,14,15,16,17,18,19,20,21,22,23]),
        [9554] = (80,[14,15,16,17,18,19,20,21,22,23]),
        [9555] = (80,[14,15,16,17,18,19,20,21,22,23]),
        [9556] = (85,[12,14,15,16,17,18,19,20,21,22,23]),
        [9505] = (85,[14,15,16,17,18,19,20,21,22,23]),
        [9506] = (85,[14,15,16,17,18,19,20,21,22,23]),
        [9591] = (85,[14,15,16,17,18,19,20,21,22,23]),
        [9592] = (85,[14,15,16,17,18,19,20,21,22,23]),
        [9593] = (85,[14,15,16,17,18,19,20,21,22,23]),
        [9594] = (85,[14,15,16,17,18,19,20,21,22,23]),
        [9508] = (85,[14,15,16,17,18,19,20,21,22,23]),
        [9515] = (85,[14,15,16,17,18,19,20,21,22,23]),
        [9516] = (85,[14,15,16,17,18,19,20,21,22,23]),
        [9517] = (85,[14,15,16,17,18,19,20,21,22,23]),
        [9557] = (85,[14,15,16,17,18,19,20,21,22,23]),
        [9558] = (90,[12,14,15,16,17,18,19,20,21,22,23,25]),
        [9535] = (90,[14,15,16,17,18,19,20,21,22,23,25]),
        [9536] = (90,[14,15,16,17,18,19,20,21,22,23,25]),
        [9537] = (90,[14,15,16,17,18,19,20,21,22,23,25]),
        [9538] = (90,[14,15,16,17,18,19,20,21,22,23,25]),
        [9539] = (90,[14,15,16,17,18,19,20,21,22,23,25]),
        [9540] = (90,[14,15,16,17,18,19,20,21,22,23,25]),
        [9541] = (95,[12]),
    };

    private static readonly Lazy<Dictionary<uint,int[][]>> AccelerationPools = new(() =>
    {
        var gear=Story.Value.Gear.Where(g=>g[3]==2 && g[4]>0).ToArray();
        var pools=AccelerationGear.ToDictionary(p=>p.Key,p=>gear.Where(g=>g[2]==p.Value.Level &&
            p.Value.Slots.Contains(CharStore.ActorSlotForEquipSlot(EquipmentMetadata.WornSlot(g[0])))).ToArray());
        foreach(var (d,items) in StartingGear)
            pools[d]=gear.Where(g=>items.Common.Contains(g[0]) || items.Weapons.Contains(g[0])).ToArray();
        return pools;
    });

    internal static IEnumerable<(long Item,int Weight)> AccelerationChoices(uint dungeon, CharRow row)
    {
        if (!AccelerationPools.Value.TryGetValue(dungeon,out var pool)) yield break;
        bool early=StartingGear.TryGetValue(dungeon,out var start);
        foreach(var gear in pool)
        {
            long item=gear[0];
            if (EquipmentMetadata.WornSlot(item)==11)
            {
                if (early)
                {
                    int job=row.Job;
                    if ((uint)job>=start.Weapons.Length || start.Weapons[job]!=item) continue;
                }
                if (!WeaponRules.CanWear(row,item,11,out _)) continue;
            }
            else if (!WeaponRules.NonWeaponAllowed(row,item)) continue;
            yield return (item,gear[4]);
        }
    }

    // 只投一次本版装备掉率。命中后在当前图的有效装备中按原物品权重抽一件。
    internal static DungeonGroundDrop[] AccelerationDrop(GameSession s,int level,int kind)
    {
        if (s.Selected==null || !AccelerationPools.Value.ContainsKey(s.DungeonId)) return [];
        var rates=Story.Value.Rates.FirstOrDefault(r=>level>=r[0] && level<=r[1]);
        var rng=Random.Shared;
        if (rates==null || !RollStoryCategory(rates,kind,s.DungeonDifficulty,1,2,rng)) return [];
        var choices=AccelerationChoices(s.DungeonId,s.Selected).ToArray();
        long total=choices.Sum(g=>(long)g.Weight);
        if (total<=0) return [];
        long draw=rng.NextInt64(total);
        foreach(var choice in choices)
        {
            if ((draw-=choice.Weight)>=0) continue;
            ushort scene=checked((ushort)(2000+s.GroundDrops.Count));
            uint key=200000u+scene;
            var drop=new DungeonGroundDrop(key,scene,choice.Item,1,s.MapId);
            s.GroundDrops.Add(key,drop);
            return [drop];
        }
        return [];
    }

    // 每張掉裝圖、每個基礎職業都要有可掉的本版裝備；起始圖武器須為 PVF 指定那把。
    internal static string AccelerationDropSelfTest()
    {
        int checks=0; var failed=new List<string>();
        void Check(bool ok,string name){checks++; if(!ok) failed.Add(name);}
        for (int job=0;job<16;job++)
        {
            var row=new CharRow(1,"selftest",0,"acc-drop-selftest",100,job,"{\"grow_type\":1}");
            foreach (uint dungeon in AccelerationGear.Keys.Concat(StartingGear.Keys))
            {
                var choices=AccelerationChoices(dungeon,row).ToArray();
                Check(choices.Length>0 && choices.All(c=>c.Weight>0),$"pool-{dungeon}-job{job}");
                if (StartingGear.TryGetValue(dungeon,out var start))
                    Check(choices.All(c=>EquipmentMetadata.WornSlot(c.Item)!=11 ||
                        c.Item==start.Weapons[job]),$"weapon-{dungeon}-job{job}");
            }
        }
        return failed.Count==0 ? $"acceleration-drop-selftest PASS checks={checks}"
            : "acceleration-drop-selftest FAIL "+string.Join(",",failed.Take(10));
    }
}

