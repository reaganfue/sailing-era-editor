
using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal enum RecruitmentKind { Related, Personal, Departure, Reunion, Prerequisite, Continuation, Joining }
internal enum RecruitmentState { Joined, NotJoined, Departed, Unknown }

internal sealed record RecruitmentStatus(RecruitmentState Kind,string Roster,string Evidence)
{
    internal string Label=>Kind switch
    {
        RecruitmentState.Joined=>"已入隊",
        RecruitmentState.NotJoined=>"未入隊",
        RecruitmentState.Departed=>"已離隊",
        _=>"未確認"
    };
}

internal sealed record RecruitmentTask(int Role,int Task,int Hero,RecruitmentKind Kind,int Goal,string Evidence,
    StoryEvent? Entry=null)
{
    internal bool IsJoining=>Kind is RecruitmentKind.Prerequisite or RecruitmentKind.Continuation or RecruitmentKind.Joining;
    internal string Label=>Kind switch
    {
        RecruitmentKind.Personal=>"夥伴個人任務",
        RecruitmentKind.Departure=>"離隊",
        RecruitmentKind.Reunion=>"重逢",
        RecruitmentKind.Prerequisite=>"入隊前置",
        RecruitmentKind.Continuation=>"入隊續篇",
        RecruitmentKind.Joining=>"入隊任務",
        _=>"夥伴相關任務"
    };
}

internal sealed record RecruitmentRoute(int Role,int Hero,CrewGrant Grant,RecruitmentTask[] TaskLinks,
    string[] ConditionKeys,string Evidence)
{
    internal int EntryPart=>Grant.Steps.FirstOrDefault()?.From.Id??Grant.Part;
}

// 歷史證據和角色名冊須由呼叫端從同一次讀取取得。沒有獨立歷史資料時保留未知。
internal sealed record RecruitmentHistory(bool? EverJoined,bool? CurrentlyDeparted,string Evidence);

internal static class Recruitment
{
    private static readonly Lazy<Index> Data=new(()=>new(DiscoveryCatalog.Current));

    internal static RecruitmentTask[] ForTask(StoryTask task)
    {
        var stories=DiscoveryCatalog.Current.Stories;
        // 只接受原固定定義。相同編號的委託或未配對實例不得接到固定故事。
        return task.Dynamic || stories.TaskError!=null ||
            !ReferenceEquals(stories.Tasks.GetValueOrDefault(task.Id),task)?[]:Data.Value.ForTask(task.Id);
    }

    internal static RecruitmentRoute[] Routes(int role)=>DiscoveryCatalog.Current.Stories.LinkError!=null?[]:
        Data.Value.ForRole(role);

    internal static RecruitmentStatus State(WorldCatalog? catalog,int role,RecruitmentHistory? history=null)
    {
        if (catalog==null || DiscoveryCatalog.Current.Locations.People.GetValueOrDefault(role) is not {Companion:true})
            return new(RecruitmentState.Unknown,"名冊未核對","固定夥伴或進度來源未核對。");
        if (catalog.Frame is { } frame)
        {
            var row=frame.Roles.SingleOrDefault(r=>r.Id==role);
            return Classify(row?.Held,row?.InTeam,"當局持有角色查詢",history);
        }

        bool known=catalog.Scanned.GetValueOrDefault("持有角色")!=null;
        var member=known?catalog.Members.GetValueOrDefault(role):null;
        return Classify(known?member!=null:null,member?.Languages.InTeam,"持有角色 · 根欄 19",history);
    }

    private static RecruitmentStatus Classify(bool? held,bool? inTeam,string source,RecruitmentHistory? history)
    {
        string roster=held switch
        {
            true when inTeam==true=>"同行",
            true when inTeam==false=>"持有，未同行",
            true=>"已持有，同行未核對",
            false=>"名冊未列入",
            null=>"名冊未核對"
        };
        string evidence=$"{source}　{roster}。";
        if (held==null) return new(RecruitmentState.Unknown,roster,evidence);
        if (history is {Evidence.Length:>0})
        {
            evidence+=" "+history.Evidence;
            if (history.EverJoined==false && (held==true || history.CurrentlyDeparted==true) ||
                history.CurrentlyDeparted==true && inTeam==true)
                return new(RecruitmentState.Unknown,roster,evidence+" 名冊與歷史證據有衝突。");
            if (history.CurrentlyDeparted==true)
                return new(RecruitmentState.Departed,roster,evidence);
            if (held==false && history.EverJoined==false)
                return new(RecruitmentState.NotJoined,roster,evidence);
        }
        return held==true?new(RecruitmentState.Joined,roster,evidence):
            new(RecruitmentState.Unknown,roster,evidence+" 首次加入及離隊歷史未核對。");
    }

    private sealed class Index
    {
        private readonly WorldStories stories;
        private readonly ILookup<int,RecruitmentTask> tasks;
        private readonly ILookup<int,RecruitmentRoute> routes;
        private readonly ILookup<int,(StoryTask Task,int Goal)> endings;

        internal Index(DiscoveryCatalog data)
        {
            stories=data.Stories;
            var companions=data.Locations.People.Values.Where(p=>p.Companion).Select(p=>p.Id).ToHashSet();
            endings=stories.Tasks.Values.Where(t=>companions.Contains(t.Role) && t.Objectives.Length>0)
                .Select(t=>(Task:t,Goal:t.Objectives[^1])).Where(row=>GoalDialog(row.Goal)>0)
                .ToLookup(row=>GoalDialog(row.Goal));
            routes=companions.SelectMany(role=>stories.Grants(role).Select(Route)).ToLookup(r=>r.Role);
            var linked=routes.SelectMany(group=>group).SelectMany(route=>route.TaskLinks)
                .Concat(stories.Tasks.Values.SelectMany(task=>TaskRewards(task,companions)))
                .Concat(stories.Tasks.Values.Where(t=>companions.Contains(t.Role)).SelectMany(TaskStory))
                .Distinct().ToLookup(row=>row.Task);
            tasks=stories.Tasks.Values.SelectMany(task=>linked.Contains(task.Id)?linked[task.Id]:
                companions.Contains(task.Role)?[new RecruitmentTask(task.Role,task.Id,0,RecruitmentKind.Related,0,
                    "同版任務指定角色；入隊或個人劇情的關係未核對。")]:Array.Empty<RecruitmentTask>()).ToLookup(row=>row.Task);
        }

        internal RecruitmentTask[] ForTask(int task)=>tasks[task].ToArray();
        internal RecruitmentRoute[] ForRole(int role)=>routes[role].ToArray();

        private RecruitmentRoute Route(CrewGrant grant)
        {
            string[] keys=grant.Event?.Conditions??[];
            if (grant.Meeting is { } meeting)
                keys=[..meeting.Appearance, ..(meeting.Phase.Contains("開場",StringComparison.Ordinal)?meeting.Open:[]),
                    ..(meeting.Phase.Contains("結束",StringComparison.Ordinal)?meeting.End:[])];
            // 話題的連續欄可記錄多條選擇。獎勵分支的主角由該段入口取值。
            int branch=Hero(grant.Steps.TakeLast(1).Select(e=>e.Evidence));
            int hero=branch>0?branch:Hero(keys);
            string evidence=$"對話 #{grant.Part} → 角色獎勵 {grant.Reward} 第 {grant.Position} 項 → 人物 #{grant.Role}";
            if (grant.Event is { } e) evidence=$"{e.Source} #{e.Id} → "+evidence;
            else if (grant.Meeting is { } m)
                evidence=$"地點 #{m.Port}、話題 #{m.Topic}（{m.Phase}） → "+evidence;
            else evidence+="。入口未確認。";
            var links=new List<RecruitmentTask>();
            if ((grant.Event is { } origin && Usable(origin) || grant.Meeting!=null) &&
                !NeedsRole(keys,grant.Role) && !grant.Steps.Select(e=>e.From.Id).Append(grant.Part)
                    .Any(part=>RoleChange(part,grant.Role) is 17 or 20))
            {
                foreach (var (task,goal,dialog) in MatchingEndings(PreviousDialogs(grant.Part),grant.Role))
                    links.Add(new(grant.Role,task.Id,hero,RecruitmentKind.Joining,goal,
                        $"目標 #{goal} 完成對話 #{dialog} → {evidence}",TaskEntry(task,hero)));
                if (grant.Event is { } exit)
                    FollowPriorTasks(exit,grant.Role,hero,RecruitmentKind.Continuation,links,new());
            }
            return new(grant.Role,hero,grant,links.Distinct().ToArray(),keys
                .Concat(grant.Steps.Where(step=>hero==0 || Hero([step.Evidence]) is 0 ||
                    Hero([step.Evidence])==hero).Select(step=>step.Evidence)).Where(HasKey).Distinct().ToArray(),evidence);
        }

        private void FollowPriorTasks(StoryEvent next,int role,int hero,RecruitmentKind kind,
            List<RecruitmentTask> links,HashSet<(string,int)> seen)
        {
            if (!seen.Add((next.Source,next.Id)) || NeedsRole(next.Conditions,role)) return;
            var required=RequiredDialog(next.Conditions);
            if (required==0) return;
            var ancestry=PreviousDialogs(required).ToArray();
            var candidates=MatchingEndings(ancestry,role).ToArray();
            if (candidates is not [var match]) return;
            var (task,goal,dialog)=match;
            if (RoleChange(dialog,role) is 17 or 20) return;
            StoryEvent? entry=TaskEntry(task,hero);
            if (entry==null) return;
            links.Add(new(role,task.Id,hero,kind,goal,
                $"目標 #{goal} 完成對話 #{dialog} → 接續到 #{required} → {next.Source} #{next.Id}（{next.Location}）",entry));
            FollowPriorTasks(entry,role,hero,RecruitmentKind.Prerequisite,links,seen);
        }

        private IEnumerable<(StoryTask Task,int Goal,int Dialog)> MatchingEndings(IEnumerable<int> dialogs,int role)=>
            dialogs.SelectMany(dialog=>endings[dialog].Where(end=>end.Task.Role==role)
                .Select(end=>(end.Task,end.Goal,dialog)));

        // 僅沿唯一、無條件的對話接續逆查。選項與未知條件可能改道。
        private IEnumerable<int> PreviousDialogs(int dialog)
        {
            var seen=new HashSet<int>();
            while (seen.Add(dialog))
            {
                yield return dialog;
                var parents=stories.Links.In(new("對話段",dialog)).Where(e=>!e.Candidate &&
                    e.From.Kind=="對話段" && e.Relation=="接續對話").ToArray();
                if (parents is not [var parent] || HasKey(parent.Evidence)) yield break;
                dialog=parent.From.Id;
            }
        }

        private StoryEvent? TaskEntry(StoryTask task,int hero)
        {
            var entries=stories.Links.In(StoryNode.Task(task))
                .Where(a=>!a.Candidate && a.From.Kind=="動作" && stories.Actions.GetValueOrDefault(a.From.Token)?.Type==2)
                .SelectMany(a=>stories.Links.In(a.From))
                .Where(e=>!e.Candidate && e.From.Kind=="對話段" && e.Relation=="對話動作")
                .SelectMany(e=>PreviousDialogs(e.From.Id))
                .SelectMany(dialog=>stories.Links.In(new("對話段",dialog)))
                .Where(e=>!e.Candidate && e.From.Kind=="動作" && stories.Actions.GetValueOrDefault(e.From.Token)?.Type==1)
                .SelectMany(e=>stories.Links.In(e.From))
                .Select(e=>stories.Events.GetValueOrDefault((e.From.Kind,e.From.Id))).OfType<StoryEvent>()
                .Where(e=>Usable(e) && (hero==0 || Hero(e.Conditions) is 0 || Hero(e.Conditions)==hero))
                .Distinct().ToArray();
            return entries is [var entry]?entry:null;
        }

        private IEnumerable<RecruitmentTask> TaskStory(StoryTask task)
        {
            foreach (var goal in task.GoalIds)
            {
                int dialog=GoalDialog(goal);
                if (dialog==0) continue;
                int type=RoleChange(dialog,task.Role);
                if (type is 17 or 20)
                    yield return new(task.Role,task.Id,0,type==17?RecruitmentKind.Departure:RecruitmentKind.Reunion,goal,
                        $"目標 #{goal} → 對話 #{dialog} → 人物 #{task.Role} 的{(type==17?"離隊":"回歸")}動作。");
            }
            if (TaskEntry(task,0) is { } entry && NeedsRole(entry.Conditions,task.Role))
                yield return new(task.Role,task.Id,Hero(entry.Conditions),RecruitmentKind.Personal,0,
                    $"任務接取由 {entry.Source} #{entry.Id} 開啟，條件明示指定角色 #{task.Role} 在隊。",entry);
        }

        private IEnumerable<RecruitmentTask> TaskRewards(StoryTask task,HashSet<int> companions)
        {
            foreach (var reward in stories.Links.Out(StoryNode.Task(task)).Where(e=>e.Relation=="任務獎勵" && !e.Candidate))
            foreach (var actor in stories.Links.Out(reward.To).Where(e=>e.To.Kind=="人物" && !e.Candidate &&
                companions.Contains(e.To.Id)))
            {
                int role=actor.To.Id;
                var entry=TaskEntry(task,0);
                if (entry!=null && NeedsRole(entry.Conditions,role) ||
                    task.GoalIds.Any(g=>RoleChange(GoalDialog(g),role) is 17 or 20)) continue;
                yield return new(role,task.Id,entry==null?0:Hero(entry.Conditions),RecruitmentKind.Joining,0,
                    $"任務 #{task.Id} 的完成獎勵 {reward.To.Token} 第 {actor.Ordinal} 項指向人物 #{role}。",entry);
            }
        }

        private int RoleChange(int dialog,int role)=>stories.Links.Out(new("對話段",dialog))
            .Where(e=>!e.Candidate && e.Relation=="對話動作")
            .Select(e=>stories.Actions.GetValueOrDefault(e.To.Token))
            .FirstOrDefault(a=>a is {Type:17 or 20,Args.Length:>0} && a.Args[0]==role.ToString())?.Type??0;

        private int GoalDialog(int goal)=>stories.Goals.GetValueOrDefault(goal) is {Conditions:[var key]} &&
            stories.Conditions.GetValueOrDefault(key) is {Types:[4]}?RequiredDialog([key]):0;

        private int RequiredDialog(IEnumerable<string> keys)=>UniqueTerms(keys,4,1);
        private int Hero(IEnumerable<string> keys)=>UniqueTerms(keys,33,1);
        private bool NeedsRole(IEnumerable<string> keys,int role)=>Terms(keys,9,1).Contains(role);
        private int UniqueTerms(IEnumerable<string> keys,int type,long amount)
        {
            // 多條條件組可能是替代路線，沒有共同值時不合併。
            var terms=keys.Where(HasKey).Select(key=>Terms([key],type,amount).Distinct().ToArray()).ToArray();
            return terms.Length>0 && terms[0] is [var id] && terms.All(row=>row.SequenceEqual([id]))?id:0;
        }

        private IEnumerable<int> Terms(IEnumerable<string> keys,int type,long amount)
        {
            foreach (string key in keys)
            {
                if (stories.Conditions.GetValueOrDefault(key) is not {Aligned:true} rule) continue;
                for (int i=0;i<rule.Types.Length;i++)
                    if (rule.Types[i]==type && rule.Amount[i]==amount && rule.Param2[rule.Param2.Length==1?0:i]==0 &&
                        rule.Param[i] is >0 and <=int.MaxValue)
                        yield return (int)rule.Param[i];
            }
        }

        private static bool HasKey(string key)=>key is not ("" or "0" or "NoCondition");
        private static bool Usable(StoryEvent e)=>e.Source is not ("設施事件" or "港口事件" or "海域事件") ||
            e.Sites.Length>0;
    }
}
