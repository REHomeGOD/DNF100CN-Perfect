#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FreshRoot;

// 帝国骑士：圣骑士（12）的第五转。只能单独创建，不与守护者的四个转职互转。
// 与男街霸、协战师分开登记，避免把那两个职业的作品规则套到圣骑士身上。
internal static class ImperialKnight
{
    internal const int Job=12, Branch=5;
    internal const uint Anchor=118000000, TrainingAnchor=118000142, SecondAnchor=118000143;
    internal const int FirstSkill=305, LastSkill=358;
    internal const string NoTransfer="帝国骑士只能单独创建，不能与守护者相互转职。";
    internal const string WrongAvatar="帝国骑士无法穿戴守护者装扮。";

    internal sealed record Spec(int Template,int Level,int Rarity,int Grade,int Durability,int Repair,int Value,int Price);
    private sealed record Source(string[] skills,Dictionary<string,int[]> anchors,Dictionary<string,uint[]> questGear,Dictionary<string,long> letters);
    private sealed record Tables(string[] Skills,Dictionary<long,Spec> Anchors,Dictionary<int,long> Drops,
        Dictionary<uint,uint[]> QuestGear,Dictionary<uint,long> Letters);

    private static readonly Lazy<Tables> Data=new(()=>
    {
        var asm=typeof(ImperialKnight).Assembly;
        using var input=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(n=>n.EndsWith("imperial-knight.json")))!;
        var raw=JsonSerializer.Deserialize<Source>(input)!;
        var anchors=raw.anchors.ToDictionary(p=>long.Parse(p.Key),
            p=>new Spec(p.Value[0],p.Value[1],p.Value[2],p.Value[3],p.Value[4],p.Value[5],p.Value[6],p.Value[7]));
        return new(raw.skills,anchors,
            anchors.Where(p=>p.Key is not (Anchor or TrainingAnchor or SecondAnchor)).ToDictionary(p=>p.Value.Template,p=>p.Key),
            raw.questGear.ToDictionary(p=>uint.Parse(p.Key),p=>p.Value),
            raw.letters.ToDictionary(p=>uint.Parse(p.Key),p=>p.Value));
    });

    // 没有穿戴装扮或武器时的默认外观。
    private static readonly (int Part,uint Id)[] Looks=
    [
        (1,413569965),(3,413509965),(4,413519965),(5,413549965),(6,413529965),(8,413589965),(10,413609965)
    ];
    private const uint SecondAnchorLook=413609966;

    private static bool installed;
    internal static bool Enabled { get { _=ModCatalog.Data; return installed; } }

    internal static bool Is(int job,int branch) => job==Job && branch==Branch;
    internal static bool Role(CharRow? row) => row is not null && Is(row.Job,CharStore.GetGrowType(row)&15);
    internal static bool IsAnchor(long id) => id is >=118000000 and <=118000143 && Data.Value.Anchors.ContainsKey(id);
    internal static Spec? Find(long id) => IsAnchor(id) ? Data.Value.Anchors[id] : null;
    internal static IEnumerable<KeyValuePair<long,Spec>> Anchors => Data.Value.Anchors;
    internal static bool OwnsSkill(int job,int id) => job==Job && id is >=FirstSkill and <=LastSkill;
    internal static bool DisplayOnly(long id) => id==SecondAnchorLook || Looks.Any(p=>p.Id==id);

    // 施放时消耗的无色小晶块数量。
    internal static int CubeCost(int job,int id) => !OwnsSkill(job,id) || !Enabled ? 0 : id switch
    {
        320 or 322 or 326 => 1,
        323 or 327 => 2,
        329 => 3,
        325 or 330 => 5,
        333 => 7,
        331 => 10,
        334 => 15,
        _ => 0
    };

    // 掉落、翻牌等按职业抽中的同模板武器换成对应的船锚。等级、品级不符时保留原物品。
    internal static long Drop(CharRow? row,long rolled,long count)
    {
        if(count!=1 || rolled is <1 or >int.MaxValue || !Role(row) || !Enabled ||
            !Data.Value.Drops.TryGetValue((int)rolled,out long anchor))return rolled;
        var spec=Data.Value.Anchors[anchor];
        return EquipmentMetadata.Level(rolled)==spec.Level && EquipmentMetadata.Rarity(rolled)==spec.Rarity &&
            EquipmentMetadata.WornSlot(rolled)==11 ? anchor : rolled;
    }

    internal static ReadOnlySpan<uint> QuestGear(uint quest) =>
        Data.Value.QuestGear.TryGetValue(quest,out var gear) ? gear : ReadOnlySpan<uint>.Empty;
    internal static long LetterWeapon(uint quest) => Data.Value.Letters.GetValueOrDefault(quest);

    // 帝国骑士专用的夏日装扮，八个部位各一件。
    internal static bool IsSummer(long item) => item is >=418500003 and <=418570003 && (item-418500003)%10000==0;

    // 1.6 的船锚自选盒与商城专属盒撞号，本版改用 490989700～490989707。
    internal static long WeaponBox(CharRow row,long box) => !Role(row) || !Enabled ? box : box switch
    {
        10307464 => 490989704,
        490012226 => 490989705,
        10313658 => 490989706,
        10316426 => 490989707,
        _ => box
    };

    // 礼盒产出：武器盒换成带船锚的版本，随机抽中的同模板武器换成船锚，守护者装扮整盒拒开、保留原盒。
    internal static void FitRewards(CharRow row,long box,List<GiftCatalog.Reward> rewards,bool random)
    {
        if(box is >=490989700 and <=490989707 && (!Role(row) || !Enabled))
            throw new System.IO.InvalidDataException("该礼盒仅限帝国骑士使用，原盒已保留。");
        if(rewards.Any(r=>IsSummer(r.Item)) && !Role(row))throw new System.IO.InvalidDataException("该装扮仅限帝国骑士使用。");
        if(!Role(row) || !Enabled)return;
        if(rewards.Any(r=>r.Kind=="avatar" && RejectAvatar(row,r.Item)))throw new System.IO.InvalidDataException(WrongAvatar);
        for(int i=0;i<rewards.Count;i++)
        {
            long item=WeaponBox(row,rewards[i].Item);
            if(random && item==rewards[i].Item && rewards[i].Kind=="equipment")item=Drop(row,item,rewards[i].Count);
            if(item!=rewards[i].Item)rewards[i]=rewards[i] with { Item=item };
        }
    }

    // 守护者装扮的骨架与帝国骑士不同，除光环与皮肤外一律不能穿。专用装扮也不给守护者穿。
    internal static bool RejectAvatar(CharRow row,long item) =>
        IsSummer(item) ? !Role(row) || !Enabled : Role(row) && GiftCatalog.AvatarSlot(item) is not (9 or 11);

    internal static IReadOnlyList<(int EquipSlot,uint ItemId)> WithLooks(CharRow row,IReadOnlyList<(int EquipSlot,uint ItemId)> gear)
    {
        if(!Role(row) || !Enabled)return gear;
        uint weapon=gear.FirstOrDefault(p=>p.EquipSlot==11).ItemId;
        var result=gear.ToList();
        foreach(var (part,id) in Looks)
        {
            if(part==10 && (weapon is 0 or uint.MaxValue || IsAnchor(weapon)))continue;
            if(result.Any(p=>p.EquipSlot==part))continue;
            if(result.Count>=255)return gear;
            result.Add((part,id));
        }
        return result;
    }

    internal static void FillSceneDefaults(CharRow row,Dictionary<int,uint> visual)
    {
        if(!Role(row) || !Enabled)return;
        foreach(var (part,id) in Looks)
            if(part!=10)visual.TryAdd(part,id);
    }

    // 职业定义、技能树、全部技能与船锚须由已启用的作品提供，缺一项就不开放。
    internal static void Register(JsonElement root) => installed=Complete(root);

    internal static bool Complete(JsonElement root)
    {
        if(!root.TryGetProperty("Packs",out var packs) || packs.ValueKind!=JsonValueKind.Array)return false;
        var need=Required();
        foreach(var pack in packs.EnumerateArray())
        {
            if(!pack.TryGetProperty("Enabled",out var on) || on.ValueKind!=JsonValueKind.True ||
                !pack.TryGetProperty("Files",out var files) || files.ValueKind!=JsonValueKind.Array)continue;
            foreach(var file in files.EnumerateArray())
                if(file.TryGetProperty("Path",out var path) && path.GetString() is {Length:>0} text)
                    need.Remove(text.Replace('\\','/'));
        }
        return need.Count==0;
    }

    internal static HashSet<string> Required()
    {
        var need=new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "pvf/character/knight/knight.chr","pvf/character/knight/knightcustomdata.chr",
            "pvf/clientonly/skilltree/knight_sp.co","merge/skill/knight.lst","merge/list/equipment.lst",
            "merge/list/passiveobject.lst","merge/string/character.chn.str","merge/string/skill.chn.str"
        };
        foreach(var skill in Data.Value.Skills)need.Add("pvf/skill/knight/m22_"+skill);
        foreach(var id in Data.Value.Anchors.Keys)need.Add($"pvf/equipment/character/imperialknight/weapon/anchor/{id}.equ");
        return need;
    }

    // 仅供自测：临时视资料已就绪，结束后还原。
    internal static T WithEnabled<T>(Func<T> run)
    {
        _=ModCatalog.Data;
        bool before=installed;
        try { installed=true; return run(); }
        finally { installed=before; }
    }
}
