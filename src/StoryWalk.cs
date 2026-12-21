using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record StoryMove(StoryEdge Edge,bool Reverse=false)
{
    internal StoryNode Node=>Reverse?Edge.From:Edge.To;
    internal string Label=>(Reverse?"← ":"→ ")+Edge.Label;
}

internal sealed class StoryWalk(StoryNode root)
{
    internal readonly List<StoryMove> Path=[];
    internal StoryNode Root=>root;
    internal StoryNode Current=>Path.Count==0?Root:Path[^1].Node;
    internal bool Variables;
    internal bool Guide;
    internal bool List;
    internal double Zoom=1;
    internal StoryNode? Focus;
    internal StoryNode? Origin;
    internal bool Repeat(StoryNode node)=>node==Root || Path.Any(m=>m.Node==node);
    internal void Move(StoryMove step)
    {
        if (step.Edge.Candidate || Repeat(step.Node)) return;
        if ((step.Reverse?step.Edge.To:step.Edge.From)!=Current) return;
        Path.Add(step);
        Focus=null;
    }
    internal void Return(int depth)
    {
        if (depth<0 || depth>Path.Count) return;
        Path.RemoveRange(depth,Path.Count-depth);
        if (depth==0) Origin=null;
        Focus=null;
    }
}

internal sealed partial class StoryIndex
{
    // 只沿明確掛接的任務事件或目標引用的對話走到 AcceptTask。
    // 這是查詢捷徑，路徑仍保留每一層的條件、選項和候選，不能據此判定必經。
    internal void ConnectTasks(Dictionary<int,StoryTask> tasks)
    {
        foreach (var task in tasks.Values)
        {
            var root=StoryNode.Task(task);
            var routes=new Queue<StoryEdge[]>();
            foreach (var edge in Out(root).Where(e=>e.To.Kind is "目標" or "任務事件"))
                routes.Enqueue([edge]);
            while (routes.TryDequeue(out var path))
            {
                var step=path[^1].To;
                foreach (var next in Out(step).Where(e=>!e.Candidate))
                {
                    if (next.To==root || path.Any(e=>e.To==next.To)) continue;
                    if (next.Relation=="接受任務" && tasks.ContainsKey(next.To.Id))
                    {
                        Link(root,next.To,"接任務關聯",path[0].Ordinal,string.Join(" → ",path.Select(e=>$"{e.Label} {e.To}")),
                            originStep:path[0].To.IsGoal?path[0].To:null);
                        continue;
                    }
                    if (next.To.Kind is "任務事件" or "對話段" or "選項" or "動作" ||
                        step.IsGoal && next.To.Kind=="條件")
                        routes.Enqueue([..path,next]);
                }
            }
        }
    }

    internal IEnumerable<(StoryEdge Edge,int Depth,bool Joined)> Chain(StoryNode start,bool reverse)
    {
        var seen=new HashSet<StoryNode>{start};
        var queue=new Queue<(StoryNode Node,int Depth)>();
        queue.Enqueue((start,0));
        while (queue.TryDequeue(out var current))
            foreach (var e in (reverse?In(current.Node):Out(current.Node)).Where(e=>e.Relation=="接任務關聯"))
            {
                var n=reverse?e.From:e.To;
                bool revisit=!seen.Add(n);
                yield return (e,current.Depth,revisit);
                if (!revisit) queue.Enqueue((n,current.Depth+1));
            }
    }

    // 一條路徑保存每次選擇的邊，匯合後仍可返回所選父分支。
    internal IEnumerable<StoryEdge[]> Branches(StoryNode task)
    {
        var queue=new Queue<StoryEdge[]>();
        queue.Enqueue([]);
        while (queue.TryDequeue(out var path))
        {
            var node=path.Length==0?task:path[^1].To;
            foreach (var edge in Out(node))
            {
                if (edge.Candidate || edge.To==task || edge.To.IsTask || path.Any(e=>e.To==edge.To)) continue;
                if (!edge.To.IsGoal && edge.To.Kind is not ("任務事件" or "動作" or "對話段" or "選項" or "條件")) continue;
                if (edge.To.IsGoal && path.Length!=0 || edge.To.Kind=="條件" && !node.IsGoal) continue;
                StoryEdge[] next=[..path,edge];
                if (edge.To.IsGoal || edge.To.Kind=="選項") yield return next;
                queue.Enqueue(next);
            }
        }
    }

    internal IEnumerable<StoryMove> Moves(StoryNode start)=>
        Out(start).OrderByDescending(e=>e.To.IsGoal).Select(e=>new StoryMove(e))
        .Concat(In(start).Select(e=>new StoryMove(e,true)));

    internal IEnumerable<StoryEdge> Facts(StoryNode node)
    {
        foreach (var edge in Out(node))
        {
            yield return edge;
            if (edge.To.Kind is "條件" or "委託條件" or "獎勵" or "動作" && !edge.Candidate)
                foreach (var term in Out(edge.To)) yield return term;
        }
    }

    // 反查只展開引用方。保留每個目標的每一條組序，不走回消費該資源的其他支線。
    internal IEnumerable<StoryEdge[]> Dependents(StoryNode resource,bool includeSources=true)
    {
        var queue=new Queue<StoryEdge[]>();
        foreach (var edge in In(resource).Where(e=>!e.Candidate && e.From!=resource))
            if (includeSources || edge.From.Kind!="獎勵" && edge.Relation is not ("取得物品" or "物品取得紀錄" or "購買物品"))
                queue.Enqueue([edge]);
        while (queue.TryDequeue(out var route))
        {
            var owner=route[0].From;
            if (owner.IsTask) { yield return route; continue; }
            if (!owner.IsGoal && owner.Kind is not ("條件" or "委託條件" or "任務事件" or "獎勵" or "動作" or "對話段" or "選項")) continue;
            foreach (var previous in In(owner))
            {
                if (previous.Candidate || previous.From==resource || route.Any(r=>r.From==previous.From)) continue;
                if (owner.IsGoal && !previous.From.IsTask) continue;
                queue.Enqueue([previous,..route]);
            }
        }
    }
}

internal sealed partial class WorldCatalog
{
    internal StoryTask? Definition(StoryNode node)=>node.Kind switch
    {
        "任務"=>DiscoveryCatalog.Current.Stories.Tasks.GetValueOrDefault(node.Id),
        "委託"=>Local?.Tasks.GetValueOrDefault(node.Id),_=>null
    };
    internal StoryGoal? Objective(StoryNode node)=>node.Kind switch
    {
        "目標"=>DiscoveryCatalog.Current.Stories.Goals.GetValueOrDefault(node.Id),
        "委託目標"=>Local?.Goals.GetValueOrDefault(node.Id),_=>null
    };
    internal StoryCondition? Clause(StoryNode node)=>node.Kind switch
    {
        "條件"=>DiscoveryCatalog.Current.Stories.Conditions.GetValueOrDefault(node.Token),
        "委託條件"=>Local?.Conditions.GetValueOrDefault(node.Token),_=>null
    };
    internal string Caption(StoryNode n)
    {
        var d=DiscoveryCatalog.Current;
        string? name=n.Kind switch
        {
            "港口"=>WorldPorts.Locations.GetValueOrDefault(n.Id)?.Name,
            "人物"=>d.Locations.People.GetValueOrDefault(n.Id)?.Title,
            "動作"=>d.Stories.Actions.GetValueOrDefault(n.Token)?.Name,
            "DLC"=>d.Stories.Dlc.GetValueOrDefault(n.Id),
            _ when n.Atlas is { } k=>d.Atlas.Entries.GetValueOrDefault(k)?.Name,
            _ when n.IsTask=>Definition(n)?.Name,
            _ when n.IsGoal=>Objective(n)?.Name,
            _=>d.Stories.Captions.GetValueOrDefault(n)
        };
        if (string.IsNullOrWhiteSpace(name)) return n.ToString();
        if (n.Kind=="委託目標" && Objective(n) is { } g)
            name=name.Replace("item%",Caption(new("物品",g.Param1))).Replace("amount%",g.Param2.ToString());
        return n+"　"+name.Replace("\n"," ").Trim();
    }
}
