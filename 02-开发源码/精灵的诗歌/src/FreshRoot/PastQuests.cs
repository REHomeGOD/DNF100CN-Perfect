using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
namespace FreshRoot;
public static class PastQuests
{
    public sealed record Definition(uint Id,int Level,string Job,int Grow,int Awakening,bool Epic,uint Parent,uint[] Children,uint[][] Required,uint[] Collisions,int[][] Targets,int[][] NonTargets,int[][] Answers);
    private static readonly Lazy<Definition[]> Data=new(()=>{using var s=typeof(PastQuests).Assembly.GetManifestResourceStream("FreshRoot.past-quests.json");return JsonSerializer.Deserialize<Definition[]>(s);});
    // Preserve the first match for acceptance, even if an imported table repeats an ID.
    private static readonly Lazy<Dictionary<uint,Definition>> ById = new(() =>
    {
        var index = new Dictionary<uint,Definition>(Data.Value.Length);
        foreach (var q in Data.Value) index.TryAdd(q.Id,q);
        return index;
    });
    private static Dictionary<uint,Definition> UniqueDefinitions()
    {
        var index = ById.Value;
        // Planning and retention require unique IDs. Keep ToDictionary's duplicate-key error.
        return index.Count == Data.Value.Length ? index : Data.Value.ToDictionary(q=>q.Id);
    }
    private static readonly Lazy<Definition[]> AnswerQuests = new(() =>
        Data.Value.Where(d=>d.Answers?.Length!=0).ToArray());
    private static readonly string[] Jobs={"swordman","fighter","gunner","mage","priest","at gunner","thief","at fighter","at mage","demonic swordman","creator mage","at swordman","knight","demonic lancer","at priest","gun blader"};
    private static bool CharacterMatches(Definition q,CharRow row)
    {
        // Exact historical match for ordinary story entries. Northmyre
        // has its own class-wide scripts after the first awakening.
        bool Target(int[] t)=>t.Length==3&&t[0]==row.Job&&(t[1]<0||t[1]==(CharStore.GetGrowType(row)&15))&&(t[2]<0||t[2]==(CharStore.GetGrowType(row)>>4));
        return (q.Targets.Length==0||q.Targets.Any(Target)||ModCareers.AddedQuestTarget(row.Job,CharStore.GetGrowType(row)&15,q.Id))&&!q.NonTargets.Any(Target)&&(q.Job==""||q.Job=="all"||(row.Job>=0&&row.Job<Jobs.Length&&q.Job==Jobs[row.Job]))&&(q.Grow<0||q.Grow==(CharStore.GetGrowType(row)&15))&&(q.Awakening<0||q.Awakening==(CharStore.GetGrowType(row)>>4));
    }
    private static bool MatchesForPlay(Definition q, CharRow row) =>
        QuestCatalog.NorthmyreChoice(q.Id) ? QuestCatalog.CharacterEligible(row,q.Id) : CharacterMatches(q,row);
    public static bool CanAcceptKnownQuest(CharRow row,uint id)
    {
        if(!ById.Value.TryGetValue(id,out var q))return true;
        var flags=CharStore.GetCompletedQuests(row).ToHashSet();
        return q.Level<=row.Level&&MatchesForPlay(q,row)&&!q.Collisions.Any(flags.Contains)&&
            !q.Answers.Any(a=>a.Length==2&&AnswerQuests.Value.Any(d=>flags.Contains(d.Id)&&d.Answers.Any(b=>b.Length==2&&a[0]==b[0]&&a[1]!=b[1])));
    }
    public static uint[] RetainedActive(CharRow row,IEnumerable<uint> completed)
    {
        var flags=completed.ToHashSet();var all=UniqueDefinitions();
        return CharStore.GetAcceptedQuests(row).Where(id=>!flags.Contains(id)&&(!all.TryGetValue(id,out var q)||(MatchesForPlay(q,row)&&!q.Collisions.Any(flags.Contains)&&
            !q.Answers.Any(a=>a.Length==2&&AnswerQuests.Value.Any(d=>flags.Contains(d.Id)&&d.Answers.Any(b=>b.Length==2&&a[0]==b[0]&&a[1]!=b[1])))))).Distinct().ToArray();
    }
    // 诺斯玛尔的职业分支随剧情一觉。独立觉醒任务和二、三觉仍走各自的条件。
    internal static bool StoryAwakening(CharRow row,uint id)
    {
        if (!QuestCatalog.NorthmyreChoice(id) || QuestCatalog.Awakening(id)!=1 ||
            !QuestCatalog.CharacterEligible(row,id) || !ById.Value.TryGetValue(id,out var q) ||
            !q.Epic || q.Level>=row.Level) return false;
        byte grow=CharStore.GetGrowType(row);
        return (grow>>4)>0 || (AwakeningProfiles.Get(row.Job,grow&15,1) is {} profile &&
            row.Level>=profile.MinLevel);
    }
    public static uint[] Plan(CharRow row)
    {
        var before=CharStore.GetCompletedQuests(row).ToHashSet();var flags=before.ToHashSet();var active=CharStore.GetAcceptedQuests(row).ToHashSet();var all=UniqueDefinitions();
        bool Match(Definition q) => q.Level < row.Level && !LevelStory.ExcludedFromSkip(q.Id)
            && (QuestCatalog.Awakening(q.Id)==0 || StoryAwakening(row,q.Id)) && MatchesForPlay(q,row)
            && BladeSongRestrictions.CanAcceptQuest(row,q.Id);
        bool Tree(Definition q,HashSet<uint> pending,HashSet<uint> visiting)
        {
            // 3427 accepts one of 79 alternatives after 3356. The old
            // collision arrays omit later branches. Do not complete
            // a different variant over a saved or active one.
            if (QuestCatalog.NorthmyreChoice(q.Id) &&
                (flags.Any(QuestCatalog.NorthmyreChoice) || pending.Any(QuestCatalog.NorthmyreChoice) ||
                 active.Any(id => id != q.Id && QuestCatalog.NorthmyreChoice(id)))) return false;
            if(FactionQuests.Handles(q.Id) || !Match(q) || q.Answers.Length != 0 || !visiting.Add(q.Id)
                || q.Collisions.Any(id=>flags.Contains(id)||pending.Contains(id)||active.Contains(id))
                || q.Required.Length>0 && !q.Required.Any(g=>g.Length>0 && g.All(id=>flags.Contains(id)||pending.Contains(id))))
                return false;
            foreach(uint id in q.Children)
            {
                if(flags.Contains(id)||pending.Contains(id))continue;
                if(!all.TryGetValue(id,out var child)||child.Parent!=q.Id||!Tree(child,pending,visiting))return false;
            }
            visiting.Remove(q.Id);
            pending.Add(q.Id);
            return true;
        }
        bool changed;do{changed=false;foreach(var q in Data.Value){if(flags.Contains(q.Id)||(q.Parent!=0&&!flags.Contains(q.Parent))||(!q.Epic&&q.Parent==0))continue;var pending=new HashSet<uint>();if(!Tree(q,pending,new()))continue;flags.UnionWith(pending);changed|=pending.Count>0;}}while(changed);
        return flags.Except(before).Order().ToArray();
    }
}
public sealed partial class CharStore
{
    public CharRow SkipPastQuests(CharRow expected,uint[] ids)
    {
        var previous=GetCompletedQuests(expected).ToHashSet();
        var added=ids.Where(id=>!previous.Contains(id)).ToHashSet();
        if(added.Count==0)return expected;
        var done=previous.Concat(added).ToHashSet();
        foreach(uint id in added)
        {
            uint flag=LevelStory.SceneFlag(id);
            if(flag!=0)done.Add(flag);
        }
        byte grow=GetGrowType(expected);
        var stories=added.Where(id=>QuestCatalog.Awakening(id)!=0).ToArray();
        if(stories.Length!=0 && (stories.Length!=1 || !done.Contains(3356u) ||
           done.Count(QuestCatalog.NorthmyreChoice)!=1 || !PastQuests.StoryAwakening(expected,stories[0])))return null;
        var active=PastQuests.RetainedActive(expected,done).ToList();
        active.RemoveAll(id=>EpicQuests.IsSubOfCompletedParent(id,done));
        EpicQuests.AddNextSteps(active,done);
        string state=expected.StateJson;
        var carry=LevelStory.CarryForward(expected,done,added);
        if(!AddQuestItems(expected,GetInventory(expected),carry,ref state))return null;
        var root=JsonNode.Parse(state)!.AsObject();
        if(stories.Length==1 && (grow>>4)==0)
        {
            var profile=AwakeningProfiles.Get(expected.Job,grow&15,1);
            active.RemoveAll(id=>profile.Quests.Contains(id) && !QuestCatalog.NorthmyreChoice(id));
            byte next=(byte)(grow|0x10);
            GrantGrowthSkills(root,expected.Job,grow,expected.Level,next,expected.Level);
            root["grow_type"]=next;
        }
        foreach(string name in new[]{"npc_quest_ready","epic_hunt_counts","quest_hunt_ready","wisdom_map_ready","quest_clear_counts"})
            if(root[name] is JsonObject values)
                foreach(uint id in added)values.Remove(id.ToString());
        if(added.Contains(BoardAirshipQuest))root.Remove("quest_airship_used");
        state=WithCompletedQuests(WithAcceptedQuests(root.ToJsonString(),active),done.Order().ToArray());
        return CommitCharacterState(expected,state);
    }
}
