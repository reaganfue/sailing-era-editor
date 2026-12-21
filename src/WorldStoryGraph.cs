using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal readonly record struct StoryNode(string Kind,int Id,string Token="")
{
    internal static StoryNode Task(StoryTask t)=>new(t.Dynamic?"委託":"任務",t.Id);
    internal static StoryNode Goal(bool dynamic,int id)=>new(dynamic?"委託目標":"目標",id);
    internal bool IsGoal=>Kind is "目標" or "委託目標";
    internal bool IsTask=>Kind is "任務" or "委託" or "當局任務" or "當局完成";
    internal AtlasKey? Atlas=>Kind switch
    {
        "物品"=>new(AtlasKind.Item,Id),"線索"=>new(AtlasKind.Clue,Id),"發現物"=>new(AtlasKind.Discovery,Id),
        "寶物"=>new(AtlasKind.Treasure,Id),"藏寶圖"=>new(AtlasKind.Map,Id),_=>null
    };
    public override string ToString()=>Token!=""?$"{Kind} {Token}":$"{Kind} #{Id}";
}

internal sealed record StoryEdge(StoryNode From,StoryNode To,string Relation,int Ordinal,string Evidence,bool Candidate)
{
    internal StoryNode? OriginStep { get; init; }
    internal string Label=>Relation+(Candidate?"（候選）":"");
}

// 同版索引只建一次，快照只加當槽委託。方向表示欄位引用，不自動推論因果。
internal sealed partial class StoryIndex(StoryIndex? shared=null)
{
    private readonly Dictionary<StoryNode,List<StoryEdge>> outgoing=new(),incoming=new();
    internal IEnumerable<StoryEdge> Unresolved()=>incoming.Values.SelectMany(edges=>edges)
        .Where(e=>e.Candidate).Concat(shared?.Unresolved()??[]);
    internal IEnumerable<StoryEdge> Out(StoryNode key)=>Edges(outgoing,key).Concat(shared?.Out(key)??[]);
    internal IEnumerable<StoryEdge> In(StoryNode key)=>Edges(incoming,key).Concat(shared?.In(key)??[]);
    private static IEnumerable<StoryEdge> Edges(Dictionary<StoryNode,List<StoryEdge>> index,StoryNode key)=>
        index.TryGetValue(key,out var list)?list:[];

    internal void Link(StoryNode from,StoryNode to,string relation,int position=0,string evidence="",bool candidate=false,
        StoryNode? originStep=null)
    {
        if (to.Id<=0 && to.Token is "" or "0") return;
        var edge=new StoryEdge(from,to,relation,position,evidence,candidate){OriginStep=originStep};
        if (!outgoing.TryGetValue(from,out var next)) outgoing.Add(from,next=[]);
        if (!incoming.TryGetValue(to,out var previous)) incoming.Add(to,previous=[]);
        next.Add(edge);
        previous.Add(edge);
    }

    internal void Groups(StoryNode owner,string[] keys,Dictionary<string,StoryCondition> conditions,bool local=false,
        string? label=null,int field=0)
    {
        for (int j=0;j<keys.Length;j++)
        {
            string key=keys[j];
            if (key is "" or "0") continue;
            var clause=new StoryNode(local?"委託條件":"條件",0,key);
            Link(owner,clause,label??$"條件第 {j+1} 組",label==null?j+1:field,key,!conditions.ContainsKey(key));
            if (outgoing.ContainsKey(clause) || !conditions.TryGetValue(key,out var c) || !c.Aligned) continue;
            for (int i=0;i<c.Types.Length;i++)
            {
                int type=c.Types[i];
                string? kind=type switch
                {
                    1=>"海域",2 or 29 or 51 or 52 or 61 or 121=>"港口",3=>"設施",4=>"對話段",5 or 10 or 113 or 124 or 128=>"物品",
                    6 or 37=>local?"委託":"任務",9 or 22 or 33 or 62 or 64 or 112=>"人物",
                    11 or 26=>local?"委託目標":"目標",27=>"線索",34=>"發現物",110=>"DLC",_=>null
                };
                int id=c.SubjectId(i);
                if (kind!=null && id!=0)
                    Link(clause,new(kind,id),StoryCondition.Label(type),i+1,key);
            }
        }
    }

    internal void AddTasks(Dictionary<int,StoryTask> tasks,Dictionary<int,StoryGoal> goals,
        Dictionary<string,StoryCondition> conditions)
    {
        foreach (var t in tasks.Values)
        {
            var root=StoryNode.Task(t);
            Link(root,new("人物",t.Role),"指定角色");
            Link(root,new("港口",t.Port),"委託港口");
            foreach (int id in t.Active) Link(root,new("任務事件",id),"啟用事件");
            foreach (int id in t.Finish) Link(root,new("任務事件",id),"完成事件");
            foreach (string k in t.Rewards) Link(root,new("獎勵",0,k),"任務獎勵");
            foreach (string k in t.ExtraRewards) Link(root,new("獎勵",0,k),"額外獎勵");
            void Add(int[] ids,bool extra)
            {
                for (int i=0;i<ids.Length;i++)
                {
                    var node=StoryNode.Goal(t.Dynamic,ids[i]);
                    bool known=goals.TryGetValue(ids[i],out var g);
                    Link(root,node,extra?"額外目標":"任務目標",i+1,"",!known);
                    if (g==null || outgoing.ContainsKey(node)) continue;
                    Groups(node,g.Conditions,conditions,t.Dynamic);
                    Link(node,new("港口",g.Port),"追蹤港口");
                    foreach (int id in g.Active) Link(node,new("任務事件",id),"目標啟用");
                    foreach (int id in g.Items) Link(node,new("物品",id),"需求物品");
                    if (t.Dynamic && g.Name.Contains("item%") && g.Name.Contains("amount%"))
                        Link(node,new("物品",g.Param1),"委託交付",0,$"數量 {g.Param2}");
                }
            }
            Add(t.Objectives,false);
            Add(t.Extra,true);
        }
    }
}

internal sealed partial class WorldStories
{
    internal StoryIndex Links { get; private set; }=new();
    internal string? LinkError { get; private set; }

    internal void LoadLinks(AtlasTables t,WorldAtlas atlas,WorldLocations locations,ReadingBook[] books)
    {
        if (TaskError!=null || EventError!=null) { LinkError="任務或事件設定未核對。"; return; }
        var graph=new StoryIndex();
        graph.AddTasks(Tasks,Goals,Conditions);
        foreach (var e in Events.Values)
        {
            var owner=new StoryNode(e.Source,e.Id);
            graph.Groups(owner,e.Conditions,Conditions);
            graph.Link(owner,new("動作",0,e.Action),"後續動作",0,e.Action,!Actions.ContainsKey(e.Action));
        }
        foreach (var a in Actions.Values)
        {
            if (!int.TryParse(a.Args.FirstOrDefault(),out int target)) continue;
            string? kind=a.Type switch {1=>"對話段",2=>"任務",14 or 17 or 20=>"人物",15=>"物品",16=>"發現物",_=>null};
            if (kind!=null) graph.Link(new("動作",0,a.Key),new(kind,target),a.Type==15?"消耗物品":a.Name,0,a.Caption);
        }
        try
        {
            LoadNarrative(t,graph);
            foreach (var person in locations.People.Values)
                foreach (int port in person.Ports) graph.Link(new("人物",person.Id),new("港口",port),"人物設定地點");
            foreach (var entry in atlas.Entries.Values)
            {
                var origin=new StoryNode(entry.Key.Label,entry.Id);
                if (entry.Target is { } target && atlas.Entries.ContainsKey(target))
                    graph.Link(origin,new(target.Label,target.Id),"線索目標");
                if (entry.ItemId>0) graph.Link(origin,new("物品",entry.ItemId),"物品關聯");
                if (!atlas.Sources.TryGetValue(entry.Key,out var sources)) continue;
                foreach (var source in sources.Where(x=>x.BookId>0))
                    graph.Link(new("書籍",source.BookId),origin,"閱讀來源",0,source.Reference);
            }
            foreach (var book in books)
            {
                StoryNode owner=new("書籍",book.Id);
                foreach (int language in book.Languages) graph.Link(owner,new("語言",language),"閱讀語言");
                for (int i=0;i<book.Terms.Length;i++)
                {
                    var term=book.Terms[i];
                    foreach (var need in term.Requirements.Where(r=>r.Type is 1 or 2 && r.Value>=0))
                        graph.Link(owner,new(need.Type==2?"技能":"屬性",need.Id),"關鍵詞",i+1,
                            $"{term.Name}　需求 {need.Value}");
                }
            }
            graph.ConnectTasks(Tasks);
            Links=graph;
            IndexGrants(locations);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            LinkError="對話或獎勵來源無法核對。";
        }
    }

    internal Dictionary<StoryNode,string> Captions { get; }=new();
    private void LoadNarrative(AtlasTables t,StoryIndex g)
    {
        var n=t.Number;
        var parts=t.Rows(12051924).ToDictionary(r=>n(r,0));
        var lines=t.Rows(7365928).ToDictionary(r=>n(r,0));
        var text=t.Rows(15536204).ToDictionary(r=>t.Text(r,0),r=>t.Text(r,1));
        void Action(StoryNode key,string k,string label)=>g.Link(key,new("動作",0,k),label,0,k,!Actions.ContainsKey(k));
        foreach (var (id,r) in parts)
        {
            var part=new StoryNode("對話段",id);
            int next=n(r,9);
            string condition=t.Text(r,8);
            if (next>0)
            {
                g.Groups(part,[condition],Conditions);
                g.Link(part,new("對話段",next),"接續對話",0,condition,!parts.ContainsKey(next));
            }
            foreach (int opt in t.Values(r,5)) g.Link(part,new("選項",opt),"對話選項");
            foreach (string k in t.Strings(r,6)) g.Link(part,new("獎勵",0,k),"對話獎勵");
            foreach (string k in t.Strings(r,7)) Action(part,k,"對話動作");
            int start=n(r,3);
            var seen=new HashSet<int>();
            var speakers=new HashSet<int>();
            for (int line=start;line>0 && seen.Add(line) && lines.TryGetValue(line,out int talk);line=n(talk,2))
            {
                if (speakers.Add(n(talk,6))) g.Link(part,new("人物",n(talk,6)),"說話者",0,$"對話行 #{line}");
                if (line==start) Captions[part]=text.GetValueOrDefault(t.Text(talk,3),"");
                if (line==n(r,4)) break;
            }
        }
        foreach (int r in t.Rows(11982184))
        {
            var opt=new StoryNode("選項",n(r,0));
            Captions[opt]=text.GetValueOrDefault(t.Text(r,1),"");
            foreach (var (index,label) in new[]{(2,"啟用"),(4,"隱藏"),(5,"選擇")})
            {
                string key=t.Text(r,index);
                if (key is "" or "0") continue;
                g.Groups(opt,[key],Conditions,false,label+"條件",index);
            }
            foreach (string k in t.Strings(r,8)) g.Link(opt,new("獎勵",0,k),"成功獎勵");
            Action(opt,t.Text(r,9),"成功動作");
            foreach (int i in new[]{10,11})
            {
                int target=n(r,i);
                bool known=parts.ContainsKey(target) && !lines.ContainsKey(target);
                g.Link(opt,new(known?"對話段":"對話目標待核",target),i==10?"成功出口":"失敗出口",i,"TalkOption",!known);
            }
        }
        foreach (int r in t.Rows(5017592))
        {
            var reward=new StoryNode("獎勵",0,t.Text(r,0));
            int[] types=t.Values(r,3),ids=t.Values(r,4),counts=t.Values(r,6);
            if (ids.Length!=types.Length || ids.Length!=counts.Length) continue;
            for (int j=0;j<ids.Length;j++)
            {
                string kind=types[j] switch {2=>"物品",3=>"人物",10=>"線索",_=>"獎勵類型 "+types[j]};
                g.Link(reward,new(kind,ids[j]),"獎勵設定",j+1,$"數量欄 {counts[j]}，領取未核對");
            }
        }
        foreach (int r in t.Rows(4104808))
            foreach (int id in t.Values(r,33)) g.Link(new("港口",n(r,0)),new("港口事件",id),"港口掛接");
        foreach (int r in t.Rows(4260252))
            foreach (int id in t.Values(r,10)) g.Link(new("港口",n(r,5)),new("設施事件",id),"設施掛接",0,$"設施 #{n(r,0)}");
    }
}
