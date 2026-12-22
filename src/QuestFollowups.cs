using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed partial class WorldCatalog
{
    private sealed record TavernStage(CrewMeeting Topic,int Threshold,StoryNode Task,int End);
    private static readonly Lazy<TavernStage[]> stages=new(ReadStages);

    // 循開場的接續段找唯一接取動作。段間有主角台詞等分流，只用於辨識話題，不推定已觸發。
    private static TavernStage[] ReadStages()
    {
        var db=DiscoveryCatalog.Current;
        var graph=db.Stories.Links;
        var thresholds=db.TavernThresholds;
        if (thresholds.Count!=3) return [];
        var meetings=db.Locations.Meetings.Values.SelectMany(a=>a).ToLookup(m=>(m.Port,m.Npc,m.Role,m.Topic));
        var stages=new List<TavernStage>();
        foreach (var topic in meetings)
        {
            if (topic.Where(m=>m.Phase=="開場").ToArray() is not [var m] ||
                topic.Where(t=>t.Phase.Contains("結束")).Select(t=>t.Entry).Distinct().ToArray() is not [var end] ||
                db.Locations.People.GetValueOrDefault(m.Role)?.Type!=2 || !WorldPorts.Locations.ContainsKey(m.Port) ||
                m.Open is not [var key] || !m.End.Any(k=>db.Stories.Conditions.GetValueOrDefault(k) is {Aligned:true}) ||
                db.Stories.Conditions.GetValueOrDefault(key) is not {Aligned:true,Result:null} rule) continue;
            int i=Array.IndexOf(rule.Types,41);
            if (i<0 || rule.Param[i]!=m.Role || !thresholds.Any(t=>t==rule.Amount[i]) ||
                rule.Param2.Length!=rule.Types.Length || rule.Param2[i]!=1) continue;
            var tasks=new HashSet<StoryNode>();
            var seen=new HashSet<StoryNode>();
            var part=new StoryNode("對話段",m.Entry);
            while (seen.Add(part))
            {
                tasks.UnionWith(graph.Facts(part).Where(TaskAcceptance).Select(e=>e.To));
                if (graph.Out(part).Where(e=>!e.Candidate && e.Relation=="接續對話").ToArray() is not [var link]) break;
                part=link.To;
            }
            if (tasks.Count==1) stages.Add(new(m,(int)rule.Amount[i],tasks.Single(),end));
        }
        return stages.GroupBy(s=>(s.Topic.Port,s.Topic.Npc,s.Topic.Role))
            .Where(g=>thresholds.All(t=>g.Any(s=>s.Threshold==t))).SelectMany(g=>g).ToArray();
    }

    private bool ForHero(StoryCondition rule)=>Enumerable.Range(0,rule.Types.Length)
        .Where(i=>rule.Types[i]==33).All(i=>rule.Amount[i]==1 && rule.Param2[rule.Param2.Length==1?0:i]==0 &&
            rule.Param[i]==StoryHero);

    private bool Applicable(string key)=>Clause(new("條件",0,key)) is {Aligned:true,Result:null} rule && ForHero(rule);
    private IEnumerable<TavernStage> Stages(StoryNode task)=>stages.Value.Where(s=>s.Task==task && Applicable(s.Topic.Open[0]));

    private string Conditions(string key)=>string.Join("　",CheckGroup(new("條件",0,key),null).Select(t=>t.Text));
    private string TopicEvidence(CrewMeeting m)
    {
        string appearance=string.Join(" 或 ",m.Appearance.Where(Applicable).Select(Conditions));
        return $"話題 #{m.Topic}，開場 #{m.Entry}。"+(appearance.Length>0?"出現條件　"+appearance+"。":"")+
            "開放條件　"+string.Join(" 或 ",m.Open.Where(Applicable).Select(k=>k+"　"+Conditions(k)));
    }

    private string StageNeeds(CrewMeeting m)
    {
        string Read(string key)=>Clause(new("條件",0,key)) is { } rule?TriggerNeeds(rule):"未讀到條件。";
        string appear=string.Join(" 或 ",m.Appearance.Where(Applicable).Select(Read));
        return (appear==""?"人物出現條件未確認。":"人物出現　"+appear)+"話題開放　"+Read(m.Open[0]);
    }

    private IEnumerable<QuestExit> NextStage(StoryNode task)
    {
        foreach (var current in Stages(task))
        {
            var db=DiscoveryCatalog.Current;
            int threshold=db.TavernThresholds.FirstOrDefault(t=>t>current.Threshold);
            foreach (var next in stages.Value.Where(t=>t.Threshold==threshold && t.Topic.Role==current.Topic.Role &&
                t.Topic.Npc==current.Topic.Npc && t.Topic.Port==current.Topic.Port && Applicable(t.Topic.Open[0])))
            {
                var m=next.Topic;
                var port=WorldPorts.Locations[m.Port];
                string person=db.Locations.People[m.Role].Title;
                var state=People.FirstOrDefault(p=>p.Person.Id==m.Role && p.Person.Port==m.Port);
                string gap=state is {HasFavor:true} ? state.Person.Favor<threshold?
                    $"目前 {state.Person.Favor}，還差 {threshold-state.Person.Favor}。":$"目前 {state.Person.Favor}，已達門檻。":"目前好感未讀。";
                yield return new(next.Task,null,$"{port.Name} · {port.Pub}","",
                    $"好感需 {threshold}，{gap}"+StageNeeds(m),
                    "交談後核對任務簿。",$"{task} → 好感 {current.Threshold} → {threshold}，下一階候選。"+
                    TopicEvidence(m)+$" → 接受{next.Task}。段間分流待核對。",person);
            }
        }
    }

    private HashSet<StoryNode> LastSources(StoryNode task)
    {
        var result=new HashSet<StoryNode>{task};
        if (Definition(task)?.Objectives.LastOrDefault() is >0 and var id)
        {
            var last=new StoryNode("目標",id);
            result.Add(last);
            foreach (var entry in QuestEndDialogs(last)) result.UnionWith(FollowDialog(entry));
        }
        return result;
    }

    private string TriggerNeeds(StoryCondition group)
    {
        var notes=new List<string>();
        for (int i=0;i<group.Types.Length;i++)
        {
            int type=group.Types[i],id=group.SubjectId(i);
            long p=group.Param[i],n=group.Amount[i],q=group.Param2[group.Param2.Length==1?0:i];
            switch (type)
            {
                case 33: case 41: break; // 已分流，酒館門檻另算差額
                case 19: notes.Add($"航行天數參數 {p}，起算點與是否達標未確認。"); break;
                case 15: notes.Add($"月份參數 {p} 至 {n}，目前"+(StoryDate is { } date?$"{date.Month} 月。":"月份未讀。")); break;
                case 5 when id>0 && n>0 && q==0:
                    bool cargo=SaveFile.CargoCategory(id)!="";
                    string stock=QuestHave(id,cargo) is long count?$"現有 {count} 件，差 {Math.Max(0,n-count)} 件":"件數未讀";
                    notes.Add($"{GuideItem(id)}設定 {n} 件，{(cargo?"船艙":"背包")}{stock}。取得紀錄另查。");
                    break;
                case 113 when id>0 && n==1 && q==0:
                    notes.Add($"查「{GuideItem(id)}」的取得紀錄，{(Frame!=null?"取得歷史未讀":QuestItemHistory(id))}。");
                    break;
                case 25 when WorldPorts.Locations.ContainsKey(id) && q==0:
                    notes.Add($"{WorldPorts.Name(id)}港口狀態參數 {n}，實際狀態待核對。");
                    break;
                case 6 when n==1 && q==0: notes.Add(CompletionNote(id)); break;
                case 4 when n==1 && q==0: notes.Add(DialogNeed(id)); break;
                case 26 when id>0 && Objective(new("目標",id)) is { } goal:
                    notes.Add($"核對目標 #{id}「{goal.Name}」的啟用狀態（參數 {n}／{q}，方向未確認）。"); break;
                case 34 when id>0: notes.Add(GuideCondition(type,p,n,q,false,true)); break;
                case 4 when n==0 && q==0: notes.Add($"對話 #{id} 旗標 0，含意待核對。"); break;
                case 110: notes.Add(GuideCondition(type,p,n,q,false,true)); break;
                case 1 when id>0: notes.Add(GuideCondition(type,p,n,q,false,true)); break;
                case 22 when p is 107 or 110 or 119 && id>0 && q==1:
                    notes.Add(QuestDutyInstruction((int)p,id)+QuestDuty(id)); break;
                case 22 when p is 107 or 110 or 119 && id>0 && q==0:
                    notes.Add("派任旗標 0，方向未確認，請核對職務設定「"+
                        QuestDutyInstruction((int)p,id).TrimEnd('。')+"」。"+QuestDuty(id)); break;
                case 61 when p==1 && n==1 && id>0: notes.Add($"核對{WorldPorts.Name(id)}的港口圖鑑。"); break;
                case 9 when n==1 && q==0: notes.Add(GuideCondition(type,p,n,q,false,true)); break;
                case 64 when id>0 && n>0 && q==0:
                    int? level=Frame!=null?Frame.Roles.FirstOrDefault(r=>r.Id==id)?.Level:Members.GetValueOrDefault(id)?.Role.Level;
                    notes.Add($"{GuidePerson(id)}等級參數 {n}，"+(level is int now?
                        $"目前 {now} 級，相差 {Math.Max(0,n-now)} 級。":"目前等級未讀。"));
                    break;
                default: notes.Add($"{StoryCondition.Label(type)}（{p}／{n}／{q}）待核對。"); break;
            }
        }
        return string.Join("",notes);
    }

    private string CompletionNote(int id)
    {
        var task=new StoryNode("任務",id);
        string status=Local?.Tasks.ContainsKey(id)==true?"同號待核對":FinishedFixed(id)?"有完成紀錄":
            Proofs.GetValueOrDefault(task) is {Conflict:false,Active:true,Done:false}?"尚未完成":"未讀";
        return $"「{Definition(task)?.Name}」#{id} {status}。";
    }

    // 回查不走接取佇列。共用對話只回查主線，或有接取動作指向本任務的上游支線。
    private IEnumerable<QuestExit> ReturnToTask(StoryNode task,HashSet<StoryNode> sources)
    {
        foreach (var source in sources.Where(n=>n==task || n.Kind=="對話段"))
        foreach (var use in FixedBindings.Value.Subjects[source])
        {
            var target=use.Task;
            int i=use.Term-1;
            if (i<0 || target==task || use.Extra || !Applicable(use.Key) ||
                Clause(new("條件",0,use.Key)) is not { } rule || rule.Types[i]!=(source==task?6:4) ||
                rule.Amount[i]!=1 || rule.Param2[rule.Param2.Length==1?0:i]!=0 ||
                Definition(target) is not { } parent ||
                source!=task && parent.Type!=1 && !Graph.Out(target).Any(e=>!e.Candidate &&
                    e.Relation=="接任務關聯" && e.To==task) ||
                parent.Person?.Captain==true && parent.Role!=StoryHero ||
                Local?.Tasks.ContainsKey(target.Id)==true || Proofs.ContainsKey(new("當局任務",target.Id)) ||
                Proofs.GetValueOrDefault(target)?.Conflict==true || Proofs.GetValueOrDefault(use.Goal)?.Conflict==true ||
                FinishedFixed(target.Id) || Objective(use.Goal) is not { } goal) continue;
            string link=source==task?"讀取任務完成狀態":"共同完成對話，不能推定已接關聯任務";
            string basis=$"{link}　{source} → {use.Key} → {use.Goal} → {target}。"+Conditions(use.Key);
            string need=TriggerNeeds(rule);
            var goals=CurrentGoals(target).ToArray();
            if (goals.Length==0)
            {
                string where=goal.Port>0?WorldPorts.Name(goal.Port):"";
                yield return new(target,use.Goal,where,$"回查「{parent.Name}」的「{goal.Name}」，先核對任務簿。",
                    need+"當前步驟未確認。","比對目標是否已啟用或結算。",basis,Return:true);
            }
            foreach (var current in goals)
            {
                var plan=QuestStep(target,current,2);
                var guide=GuideStep(target,current,2);
                yield return new(target,current,plan.Position,$"回到「{parent.Name}」。"+guide.Action,
                    need+guide.Requirement+"　"+guide.Value,guide.Completion,basis+"　"+guide.Variable,plan.Contact,true);
            }
        }
    }

    // 話題開放鍵並非事件圖的擁有者，直接反查同版條件表，保留命中的組別。
    private static readonly Lazy<ILookup<int,(CrewMeeting Meeting,string Key)>> topicsByDialog=new(()=>
    {
        var db=DiscoveryCatalog.Current;
        return (from m in db.Locations.Meetings.Values.SelectMany(a=>a)
                where m.Phase.StartsWith("開場",StringComparison.Ordinal)
                from key in m.Open
                let rule=db.Stories.Conditions.GetValueOrDefault(key)
                where rule is {Aligned:true,Result:null}
                from i in Enumerable.Range(0,rule.Types.Length)
                where rule.Types[i]==4 && rule.Amount[i]==1 && rule.Param2[rule.Param2.Length==1?0:i]==0
                select (Id:rule.SubjectId(i),m,key)).ToLookup(t=>t.Id,t=>(t.m,t.key));
    });

    private IEnumerable<StoryEvent> DialogEvents(StoryNode part)
    {
        var events=DiscoveryCatalog.Current.Stories.Events;
        foreach (var action in Graph.In(part).Where(e=>!e.Candidate && e.From.Kind=="動作"))
        foreach (var parent in Graph.In(action.From).Where(e=>!e.Candidate))
            if (events.TryGetValue((parent.From.Kind,parent.From.Id),out var ev)) yield return ev;
    }

    private IEnumerable<QuestExit> ThroughCrewTopic(StoryNode task,HashSet<StoryNode> last)
    {
        var locations=DiscoveryCatalog.Current.Locations;
        foreach (var topic in locations.CrewTopics)
        {
            if (!Applicable(topic.Key) || Clause(new("條件",0,topic.Key)) is not { } rule ||
                !Enumerable.Range(0,rule.Types.Length).Any(i=>rule.Types[i]==6 && rule.Param[i]==task.Id &&
                    rule.Amount[i]==1 && rule.Param2[rule.Param2.Length==1?0:i]==0) ||
                !locations.People.TryGetValue(topic.Role,out var person)) continue;
            // 同名任務的話題條件沒有主角，必須從該任務末段的觸發事件確認路線。
            var gates=last.Where(n=>n.Kind=="對話段").SelectMany(DialogEvents).SelectMany(e=>e.Conditions).Distinct().ToArray();
            if (gates is not [var gate] || !Applicable(gate) ||
                Clause(new("條件",0,gate))?.Types.Contains(33)!=true) continue;
            foreach (var next in NextTopics([new("對話段",topic.Entry)]).Where(t=>t.Target.IsTask))
                yield return next with {
                    Action=$"先確認{person.Title}的同行話題已看完，再核對下一站。",
                    Need=$"先查同行話題（地點未確認）。{TriggerNeeds(rule)}\n再查接取話題。{next.Need}",
                    Evidence=$"{gate} → {task} → {topic.Key}（話題 #{topic.Topic}，對話 #{topic.Entry}）。"+
                        Conditions(topic.Key)+" → "+next.Evidence};
        }
    }

    private IEnumerable<QuestExit> NextTopics(HashSet<StoryNode> sources)
    {
        var db=DiscoveryCatalog.Current;
        foreach (var (m,key) in sources.Where(n=>n.Kind=="對話段").SelectMany(n=>topicsByDialog.Value[n.Id]).Distinct())
        {
            var node=new StoryNode("條件",0,key);
            if (!Applicable(key) || Clause(node) is not { } rule || rule.Types.Contains(41) ||
                !WorldPorts.Locations.TryGetValue(m.Port,out var port)) continue;
            string contact=db.Locations.People.GetValueOrDefault(m.Role)?.Title??"";
            string place=MeetingPlace(m,port);
            var entry=new StoryNode("對話段",m.Entry);
            var tasks=FollowDialog(entry).SelectMany(Graph.Facts).Where(TaskAcceptance).Select(e=>e.To).Distinct().ToArray();
            string basis=$"話題 #{m.Topic} → {entry}，開放組 {key}。"+Conditions(key);
            string need=TriggerNeeds(rule)+"人物是否出現及對話分流另查。";
            if (tasks.Length==0)
                yield return new(entry,null,place,$"到{place}核對{contact}的後續話題。",need,
                    "查看對話有無出現，尚未確認新任務。",basis,contact,Trigger:rule);
            foreach (var target in tasks)
                yield return new(target,null,place,"",need,"",basis+$" → 接受{target}。",contact,Trigger:rule);
        }
    }

    private QuestExit? EventFollowup(StoryNode trigger,string site,string need,string evidence)
    {
        var stories=DiscoveryCatalog.Current.Stories;
        if (trigger.Kind=="海域事件" && stories.Events.TryGetValue((trigger.Kind,trigger.Id),out var ev) &&
            stories.Actions.GetValueOrDefault(ev.Action) is {Type:4} battle)
            return new(trigger,null,site,"核對海域戰鬥事件，尚未確認能否接取任務。",need,
                "查戰鬥是否出現，戰後再核對任務簿。",evidence+$" → {battle.Caption}。");
        var talks=Graph.Facts(trigger).Where(e=>!e.Candidate && e.From.Kind=="動作" && e.To.Kind=="對話段")
            .Select(e=>e.To).Distinct().ToArray();
        if (talks is not [var entry]) return null;
        var rewards=FollowDialog(entry).SelectMany(Graph.Facts)
            .Where(e=>!e.Candidate && e.From.Kind=="獎勵" && e.To.Kind=="物品")
            .Select(e=>$"{GuideItem(e.To.Id)} #{e.To.Id}").Distinct().ToArray();
        string reward=rewards.Length>0?"獎勵設定　"+string.Join("、",rewards)+"。":"";
        string where=site==""?"依條件":$"到{site}";
        return new(trigger,null,site,$"{where}核對後續事件（{entry}）。",need,
            "查看事件對話與獎勵紀錄，尚未確認新任務。",evidence+$" → {entry}。"+reward);
    }

    // 限定收尾所指的範圍。同一張懸賞或同一組好感任務結束後，仍可能被另一條故事引用。
    internal string QuestEnding(StoryNode root,int level)
    {
        if (level!=2 || root.Kind is not ("任務" or "當局完成") ||
            Local?.Tasks.ContainsKey(root.Id)==true || !FinishedFixed(root.Id) ||
            Definition(new("任務",root.Id)) is not {Dynamic:false} task) return "";
        string prefix=root.Kind=="當局完成"?"僅依完成編號對照同號設定。":"";
        if (task.Type==3 && task.Objectives.LastOrDefault() is >0 and var last &&
            Objective(new("目標",last)) is {Conditions:[var key]} &&
            Clause(new("條件",0,key)) is {Types:[37],Param:[4],Amount:[var id],Param2:[0],Result:null} && id==task.Id)
            return prefix+$"本張懸賞到此結束。末步 #{last} 提交的是本單 #{id}。其他任務與領獎紀錄須另查。";
        foreach (var stage in Stages(StoryNode.Task(task)))
            if (stage.Threshold==DiscoveryCatalog.Current.TavernThresholds.Last())
                return prefix+$"酒館好感任務末階（{stage.Threshold}）。本組三階到此結束。請另核對話題 #{stage.Topic.Topic} 的結束對話 #{stage.End} 與其他支線。";
        if (task.Type==1 && task.Role==StoryHero && task.Person?.Captain==true)
        {
            var chapters=DiscoveryCatalog.Current.Stories.Tasks.Values.Where(t=>t.Type==1 && t.Role==task.Role)
                .Select(t=>t.Chapter).ToArray();
            string[] order=["一","二","三","四"];
            if (chapters.Length==4 && order.All(n=>chapters.Count(c=>c.Contains("第"+n) || c.Contains("其"+n))==1) &&
                (task.Chapter.Contains("第四") || task.Chapter.Contains("其四")))
                return prefix+$"本版主線末章　{task.Chapter}。此主角共四章，結局播放和其他支線另查。";
        }
        foreach (var link in Recruitment.ForTask(task))
            if (link.Kind==RecruitmentKind.Joining && link.Goal>0 && link.Goal==task.Objectives.LastOrDefault() &&
                (link.Hero==0 || link.Hero==StoryHero))
                return prefix+$"招募線結算　{GuidePerson(link.Role)}。請核對名冊（{Recruitment.State(this,link.Role).Label}），其他任務另查。"+link.Evidence;
        return "";
    }

    private bool FinishedFixed(int id)=>
        Proofs.GetValueOrDefault(new("任務",id)) is {Done:true,Conflict:false} ||
        Proofs.GetValueOrDefault(new("當局完成",id)) is {Done:true,Conflict:false};
}
