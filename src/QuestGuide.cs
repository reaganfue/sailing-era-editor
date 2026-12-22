using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record QuestOption(StoryNode Dialog,StoryNode Key,string Caption,string[] Outcomes);
internal sealed record QuestGuide(string Title,string Action,string Variable,string Value,string Requirement,
    string Completion,string[] Details)
{
    internal QuestOption[] Options { get; init; }=[];
    internal QuestGuideConditionGroup[] ConditionGroups { get; init; }=[];
    internal string[] Gifts { get; init; }=[];
}

internal sealed record QuestGuideCoverage(int QuestRows,int ObjectiveRows,int MatchedObjectiveRows,
    int UnmatchedObjectiveRows,int UninterpretedObjectiveRows,string[] Details)
{
    internal int ValidObjectiveRows { get; init; }
    internal int PartialObjectiveRows { get; init; }
    internal int MissingObjectiveReferences { get; init; }
    internal bool Available { get; init; }
    internal int ReviewedPartialObjectiveRows { get; init; }
    internal int PartialConditionGroups { get; init; }
    internal int PartialConditionRows { get; init; }
    internal int UnconfirmedPartialObjectiveRows { get; init; }
    internal IReadOnlySet<int> PartialIds { get; init; }=new HashSet<int>();
    internal string PlaytestSummary=>FormatPlaytests(PartialObjectiveRows,UnconfirmedPartialObjectiveRows);
    internal static string FormatPlaytests(int total,int pending)=>$"實測推進 {total-pending} 筆，待實測 {pending} 筆。";
}

internal sealed partial class WorldCatalog
{
    private static readonly Lazy<QuestGuideCoverage> FixedQuestCoverage=new(()=>
    {
        var stories=DiscoveryCatalog.Current.Stories;
        return CountQuestGuides(stories.Tasks,stories.Goals,stories.Conditions,stories.TaskError);
    });

    private QuestGuideCoverage? localQuestCoverage;
    internal QuestGuideCoverage QuestGuideCoverage=>FixedQuestCoverage.Value;
    internal QuestGuideCoverage LocalQuestGuideCoverage=>localQuestCoverage??=Local is { } local?
        CountQuestGuides(local.Tasks,local.Goals,local.Conditions,null):
        new(0,0,0,0,0,["本槽委託定義未讀取。"]);

    private static QuestGuideCoverage CountQuestGuides(Dictionary<int,StoryTask> tasks,
        Dictionary<int,StoryGoal> goals,Dictionary<string,StoryCondition> conditions,string? error)
    {
        if (error!=null) return new(0,0,0,0,0,[error]);
        var links=tasks.Values.SelectMany(t=>t.GoalIds.Select(id=>(Task:t.Id,Id:id))).ToArray();
        var matched=links.Select(r=>r.Id).Where(goals.ContainsKey).ToHashSet();
        var owners=links.ToLookup(r=>r.Id,r=>r.Task);
        var partialIds=new HashSet<int>();
        int missing=links.Count(r=>!goals.ContainsKey(r.Id));
        int valid=0,partial=0,unknown=0,reviewed=0,partialGroups=0,partialTerms=0,unconfirmed=0;
        var partialTypes=new Dictionary<int,int>();
        foreach (int id in matched)
        {
            var goal=goals[id];
            var keys=goal.Conditions.Where(k=>k is not ("" or "0")).ToArray();
            var groups=keys.Select(conditions.GetValueOrDefault).OfType<StoryCondition>()
                .Where(c=>c.Aligned).ToArray();
            var terms=groups.SelectMany(c=>c.Types.Select((type,i)=>(Type:type,
                Supported:QuestRecognized(type,c.Param[i],c.Amount[i],c.Param2[c.Param2.Length==1?0:i])))).ToArray();
            foreach (var term in terms.Where(t=>!t.Supported))
                partialTypes[term.Type]=partialTypes.GetValueOrDefault(term.Type)+1;
            if (string.IsNullOrWhiteSpace(goal.Name) && string.IsNullOrWhiteSpace(goal.Detail)) unknown++;
            else if (groups.Length!=1 || groups.Length!=keys.Length || terms.Length!=1 ||
                terms.Any(t=>!t.Supported))
            {
                partial++;
                partialIds.Add(id);
                partialGroups+=keys.Length;
                partialTerms+=terms.Length;
                if (keys.Length>0 && groups.Length==keys.Length &&
                    groups.All(g=>g.Types.Select((type,i)=>QuestTermInterpreted(type,g.Param[i],g.Amount[i],
                        g.Param2[g.Param2.Length==1?0:i])).All(known=>known))) reviewed++;
                // 保留原表分母。僅計入有同版操作前後對照的目標，不從同類型或已完成狀態推算。
                if (groups.Length!=1 || !owners[id].Any(owner=>ObservedCaptain(tasks[owner],goal,groups[0])))
                    unconfirmed++;
            }
            else valid++;
        }
        var details=new List<string>
        {
            $"可判讀 {valid}，部分可判讀 {partial}，無可讀目標 {unknown}。",
            $"原部分可判讀的目標已逐項說明 {reviewed}/{partial} 筆（{partialGroups} 組、{partialTerms} 項）。"+
                QuestGuideCoverage.FormatPlaytests(partial,unconfirmed),
            $"未配對原表目標 {goals.Count-matched.Count}，缺定義的任務目標引用 {missing}。"
        };
        if (partialTypes.Count>0)
            details.Add("原單項判讀基準以外　"+string.Join("、",partialTypes.OrderBy(p=>p.Key)
                .Select(p=>$"{StoryCondition.Label(p.Key)} {p.Value} 項"))+"。");
        return new(tasks.Count,goals.Count,matched.Count,goals.Count-matched.Count,unknown,details.ToArray())
        {
            Available=true,ValidObjectiveRows=valid,PartialObjectiveRows=partial,MissingObjectiveReferences=missing,
            ReviewedPartialObjectiveRows=reviewed,PartialConditionGroups=partialGroups,
            PartialConditionRows=partialTerms,UnconfirmedPartialObjectiveRows=unconfirmed,PartialIds=partialIds
        };
    }

    // 僅計入已有欄位或同版對照支持的單一條件。原文可以支援行動，條件組合另核。
    private static bool QuestRecognized(int type,long parameter,long amount,long second)=>type switch
    {
        0=>parameter==0 && amount==0 && second==0,
        2 or 4 or 9 or 27 or 33=>parameter>0 && amount==1 && second==0,
        8=>parameter>0 && amount==1 && second==0,
        _=>false
    };

    internal QuestGuide GuideStep(StoryNode root,StoryNode step,int level)
    {
        if (QuestSelection(root,step) is not { } selected)
            return new("目標待核對","","目標來源","未配對","缺同來源目標設定。","請在任務簿核對目標。",[]);
        var (task,goal,active,done)=selected;
        var proof=Proofs.GetValueOrDefault(step);
        bool unverifiedDone=done && proof is not {Done:true,Conflict:false} &&
            Proofs.GetValueOrDefault(root) is not {Done:true,Conflict:false};
        if (unverifiedDone) done=false;
        if (level<2 && !active && proof is not {Done:true,Conflict:false})
            return new("未公開步驟","","","未讀到可公開的步驟","","",[]);
        bool extra=task.Extra.Contains(goal.Id) && !task.Objectives.Contains(goal.Id);
        bool ambiguous=task.Extra.Contains(goal.Id) && task.Objectives.Contains(goal.Id);
        string variable=ambiguous?"主／額外目標歸屬未核對":extra?"額外目標":"主任務目標";
        if (goal.Group>0) variable+=$" · 第 {goal.Group} 組";
        if (level>=2) variable+=$" · {(task.Dynamic?"本槽委託":"同版任務")} #{task.Id}／目標 #{goal.Id}";
        int? amount=ambiguous?null:GuideProgress(root,goal,extra);
        string state=proof is {Conflict:false,Done:true}?"已記錄完成":
            done?"任務已完成，個別目標明細待核對":active?"目前啟用":"未讀到啟用或完成";
        string value=$"{state} · 目標數量欄 {amount?.ToString()??"未讀"}";
        string text=GuideText(task,goal,string.IsNullOrWhiteSpace(goal.Detail)?goal.Name:goal.Detail);
        string title=GuideText(task,goal,string.IsNullOrWhiteSpace(goal.Name)?goal.Detail:goal.Name);
        title=string.Join(" ",title.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries));
        if (title.Length>25) title=title[..24]+"…";

        var published=unverifiedDone?EmptyQuestAction:QuestStep(root,step,level);
        string action=GuideText(task,goal,published.Action);
        if (level==2 && action.Length==0 && !done) action=text;
        string completion=done?state+"。":published.Check;
        if (completion.Length==0 && action.Length>0) completion="操作後回到任務簿，核對本步是否完成及下一步是否啟用。";
        var details=new List<string>();
        var requirements=new List<string>();
        var options=new List<QuestOption>();
        bool current=active && !done;
        if (current && published.Related.Length>0 && published.Detail.Length>0) details.Add(published.Detail);
        if (published.Position.Length>0) details.Add($"行動位置　{published.Position}");
        else if (goal.Port>0 && (current || level==2)) details.Add($"追蹤港口　{WorldPorts.Name(goal.Port)}");
        else if (task.Dynamic && task.Port>0) details.Add($"委託設定港口　{WorldPorts.Name(task.Port)}");
        if (level==2 && goal.TraceType is >0 and not (1 or 2) && goal.Trace.Any(i=>i>0) &&
            published.Position.Length==0)
            details.Add("追蹤設定已讀取，個別行動點位待核對。");

        if (QuestCost(step) is { } expense && (current || level==2))
        {
            string name=GuideItem(expense.Item),container=SaveFile.CargoCategory(expense.Item)!=""?"船艙":"背包";
            long? have=container=="船艙"?QuestHave(expense.Item,true):QuestHave(expense.Item,false);
            requirements.Add($"交付 {expense.Count} 件{name}。");
            if (current) value+=$" · {container} {(have is long quantity?$"{quantity} 件":"未讀")}";
            if (published.Detail.Length>0 && published.Related.Length==0) details.Add(published.Detail);
        }
        else if (task.Dynamic && GuideUsesGoods(goal))
        {
            string name=GuideItem(goal.Param1);
            long? have=QuestHave(goal.Param1,true);
            requirements.Add($"交付 {goal.Param2} 件{name}。");
            if (current)
            {
                value+=$" · 船艙 {(have is long quantity?$"{quantity} 件":"未讀")}";
                string check=have is long n && n<goal.Param2?$"還缺 {goal.Param2-n} 件，先補足。":
                    have==null?"先核對船艙。":"船艙數量已足。";
                action=$"{check}備妥 {goal.Param2} 件{name}後，"+
                    (task.Port>0?$"前往{WorldPorts.Name(task.Port)}，依委託簿交付。":"依委託簿確認交付地點及對象。");
                completion="交付後核對船艙數量、委託完成狀態與回報規則。";
            }
            else if (level==2 && !done)
                action=$"備妥 {goal.Param2} 件{name}，"+
                    (task.Port>0?$"前往{WorldPorts.Name(task.Port)}，依委託簿交付。":"依委託簿確認交付地點及對象。");
        }
        else if (goal.Items.Any(id=>id>0) && (current || level==2))
            requirements.Add("相關物品："+string.Join("、",goal.Items.Where(id=>id>0).Select(GuideItem))+"，數量及是否消耗待核對。");

        var conditionGroups=new List<QuestGuideConditionGroup>();
        for (int i=0;i<goal.Conditions.Length;i++)
        {
            string key=goal.Conditions[i], label=$"條件第 {i+1} 組";
            if (key is "" or "0") continue;
            if (level>=2)
                conditionGroups.Add(GuideObjectiveConditions(i+1,key,task,goal,requirements,details));
            else
                GuideGroup(label,key,task.Dynamic,level,requirements,objective:true);
        }
        var conditionKeys=goal.Conditions.Where(key=>key is not ("" or "0")).ToArray();
        if (current && !task.Dynamic && conditionKeys is [var coinKey] &&
            goal.Detail=="回收四枚凱撒金幣" && task.Detail.Contains("凱撒金幣下落") &&
            Clause(new("條件",0,coinKey)) is {Aligned:true,Types:[5,5,5,5,38],
                Param:[10114,10115,10116,10117,1015],Amount:[1,1,1,1,1]} coins &&
            coins.Param2.All(p=>p==0))
        {
            // 五條人物路線共用這四件同名物品。只盤點現有種類，事件和任務完成另讀。
            var items=coins.Param.Take(4).Select(p=>(Id:(int)p,Count:QuestHave((int)p,false))).ToArray();
            int held=items.Count(i=>i.Count>0), unknown=items.Count(i=>i.Count==null);
            value+=unknown==0?$" · 背包凱撒金幣 {held}/4":$" · 背包已確認 {held} 種，未讀 {unknown} 種";
            action=unknown>0?"先核對背包中四枚凱撒金幣的來歷。":
                held<4?$"背包還缺 {4-held} 種凱撒金幣。先核對取得紀錄與任務簿，再查《凱撒金幣下落》。":
                "四種凱撒金幣都在背包，回任務簿核對後續事件。";
            if (level==2)
            {
                foreach (var coin in items)
                {
                    string status=coin.Count switch {null=>"未讀",0=>"背包缺少",_=>"背包已有"};
                    var entry=DiscoveryCatalog.Current.Atlas.Entries.GetValueOrDefault(new(AtlasKind.Item,coin.Id));
                    details.Add($"{status} #{coin.Id}　{entry?.Detail}");
                }
                requirements.Insert(0,string.Join("　",items.Select(i=>$"#{i.Id} "+
                    (i.Count switch {null=>"未讀",0=>"缺少",_=>"已有"}))));
            }
        }
        if (conditionKeys.Length>1 || conditionKeys.Any(k=>Clause(new(task.Dynamic?"委託條件":"條件",0,k))?.Types.Length>1))
            requirements.Add("逐項列出原表設定，組合（同時或擇一）及檢查順序未核對。");
        if (requirements.Count==0) requirements.Add("任務表未提供可判讀的條件，請依任務簿核對。");

        var matchedGifts=level==2 && Proofs.GetValueOrDefault(root) is {Active:true,Done:not true,Conflict:false} &&
            !unverifiedDone?BernardGifts(task):[];
        if (level>=2)
        {
            if (!task.Dynamic && QuestGuideCoverage.PartialIds.Contains(goal.Id))
            {
                string evidence="條件驗證　原版觸發待實測。";
                if (conditionGroups is [{Source:var source}] && ObservedCaptain(task,goal,source))
                    evidence="條件驗證　原版實測已推進。本局進度請看目前值。";
                else if (matchedGifts is [(5010101,33012),(5010102,33006),(5010103,33044),(5010104,34030)])
                    evidence="原版讀檔對照　副本已持有並有取得紀錄時，單件只完成對應一步，四件齊備時任務完成。"+
                        "僅有取得紀錄時四步都未完成。自然取得的原版觸發待實測。本局請看任務簿。";
                requirements.Insert(0,evidence);
            }
            GuideObjectiveParameters(task,goal,details);
            details.AddRange(VariableReferences(root,step));
            if (text.Length>0 && text!=action) details.Add($"任務目標文字　{text}");
            GuideNarrative(root,step,task,goal,details,options);
        }
        if (title.Length==0) title="目標名稱待核對";
        if (action.Length==0 && !done) action="請在任務簿核對這一步的行動。";
        string[] gifts=matchedGifts.Select(g=>
        {
            string stock=QuestHave(g.Item,false) is long have?$"背包 {have} 件":"背包未讀";
            string progress=Proofs.GetValueOrDefault(new("目標",g.Goal)) switch
            {
                {Conflict:false,Done:true}=>"已完成",
                {Conflict:false,Active:true}=>"進行中",
                _=>"未確認"
            };
            return $"{GuideItem(g.Item)}　{stock}　{progress}";
        }).ToArray();
        return new(title,action,variable,value,string.Join("\n",requirements),completion,
            details.Distinct().ToArray()){Options=options.ToArray(),ConditionGroups=conditionGroups.ToArray(),Gifts=gifts};
    }

    private int? GuideProgress(StoryNode root,StoryGoal goal,bool extra)
    {
        var node=StoryNode.Goal(root.Kind=="委託",goal.Id);
        if (Proofs.GetValueOrDefault(node) is not {Conflict:false} ||
            Proofs.GetValueOrDefault(root) is not {Conflict:false}) return null;
        if (Frame!=null)
        {
            var mission=Frame.Doing?.SingleOrDefault(m=>m.Id==root.Id);
            return (extra?mission?.Extra:mission?.Objectives)?.SingleOrDefault(g=>g.Id==goal.Id &&
                (goal.Group<=0 || g.Index==goal.Group))?.Amount;
        }
        var row=Journal.SingleOrDefault(e=>e.TaskData!=null && e.Id==root.Id);
        return row?.TaskData?.Goals.SingleOrDefault(g=>g.Id==goal.Id && g.Extra==extra &&
            (goal.Group<=0 || g.Step==goal.Group))?.Amount;
    }

    private static bool GuideUsesGoods(StoryGoal goal)=>goal.Param1>0 && goal.Param2>0 &&
        (goal.Name+goal.Detail).Contains("item%") && (goal.Name+goal.Detail).Contains("amount%");

    private static string GuideText(StoryTask task,StoryGoal goal,string text)=>task.Dynamic?
        text.Replace("item%",goal.Param1>0?GuideItem(goal.Param1):"指定貨品")
            .Replace("amount%",goal.Param2>0?goal.Param2.ToString():"數量待核對"):text;

    private static string GuideItem(int id)=>GuideAtlas(AtlasKind.Item,id,"物品");
    private static string GuideAtlas(AtlasKind type,int id,string label)=>
        DiscoveryCatalog.Current.Atlas.Entries.GetValueOrDefault(new(type,id)) is {Name.Length:>0} e?
            e.Name:$"{label} #{id}（名稱待核對）";

    private string GuidePerson(int id)=>DiscoveryCatalog.Current.Locations.People.GetValueOrDefault(id) is {Name.Length:>0} p?
        p.Name:$"人物 #{id}（名稱待核對）";

    private void GuideGroup(string label,string key,bool local,int level,List<string> lines,bool objective=false)
    {
        if (key is "" or "0") return;
        if (Clause(new(local?"委託條件":"條件",0,key)) is not {Aligned:true} group)
        {
            lines.Add($"{label}　條件定義缺少或欄位未對齊。"+(level>=2?$"（{key}）":""));
            return;
        }
        for (int i=0;i<group.Types.Length;i++)
        {
            int type=group.Types[i];
            long p=group.Param[i],n=group.Amount[i],q=group.Param2[group.Param2.Length==1?0:i];
            string input=level>=2?$"（條件 {key} · 參數 {p}／數值 {n}／第二參數 {q}）":"";
            string text=objective && type==22 && QuestTermInterpreted(type,p,n,q)?
                QuestDutyInstruction((int)p,(int)n):GuideCondition(type,p,n,q,local,level>=2);
            lines.Add($"{label} · 第 {i+1} 項　{text}{input}");
        }
        if (level>=2 && group.Result is int result) lines.Add($"{label}　回傳索引 {result}，觸發含意待核對。");
    }

    private string GuideCondition(int type,long p,long n,long q,bool local,bool full)
    {
        int id=p is >0 and <=int.MaxValue?(int)p:0;
        int second=n is >0 and <=int.MaxValue?(int)n:0;
        string Port(int i)=>WorldPorts.Locations.GetValueOrDefault(i)?.Name??$"港口 #{i}（名稱待核對）";
        string Linked(string kind,int i)=>Definition(new(kind,i))?.Name??$"{kind} #{i}";
        string Team()=>(Frame!=null?Frame.Roles.FirstOrDefault(r=>r.Id==id)?.InTeam:
            Members.GetValueOrDefault(id)?.Languages.InTeam) switch
            {
                true=>"已讀到在隊",false=>"已讀到未在隊",_=>"在隊狀態未讀"
            };
        return type switch
        {
            0 when QuestRecognized(type,p,n,q)=>"未設額外條件。",
            1 when id>0=>$"核對海域「{DiscoveryCatalog.Current.Locations.Seas.GetValueOrDefault(id,$"#{id}")}」，抵達範圍待核對。",
            2 when QuestRecognized(type,p,n,q)=>$"停靠{Port(id)}。目前{(StoryPort>0?Port(StoryPort):"未讀到停靠港")}。",
            2 when id>0=>$"核對停靠港口「{Port(id)}」的條件。",
            4 when QuestRecognized(type,p,n,q)=>"完成本組指定對話，對話完成紀錄未讀。",
            4 when id>0=>"核對指定對話的完成旗標與觸發方向。",
            5 or 113 when id>0=>$"核對「{GuideItem(id)}」的取得紀錄。取得紀錄與現有庫存分開。",
            6 when id>0=>full?$"核對「{Linked(local?"委託":"任務",id)}」的完成紀錄，旗標方向待核對。":
                "核對相關任務完成紀錄，旗標方向待核對。",
            8 when QuestRecognized(type,p,n,q)=>"結束本步指定戰鬥，再核對戰鬥結果是否推進目標。",
            9 when QuestRecognized(type,p,n,q)=>$"讓{GuidePerson(id)}留在隊中，目前{Team()}。",
            10 when id>0=>$"購買「{GuideItem(id)}」，設定數量欄 {n}，以任務簿確認是否達標。",
            11 or 26 when id>0=>$"核對{(full?$"「{Objective(StoryNode.Goal(local,id))?.Name??$"目標 #{id}"}」":"相關目標")}"+
                $"的{(type==11?"完成":"啟用")}紀錄，旗標方向待核對。",
            15=>$"核對月份限制，目前月份 {StoryDate?.Month.ToString()??"未讀"}，範圍規則待核對。",
            22 when id>0=>$"核對{GuidePerson(id)}的艙室派任，指定艙室及替代人物規則待核對。",
            27 when QuestRecognized(type,p,n,q)=>full || Frame?.Clues.Any(c=>c.Id==id && c.Held)==true ||
                Journal.Any(c=>c.Id==id && c.Category is "現有線索" or "完成線索")?
                $"取得線索「{GuideAtlas(AtlasKind.Clue,id,"線索")}」。":"先在任務簿核對所需線索。",
            29 when id>0=>$"提升{Port(id)}貢獻，設定數值 {n}。",
            30 when p>0=>$"核對金幣條件，設定金額 {p:N0}，比較方向待核對。",
            33 when QuestRecognized(type,p,n,q)=>$"適用主角「{GuidePerson(id)}」，{(StoryHero==id?"符合目前主角":StoryHero>0?"目前主角不同":"目前主角未讀")}。",
            34 when id>0=>$"核對發現物「{GuideAtlas(AtlasKind.Discovery,id,"發現物")}」的持有條件。",
            37 when second>0=>full?$"回報「{Linked(local?"委託":"任務",second)}」，交付方式依受理處及任務簿。":
                "依任務簿回到受理處回報。",
            38 when id>0=>"抵達相關陸地探索地點後，完成指定事件並核對任務簿。",
            50 when p>0=>$"核對艦隊船數，設定數值 {p}，比較方向待核對。",
            51 or 52 or 121 when id>0=>$"核對{Port(id)}的{StoryCondition.Label(type)}，設定數值 {n}。",
            61 when q is >0 and <=int.MaxValue && p==1 && WorldPorts.Locations.ContainsKey((int)q)=>
                $"核對{Port((int)q)}的圖鑑紀錄。",
            62 when second>0=>$"核對{(id>0?GuidePerson(id):"船員")}的{RoleNames.Skill(second)}技能，"+
                $"設定等級欄 {q}，比較方向待核對。",
            64 when id>0=>$"核對{GuidePerson(id)}等級，設定數值 {n}。",
            110 when id>0=>$"需要追加內容「{DiscoveryCatalog.Current.Stories.Dlc.GetValueOrDefault(id,$"#{id}")}」，持有狀態未讀。",
            112 when second>0=>$"核對{GuidePerson(second)}的僚艦艦長派任。",
            124 or 128 when id>0=>$"核對船艙內「{GuideItem(id)}」，設定數量 {n}，目前 "+
                (QuestHave(id,true) is long have?$"{have} 件。":"未讀。"),
            _=>$"{StoryCondition.Label(type)}，適用對象、比較方向或觸發規則待核對。"
        };
    }

    private void GuideNarrative(StoryNode root,StoryNode step,StoryTask task,StoryGoal goal,List<string> details,List<QuestOption> options)
    {
        var source=DiscoveryCatalog.Current;
        var stories=source.Stories;
        if (task.Role>0) details.Add($"任務指定人物　{GuidePerson(task.Role)}。");
        if (task.Days is >0) details.Add($"設定期限　{task.Days} 日。");
        if (Proofs.GetValueOrDefault(root) is {Conflict:false,Active:true} &&
            Deadlines.FirstOrDefault(d=>d.Id==root.Id)?.Remaining is int days)
            details.Add($"進度剩餘期限　{days} 日。");
        if (task.Dynamic && task.Influence!=0) details.Add($"委託勢力欄　{task.Influence}，影響時機待核對。");
        if (goal.Location>0) details.Add($"目標地點欄 #{goal.Location}，實際地點待核對。");
        if (stories.LinkError!=null) details.Add(stories.LinkError);

        var queue=new Queue<(StoryNode Dialog,string Relation)>();
        void Action(string label,StoryEdge edge)
        {
            if (!stories.Actions.TryGetValue(edge.To.Token,out var action))
            {
                details.Add($"{label}　動作設定待核對（{edge.To.Token}）。");
                return;
            }
            int.TryParse(action.Args.FirstOrDefault(),out int id);
            string body=action.Type switch
            {
                1 when id>0=>"播放對話",
                2 when stories.Tasks.TryGetValue(id,out var t)=>$"接取「{t.Name}」",
                3 when id>0=>$"取得線索「{GuideAtlas(AtlasKind.Clue,id,"線索")}」",
                6 when WorldPorts.Locations.TryGetValue(id,out var port)=>$"停靠{port.Name}",
                14 or 17 or 20 when id>0=>$"{action.Name}「{GuidePerson(id)}」",
                15 when id>0 && action.Args.Length>=2 && int.TryParse(action.Args[1],out int n) && n>0=>
                    $"消耗 {n} 件{GuideItem(id)}",
                16 when id>0=>$"取得發現物「{GuideAtlas(AtlasKind.Discovery,id,"發現物")}」",
                _=>$"{action.Name}，參數作用待核對"
            };
            details.Add($"{label}　{body}。（動作 {action.Key} · {string.Join("／",action.Args)}）");
            if (action.Type==1 && id>0) queue.Enqueue((new("對話段",id),label));
        }

        void Reward(string label,StoryNode reward)
        {
            var rows=Graph.Out(reward).ToArray();
            if (rows.Length==0)
            {
                details.Add($"{label}　獎勵設定待核對（{reward.Token}）。");
                return;
            }
            foreach (var row in rows)
            {
                string target=row.To.Kind switch
                {
                    "物品"=>GuideItem(row.To.Id),"人物"=>GuidePerson(row.To.Id),
                    "線索"=>GuideAtlas(AtlasKind.Clue,row.To.Id,"線索"),
                    _=>$"{row.To}（對應項目待核對）"
                };
                details.Add($"{label}　{target} · {row.Evidence}（{reward.Token}）");
            }
        }

        void Trigger(string label,int id)
        {
            if (task.Dynamic || !stories.Events.TryGetValue(("任務事件",id),out var trigger))
            {
                details.Add($"{label}　事件 #{id} 的所屬或定義待核對。");
                return;
            }
            details.Add($"{label}　任務事件 #{id}。");
            foreach (var k in trigger.Conditions) GuideGroup(label,k,false,2,details);
            foreach (var edge in Graph.Out(new(trigger.Source,id)).Where(e=>e.To.Kind=="動作")) Action(label,edge);
        }

        foreach (int id in task.Active.Where(i=>i>0)) Trigger("任務啟用",id);
        foreach (int id in goal.Active.Where(i=>i>0)) Trigger("目標啟用",id);
        foreach (int id in task.Finish.Where(i=>i>0)) Trigger("任務完成",id);
        if (!task.Dynamic)
        {
            foreach (var dialog in QuestEndDialogs(step)) queue.Enqueue((dialog,"目標完成條件"));
            foreach (var edge in Graph.In(root).Where(TaskAcceptance))
                foreach (var entrance in Graph.In(edge.From).Where(e=>!e.Candidate &&
                    e.From.Kind is "對話段" or "選項" or "一般事件" or "港口事件" or "設施事件" or "海域事件"))
                {
                    var entry=entrance.From;
                    if (entry.Kind=="對話段") queue.Enqueue((entry,"接取來源"));
                    else if (entry.Kind=="選項")
                    {
                        foreach (var option in Graph.In(entry).Where(e=>!e.Candidate && e.From.Kind=="對話段"))
                            queue.Enqueue((option.From,"接取來源"));
                    }
                    else if (stories.Events.GetValueOrDefault((entry.Kind,entry.Id)) is { } sourceEvent)
                    {
                        details.Add($"接取來源　{entry} · {sourceEvent.Location}。");
                        foreach (string key in sourceEvent.Conditions) GuideGroup("接取事件條件",key,false,2,details);
                    }
                }
        }
        foreach (var reward in Graph.Out(root).Where(e=>e.To.Kind=="獎勵"))
            Reward(reward.Relation,reward.To);

        var seen=new HashSet<StoryNode>();
        foreach (var entry in queue.Distinct().ToArray())
            GuideDialogSites(entry.Dialog,entry.Relation,details);
        while (queue.TryDequeue(out var entry))
        {
            var (dialog,label)=entry;
            if (!seen.Add(dialog)) continue;
            string text=stories.Captions.GetValueOrDefault(dialog,"");
            details.Add($"{label}　{dialog}"+(text.Length>0?$"「{text}」":"（對話文字待核對）"));
            foreach (var edge in Graph.Out(dialog).Where(e=>e.To.Kind!="人物"))
            {
                if (edge.To.Kind=="對話段" && !edge.Candidate) queue.Enqueue((edge.To,edge.Relation));
                else if (edge.To.Kind=="條件") GuideGroup("接續條件",edge.To.Token,false,2,details);
                else if (edge.To.Kind=="動作") Action(edge.Relation,edge);
                else if (edge.To.Kind=="獎勵") Reward(edge.Relation,edge.To);
                else if (edge.To.Kind=="選項")
                {
                    string choice=stories.Captions.GetValueOrDefault(edge.To,"文字待核對");
                    details.Add($"對話選項　「{choice}」（{edge.To}）。");
                    int start=details.Count;
                    foreach (var child in Graph.Out(edge.To))
                    {
                        if (child.To.Kind=="條件") GuideGroup(child.Relation,child.To.Token,false,2,details);
                        else if (child.To.Kind=="動作") Action(child.Relation,child);
                        else if (child.To.Kind=="獎勵") Reward(child.Relation,child.To);
                        else if (child.To.Kind=="對話段" && !child.Candidate)
                        {
                            details.Add($"{child.Relation}　{child.To}「{stories.Captions.GetValueOrDefault(child.To,"文字待核對")}」");
                            queue.Enqueue((child.To,child.Relation));
                        }
                        else if (child.Candidate) details.Add($"{child.Relation}　對話關聯待核對（{child.To}）。");
                    }
                    if (!edge.Candidate) options.Add(new(dialog,edge.To,choice,details.Skip(start).ToArray()));
                }
                else if (edge.Candidate) details.Add($"{edge.Relation}　對話關聯待核對（{edge.To}）。");
            }
        }
    }

    private void GuideDialogSites(StoryNode dialog,string label,List<string> details)
    {
        var source=DiscoveryCatalog.Current;
        foreach (var meeting in source.Locations.Meetings.GetValueOrDefault(dialog.Id)??[])
        {
            details.Add($"{label}的話題地點　{WorldPorts.Name(meeting.Port)} · {GuidePerson(meeting.Role)} · {meeting.Phase}。");
            foreach (var (name,keys) in new[]{("人物出現",meeting.Appearance),("話題開放",meeting.Open),("話題結束",meeting.End)})
                foreach (string key in keys) GuideGroup(name,key,false,2,details);
        }
        foreach (var action in Graph.In(dialog).Where(e=>!e.Candidate && e.From.Kind=="動作" && e.Relation=="對話"))
            foreach (var hook in Graph.In(action.From).Where(e=>!e.Candidate && e.From.Kind is "港口事件" or "設施事件" or "海域事件"))
                if (source.Stories.Events.GetValueOrDefault((hook.From.Kind,hook.From.Id)) is { } trigger)
                {
                    details.Add($"{label}的觸發設定　{trigger.Source} · {trigger.Location}（事件 #{trigger.Id}）。");
                    foreach (string key in trigger.Conditions) GuideGroup("地點事件條件",key,false,2,details);
                }
    }
}
