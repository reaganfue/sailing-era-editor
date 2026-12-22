using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

// 同版設定可以共用，實例、狀態與數量一律在目前的 WorldCatalog 另查。
internal sealed record QuestUse(StoryNode Task,StoryNode Goal,bool Extra,int Group,StoryNode Subject,
    string Purpose,string Key,int Clause,int Term);

internal sealed record QuestExit(StoryNode Target,StoryNode? Step,string Place,string Action,string Need,
    string Check,string Evidence,string Contact="",bool Return=false,StoryCondition? Trigger=null)
{
    internal IEnumerable<int> ItemIds()
    {
        if (Trigger is not {Aligned:true} rule) yield break;
        for (int i=0;i<rule.Types.Length;i++)
            if (rule.Types[i]==5 && rule.SubjectId(i)>0) yield return rule.SubjectId(i);
    }
}

internal sealed class QuestBindings
{
    internal readonly ILookup<(StoryNode Task,StoryNode Goal),QuestUse> Steps;
    internal readonly ILookup<StoryNode,QuestUse> Subjects;

    internal QuestBindings(IEnumerable<StoryTask> tasks,Dictionary<int,StoryGoal> goals,StoryIndex graph)
    {
        IEnumerable<QuestUse> Read()
        {
            foreach (var t in tasks)
            foreach (bool extra in new[]{false,true})
            foreach (int id in extra?t.Extra:t.Objectives)
            {
                var task=StoryNode.Task(t);
                var step=StoryNode.Goal(t.Dynamic,id);
                var goal=goals.GetValueOrDefault(id);
                int group=goal?.Group??0;
                yield return new(task,step,extra,group,step,goal==null?"缺目標設定":"啟用、完成與數量","",0,0);
                if (goal==null) continue;
                foreach (var edge in graph.Out(step))
                {
                    if (edge.To.Kind is "條件" or "委託條件")
                    {
                        yield return new(task,step,extra,group,edge.To,edge.Candidate?"缺條件設定":"目標條件",
                            edge.To.Token,edge.Ordinal,0);
                        if (edge.Candidate) continue;
                        foreach (var term in graph.Out(edge.To).Where(e=>!e.Candidate))
                            yield return new(task,step,extra,group,term.To,term.Relation,edge.To.Token,edge.Ordinal,term.Ordinal);
                    }
                    else if (!edge.Candidate)
                        yield return new(task,step,extra,group,edge.To,edge.Relation,"",0,0);
                }
                if (goal.TraceType is 4 or 5 && goal.Trace is [>0 and var trace])
                    yield return new(task,step,extra,group,new(goal.TraceType==5?"線索":"藏寶圖",trace),"追蹤設定","",0,0);
            }
        }
        var rows=Read().ToArray();
        Steps=rows.ToLookup(u=>(u.Task,u.Goal));
        Subjects=rows.ToLookup(u=>u.Subject);
    }
}

internal sealed partial class WorldCatalog
{
    private static readonly Lazy<QuestBindings> FixedBindings=new(()=>
    {
        var s=DiscoveryCatalog.Current.Stories;
        return new(s.Tasks.Values,s.Goals,s.Links);
    });
    private QuestBindings? localBindings;

    internal QuestBindings? Bindings(bool local)=>!local?FixedBindings.Value:Local==null?null:
        localBindings??=new(Local.Tasks.Values,Local.Goals,Graph);

    internal IEnumerable<QuestUse> UsesOf(StoryNode subject)
    {
        foreach (var index in new[]{Bindings(false),Bindings(true)})
            if (index!=null)
                foreach (var use in index.Subjects[subject])
                    if (ResolveTask(use.Task.Id) is { } owner && StoryNode.Task(owner)==use.Task &&
                        Proofs.GetValueOrDefault(use.Task)?.Conflict!=true && Proofs.GetValueOrDefault(use.Goal)?.Conflict!=true)
                        yield return use;
    }

    internal IEnumerable<WorldVariable> GuideVariables(int level)
    {
        foreach (var value in Variables) yield return value;
        if (level!=2 || Frame!=null || Local==null) yield break;
        // 任務物品可能從未取得。只補顯示與反查入口，不新增任何持有或取得證據。
        var shown=Variables.Where(v=>v.Code=="V08").Select(v=>v.Id).ToHashSet();
        foreach (var index in new[]{Bindings(false),Bindings(true)})
            if (index!=null)
                foreach (var group in index.Subjects)
                {
                    var item=group.Key;
                    if (item.Kind!="物品" || !shown.Add(item.Id) || !UsesOf(item).Any()) continue;
                    yield return new("V08",item.Id,"任務物品 · 背包件數",GuideItem(item.Id),QuestHave(item.Id,false),
                        "任務設定與本槽背包對照","本槽變數目錄沒有獨立的物品列。下方列出任務用途，無法據此推定曾經取得或交付。");
                }
    }

    internal IEnumerable<string> VariableReferences(StoryNode root,StoryNode step)
    {
        if (Bindings(root.Kind=="委託") is not { } index) yield break;
        foreach (var use in index.Steps[(root,step)])
        {
            if (use.Subject==step || use.Subject.Kind is "條件" or "委託條件") continue;
            var owners=index.Subjects[use.Subject].Select(x=>$"{x.Task}／{x.Goal}").Distinct().ToArray();
            string key=use.Key==""?"":$"　{use.Key} 第 {use.Clause} 組第 {use.Term} 項";
            yield return $"變數反查　{use.Subject} · {use.Purpose}{key} → "+string.Join("、",owners);
        }
    }

    // 只向前走有明確方向的對話段。說話者相同、連號或同一港口都不能建立任務順序。
    private IEnumerable<StoryNode> FollowDialog(StoryNode entry)
    {
        var seen=new HashSet<StoryNode>();
        while (seen.Add(entry))
        {
            yield return entry;
            var next=Graph.Out(entry).Where(e=>!e.Candidate && e.Relation=="接續對話" &&
                e.To.Kind=="對話段").ToArray();
            if (next is not [var link] || link.Evidence is not ("" or "0" or "NoCondition")) yield break;
            entry=link.To;
        }
    }

    private IEnumerable<(StoryNode Source,StoryNode Condition,StoryNode Event)> NextEvents(StoryNode task)
    {
        var sources=new HashSet<StoryNode>{task};
        foreach (var step in Graph.Out(task).Where(e=>e.To.IsGoal && !e.Candidate).Select(e=>e.To))
        {
            sources.Add(step);
            foreach (var entry in QuestEndDialogs(step))
                sources.UnionWith(FollowDialog(entry));
        }
        foreach (var source in sources)
        foreach (var edge in Graph.In(source))
        {
            int type=source.Kind=="對話段"?4:source.IsTask?6:11;
            if (edge.From.Kind!="條件" || !PositiveQuestCondition(edge,type)) continue;
            foreach (var owner in Graph.In(edge.From).Where(e=>!e.Candidate &&
                e.From.Kind is "港口事件" or "設施事件" or "海域事件" or "一般事件"))
                yield return (source,edge.From,owner.From);
        }
    }

    private IEnumerable<StoryNode> EventResults(StoryNode trigger)
    {
        foreach (var start in Graph.Facts(trigger).Where(e=>!e.Candidate && e.From.Kind=="動作"))
        {
            if (TaskAcceptance(start)) yield return start.To;
            if (start.To.Kind!="對話段") continue;
            foreach (var dialog in FollowDialog(start.To))
            foreach (var output in Graph.Facts(dialog).Where(e=>!e.Candidate))
            {
                if (TaskAcceptance(output)) yield return output.To;
                if (output.From.Kind=="獎勵" && output.To.Kind=="人物" &&
                    DiscoveryCatalog.Current.Locations.People.GetValueOrDefault(output.To.Id)?.Companion==true)
                    yield return output.To;
            }
        }
    }

    private string EntryCheck(StoryNode task,StoryNode source,StoryNode trigger,string site)
    {
        string how=EventTiming(trigger,site);
        if (source.Kind=="對話段")
        {
            var steps=Graph.Out(task).Where(e=>e.To.IsGoal && !e.Candidate)
                .Where(e=>QuestEndDialogs(e.To).Any(start=>FollowDialog(start).Contains(source)))
                .Select(e=>e.To).Distinct().ToArray();
            if (steps is [var step] && Objective(step) is {Name.Length:>0} goal)
            {
                string link=QuestEndDialogs(step).Contains(source)?"的完成對話":"後的接續對話";
                return $"{how}若沒有反應，請核對「{goal.Name}」{link}（#{source.Id}）是否看完。";
            }
        }
        return $"{how}請另核對{source}的完成紀錄及其他事件條件。";
    }

    internal QuestExit[] NextQuests(StoryNode root,int level)
    {
        if (level!=2 || root.Kind is not ("任務" or "當局完成")) return [];
        var seen=new HashSet<StoryNode>();
        var pending=new Queue<StoryNode>();
        pending.Enqueue(new("任務",root.Id));
        var routes=new List<QuestExit>();
        while (pending.TryDequeue(out var current))
        {
            if (!seen.Add(current)) continue;
            routes.AddRange(NextAfter(current,pending));
        }
        return routes.Distinct().ToArray();
    }

    private IEnumerable<QuestExit> NextAfter(StoryNode task,Queue<StoryNode> pending)
    {
        bool listed=Proofs.GetValueOrDefault(new("當局完成",task.Id)) is {Done:true,Conflict:false};
        if (Proofs.GetValueOrDefault(task) is not {Done:true,Conflict:false} && !listed ||
            Definition(task) is not { } definition || Local?.Tasks.ContainsKey(task.Id)==true ||
            definition.Person?.Captain==true && definition.Role!=StoryHero) return [];
        var exits=new List<QuestExit>();
        var db=DiscoveryCatalog.Current;
        void Add(StoryNode target,string site,string condition,string evidence,string contact="",StoryCondition? trigger=null,
            string prior="")
        {
            if (target==task) return;
            if (listed) evidence="當局完成名單只有編號，以下是同號固定任務的候選路線。"+evidence;
            if (target.Kind=="人物")
            {
                if (Recruitment.State(this,target.Id).Kind is RecruitmentState.Joined or RecruitmentState.Departed) return;
                string person=db.Locations.People[target.Id].Title;
                string actionAt=site==""?"核對地點後查看":$"前往{site}查看";
                exits.Add(new(target,null,site,$"若尚未加入，{actionAt}{person}的加入對話。",
                    condition+"，另核對名冊與離隊紀錄。","交談後核對是否已持有這位夥伴。",evidence,person,Trigger:trigger));
                return;
            }
            if (Definition(target) is not { } other || Local?.Tasks.ContainsKey(target.Id)==true ||
                other.Person?.Captain==true && other.Role!=StoryHero) return;
            var state=Proofs.GetValueOrDefault(target);
            var completed=Proofs.GetValueOrDefault(new("當局完成",target.Id));
            if (state?.Conflict==true || completed?.Conflict==true ||
                Proofs.ContainsKey(new("當局任務",target.Id)))
            {
                exits.Add(new(target,null,"未確認",$"先核對「{other.Name}」的任務實例。","同號紀錄未能唯一配對。",
                    "核對進行中與完成名單。",evidence));
                return;
            }
            if (state?.Done==true || completed?.Done==true)
            {
                pending.Enqueue(target);
                return;
            }
            if (state?.Active==true)
            {
                var goals=CurrentGoals(target).ToArray();
                foreach (var next in goals)
                {
                    var guide=GuideStep(target,next,2);
                    var step=QuestStep(target,next,2);
                    exits.Add(new(target,next,step.Position,guide.Action,guide.Requirement+"　"+guide.Value,
                        guide.Completion,evidence+"　"+guide.Variable,step.Contact));
                }
                if (goals.Length==0)
                    exits.Add(new(target,null,"未確認",$"「{other.Name}」已接取，請查任務簿。","目前目標未確認。",
                        "核對哪個目標已啟用。",evidence));
                return;
            }
            var recruitment=Recruitment.ForTask(other).Where(link=>link.IsJoining &&
                (link.Hero==0 || link.Hero==StoryHero)).ToArray();
            if (recruitment.Length>0 && recruitment.All(link=>Recruitment.State(this,link.Role).Kind is
                RecruitmentState.Joined or RecruitmentState.Departed)) return;
            string action=site.Length==0?$"核對「{other.Name}」是否已接取，觸發位置未確認。":
                contact.Length>0?$"若尚未接取「{other.Name}」，到{site}找{contact}交談。":
                $"若尚未接取「{other.Name}」，到{site}核對接續事件。";
            exits.Add(new(target,null,site,prior+action,condition,"確認任務簿出現續篇及啟用目標。",evidence,contact,Trigger:trigger));
        }
        foreach (var stage in NextStage(task)) Add(stage.Target,stage.Place,stage.Need,stage.Evidence,stage.Contact);
        var last=LastSources(task);
        exits.AddRange(RelatedChecks(last));
        if (definition.Type!=1) exits.AddRange(ReturnToTask(task,last));
        foreach (var clue in ClueRoutes(task,last))
            if (!exits.Any(e=>e.Target==clue.Target && e.Step==clue.Step)) exits.Add(clue);
        foreach (var topic in NextTopics(last).Concat(ThroughCrewTopic(task,last)))
        {
            if (topic.Target.IsTask) Add(topic.Target,topic.Place,topic.Need,topic.Evidence,topic.Contact,topic.Trigger,topic.Action);
            else exits.Add(topic);
        }
        foreach (var link in RewardEvents(last))
        {
            if (link.Target.IsTask)
                Add(link.Target,link.Place,link.Need,link.Evidence,trigger:link.Trigger,prior:link.Action);
            else exits.Add(link);
        }
        // 同組同時讀前篇完成及末步對話，只列一次。多組只讀命中本路線的那一組。
        foreach (var (source,key,trigger) in NextEvents(task).OrderByDescending(x=>last.Contains(x.Source))
            .DistinctBy(x=>(x.Condition,x.Event)))
        {
            if (!db.Stories.Events.TryGetValue((trigger.Kind,trigger.Id),out var ev) ||
                !Applicable(key.Token) || Clause(key) is not { } rule) continue;
            bool terminal=last.Contains(source);
            if (!terminal && ev.Conditions.Length!=1) continue;
            string site=EventPlace(ev);
            string prior="";
            if (source.Kind=="對話段" && DialogEvents(source).ToArray() is [{Conditions:[var opening]} origin] &&
                Clause(new("條件",0,opening)) is {Aligned:true,Result:null} gate && gate.Types.Contains(33))
            {
                if (!ForHero(gate)) continue;
                prior=$"前置事件　{origin.Source} #{origin.Id}（{opening}） → ";
            }
            if (site=="" && Array.IndexOf(rule.Types,1) is >=0 and var area && rule.Amount[area]==0 &&
                rule.Param2[rule.Param2.Length==1?0:area]==0 &&
                db.Locations.Seas.TryGetValue(rule.SubjectId(area),out var sea)) site=sea+"（海域條件）";
            string need=EntryCheck(task,source,trigger,site)+TriggerNeeds(rule);
            string basis=$"{prior}{source} → {key}（第 {Array.IndexOf(ev.Conditions,key.Token)+1} 組） → {trigger}。"+Conditions(key.Token);
            var results=EventResults(trigger).Distinct().ToArray();
            foreach (var target in results) Add(target,site,need,basis+$" → {target}。",trigger:rule);
            if (terminal && results.Length==0 && EventFollowup(trigger,site,need,basis) is { } followup)
                exits.Add(followup with {Trigger=rule});
        }
        foreach (var link in Graph.Out(task).Where(e=>e.Relation=="接任務關聯" && !e.Candidate))
        {
            if (exits.Any(x=>x.Target==link.To)) continue;
            if (AcceptanceSite(link) is { } via)
                Add(link.To,via.Place,via.Need,via.Evidence,via.Contact,via.Trigger,via.Action);
            else Add(link.To,"","核對前置事件與接取對話。",link.Evidence);
        }
        return exits;
    }
}
