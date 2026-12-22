using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed partial class WorldCatalog
{
    private HashSet<StoryNode> ReviewSources(StoryNode root,int level)
    {
        if (level!=2 || root.Kind is not ("任務" or "當局完成") || !FinishedFixed(root.Id) ||
            Local?.Tasks.ContainsKey(root.Id)==true || Definition(new("任務",root.Id)) is not {Dynamic:false} task ||
            task.Person?.Captain==true && task.Role!=StoryHero) return [];
        return LastSources(StoryNode.Task(task));
    }

    // 分流段只作為查閱候選。跳過明確屬於其他主角的台詞，其他未知條件立即停止。
    private IEnumerable<StoryNode> ResolutionParts(HashSet<StoryNode> last)
    {
        var seen=new HashSet<StoryNode>();
        foreach (var source in last.Where(n=>n.Kind is "任務" or "對話段"))
        {
            if (source.IsTask) { yield return source; continue; }
            var part=source;
            bool include=true;
            while (seen.Add(part))
            {
                if (include) yield return part;
                if (Graph.Out(part).Where(e=>!e.Candidate && e.Relation=="接續對話").ToArray() is not [var next]) break;
                if (next.Evidence is "" or "0" or "NoCondition") include=true;
                else if (Clause(new("條件",0,next.Evidence)) is {Aligned:true,Types:[33],Amount:[1],Param2:[0],Result:null} hero)
                    include=ForHero(hero);
                else break;
                part=next.To;
            }
        }
    }

    private IEnumerable<(StoryNode Part,StoryNode Clue)> AwardedClues(HashSet<StoryNode> last)=>
        from part in ResolutionParts(last)
        from grant in Graph.Facts(part)
        where !grant.Candidate && grant.From.Kind=="獎勵" && grant.To.Kind=="線索"
        select (part,grant.To);

    internal IEnumerable<StoryNode> ResolutionClues(StoryNode root,int level)
    {
        var last=ReviewSources(root,level);
        return EndReferences(last).Where(r=>r.Target.Kind=="線索").Select(r=>r.Target)
            .Union(AwardedClues(last).Select(pair=>pair.Clue));
    }

    private IEnumerable<QuestExit> ClueRoutes(StoryNode task,HashSet<StoryNode> last)
    {
        var db=DiscoveryCatalog.Current;
        foreach (var (part,clue) in AwardedClues(last))
        {
            var key=new AtlasKey(AtlasKind.Clue,clue.Id);
            if (!db.Atlas.Entries.TryGetValue(key,out var item)) continue;
            string proof=$"{task} → "+(last.Contains(part)?"":"主角台詞分流候選 → ")+$"{part} → 獎勵{clue}。";
            string need=$"先核對{clue}「{item.Name}」。"+ResourceState(key);
            if (item.Target is {Kind:AtlasKind.Discovery} target &&
                db.Stories.DiscoveryGates.TryGetValue(target.Id,out var gate) && Applicable(gate.Key) &&
                db.Stories.Conditions[gate.Key] is {Types:[27],Param:[var id],Amount:[1],Param2:[0]} && id==clue.Id)
            {
                string dlc=gate.Dlc>0?GuideCondition(110,gate.Dlc,0,0,false,true):"";
                yield return new(new("發現物",target.Id),null,item.Detail,
                    $"取得線索後，依提示調查「{GuideAtlas(target.Kind,target.Id,"發現物")}」。",need+dlc,
                    "查看發現物圖鑑，領獎另查。",proof+$" → {gate.Key} → {target}。");
            }
            foreach (var use in FixedBindings.Value.Subjects[clue].Where(u=>u.Purpose=="追蹤設定" && !u.Extra))
            {
                var parent=use.Task;
                if (parent==task || FinishedFixed(parent.Id) || Local?.Tasks.ContainsKey(parent.Id)==true ||
                    Proofs.ContainsKey(new("當局任務",parent.Id)) || Proofs.GetValueOrDefault(parent)?.Conflict==true ||
                    Proofs.GetValueOrDefault(use.Goal)?.Conflict==true || Definition(parent) is not { } other ||
                    other.Person?.Captain==true && other.Role!=StoryHero ||
                    Objective(use.Goal) is not {Conditions:[var condition]} goal || !Applicable(condition)) continue;
                string basis=proof+$" → {use.Goal} 的追蹤線索 → {parent}。"+Conditions(condition);
                string settlement="";
                if (QuestEndDialogs(use.Goal) is [var finish] &&
                    DialogEvents(finish).ToArray() is [{Conditions:[var settle]} origin] && Applicable(settle))
                {
                    settlement="\n另查結算事件。"+TriggerNeeds(db.Stories.Conditions[settle]);
                    basis+=$"　{origin.Source} #{origin.Id} → {finish}。"+Conditions(settle);
                }
                var active=CurrentGoals(parent).ToArray();
                if (active.Length==0)
                    yield return new(parent,use.Goal,"",$"回查「{other.Name}」的「{goal.Name}」。",
                        need+TriggerNeeds(db.Stories.Conditions[condition])+settlement,
                        "先查目標是否啟用。追蹤線索不代表接取。",basis,Return:true);
                foreach (var current in active)
                {
                    var step=QuestStep(parent,current,2);
                    var guide=GuideStep(parent,current,2);
                    yield return new(parent,current,step.Position,$"回到「{other.Name}」。"+guide.Action,
                        guide.Requirement+"　"+guide.Value+"\n關聯線索另查。"+need+(current==use.Goal?settlement:""),
                        guide.Completion,basis,step.Contact,true);
                }
            }
        }
    }

    // 這裡只描述結算設定，沒有正向接取證據就不新增出口，也不把所有替代條件當作已走過。
    internal IEnumerable<string> ResolutionNotes(StoryNode root,int level)
    {
        var last=ReviewSources(root,level);
        foreach (var r in EndReferences(last).Where(r=>r.Target.Kind=="線索"))
            yield return $"{r.Target}「{r.Name}」　{ResourceState(new(AtlasKind.Clue,r.Target.Id))}"+
                $"條件 {r.Key} 引用本篇，開放或結清方向未確認。";
        var actions=DiscoveryCatalog.Current.Stories.Actions;
        foreach (var source in ResolutionParts(last))
        {
            var notes=new List<string>();
            foreach (var edge in Graph.Out(source).Where(e=>!e.Candidate))
            {
                if (edge.Relation is "任務獎勵" or "對話獎勵")
                    foreach (var grant in Graph.Out(edge.To).Where(e=>!e.Candidate))
                    {
                        int id=grant.To.Id;
                        if (grant.To.Kind=="物品") notes.Add($"獎勵{grant.To}「{GuideItem(id)}」");
                        if (grant.To.Kind=="人物") notes.Add($"獎勵{grant.To}「{GuidePerson(id)}」，在隊另查");
                        if (grant.To.Kind=="線索") notes.Add($"獎勵{grant.To}「{GuideAtlas(AtlasKind.Clue,id,"線索")}」"+
                            ResourceState(new(AtlasKind.Clue,id)));
                    }
                if (edge.Relation!="對話動作" || !actions.TryGetValue(edge.To.Token,out var action) ||
                    !int.TryParse(action.Args.FirstOrDefault(),out int subject) || subject<=0) continue;
                switch (action.Type)
                {
                    case 15 when action.Args.Length>1 && int.TryParse(action.Args[1],out int count) && count>0:
                        notes.Add($"消耗物品 #{subject}「{GuideItem(subject)}」× {count}"); break;
                    case 16: notes.Add($"查發現物 #{subject}「{GuideAtlas(AtlasKind.Discovery,subject,"發現物")}」"); break;
                    case 19 when action.Key=="GovHouseRewardTask_FunctionOpen":
                        notes.Add($"到行政設施核對懸賞是否開放（功能 #{subject}）"); break;
                    case 33: notes.Add($"查編年史 #{subject}"); break;
                }
            }
            if (notes.Count>0) yield return (last.Contains(source)?"":"主角分流候選　")+$"{source}　"+string.Join("、",notes);
        }
    }

    private static string EventPlace(StoryEvent ev)
    {
        var locations=DiscoveryCatalog.Current.Locations;
        if (ev.Source=="設施事件")
        {
            var enter=locations.FacilityEntrances.GetValueOrDefault(ev.Id);
            var leave=locations.FacilityExits.GetValueOrDefault(ev.Id);
            return enter!=null && leave!=null?"":string.Join("、",(enter??leave??[]).Distinct());
        }
        return string.Join("、",ev.Sites.Where(s=>!s.StartsWith("海域設定 #",StringComparison.Ordinal)));
    }

    // 同版存在名稱寫 Leave 卻掛進入欄的反例（#25308），時機只認實際掛接欄。
    internal static string EventTiming(StoryNode trigger,string site)
    {
        var locations=DiscoveryCatalog.Current.Locations;
        return trigger.Kind switch
        {
            "設施事件" when site!="" && locations.FacilityExits.ContainsKey(trigger.Id)=>
                "離開設施時查看是否出現對話，未確認需找指定人物。",
            "設施事件" when site!="" && locations.FacilityEntrances.ContainsKey(trigger.Id)=>
                "進入設施後查看是否出現對話，未確認需找指定人物。",
            "設施事件"=>"設施觸發時機未確認，請核對事件條件。",
            "港口事件" when site!=""=>"入港時查看是否出現事件。",
            "海域事件"=>"先核對海域與航行條件。",
            _=>"接取方式待確認。"
        };
    }

    // 只查任務獎勵和末步對話列出的獎勵。交付消耗、同名物品、在隊與領取是不同證據。
    private IEnumerable<QuestExit> RewardEvents(HashSet<StoryNode> last)
    {
        var stories=DiscoveryCatalog.Current.Stories;
        foreach (var source in last.Where(n=>n.Kind is "任務" or "對話段"))
        foreach (var gift in Graph.Out(source).Where(e=>!e.Candidate && e.Relation is "任務獎勵" or "對話獎勵"))
        foreach (var grant in Graph.Out(gift.To).Where(e=>!e.Candidate && e.To.Kind is "人物" or "物品"))
        {
            var subject=grant.To;
            bool person=subject.Kind=="人物";
            var references=from edge in Graph.In(subject)
                where edge.From.Kind=="條件" && Applicable(edge.From.Token) &&
                    (person?PositiveQuestCondition(edge,9):PositiveQuestCondition(edge,5) || PositiveQuestCondition(edge,113))
                from owner in Graph.In(edge.From)
                where !owner.Candidate && owner.From.Kind is "設施事件" or "一般事件" or "港口事件"
                group edge.From.Token by owner.From;
            foreach (var refs in references)
            {
                var trigger=refs.Key;
                if (!stories.Events.TryGetValue((trigger.Kind,trigger.Id),out var ev) ||
                    Graph.Facts(trigger).Where(e=>!e.Candidate && e.From.Kind=="動作" && e.To.Kind=="對話段")
                        .Select(e=>e.To).ToArray() is not [var entry]) continue;
                var parts=FollowDialog(entry).ToArray();
                if (parts.Any(last.Contains)) continue;
                var groups=ev.Conditions.Where(refs.Contains).Select(k=>stories.Conditions[k]).ToArray();
                if (groups.Length==0) continue;
                string site=EventPlace(ev);
                string proof=$"{source} → {gift.To} → {subject}（{grant.Evidence}） → {trigger}。"+
                    string.Join(" 或 ",groups.Select(g=>$"第 {Array.IndexOf(ev.Conditions,g.Key)+1} 組　"+Conditions(g.Key)))+
                    " → "+string.Join(" → ",parts);
                string needs=EventTiming(trigger,site)+string.Join("\n或　",groups.Select(TriggerNeeds));
                if (person)
                {
                    // 僅把明確接取新任務的組隊事件列為候選，避免把任務途中每次查名冊都當作起點。
                    if (!groups.All(g=>g.Types.Count(t=>t==9)>1)) continue;
                    foreach (var target in parts.SelectMany(Graph.Facts).Where(TaskAcceptance).Select(e=>e.To).Distinct())
                        yield return new(target,null,site,$"先核對獎勵夥伴{GuidePerson(subject.Id)}是否在隊。",
                            needs,"",proof+$" → 接受{target}。");
                    continue;
                }
                if (groups is not [var rule] || EventFollowup(trigger,site,needs,proof) is not { } route) continue;
                var main=ReturnToTask(last.Single(n=>n.IsTask),parts.ToHashSet())
                    .Where(e=>Definition(e.Target)?.Type==1).Select(e=>$"另查「{Definition(e.Target)?.Name}」的{e.Step}。");
                yield return route with {Action=$"若已取得「{GuideItem(subject.Id)}」，"+route.Action,
                    Need="物品關聯，任務完成不能證明已領取或事件先後。"+needs,
                    Check=route.Check+string.Join("",main.Distinct()),Trigger=rule};
            }
        }
    }
}
