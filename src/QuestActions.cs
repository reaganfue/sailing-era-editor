using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record QuestAction(string Action,string Detail,string Check,string Position,AtlasKey? Point=null)
{
    internal StoryNode[] Related { get; init; }=[];
    internal string Destination { get; init; }="";
    internal string Contact { get; init; }="";
    internal string Missing { get; init; }="";
}

internal sealed partial class WorldCatalog
{
    private static readonly QuestAction EmptyQuestAction=new("","","","");
    private readonly SaveFile? QuestSave;

    private (StoryTask Task,StoryGoal Goal,bool Active,bool Done)? QuestSelection(StoryNode task,StoryNode step)
    {
        if (Definition(task) is not { } definition || Objective(step) is not { } goal ||
            step!=StoryNode.Goal(definition.Dynamic,goal.Id) || !definition.GoalIds.Contains(goal.Id))
            return null;
        var owner=Proofs.GetValueOrDefault(task);
        var progress=Proofs.GetValueOrDefault(step);
        bool done=owner is {Conflict:false,Done:true} || progress is {Conflict:false,Done:true} ||
            task.Kind=="任務" && Proofs.GetValueOrDefault(new("當局完成",task.Id)) is {Conflict:false,Done:true};
        bool active=owner is {Active:true,Conflict:false} && progress is {Active:true,Conflict:false};
        return (definition,goal,active,done);
    }

    internal QuestAction QuestStep(StoryNode task,StoryNode step,int level)
    {
        if (QuestSelection(task,step) is not { } selection) return EmptyQuestAction;
        var (definition,goal,active,done)=selection;
        if (done) return EmptyQuestAction with {Check="已記錄完成。"};
        if (!active && level<2) return EmptyQuestAction;
        if (level==2 && active && BernardGifts(definition).FirstOrDefault(g=>g.Goal==goal.Id).Item is >0 and var gift &&
            GiftSearch(gift) is { } search) return search;
        if (active && definition.Type==1 && QuestRelatedAction(task,definition,step,level) is { } related) return related;
        var action=DescribeQuestStep(goal,level);
        action=QuestConversation(step,goal,level,action);
        action=QuestDelivery(step,level,active,action);
        return QuestTreasure(definition,goal,level,active,action);
    }

    internal string QuestLandmark(StoryNode root,StoryNode step,int level)
    {
        if (QuestSelection(root,step) is not {Done:false} selection || !selection.Active && level<2 ||
            QuestAtlasTarget(selection.Task,selection.Goal) is not {Clue:{ } clue} route ||
            !QuestAtlasRevealed(route,level)) return "";
        return clue.Detail;
    }

    internal IEnumerable<StoryNode> QuestReadKeys(StoryNode step)
    {
        if (QuestCost(step) is { } cost) yield return new("物品",cost.Item);
        if (step.Kind!="目標" || Objective(step) is not { } goal) yield break;
        var parents=Graph.In(step).Where(e=>!e.Candidate && e.From.Kind=="任務").Select(e=>e.From).Distinct().ToArray();
        if (parents is not [var task] || Definition(task) is not { } definition) yield break;
        foreach (var gift in BernardGifts(definition)) yield return new("物品",gift.Item);
        if (QuestAtlasTarget(definition,goal) is not { } route) yield break;
        if (route.Clue!=null) yield return new("線索",route.Clue.Id);
        if (route.Target is {Key.Kind:AtlasKind.Treasure,ItemId:>0} treasure) yield return new("物品",treasure.ItemId);
        if (goal.TraceType==4 && route.Map is {ItemId:>0} map) yield return new("物品",map.ItemId);
    }

    // 四個目標共用一條線索。按各步取得條件辨認物品，不能拿線索編號當成箱號。
    private (int Goal,int Item)[] BernardGifts(StoryTask task)
    {
        if (task is not {Id:50101,Dynamic:false,Objectives:[5010101,5010102,5010103,5010104],Extra:[]}) return [];
        if (Frame!=null)
        {
            var matches=Frame.Doing?.Where(t=>t.Id==task.Id).ToArray();
            if (matches is not [{Group:1,Extra:[],Objectives:{Length:4} goals}] ||
                goals.Any(g=>g.Index!=1) || !goals.Select(g=>g.Id).Order().SequenceEqual(task.Objectives)) return [];
        }
        else if (ResolveTask(task.Id)!=task) return [];
        var gifts=new (int Goal,int Item)[4];
        for (int i=0;i<gifts.Length;i++)
        {
            int id=task.Objectives[i];
            if (Objective(new("目標",id)) is not {Group:1,TraceType:5,Trace:[10181],Conditions:[var key]} ||
                key!=$"TaskObjective_Condition_{id}" ||
                Clause(new("條件",0,key)) is not {Types:[5],Param:[var item],Amount:[1],Param2:[0],Result:null} ||
                item is <=0 or >int.MaxValue) return [];
            gifts[i]=(id,(int)item);
        }
        return gifts.Select(g=>g.Item).Distinct().Count()==4?gifts:[];
    }

    private QuestAction? GiftSearch(int item)
    {
        var atlas=DiscoveryCatalog.Current.Atlas;
        var rewards=(atlas.Sources.GetValueOrDefault(new(AtlasKind.Item,item))??[])
            .Where(s=>s.Method=="寶物獎勵").ToArray();
        if (rewards is not [{Owner:{Kind:AtlasKind.Treasure} key,Amount:1}] ||
            !atlas.Points.TryGetValue(key,out var point) ||
            !atlas.Entries.TryGetValue(key,out var box) || box.Name.Length==0) return null;
        string position=SailingCoordinates.Format(point.X,point.Z);
        if (position=="") return null;
        string name=GuideItem(item);
        long? count=QuestHave(item,false);
        string action=count switch
        {
            >0=>$"背包已有「{name}」，先查任務簿是否記錄完成。",
            null=>$"先核對背包。若還缺少「{name}」，到 {position} 附近搜尋。",
            _=>$"到 {position} 附近搜尋「{name}」。"
        };
        return new(action,count>0?"若仍在進行中，保留物品並核對任務簿的下一步。":
            "先查「伯納德的禮物」線索，按赤道附近的設定位置找木箱。",
            "取得後核對這一步與其他三步。背包件數不代表已結算。",
            $"{box.Name} #{key.Id}　設定位置 {position}",key)
        {
            Destination=count>0?"任務簿":count==null?"背包":"",
            Contact=count>0?"先查任務簿":count==null?"先查持有量":"",
            Missing=count>0?"已有物品，尚缺目標完成紀錄":count==null?"背包件數未讀":""
        };
    }

    private static QuestAction DescribeQuestStep(StoryGoal goal,int level)
    {
        string prose=goal.Detail.Length>0?goal.Detail:goal.Name;
        string title=goal.Name.Length>0 && goal.Name!=prose?goal.Name:"";
        string next=prose.Length>0?"完成此步後，查看任務簿是否標為完成或啟用下一步。":"";
        var port=WorldPorts.Locations.GetValueOrDefault(goal.Port);
        string position=port==null?"":level>0?$"追蹤港口 {port.Name} · 出港點 {SailingCoordinates.Format(port.X,port.Z)}":port.Name;
        if (level>0 && goal is {TraceType:2,Trace:[var lon,var lat]} && Math.Abs((long)lon)<=180 && Math.Abs((long)lat)<=90)
            position=FormattableString.Invariant($"航行座標 {(lon<0?'W':'E')}{Math.Abs(lon)},{(lat<0?'S':'N')}{Math.Abs(lat)}");
        string destination=port==null?position:$"追蹤港口 · {port.Name}";
        if (port!=null && prose.Contains(port.Name) && port.Facilities.Contains(5) && prose.Contains("驛站"))
            destination=$"{port.Name} · 驛站";
        return new(prose,level>0?title:"",next,position){Destination=destination};
    }

    private bool PositiveQuestCondition(StoryEdge edge,int type)
    {
        if (edge.Candidate || Clause(edge.From) is not {Aligned:true} clause) return false;
        int index=edge.Ordinal-1;
        return index>=0 && index<clause.Types.Length && clause.Types[index]==type &&
            clause.Amount[index]==1 && clause.Param2[clause.Param2.Length==1?0:index]==0;
    }

    private bool PositiveQuestDialog(StoryEdge edge)=>edge.To.Kind=="對話段" && PositiveQuestCondition(edge,4);

    private StoryNode[] QuestEndDialogs(StoryNode step)=>Graph.Facts(step).Where(PositiveQuestDialog)
        .Select(e=>e.To).Distinct().ToArray();

    private static bool TaskAcceptance(StoryEdge edge)=>!edge.Candidate && edge.Relation=="接受任務" && edge.To.Kind=="任務";

    private QuestAction? QuestRelatedAction(StoryNode root,StoryTask main,StoryNode step,int level)
    {
        int current=Array.IndexOf(main.Objectives,step.Id);
        if (current<=0 || QuestEndDialogs(step) is not [var ending]) return null;
        // 從主線先前目標的完成對話找接任務入口，再用共同完成段確認旁支可接回本步。
        var starters=main.Objectives.Take(current).Select(id=>StoryNode.Goal(false,id))
            .SelectMany(QuestEndDialogs).SelectMany(Graph.Facts).Where(TaskAcceptance)
            .Select(e=>e.To).Distinct().ToArray();
        if (starters.Length==0) return null;
        var endings=Graph.In(ending).Where(PositiveQuestDialog).SelectMany(e=>Graph.In(e.From))
            .Where(e=>!e.Candidate && e.From.IsGoal).SelectMany(e=>Graph.In(e.From))
            .Where(e=>!e.Candidate && e.From.Kind=="任務" && e.From!=root)
            .Select(e=>e.From).Distinct();
        var returnRoutes=endings.SelectMany(last=>Graph.Chain(last,reverse:true)
            .Select(hop=>hop.Edge.From).Prepend(last)).ToHashSet();
        var candidates=starters.SelectMany(first=>Graph.Chain(first,reverse:false)
            .Select(hop=>hop.Edge.To).Prepend(first)).Distinct();
        var active=new List<(StoryNode Task,string Name,QuestAction Guide)>();
        foreach (var related in candidates)
        {
            if (!returnRoutes.Contains(related) ||
                Proofs.GetValueOrDefault(related) is not {Active:true,Done:not true,Conflict:false} ||
                Definition(related) is not {Type:2} task) continue;
            foreach (int goal in task.GoalIds)
            {
                var target=new StoryNode("目標",goal);
                if (Proofs.GetValueOrDefault(target) is not {Active:true,Done:not true,Conflict:false}) continue;
                var guide=QuestStep(related,target,level);
                if (guide.Action.Length>0) active.Add((related,task.Name,guide));
            }
        }
        if (active.Count==0) return null;
        var first=active[0].Guide;
        string actions=string.Join("\n",active.Select(row=>row.Guide.Action));
        string details=string.Join("\n",active.Select(row=>$"相關任務「{row.Name}」。{row.Guide.Detail}"));
        string check=string.Join("\n",active.Select(row=>row.Guide.Check).Where(c=>c.Length>0).Distinct());
        return new QuestAction(actions,details,(check.Length>0?check+"\n":"")+"再查看主線目前這一步是否完成。",
            active.Count==1?first.Position:"",active.Count==1?first.Point:null)
        {
            Related=active.Select(row=>row.Task).Distinct().ToArray(),
            Destination=active.Count==1?first.Destination:"請分別查看支線步驟",
            Contact=active.Count==1?first.Contact:"",
            Missing=active.Count==1?first.Missing:"各支線目標分開核對"
        };
    }

    private QuestAction QuestConversation(StoryNode step,StoryGoal goal,int level,QuestAction action)
    {
        var dialogs=QuestEndDialogs(step);
        if (dialogs.Length!=1) return action;
        action=action with {Check="看完這段對話後，查看任務簿是否標為完成或啟用下一步。"};
        var source=DiscoveryCatalog.Current;
        if (!WorldPorts.Locations.TryGetValue(goal.Port,out var port) || !port.Facilities.Contains(2) ||
            !(goal.Detail.Contains("酒館") || goal.Detail.Contains(port.Pub) || goal.Name.Contains("酒館")))
            return action;
        var meetings=source.Locations.Meetings.GetValueOrDefault(dialogs[0].Id)??[];
        var roles=meetings.Where(m=>m.Port==port.Id).Select(m=>m.Role).Distinct().ToArray();
        if (roles is not [var role] || source.Locations.People.GetValueOrDefault(role) is not {Name.Length:>0} person)
            return action;
        bool ask=goal.Detail.Contains("打聽") || goal.Name.Contains("打探");
        bool enter=goal.Detail.StartsWith("進入",StringComparison.Ordinal) || goal.Name.StartsWith("進入",StringComparison.Ordinal);
        if (!ask && !enter && !goal.Detail.Contains(person.Name)) return action;
        action=action with {Destination=$"{port.Name} · {port.Pub}",Contact=person.Name,Missing="對話完成尚未確認"};
        if (!ask && !enter) return action;
        string detail=level>0?$"任務原文「{goal.Detail}」。{port.Pub}是當地的酒館。":"";
        bool needsEarlierTalk=meetings.Where(m=>m.Port==port.Id && m.Role==role)
            .SelectMany(m=>m.Appearance.Concat(m.Open)).Distinct()
            .Select(key=>Clause(new("條件",0,key))).OfType<StoryCondition>()
            .Any(c=>c.Aligned && Enumerable.Range(0,c.Types.Length)
                .Any(i=>c.Types[i]==4 && c.Amount[i]==1 && c.Param[i]!=dialogs[0].Id));
        string check="交談後看任務簿是否換了目標。";
        if (needsEarlierTalk) check+=$"找不到{person.Name}時，先確認前一段對話已完成，以及任務簿是否仍要求進入酒館。";
        return action with {Action=$"到{port.Name}的{port.Pub}找{person.Name}{(ask?"打聽消息":"交談")}。",Detail=detail,Check=check};
    }

    private sealed record QuestExpense(int Item,int Count);

    private QuestExpense? QuestCost(StoryNode step)
    {
        if (step.Kind!="目標" || Objective(step) is not {Conditions:[var key]} ||
            Clause(new("條件",0,key)) is not {Aligned:true,Types:[4],Amount:[1],Param2:[0]} ||
            QuestEndDialogs(step) is not [var dialog]) return null;
        var source=DiscoveryCatalog.Current.Stories;
        var expenses=Graph.Out(dialog)
            .Where(e=>!e.Candidate && e.Relation=="對話動作")
            .Select(e=>source.Actions.GetValueOrDefault(e.To.Token))
            .OfType<StoryAction>().Where(a=>a.Type==15).ToArray();
        if (expenses is not [{Args:[var item,var amount,..]} action] || action.Args.Skip(2).Any(arg=>arg!="0") ||
            !int.TryParse(item,out int id) || !int.TryParse(amount,out int count) || id<=0 || count<=0) return null;
        return new(id,count);
    }

    private long? QuestHave(int item,bool cargo)
    {
        var stock=Progress.Stock.GetValueOrDefault(item);
        long? count=cargo?stock?.Cargo:stock?.Bag;
        if (Frame!=null) return count;
        if (Progress.Errors.ContainsKey(AtlasKind.Item) ||
            (cargo?Progress.CargoError:Progress.BagError)!=null) return null;
        return count??0;
    }

    private (int Quantity,int Worn)? QuestEquipment(int item)
    {
        if (QuestSave==null) return null;
        try
        {
            var stock=QuestSave.ReadEquipment(item);
            return (stock.Quantity,stock.Worn);
        }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException)
        {
            return null;
        }
    }

    private QuestAction QuestDelivery(StoryNode step,int level,bool active,QuestAction action)
    {
        if (QuestCost(step) is not { } cost || action.Action.Length==0) return action;
        var atlas=DiscoveryCatalog.Current.Atlas;
        var key=new AtlasKey(AtlasKind.Item,cost.Item);
        if (!atlas.Entries.TryGetValue(key,out var item) || item.Name.Length==0) return action;
        bool cargo=SaveFile.CargoCategory(item.Id)!="";
        string container=cargo?"船艙":"背包";
        string unit="件";
        string required=$"需 {cost.Count} {unit}{item.Name}（{item.Category}）。";
        bool equipment=SaveFile.EquipmentCategory(item.Id)!="";
        string usable=equipment?"未穿戴的":"";
        string arrive=action.Action;
        string check=$"{action.Check}另查{container}是否扣除交付的{item.Name}。";
        if (!active) return action with {Detail=required+action.Detail,Check=check};
        var gear=equipment?QuestEquipment(item.Id):null;
        long? have=gear?.Quantity??QuestHave(item.Id,cargo);
        string stock=have.HasValue?$"{container}共 {have} {unit}。":"";
        int shortageFromWear=0;
        if (gear is { } known)
        {
            int available=known.Quantity-known.Worn;
            stock+=$"未穿戴 {available} {unit}，已穿戴 {known.Worn} {unit}。";
            if (available>=cost.Count) return action with {Detail=required+stock,Check=check,Missing="已備妥，交付待確認"};
            shortageFromWear=Math.Min(known.Worn,cost.Count-available);
            if (known.Quantity>=cost.Count)
                return action with {Action=$"缺 {cost.Count-available} {unit}未穿戴的{item.Name}。先卸下 {shortageFromWear} {unit}再交付。",
                    Detail=required+stock+$"卸下後，{arrive}。",Check=check,Destination="裝備欄",Contact="先卸下裝備",Missing=$"尚缺 {shortageFromWear} 件可交付的{item.Name}"};
        }
        if (have>=cost.Count)
        {
            string delivery=equipment?$"先在{container}確認有足量未穿戴的{item.Name}，再{arrive}。":arrive;
            string availability=equipment?"可交付件數未核對。若已穿戴，先卸下要交付的裝備。":"";
            return action with {Action=delivery,Detail=required+stock+availability,Check=check,
                Missing=equipment?"確認能否卸下交付":"數量已足，交付待確認"};
        }
        var routes=QuestStores(key);
        string[] stores=routes.Select(s=>WorldPorts.Name(s.Port)+s.Method).ToArray();
        string search=stores.Length switch
        {
            0=>"回遊戲查物品的取得途徑。",
            1=>$"先查{stores[0]}。",
            _=>$"可查看{string.Join("、",stores)}。"
        };
        string source=stores.Length>0?"商品設定有售，現貨待確認。":"";
        if (have==null)
            return action with {Action=$"先在{container}確認是否有足量{usable}{item.Name}。",
                Destination=container,Contact="先查庫存",Missing="可交付數量未讀",
                Detail=$"{required}可交付件數未核對。備妥後，{arrive}。缺貨時，{search}{source}",Check=check};
        string position=action.Position;
        if (level>0 && routes.Select(s=>s.Port).Distinct().ToArray() is [var shop])
        {
            var port=WorldPorts.Locations[shop];
            string stop=position.Length>0?$"。交付位置 {position}":"";
            position=$"補貨港口 {port.Name} · 出港點 {SailingCoordinates.Format(port.X,port.Z)}{stop}";
        }
        string remove=shortageFromWear>0?$"先卸下 {shortageFromWear} {unit}{item.Name}，還":"";
        return action with
        {
            Action=$"{remove}{(equipment && gear==null && have>0?"至少":"")}缺 {cost.Count-have} {unit}{item.Name}。{search}",
            Detail=$"{required}{stock}{source}備妥後，{arrive}。",
            Destination=stores.Length>0?string.Join("、",stores):"取得地點待確認",Contact="先補貨",
            Missing=$"尚缺 {cost.Count-have} 件{item.Name}"+(shortageFromWear>0?$"，另需卸下 {shortageFromWear} 件":""),
            Check=check,
            Position=position
        };
    }

    private static AtlasSource[] QuestStores(AtlasKey key)=>
        (DiscoveryCatalog.Current.Atlas.Sources.GetValueOrDefault(key)??[])
        .Where(s=>!s.Candidate && s.Method is "商店" or "黑市" or "交易所" && WorldPorts.Locations.ContainsKey(s.Port))
        .DistinctBy(s=>(s.Port,s.Method)).ToArray();

    internal sealed record Preparation(string[] Stores,string Item,long? Have,int Need,string Clue,string Coordinates);

    // 只在本局啟用的同來源目標補上行動指引。這些動作本身沒有任務完成旗標。
    internal Preparation? QuestPreparation(StoryNode root,StoryNode node,int level)
    {
        if (QuestSelection(root,node) is not {Active:true,Done:false} selection) return null;
        var expense=selection.Task.Dynamic && GuideUsesGoods(selection.Goal)?
            new QuestExpense(selection.Goal.Param1,selection.Goal.Param2):QuestCost(node);
        if (expense is { } cost)
        {
            var key=new AtlasKey(AtlasKind.Item,cost.Item);
            if (!DiscoveryCatalog.Current.Atlas.Entries.TryGetValue(key,out var item) || item.Name=="") return null;
            long? have=QuestHave(item.Id,selection.Task.Dynamic || SaveFile.CargoCategory(item.Id)!="");
            string[] stores=have>=cost.Count?[]:QuestStores(key).Select(s=>WorldPorts.Name(s.Port)+s.Method).ToArray();
            return new(stores,item.Name,have,cost.Count,"","");
        }
        if (QuestAtlasTarget(selection.Task,selection.Goal) is not {Clue:{ } clue} route ||
            !QuestAtlasRevealed(route,level) || QuestStep(root,node,level).Point is not { } point ||
            !DiscoveryCatalog.Current.Atlas.Points.TryGetValue(point,out var position)) return null;
        return new([],"",null,0,clue.Name,SailingCoordinates.Format(position.X,position.Z));
    }

    private sealed record QuestAtlasRoute(AtlasEntry? Clue,AtlasEntry? Map,AtlasEntry Target);

    private bool QuestAtlasHeld(QuestAtlasRoute route)=>
        route.Clue is { } clue && (Frame?.Clues.Any(c=>c.Id==clue.Id && c.Held)==true ||
            Journal.Any(c=>c.Id==clue.Id && c.Category is "現有線索" or "完成線索")) ||
        route.Map is {ItemId:>0} map && QuestHave(map.ItemId,false)>0;

    private bool QuestAtlasRevealed(QuestAtlasRoute route,int level)=>level==2 || QuestAtlasHeld(route);

    private static QuestAtlasRoute? QuestAtlasTarget(StoryTask task,StoryGoal goal)
    {
        if (task.Dynamic || goal.TraceType is not (4 or 5) || goal.Trace is not [var trace] || trace<=0)
            return null;
        var source=DiscoveryCatalog.Current;
        var atlas=source.Atlas;
        int matches=task.GoalIds.Select(id=>source.Stories.Goals.GetValueOrDefault(id))
            .Count(g=>g!=null && g.TraceType==goal.TraceType && g.Trace.SequenceEqual(goal.Trace));
        if (matches!=1) return null;
        var key=new AtlasKey(goal.TraceType==5?AtlasKind.Clue:AtlasKind.Map,trace);
        if (!atlas.Entries.TryGetValue(key,out var entry)) return null;
        var clue=goal.TraceType==5?entry:atlas.Entries.GetValueOrDefault(new(AtlasKind.Clue,entry.ClueId));
        var map=goal.TraceType==4?entry:atlas.Entries.GetValueOrDefault(new(AtlasKind.Map,entry.ReverseMap));
        if ((map?.Target??clue?.Target) is not { } target || map!=null && clue!=null &&
            (map.ClueId!=clue.Id || !clue.MatchesMap(map.Id,target)))
            return null;
        return atlas.Entries.TryGetValue(target,out var find)?new(clue,map,find):null;
    }

    private QuestAction QuestTreasure(StoryTask task,StoryGoal goal,int level,bool active,QuestAction action)
    {
        if (goal.TraceType is not (4 or 5)) return action;
        if (QuestAtlasTarget(task,goal) is not { } path)
            return action with {Detail="請在任務簿核對這一項的線索，個別位置待確認。"};
        var atlas=DiscoveryCatalog.Current.Atlas;
        var (clue,map,find)=path;
        var target=find.Key;
        if (!QuestAtlasRevealed(path,level)) return action with
        {
            Check="請先在任務簿核對線索或背包中的藏寶圖。尚未確認持有，無法判定已到場或已挖掘。"
        };
        string location="";
        if (atlas.Points.TryGetValue(target,out var point))
        {
            string coordinates=SailingCoordinates.Format(point.X,point.Z);
            location=FormattableString.Invariant($"海圖格 {point.Column}，{point.Line} · 世界 X {point.X:R}，Z {point.Z:R}");
            if (coordinates.Length>0) location=$"航行座標 {coordinates} · "+location;
        }
        action=action with
        {
            Detail=clue?.Detail??action.Detail,
            Position=location,
            Point=point==null?null:target
        };
        if (find.Key.Kind!=AtlasKind.Treasure || clue is not {Detail.Length:>0}) return action;
        var step=StoryNode.Goal(task.Dynamic,goal.Id);
        var clueNode=new StoryNode("線索",clue.Id);
        var taskNode=StoryNode.Task(task);
        // 只在同一對話直接接下此任務並獎勵這條線索時，才反查以它為條件的海域劇情。
        var grants=Graph.In(taskNode).Where(TaskAcceptance).SelectMany(e=>Graph.In(e.From))
            .Where(e=>!e.Candidate && e.From.Kind=="對話段" && e.Relation=="對話動作")
            .Select(e=>e.From).Distinct();
        bool sea=grants.Any(dialog=>Graph.Facts(dialog).Any(e=>!e.Candidate && e.To==clueNode && e.From.Kind=="獎勵")) &&
            Graph.In(clueNode).Where(e=>PositiveQuestCondition(e,27)).SelectMany(e=>Graph.In(e.From))
                .Where(e=>!e.Candidate && e.From.Kind=="海域事件").Select(e=>e.From).Distinct()
                .Any(hook=>Graph.Facts(hook).Any(e=>!e.Candidate && e.To.Kind=="對話段" && e.Relation=="對話"));
        bool dug=Frame==null && Journal.Any(e=>e.Category=="藏寶線索" && e.Id==find.Id && e.State=="已挖掘");
        var record=Journal.FirstOrDefault(c=>c.Id==clue.Id && c.Category=="現有線索");
        string advice=record?.State switch
        {
            "已讀"=>$"已讀「{clue.Name}」。",
            "未讀"=>$"先讀「{clue.Name}」。",
            _=>QuestAtlasHeld(path)?$"先核對手上的「{clue.Name}」。":""
        };
        var item=new AtlasKey(AtlasKind.Item,find.ItemId);
        bool reward=(atlas.Sources.GetValueOrDefault(item)??[])
            .Where(s=>s.Method=="寶物獎勵").Select(s=>s.Owner).Distinct().ToArray() is [var owner] && owner==target;
        if (active && QuestEndDialogs(step).Length>0 && (dug || reward && QuestHave(find.ItemId,false)>0))
        {
            string evidence=dug?"藏寶紀錄已列挖掘。":$"背包已有「{find.Name}」。";
            return action with {Action="看完取寶後的對話，再查看任務簿。",
                Detail=evidence,Check="確認這一步標為完成。獎勵領取另查。",Position="",Point=null};
        }
        return action with
        {
            Action="按線索前往藏寶點。"+clue.Detail,
            Detail=advice,
            Check=sea?"抵達後先查看線索地標附近有沒有出現海域劇情。若看過劇情，就依線索找寶物，取寶後核對對話與任務簿。挖掘與完成狀態仍待核對。":action.Check
        };
    }
}
