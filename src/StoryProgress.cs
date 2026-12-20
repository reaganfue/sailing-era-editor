using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record StoryStatus(string Trigger,string Progress,string Requirement,string Evidence,bool? Active=null,bool? Done=null)
{
    internal string Summary=>$"{Trigger}　·　{Progress}　·　前置 {Requirement}";
    internal bool Matches(string trigger,string progress,string requirement)=>
        (trigger=="全部" || trigger==Trigger) && (progress=="全部" || progress==Progress) &&
        (requirement=="全部" || requirement==Requirement);
}

// 明確初始、已選、可選規則、互斥須有獨立證據，不能從欄位省略或同組目標倒推。
internal sealed record StoryProof(bool? Active=null,bool? Done=null,bool Initial=false,bool? Ready=null,
    bool Chosen=false,bool Excluded=false,bool ChoiceRule=false,bool Conflict=false,string Source="缺少可核對的紀錄")
{
    internal StoryStatus Decide(bool branch)
    {
        bool started=Active==true || Done==true || Chosen;
        if (Conflict || (Initial && started) || (Chosen && Excluded))
            return new("未核對","未核對","未核對","證據衝突　"+Source);
        string trigger=started?"已觸發":Initial?"未觸發":"未核對";
        string progress=branch ? Chosen?"已走":Excluded?"已排除":!ChoiceRule?"未核對":
                Ready==true?"可選":Ready==false?"尚不可選":"未核對" :
            Done==true?"已完成":Active==true?"進行中":Initial?"尚未開始":"未核對";
        string need=Done==true || Excluded?"不適用":Ready==true?"已知前置符合":Ready==false?"尚缺":"未核對";
        return new(trigger,progress,need,Source,Active,Done);
    }
}

internal sealed partial class WorldCatalog
{
    internal Dictionary<StoryNode,StoryEdge[][]> Routes {get;}=new();

    private void IndexBranches()
    {
        var s=DiscoveryCatalog.Current.Stories;
        foreach (var t in s.Tasks.Values.Concat(Local?.Tasks.Values.AsEnumerable()??[]))
        {
            var root=StoryNode.Task(t);
            Routes[root]=Graph.Branches(root).ToArray();
        }
        Scanned["分支與目標"]=s.LinkError!=null || Local==null?null:Routes.Values.Sum(r=>r.Length);
    }

    internal int StoryHero {get;private set;}
    internal int StoryPort {get;private set;}
    internal readonly Dictionary<StoryNode,StoryProof> Proofs=new();
    internal DateOnly? StoryDate {get;private set;}
    internal StoryStatus Status(StoryNode node)=>Assess(node,null);

    private StoryStatus Assess(StoryNode node,StockTrial? trial)
    {
        var proof=Proofs.GetValueOrDefault(node)??new();
        var groups=Graph.Out(node).Where(e=>e.To.Kind is "條件" or "委託條件").ToArray();
        var checks=node.Kind is "條件" or "委託條件"?CheckGroup(node,trial).ToArray():
            groups.SelectMany(g=>CheckGroup(g.To,trial).Select(v=>(Text:g.Label+"　"+v.Text,Match:v.Match))).ToArray();
        if (checks.Length!=0)
        {
            string detail=string.Join("\n",checks.Select(v=>v.Text));
            bool direct=checks.Length==1 && groups.Length==1 && node.Kind!="選項";
            if (!direct) detail+="\n條件方向或組合方式未核對，逐項顯示。";
            proof=proof with {Ready=direct?checks[0].Match:null,Source=proof.Source+"\n"+detail};
        }
        if (node.IsGoal || node.Kind is "條件" or "委託條件")
            foreach (var supply in Supplies(node,trial))
            {
                proof=proof with {Source=proof.Source+"\n"+supply.Describe()};
                if (node.IsGoal && groups.Length==1 && Clause(groups[0].To) is {Aligned:true,Types:[4],Amount:[1]} &&
                    supply.Purpose.StartsWith("對話消耗",StringComparison.Ordinal) &&
                    supply.Have is long have && have<supply.Required && !supply.Completed)
                    proof=proof with {Ready=false};
            }
        return PathEvidence(node,proof.Decide(!node.IsTask),groups,trial);
    }

    private IEnumerable<(string Text,bool? Match)> CheckGroup(StoryNode key,StockTrial? trial)
    {
        if (Clause(key) is not {Aligned:true} c)
        {
            yield return (key+"　缺少定義或欄位不齊，未核對",null);
            yield break;
        }
        for (int i=0;i<c.Types.Length;i++)
        {
            int type=c.Types[i];
            long p=c.Param[i],amount=c.Amount[i],other=c.Param2.Length==1?c.Param2[0]:c.Param2[i];
            int id=p is >0 and <=int.MaxValue?(int)p:0;
            var stock=Progress.Stock.GetValueOrDefault(id);
            long? now=null,want=null;
            bool? match=null;
            string extra="";
            switch (type)
            {
                case 33: case 2:
                    now=type==33?StoryHero:StoryPort;
                    want=p;
                    if (id>0 && amount==1 && other==0) match=now==p;
                    break;
                case 6: case 11: case 26:
                    bool local=key.Kind=="委託條件";
                    var target=type==6?new StoryNode(local?"委託":"任務",id):StoryNode.Goal(local,id);
                    if (Proofs.TryGetValue(target,out var state) && !state.Conflict &&
                        (type==26?state.Active:state.Done) is bool value) now=value?1:0;
                    want=amount;
                    extra="　完成、啟用與進行狀態的組合規則未核對";
                    break;
                case 9:
                    if (Members.TryGetValue(id,out var role)) now=role.Languages.InTeam?1:0;
                    if (Frame?.Roles.FirstOrDefault(r=>r.Id==id)?.InTeam is bool team) now=team?1:0;
                    want=amount;
                    if (now!=null && amount==1 && other==0) match=now==amount;
                    break;
                case 15:
                    now=StoryDate?.Month;
                    extra=$"　月份參數 {p} / {amount} / {other}";
                    break;
                case 110:
                    extra=$"　追加內容 #{p}，原值 {amount} / {other}，持有未核對";
                    break;
                case 113:
                    if (stock?.Gained==true) now=1;
                    extra="　取得紀錄與庫存分列";
                    break;
                case 128:
                    if (Frame!=null) now=stock?.Cargo;
                    else if (Progress.CargoError==null && !Progress.Errors.ContainsKey(AtlasKind.Item))
                        now=trial is {Cargo:true} t && t.Item==id?t.Quantity:stock?.Cargo??0;
                    want=amount;
                    if (now!=null && amount>0) extra=$"　與數值欄差額 {Math.Max(0,amount-now.Value)}，比較方式未核對";
                    break;
            }
            string result=match==true?"符合":match==false?"不符":"未核對";
            yield return ($"{c.Key} · 項 {i+1}　{StoryCondition.Label(type)}　現值 {now?.ToString()??"未核對"}"+
                $"　需求 {want?.ToString()??"未核對"}　{result}{extra}",match);
        }
    }

    private void ReadStory(int hero,int port)
    {
        StoryHero=hero; StoryPort=port;
        IndexBranches();
        Scanned["攻略問題"]=Questions.Length;
        foreach (var e in Journal)
        {
            if (e.TaskData is not { } data || ResolveTask(e.Id) is not { } task) continue;
            bool done=e.Category=="已完成任務";
            Record(task,done,data.Goals,"任務簿 · 根欄 11　"+e.State);
        }
        foreach (var a in GuildOnly)
            if (ResolveTask(a.Id) is {Dynamic:true} task)
                Record(task,false,[],"行會受理 · 根欄 37");
        Scanned["已觸發任務"]=Scanned["任務"]==null || Scanned["行會受理"]==null ||
            Local==null || DiscoveryCatalog.Current.Stories.TaskError!=null?
            null:Proofs.Count(p=>p.Key.IsTask && p.Value.Decide(false).Trigger=="已觸發");
    }

    private void Record(StoryTask task,bool done,IEnumerable<JournalGoal> goals,string source)
    {
        var root=StoryNode.Task(task);
        if (!Proofs.TryAdd(root,new(!done,done,Source:source)))
        {
            Proofs[root]=new(Conflict:true,Source:source);
            return;
        }
        string Flag(bool? value)=>value==true?"是":value==false?"否":"未記錄";
        foreach (var g in goals)
        {
            var n=StoryNode.Goal(task.Dynamic,g.Id);
            var ids=g.Extra?task.Extra:task.Objectives;
            if (!ids.Contains(g.Id) || Objective(n) is not { } def || def.Group>0 && def.Group!=g.Step ||
                Graph.In(n).Count(e=>e.From.IsTask)!=1 || Proofs.ContainsKey(n))
            {
                Issues.Add(new("目標",g.Id,"所屬任務、目標組或實例未能唯一核對。"));
                if (ids.Contains(g.Id)) Proofs[n]=new(Conflict:true,Source:source);
                continue;
            }
            Proofs[n]=new(g.Active,g.Done,Source:$"{source}　{(g.Extra?"額外":"")}目標 #{g.Id}　"+
                $"第 {g.Step} 組　啟用 {Flag(g.Active)}　完成 {Flag(g.Done)}　數量欄 {g.Amount?.ToString()??"未記錄"}");
        }
    }
}
