using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SailingEra;

internal sealed record QuestGuideCondition(int Type,long Parameter,long Amount,long SecondParameter,string Text);
internal sealed record QuestGuideConditionGroup(int Ordinal,string Key,StoryCondition? Source,QuestGuideCondition[] Terms);

internal sealed partial class WorldCatalog
{
    // 項目語意有同版類型和欄位對照。這裡不判定整組成立或遊戲執行結果。
    private static bool QuestTermInterpreted(int type,long p,long n,long q)=>type switch
    {
        0=>QuestRecognized(type,p,n,q),
        2 or 4 or 5 or 6 or 8 or 9 or 10 or 19 or 26 or 27 or 28 or 30 or 33 or 34 or 35 or 38 or 50 or
            110 or 120 or 128=>p is >0 and <=int.MaxValue && n>=0 && q==0,
        22=>p is 110 or 119 && n is >0 and <=int.MaxValue && q==1,
        29=>p is >0 and <=int.MaxValue && n>0 && q==1,
        37=>p==4 && n is >0 and <=int.MaxValue && q==0,
        61=>p==1 && n==1 && q is >0 and <=int.MaxValue && WorldPorts.Locations.ContainsKey((int)q),
        62=>p is >=0 and <=int.MaxValue && n is >0 and <=int.MaxValue && q>=0,
        112=>p>0 && n is >0 and <=int.MaxValue && q==0,
        _=>false
    };

    private QuestGuideConditionGroup GuideObjectiveConditions(int ordinal,string key,StoryTask task,StoryGoal goal,
        List<string> requirements,List<string> details)
    {
        string label=$"條件第 {ordinal} 組";
        string origin=task.Dynamic?"本槽委託條件表":$"Build {Game.Supported} 同版條件表";
        var group=Clause(new(task.Dynamic?"委託條件":"條件",0,key));
        if (group is not {Aligned:true})
        {
            requirements.Add($"{label}　條件定義缺少或欄位未對齊。");
            details.Add($"{label} · {origin} · {key}"+(group==null?"，找不到原始列。":$"\n{group.Describe(DiscoveryCatalog.Current.Stories)}"));
            return new(ordinal,key,group,[]);
        }

        var terms=new QuestGuideCondition[group.Types.Length];
        details.Add($"{label} · {origin} · {key}"+
            (group.Result is int result?$" · 回傳索引 {result}，索引用途和計算方式未核對。":" · 回傳索引省略。"));
        for (int i=0;i<terms.Length;i++)
        {
            int type=group.Types[i];
            long p=group.Param[i], n=group.Amount[i], q=group.Param2[group.Param2.Length==1?0:i];
            string item=$"{label} · 第 {i+1} 項";
            string text=GuideObjectiveCondition(task,goal,group,type,p,n,q);
            terms[i]=new(type,p,n,q,text);
            requirements.Add($"{item}　{text}");
            details.Add($"{item} · {StoryCondition.Label(type)}（類型 {type}） · 參數 {p}／數值 {n}／第二參數 {q}。");
        }
        return new(ordinal,key,group,terms);
    }

    private static void GuideObjectiveParameters(StoryTask task,StoryGoal goal,List<string> details)
    {
        if (goal.TraceType!=0 || goal.Trace.Length>0)
            details.Add($"追蹤設定　類型 {goal.TraceType} · 原值 [{string.Join("、",goal.Trace)}]。");
        if (task.Dynamic && (goal.Param1!=0 || goal.Param2!=0))
            details.Add($"本槽委託參數　第一欄 {goal.Param1} · 第二欄 {goal.Param2}。"+
                (GuideUsesGoods(goal)?"依委託原文代換貨品及交付數量。":"欄位用途未核對。"));
    }

    // R36 哥本哈根、R40 勃固。只套用同版同一目標的整組條件，排除同號委託。
    internal static bool ObservedCaptain(StoryTask? task,StoryGoal goal,StoryCondition? condition)=>
        task is {Dynamic:false} && task.GoalIds.Contains(goal.Id) && goal.Conditions is [var key] &&
        condition is {Types:[112],Param:[1],Amount:[var person],Param2:[0],Result:null} &&
        condition.Key==key && key==$"TaskObjective_Condition_{goal.Id}" &&
        (task.Id,goal.Id,person) is (80001,8000101,131) or (82001,8200101,113);

    private string GuideObjectiveCondition(StoryTask task,StoryGoal goal,StoryCondition group,int type,long p,long n,long q)
    {
        if (!QuestTermInterpreted(type,p,n,q)) return GuideCondition(type,p,n,q,task.Dynamic,true);
        int id=(int)p, second=(int)n;
        const string zero="，零值含意未核對。";
        const string comparison="比較方式未核對。";
        string Port(int port)=>WorldPorts.Locations.GetValueOrDefault(port)?.Name??$"港口 #{port}（名稱未核對）";
        string Number(long? number,string unit)=>number is long value?$"{value:N0}{unit}":"未讀";
        string CurrentPort()=>StoryPort>0?Port(StoryPort):QuestSave!=null?"未入港":"未讀";
        string Item(int item)=>GuideItem(item);
        string Cargo(int item)=>Number(QuestHave(item,true)," 件");
        string Dialog()=>DiscoveryCatalog.Current.Stories.Captions.ContainsKey(new("對話段",id))?
            $"對話段 #{id}":$"對話段 #{id}（原文未配對）";
        string Stock(int item)
        {
            if (SaveFile.CargoCategory(item)!="") return $"船艙 {Cargo(item)}";
            return $"背包 {Number(QuestHave(item,false)," 件")}";
        }
        string Proof(StoryNode node,bool active)
        {
            if (Proofs.GetValueOrDefault(node) is {Conflict:false} proof &&
                (active?proof.Active:proof.Done) is bool value) return value?"有紀錄":"讀到否";
            if (!active && node.Kind=="任務" &&
                Proofs.GetValueOrDefault(new("當局完成",node.Id)) is {Conflict:false,Done:true}) return "有完成紀錄";
            return "未讀";
        }
        string TaskCondition()
        {
            var target=new StoryNode(task.Dynamic?"委託":"任務",id);
            string name=Definition(target)?.Name??$"{target.Kind} #{id}（此來源未配對定義）";
            return $"核對「{name}」的完成紀錄，目前{Proof(target,false)}"+
                (n==1?"。完成規則和其他前置須以任務簿核對。":zero);
        }
        string Submission()
        {
            var target=new StoryNode(task.Dynamic?"委託":"任務",second);
            if (task.Id!=second || Definition(target)?.GoalIds.Contains(goal.Id)!=true)
                return $"依受理處核對任務回報，引用歸屬未核對。提交模式 {p} 的細則未核對。";
            return $"回報「{task.Name}」。依任務簿確認受理處及交付方式。提交模式 {p} 的細則未核對。";
        }
        string Discovery()
        {
            var key=new AtlasKey(AtlasKind.Discovery,id);
            return QuestDiscoveryCondition(GuideAtlas(key.Kind,id,"發現物"),n,
                Progress.Errors.ContainsKey(key.Kind),Progress.States.GetValueOrDefault(key));
        }
        return type switch
        {
            0=>"未設額外條件。",
            2 when n==1=>$"停靠{Port(id)}。目前港口：{CurrentPort()}。",
            2=>$"在{Port(id)}核對停靠條件。目前港口：{CurrentPort()}"+(n==0?zero:$"，判定欄 {n} 的含意未核對。"),
            4 when n==1=>$"完成指定對話，再查任務簿（{Dialog()}）。對話完成紀錄未讀。",
            4=>$"查看指定對話（{Dialog()}）。對話完成紀錄未讀"+(n==0?zero:$"，旗標 {n} 的方向未核對。"),
            5 when n>0=>$"蒐集「{Item(id)}」，設定數量 {n} 件。{Stock(id)}，{QuestItemHistory(id)}。數量採計方式未核對。",
            5=>$"查看「{Item(id)}」的取得紀錄。{Stock(id)}，{QuestItemHistory(id)}"+zero,
            6=>TaskCondition(),
            8=>$"結束指定戰鬥後核對任務簿。戰鬥 #{id} 的勝負紀錄與接受結果未核對。",
            9=>GuideCondition(type,p,n,q,task.Dynamic,true),
            10 when n>0=>$"購買{Item(id)}，設定數量 {n} 件。{Stock(id)}，購買採計方式未核對。",
            10=>$"查看「{Item(id)}」的購買紀錄"+zero,
            19=>$"核對本步的航行天數（天數原值 {p}）。{comparison}本步起算與天數未讀。",
            22=>QuestDutyInstruction(id,second)+QuestDuty(second)+"派任觸發方式未核對。",
            26=>$"在任務簿核對目標啟用狀態。目前{Proof(StoryNode.Goal(task.Dynamic,id),true)}"+
                (n==0?zero:$"，旗標 {n} 的方向未核對。"),
            27=>$"取得線索「{GuideAtlas(AtlasKind.Clue,id,"線索")}」。取得紀錄：{Acquisition(new(AtlasKind.Clue,id))}。",
            28=>$"依原文前往{CalendarPort.TradeCultures.GetValueOrDefault(id,$"文化 #{id}")}一帶，在任務簿核對進度。文化條件的地點範圍與零值含意未核對。",
            29=>QuestNumericCondition($"將{Port(id)}貢獻值提升至 {n}","本槽港口貢獻",n,
                QuestSaved<int?>(f=>f.ReadPortInvestments().SingleOrDefault(port=>port.Id==id)?.Contribution),"")+
                "港口勢力變化另查。",
            30=>QuestNumericCondition($"核對金幣金額 {p:N0}","目前金幣",p,QuestSave?.Coins,""),
            33=>GuideCondition(type,p,n,q,task.Dynamic,true),
            34=>Discovery(),
            35=>"依任務原文備妥船材，在造船廠建造指定船。造船目標參照及完成紀錄未讀"+zero,
            37=>Submission(),
            38=>$"依原文完成指定陸地探索事件（#{id}），回任務簿核對。"+
                (task.Dynamic?"本槽委託與原版地圖事件的對應未核對。":QuestLandEvents(id)),
            50=>QuestNumericCondition($"核對艦隊船數 {p} 艘","本槽現役艦隊",p,QuestSaved<int?>(f=>f.ReadFleet().Length)," 艘"),
            61=>$"把{Port((int)q)}登錄到港口圖鑑。{QuestPortDiscovery((int)q)}條件回傳方式未核對。",
            62=>QuestSkillCondition(task,goal,id,second,q),
            110=>GuideCondition(type,p,n,q,task.Dynamic,true),
            112 when ObservedCaptain(task,goal,group)=>
                $"任命{GuidePerson(second)}為僚艦艦長。開啟艦隊，選僚艦並按「任命船長」。"+
                (goal.Id==8200101?"實測第四艘僚艦（含旗艦為第五列）也能完成本步。":"第二艘僚艦也能完成本步。")+
                $"{QuestDuty(second)}卸任後本步仍可保留完成紀錄，後續派任請依任務簿核對。",
            112=>$"任命{GuidePerson(second)}為僚艦艦長。{QuestDuty(second)}僚艦欄 {p} 的排序規則未核對。",
            120=>"依原文到議事廳報告，再核對議會任務簿。參照對象的歸屬未核對，受理及回報紀錄未讀。",
            128=>$"在船艙備妥「{Item(id)}」，設定數量 {n} 件。目前船艙 {Cargo(id)}。{comparison}",
            _=>GuideCondition(type,p,n,q,task.Dynamic,true)
        };
    }

    internal static string QuestNumericCondition(string instruction,string label,long target,long? current,string unit)
    {
        string reading=current is long value?$"{value:N0}{unit}":"未讀";
        // 差額只比較目前讀值和設定值。遊戲的比較方式與任務結算各自核對。
        string difference=current switch
        {
            long below when below<target=>$"距設定值還差 {(decimal)target-below:N0}{unit}。",
            long above when above>target=>$"高於設定值 {(decimal)above-target:N0}{unit}。",
            long=>"目前等於設定值。",
            _=>""
        };
        return $"{instruction}。{label} {reading}。{difference}比較方式未核對。回任務簿核對是否結算。";
    }

    internal static string QuestDiscoveryCondition(string name,long flag,bool unread,string? state)
    {
        string progress=unread?"發現物紀錄未讀":state==null?"未列於本槽發現物紀錄":$"已登錄（{state}）";
        string trigger=flag==0?"零值含意未核對。":"持有條件的觸發方式未核對。";
        return $"在圖鑑核對「{name}」的取得紀錄。目前{progress}。{trigger}回任務簿核對是否結算。";
    }

    private T? QuestSaved<T>(Func<SaveFile,T?> read)
    {
        if (QuestSave==null) return default;
        try { return read(QuestSave); }
        catch (Exception ex) when (ex is InvalidDataException or OverflowException) { return default; }
    }

    private string QuestDuty(int role)
    {
        var duties=QuestSaved(f=>f.ReadShipDuties());
        if (duties==null) return "目前派任未讀。";
        return duties.TryGetValue(role,out var duty)?$"本槽派任為{duty.Ship.Name}的{duty.Title}。":"本槽沒有此人的艙室派任紀錄。";
    }

    private string QuestDutyInstruction(int cabin,int role)
    {
        int job=cabin switch {107=>5,110=>8,_=>15};
        string room=FleetCatalog.Cabins.GetValueOrDefault(cabin)?.Name??$"艙室 #{cabin}";
        return $"任命{GuidePerson(role)}為{ShipDuty.JobName(job)}（{room}）。";
    }

    private string QuestItemHistory(int id)
    {
        if (Progress.Errors.ContainsKey(AtlasKind.Item)) return "取得歷史未讀";
        return Progress.Stock.GetValueOrDefault(id)?.Gained==true?"有取得歷史":"取得歷史未列入";
    }

    private string QuestPortDiscovery(int port)
    {
        var history=QuestSaved(f=>f.ReadExploration());
        if (history==null) return "港口發現紀錄未讀。";
        return history.Discovered.Contains(port)?"本槽已有發現紀錄。":"本槽發現紀錄未列入。";
    }

    private string QuestSkillCondition(StoryTask task,StoryGoal goal,int role,int skill,long threshold)
    {
        string person=role>0?GuidePerson(role):"任一船員";
        string name=RoleNames.Skill(skill);
        // 原文中的等級與比較欄分列。不可使用原文等級倒推遊戲採 > 或 >=。
        var match=Regex.Match(GuideText(task,goal,goal.Detail.Length>0?goal.Detail:goal.Name),
            @"技能等級達到\s*([0-9]+)");
        string desired=match.Success?$"原文要求達到 {match.Groups[1].Value} 級。":"";
        var levels=Members.Values.Where(m=>role>0?m.Role.Id==role:m.Languages.InTeam)
            .SelectMany(m=>m.Role.Skills.Where(s=>s.Id==skill && !s.Omitted)
                .Select(s=>$"{m.Role.Name} {s.Value} 級")).ToArray();
        string current=levels.Length==0?"技能等級未讀":string.Join("、",levels);
        return $"提升{person}的{name}技能。{desired}門檻原值 {threshold}，比較方式未核對。{current}。";
    }
}
