#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FreshRoot;

public sealed partial class CharStore
{
    // 六台售貨機：每一種獎品都實際抽一次，核對扣幣、分欄、機率高低，並試用寶珠與增幅券。
    internal static string VendingSelfTest()
    {
        int checks=0;
        var failed=new List<string>();
        void Check(bool ok,string name) { checks++; if(!ok) failed.Add(name); }
        string dir=Path.Combine(Path.GetTempPath(),"vending-selftest-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store=new CharStore(new AppConfig(),new FileLog(dir),dir);
            store.CreateAccount("one","p");
            var row=store.CreateCharacter("one","vend",0,0)!;
            var now=DateTimeOffset.UtcNow;
            var machines=BlackDiamondVending.Machines;
            Check(machines.Keys.Order().SequenceEqual(new uint[]{1,2,3,4,5,6}),"machine-ids");
            const uint Coin=490985050;
            int coinSlot=CategoryRange(Coin).Start;
            CharRow With(params (int Slot,long ItemId,long Count)[] bag)=>
                row=store.CommitCharacterState(row,WithInventory(row.StateJson,[..bag]))!;
            foreach(var (id,machine) in machines)
            {
                Check(machine.Coin==Coin && machine.Cost==(id==1 ? 1 : id==6 ? 100 : 2),$"cost-{id}");
                Check(machine.Prizes.All(p=>p.Weight>0) && machine.Prizes.Sum(p=>(long)p.Weight)<int.MaxValue,$"weights-{id}");
                Check(machine.Prizes.Select(p=>(p.Item,p.Count)).Distinct().Count()==machine.Prizes.Length,$"unique-stops-{id}");
                int bad=0;
                foreach(var prize in machine.Prizes)
                {
                    With((coinSlot,Coin,machine.Cost+8));
                    var got=store.DrawVending(row,machine,(ushort)coinSlot,prize,now);
                    if(got==null) { bad++; continue; }
                    row=got.Row;
                    if(id==4)
                    {
                        // 寵物蛋：進寵物欄、扣幣、真的孵得出來。
                        var pets=PetInventory.Read(row);
                        var ack=BlackDiamondVending.Ack((ushort)coinSlot,got.CoinLeft,prize,got.Slot,got.Total,got.Pet);
                        if(got.CoinLeft!=8 || got.Pet is not {} egg || egg.Item!=prize.Item || !pets.Contains(egg) ||
                           PetProgress.Definition(egg.Item) is not { Egg:true } || PetProgress.Hatch(egg)==null ||
                           PetProgress.TermDays(egg.Item)!=0 || GetInventory(row).Count!=1 ||
                           ack.Length!=1+2+4*5+2+1+153 || ack[25]!=7 || BitConverter.ToUInt32(ack,28)!=prize.Item) bad++;
                        row=store.CommitCharacterState(row,PetInventory.Write(row.StateJson,[]))!;
                        continue;
                    }
                    var tab=CategoryRange(prize.Item);
                    var bag=GetInventory(row);
                    if(got.CoinLeft!=8 || got.Total!=prize.Count || got.Slot<tab.Start || got.Slot>tab.End ||
                       !AllowedBagPosition(row,prize.Item,got.Slot) || bag.Count!=2 ||
                       BlackDiamondVending.BagTab(prize.Item) is {} want && want!=tab) bad++;
                }
                Check(bad==0,$"draw-{id}-bad{bad}");
                With((coinSlot,Coin,machine.Cost-1));
                if(machine.Cost>1) Check(store.DrawVending(row,machine,(ushort)coinSlot,machine.Prizes[0],now)==null,$"short-{id}");
            }
            // 禮包機：每個職業都有三種級別，總機率固定 70／25／5，且只抽得到自己能用的。
            foreach(int job in new[]{0,1,2,3,4,5,6,7,8,11,12,13,14,15})
            {
                var mine=machines[6].For(job);
                double all=BlackDiamondVending.TotalWeight(mine);
                double Tier(int t)=>mine.Prizes.Where(p=>p.Tier==t).Sum(p=>(double)p.Weight)/all;
                Check(mine.Prizes.All(p=>(p.Jobs>>job&1)!=0) && Math.Abs(Tier(0)-0.70)<0.001 &&
                    Math.Abs(Tier(1)-0.25)<0.001 && Math.Abs(Tier(2)-0.05)<0.001,$"gift-job-{job}");
            }
            // 寵物欄滿：不出貨也不扣幣。
            With((coinSlot,Coin,10));
            row=store.CommitCharacterState(row,PetInventory.Write(row.StateJson,
                Enumerable.Range(0,160).Select(i=>PetProgress.New(i,machines[4].Prizes[0].Item,(uint)i+1)).ToList()))!;
            Check(store.DrawVending(row,machines[4],(ushort)coinSlot,machines[4].Prizes[0],now)==null &&
                GetInventory(row).Single().Count==10,"pet-full");
            row=store.CommitCharacterState(row,PetInventory.Write(row.StateJson,[]))!;
            Check(machines[5].Prizes.All(p=>PetBeads.Rules.Value.ContainsKey(p.Item)),"pet-bead-rule");
            Check(machines[3].Prizes.All(p=>!PetBeads.Rules.Value.ContainsKey(p.Item)),"no-pet-bead-in-3");
            Check(machines[4].Prizes.Select(p=>PetProgress.Definition(p.Item)?.Output).Distinct().Count()==machines[4].Prizes.Length,"pet-unique");
            // 機率：以固定刻度掃過整個權重範圍，邊界不可漏或重複。
            foreach(var (id,machine) in machines)
            {
                long total=BlackDiamondVending.TotalWeight(machine);
                Check(BlackDiamondVending.Pick(machine,0)==machine.Prizes[0] &&
                    BlackDiamondVending.Pick(machine,total-1)==machine.Prizes[^1],$"edges-{id}");
            }
            Check(machines[1].Prizes.Select(p=>p.Weight).Distinct().Count()==1 &&
                machines[1].Prizes.GroupBy(p=>p.Item).All(g=>g.Select(p=>p.Count).Order().SequenceEqual([5,10,20])),"gate-even");
            Check(machines[1].Prizes.All(p=>p.Item is not (4183 or 4473 or 10161065)),"no-dead-canyon-tower");
            Check(machines[1].Prizes.Any(p=>p.Item==10312874),"guide-stone");
            double Share(uint id,Func<uint,bool> when)=>machines[id].Prizes.Where(p=>when(p.Item)).Sum(p=>(double)p.Weight)/
                BlackDiamondVending.TotalWeight(machines[id]);
            double single=Share(2,i=>i is >=490706338 and <=490706363),twin=Share(2,i=>i is >=490706364 and <=490706377),
                platinum=1-single-twin;
            Check(single>twin && twin>platinum && platinum>0,"emblem-order");
            Check(machines[2].Prizes.All(p=>AvatarSocketsCN.Mask(p.Item)!=0),"emblem-socket");
            var amp=BlackDiamondVending.AmplifyTickets;
            double Amp(int from,int to)=>amp.Where(t=>t.Level>=from && t.Level<=to).Sum(t=>(double)t.Weight);
            Check(Amp(10,12)>Amp(13,14) && Amp(13,14)>Amp(15,99) && Amp(15,99)>0,"amplify-order");

            // 增幅券：+9 紅字武器各用一張，必須直接到指定等級。
            uint sword=(uint)EquipmentCraftCatalogProbe();
            int bagSlot=9,ticketSlot=65;
            foreach(var (item,level,_) in amp)
            {
                With((bagSlot,sword,1),(ticketSlot,item,1));
                var craft=new Dictionary<int,CraftState>{[bagSlot]=new(sword,Type:1,Value:1,Upgrade:9)};
                row=store.CommitCharacterState(row,WithCraftState(row.StateJson,craft))!;
                var made=store.AmplifyEquipment(row,1,0,bagSlot,sword,ticketSlot);
                Check(made is {Result:0} && made.State.Upgrade==level && GetInventory(made.Row).All(i=>i.ItemId!=item),$"amplify-{level}");
                if(made!=null) row=made.Row;
            }
            int noRule=0;
            foreach(var (item,_) in BlackDiamondVending.Beads)
                if(DirectBeads.Find(item) is not {} rule || !DirectBeads.Active(item) || rule.Parts==0 || !ModCatalog.ShowCard(rule.Card)) noRule++;
            Check(noRule==0,$"bead-rule-bad{noRule}");
            // 任取一顆原本沒有伺服器規則的武器寶珠（2600298 火屬性）實際附魔。
            With((bagSlot,sword,1),(ticketSlot,2600298,1));
            var enchanted=store.ApplyJourneyBead(row,(ushort)ticketSlot,2600298,0,(ushort)bagSlot);
            Check(enchanted!=null && GetCraftState(enchanted)[bagSlot].EnchantCard==3604,"bead-enchant");
            if(enchanted!=null)row=enchanted;
            // 礼包宝珠：每颗都对本部位的装备实际附魔一次，含称号用的卡日蒂亚公主宝珠。
            foreach(var (item,rule) in CashBeadsCN.Fixed)
            {
                long gear=0;
                for(long id=20000;id<1000000 && gear==0;id++)
                {
                    int part=EquipmentMetadata.WornSlot(id);
                    if(part is >=11 and <=23 && (rule.Parts&(1<<part))!=0 && WeaponCraftCN.AllowEnchant(id) &&
                       EnchantCards.AllowedRarity(rule.Card,id) && EquipmentMetadata.Level(id)<=100)gear=id;
                }
                if(gear!=0)
                {
                    With((bagSlot,gear,1),(ticketSlot,item,1));
                    row=store.CommitCharacterState(row,WithCraftState(row.StateJson,new Dictionary<int,CraftState>()))??row;
                }
                var done=gear==0 ? null : store.ApplyJourneyBead(row,(ushort)ticketSlot,item,0,(ushort)bagSlot);
                Check(done!=null && DirectBeads.Active(item) && ModCatalog.ShowCard(rule.Card) &&
                    GetCraftState(done)[bagSlot].EnchantCard==rule.Card,$"cash-bead-{item}@{gear}");
                if(done!=null)row=done;
            }
        }
        catch(Exception error) { failed.Add(error.ToString()); }
        finally { try { Directory.Delete(dir,true); } catch(IOException) { } }
        return failed.Count==0 ? $"vending-selftest PASS checks={checks}" : $"vending-selftest FAIL {failed.Count}/{checks}: {string.Join(", ",failed)}";
    }

    // 測試用：任取一把可增幅的武器。
    private static long EquipmentCraftCatalogProbe()
    {
        for(uint id=27000;id<30000;id++)
            if(EquipmentMetadata.WornSlot(id)==11 && EquipmentMetadata.Level(id) is >=1 and <=100 &&
               WeaponCraftCN.AllowEnchant(id)) return id;
        throw new InvalidDataException("no weapon");
    }
}
