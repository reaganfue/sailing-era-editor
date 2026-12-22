using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static WorldPorts.Place[] QuestPorts(WorldCatalog catalog,StoryTask? task,int level)
    {
        if (task==null) return [];
        var goals=level==2?task.GoalIds.Select(id=>StoryNode.Goal(task.Dynamic,id)):
            catalog.CurrentGoals(StoryNode.Task(task));
        return goals.Select(g=>catalog.Objective(g)?.Port??0).Append(task.Port).Distinct()
            .Where(WorldPorts.Locations.ContainsKey).Select(p=>WorldPorts.Locations[p]).ToArray();
    }

    private static WorldPorts.Place[] QuestBranchPorts(WorldCatalog catalog,StoryEdge[] path)
    {
        // 參照同一路徑自己的目標。若分支沒有目標港口，讓它留在「全部」。
        var goal=path.Select(edge=>edge.To).LastOrDefault(node=>node.IsGoal);
        return catalog.Objective(goal) is {Port:>0} target &&
            WorldPorts.Locations.TryGetValue(target.Port,out var port)?[port]:[];
    }

    private static void PopulateTasks(List<WorldItem>[] groups,List<WorldItem> branches,WorldCatalog c,int hero,int level)
    {
        var s=DiscoveryCatalog.Current.Stories;
        var journal=c.Journal.Where(e=>e.TaskData!=null).ToDictionary(e=>e.Id);
        var paired=new HashSet<(bool Dynamic,int Id)>();
        void AddTask(StoryTask? task,DiscoveryEntry? record,CalendarActivity? guild=null)
        {
            int id=task?.Id??record?.Id??guild!.Id;
            if (task!=null) paired.Add((task.Dynamic,task.Id));
            var goals=task?.Dynamic==true?c.Local!.Goals:s.Goals;
            var conditions=task?.Dynamic==true?c.Local!.Conditions:s.Conditions;
            string source=guild!=null?"行會已接委託":task==null?"本槽未分類":task.Dynamic?"本槽委託":"同版任務";
            string name=record?.Name??task?.Name??"";
            string title=$"{(name==""?"名稱未核對":name)} · {task?.Category??source}";
            if (task?.Dynamic==true) title+=" · 本槽委託";
            var ports=QuestPorts(c,task,level);
            string keywords=$"{source} {record?.State} {task?.RoleLabel} {task?.Relation} {QuestLandmarks(c,task,level)}";
            if (level==2 && task!=null)
                keywords+=$" {task.Chapter} {task.Detail} "+string.Join(" ",ports.Select(p=>p.Name))+" "+
                    string.Join(" ",task.GoalIds.Select(i=>$"{i} {goals.GetValueOrDefault(i)?.Name}"));
            var stateOfTask=task!=null?c.Status(StoryNode.Task(task)):
                new StoryProof(Active:guild!=null,Conflict:record!=null,Source:source).Decide(false);
            var item=new WorldItem(new(source,id),title+" · "+stateOfTask.Trigger,keywords,()=>
            {
                string accepted=$"行會已接委託　·　根欄 37　·　剩餘日未記錄　·　設定期限 {guild?.Limit?.ToString()??"未記錄"}";
                if (task==null && guild!=null) return Card(Stack(Note($"{title}　#{id}",Dark),Note(accepted,Teal),
                    Note("委託定義未能唯一核對，僅列行會受理紀錄。")));
                if (task==null) return WorldTaskCard(record!,level,null);
                var body=Stack(Split(Note($"{title}　#{id}",Dark),Badge(source)),
                    Line(Note(guild!=null?accepted:record is {TaskData:{ } state}?$"{record.Category}　{record.State}　·　目標組 {state.Group}":
                        journal.ContainsKey(id)?"同號或來源未核對，未分派本槽進度":"本槽進度未核對",Teal)),
                    Note($"類型 {task.Type}　{task.TypeName}　{task.Relation}　{task.RoleLabel}"));
                if (record!=null && level>0) body.Children.Add(Line(Note(record.Detail,Dark)));
                if (level==2)
                {
                    body.Children.Add(Note($"{task.Chapter}　·　{task.Route(hero)}　·　設定期限 "+
                        (task.Days.HasValue?$"{task.Days} 日":"未指定")));
                    if (task.Role!=0) body.Children.Add(Note($"依據　Task.RoleId #{task.Role} 直接關聯，未判定招募或在隊。"));
                    if (task.Port!=0) body.Children.Add(Note($"委託港口　{WorldPorts.Name(task.Port)} #{task.Port}　勢力參數 {task.Influence}"));
                    if (task.Detail!="") body.Children.Add(Line(Note(task.Detail,Dark)));
                    foreach (int i in task.Objectives) Goal(body,i,"目標");
                    foreach (int i in task.Extra) Goal(body,i,"額外目標");
                    Links(body,"啟用事件",task.Active);
                    Links(body,"完成事件",task.Finish);
                    void Rewards(string label,string[] keys)
                    {
                        var names=keys.Where(k=>k is not ("" or "0")).ToArray();
                        if (names.Length>0) body.Children.Add(Note(label+"　"+string.Join("、",names)));
                    }
                    Rewards("獎勵鍵",task.Rewards);
                    Rewards("額外獎勵鍵",task.ExtraRewards);
                }
                body.Children.Add(Note("任務簿 · 根欄 11　／　設定不代表已觸發、已完成或可領獎。"));
                return Card(body);

                void Goal(StackPanel panel,int key,string label)
                {
                    if (!goals.TryGetValue(key,out var g))
                    {
                        panel.Children.Add(Note($"{label} #{key}　缺少同來源設定。","#A05625"));
                        return;
                    }
                    string description=g.Detail!=""?g.Detail:g.Name;
                    if (task.Dynamic)
                    {
                        string item=Items.FirstOrDefault(i=>i.Id==g.Param1)?.Name??"物品未核對";
                        description=description.Replace("item%",$"{item} #{g.Param1}").Replace("amount%",g.Param2.ToString())+
                            $"　參數 {g.Param1} / {g.Param2}";
                    }
                    panel.Children.Add(Line(Note($"{label} #{key}　·　第 {g.Group} 組　{description}",Dark)));
                    if (g.Port!=0) panel.Children.Add(Note($"追蹤港口　{WorldPorts.Name(g.Port)} #{g.Port}",Teal));
                    else if (g.TraceType!=0) panel.Children.Add(Note($"追蹤類型 {g.TraceType}　參數 {string.Join("、",g.Trace)}"));
                    if (g.Location!=0) panel.Children.Add(Note($"位置原值　{g.Location}"));
                    Links(panel,"需求物品原值",g.Items);
                    Links(panel,"啟用事件",g.Active);
                    Conditions(panel,g.Conditions,conditions,s);
                }
            })
            {
                Task=new(task,ports,guild!=null,stateOfTask)
                {
                    Source=c,
                    VisibleGoalIds=level<2 && task!=null?
                        task.GoalIds.Where(id=>c.Proofs.GetValueOrDefault(StoryNode.Goal(task.Dynamic,id)) is
                            {Conflict:false,Done:true} or {Conflict:false,Active:true}).ToHashSet():null
                }
            };
            groups[TaskQuery].Add(item);
            if (guild!=null) groups[ActiveTasks].Add(item);
            if (task==null || !c.Routes.TryGetValue(StoryNode.Task(task),out var routes)) return;
            int key=0;
            foreach (var route in routes)
            {
                key++;
                var step=route[^1].To;
                var status=c.Status(step);
                if (level<2) status=status with {Requirement="未核對"};
                if (level<2 && (record==null || status.Trigger!="已觸發" || !step.IsGoal)) continue;
                var caption=level==2?c.Caption(step):step.ToString();
                string path=level==2?string.Join(" › ",route.Select(e=>e.To.ToString())):caption;
                string evidence=level==0?"已核對到本次目標紀錄。":level==1?
                    status.Evidence.Split('\n')[0]:status.Evidence;
                var result=new WorldItem(new(source+"分支",step.Id,id,key),
                    $"{title} #{id}　›　{caption}　·　{status.Trigger}",path+" "+task.RoleLabel,
                    ()=>Card(Stack(Note($"{title} #{id}　›　{path}",Dark),Note(status.Summary,Teal),Note(evidence))))
                    {Task=new(task,QuestBranchPorts(c,route),false,status,route){Source=c}};
                branches.Add(result);
            }
        }
        foreach (var e in journal.Values) AddTask(c.ResolveTask(e.Id),e);
        foreach (var a in c.GuildOnly)
            AddTask(c.ResolveTask(a.Id) is {Dynamic:true} unique?unique:null,null,a);
        if (level<2) return;
        foreach (var t in s.Tasks.Values.Concat(c.Local?.Tasks.Values.AsEnumerable()??[]))
            if (!paired.Contains((t.Dynamic,t.Id))) AddTask(t,null);
        var flags=c.Variables.Where(v=>v.Event!=null).ToDictionary(v=>v.Id,v=>v.Event!);
        foreach (var e in s.Events.Values)
        {
            string action=s.Actions.GetValueOrDefault(e.Action)?.Caption??"動作鍵未核對　"+e.Action;
            string search=$"{e.Location} {action} "+string.Join(" ",e.Conditions.Select(k=>s.Conditions.GetValueOrDefault(k)?.Describe(s)??k));
            groups[StoryEvents].Add(new(new(e.Source,e.Id),$"{e.Source} · {action.Split('　')[0]}",search,()=>
            {
                var panel=Stack(Split(LabelText($"{e.Source}　#{e.Id}",17,Dark,true),Badge("同版設定")),
                    Note(e.Location),Note("依序為參數、數值、第二參數。各組關係與比較方式未核對。"));
                if (e.Source=="一般事件" && flags.TryGetValue(e.Id,out var raw))
                    panel.Children.Add(Line(Note("本槽 V05　·　根欄 23\n"+EventFlags(raw,0),Teal)));
                Conditions(panel,e.Conditions,s.Conditions,s);
                panel.Children.Add(Line(Note($"後續動作　{action}",Dark)));
                panel.Children.Add(Note("條件及動作均為定義，不能據此判定本槽觸發或跨槽解鎖。"));
                return Card(panel);
            }));
        }
        foreach (var (gap,index) in s.Gaps.Select((value,i)=>(value,i)))
            groups[Review].Add(new(new("任務查漏",0,index),"任務與事件查漏　·　"+gap,gap,()=>Card(Note(gap,"#A05625"))));
    }

    private static void Links(StackPanel body,string label,int[] ids)
    {
        string text=WorldLocations.Keys(ids);
        if (text!="") body.Children.Add(Note(label+"　"+text));
    }

    private static void Conditions(StackPanel panel,string[] keys,Dictionary<string,StoryCondition> conditions,WorldStories stories)
    {
        for (int j=0;j<keys.Length;j++)
        {
            string key=keys[j];
            string detail=conditions.GetValueOrDefault(key)?.Describe(stories)??"缺少同來源條件鍵 "+key;
            panel.Children.Add(Line(Note($"條件第 {j+1} 組　{detail}",Dark)));
        }
    }
}
