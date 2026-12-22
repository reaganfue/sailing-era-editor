using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal static class WorldTaskChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("世界任務驗收失敗，"+reason);
    }

    private static WorldCatalog Slot(string root,int slot)=>
        new(new WorldVariableChecks.Sample(root,slot).FileCopy(),RoleNames.Hero);

    internal static void Types(string root)
    {
        RecruitmentChecks.Run(root);
        var c=Slot(root,4);
        Check(c.Scanned.GetValueOrDefault("夥伴關聯任務")==69,"R06.query.type 未建立夥伴直接關聯");
        var story=DiscoveryCatalog.Current.Stories;
        var a=story.Tasks[12001] with {Id=1,Type=1,TypeName="主線任務"};
        var b=story.Tasks[998201] with {Id=2};
        var d=b with {Id=4,Type=0,TypeName="",Detail="只在對話提到安德莉亞"};
        var other=d with {Id=3,Role=316,Person=DiscoveryCatalog.Current.Locations.People[316]};
        StoryTask[] rows=[a,b,other,d];
        int[] Filter(string tag)=>rows.Where(t=>t.Matches(tag)).Select(t=>t.Id).ToArray();
        Check(Filter("主線").SequenceEqual([1]) && Filter("支線").SequenceEqual([2]) &&
            Filter("人物任務").SequenceEqual([3]) && Filter("夥伴任務").SequenceEqual([1]) &&
            Filter("未分類").SequenceEqual([4]) && Filter("全部").SequenceEqual([1,2,3,4]) &&
            story.Tasks[52101].Route(152).Contains("符合") && story.Tasks[52101].Route(151).Contains("其他主角") &&
            story.Tasks[45301].Route(151).Contains("未核對"),"R06.query.type 重疊、同名、對話提及或路線誤判");
        Console.WriteLine("R06.query.type 通過同名人物與夥伴、重疊及未分類對照。");
    }

    internal static void Scope(string root)
    {
        var c=Slot(root,7);
        Check(c.Scanned.GetValueOrDefault("動態委託")==8 && c.Scanned.GetValueOrDefault("動態目標")==13 &&
            c.Scanned.GetValueOrDefault("動態條件")==13,"R06.query.scope 第 7 槽缺委託、目標或條件");
        var local=c.Local!;
        Check(local.Tasks[51302] is {Type:4,Port:178,Influence:300,Name:"船材採購合約"} &&
            local.Goals[513021] is {Group:1,Param1:22323,Param2:20} && local.Conditions["513021"].Param.SequenceEqual([51302L]),
            "R06.query.scope 交易委託、交付數量或長整數參數不符");
        var sample=new WorldVariableChecks.Sample(root,7);
        int row=sample.Row(sample.Table(11),3,2526571);
        sample.Set(sample.Field(row,0),52101);
        var clash=new WorldCatalog(sample.FileCopy(),RoleNames.Hero);
        Check(clash.Local?.Tasks[52101].Dynamic==true && clash.ResolveTask(52101)==null &&
            DiscoveryCatalog.Current.Stories.Tasks[52101].Name=="啟航" &&
            Slot(root,4).ResolveTask(52101) is {Dynamic:false,Role:152} &&
            Slot(root,0).Local?.Tasks.Count==0 && Slot(root,5).Local is {Tasks.Count:2,Goals.Count:4,Conditions.Count:4},
            "R06.query.scope 同號套用進度、改寫同版定義或跨槽");
        int cond=sample.Follow(sample.Child(sample.Table(11),5)+4);
        sample.Set(sample.Child(cond,3),4097);
        var rejected=new WorldCatalog(sample.FileCopy(),RoleNames.Hero);
        Check(rejected.Local==null && rejected.Scanned["任務設定"]==345 && rejected.ResolveTask(52101)==null &&
            rejected.Issues.Any(i=>i.Source.StartsWith("動態委託")),"R06.query.scope 壞向量誤接固定任務");
        Console.WriteLine("R06.query.scope 通過當槽委託、跨槽同號、交付數量與壞向量拒讀。");
    }

    internal static void Events(string root)
    {
        var c=Slot(root,0);
        Check(c.Scanned.GetValueOrDefault("事件定義")==1266 && c.Scanned.GetValueOrDefault("條件設定")==5618,
            "R06.b 五種事件來源或條件設定未收齊");
        var s=DiscoveryCatalog.Current.Stories;
        StoryEvent E(int id,string source="一般事件")=>s.Events[(source,id)];
        StoryCondition First(int id)=>s.Conditions[E(id).Conditions[0]];
        Check(s.Events.Values.GroupBy(e=>e.Source).Select(g=>g.Count()).Order().SequenceEqual([119,130,177,215,625]) &&
            s.Actions[E(1).Action] is {Type:46,Args:["131"]} && First(1).Types.SequenceEqual([120,129]) &&
            s.Actions[E(54011).Action].Args[0]=="5400901" &&
            s.Actions[E(54011,"設施事件").Action].Args[0]=="5401101" && E(54011,"設施事件").Sites.Length==0,
            "R06.b 跨表同號、非前置動作或未掛接設施誤認");
        var d=First(52007);
        Check(d is {Types:[33,4,12],Param:[152,5200601,129],Amount:[1,1,0],Param2:[0],Aligned:true} &&
            d.Describe(s).Contains("第二參數 [0]") && E(12502).Conditions.Select(k=>s.Conditions[k].Param[1]).SequenceEqual([5L,8,11]) &&
            !(d with {Param2=[1]}).Aligned && (d with {Amount=[1]}).Describe(s).Contains("停止配對"),
            "R06.b 向量補值或三組天候遭合併");
        Check(First(55915).Describe(s).Contains("漢堡") && First(55915).Describe(s).Contains("2401890") &&
            First(9006).Describe(s).Contains("2224340") && First(9006).Describe(s).Contains("持有狀態未核對") &&
            !s.Conditions.ContainsKey(E(55580,"港口事件").Conditions.Single()) &&
            s.Conditions.ContainsKey(E(55580,"設施事件").Conditions.Single()) &&
            !s.Actions.ContainsKey(E(5599999,"任務事件").Action) &&
            s.Goals.Values.SelectMany(g=>g.Conditions).All(s.Conditions.ContainsKey),
            "R06.b DLC 適用性、地點、缺鍵或同號錯接");
        Console.WriteLine("R06.b 通過五表 1266 事件、5618 條件、多組、短向量、跨表同號與 DLC 對照。");
    }

    internal static void Presence(string root)
    {
        var s=DiscoveryCatalog.Current.Stories;
        var d=s.Conditions["GameEvent_Condition_52007"];
        Check(s.Conditions.Values.Count(t=>t.Result==null)==5537 && d.Result==null &&
            d.Describe(s).Contains("回傳索引 省略") && (d with {Result=0}).Describe(s).Contains("回傳索引 0"),
            "R06.c 靜態回傳索引省略與明零混同");
        var culture=new StoryCondition("test",[28,62],[104,120],[0,1],[0],null);
        Check(!culture.Describe(s).Contains("阿姆斯特丹") && culture.Describe(s).Contains("人物技能 安德莉亞"),
            "R06.d 文化編號誤標港口或人物技能誤限定主角");
        Console.WriteLine("R06.c–d 通過回傳索引省略、明零、文化與人物技能對照。");
    }

    internal static void Conflict(string root)
    {
        Check(Slot(root,5).GuildOnly.Length==0,"R06.f 行會與任務簿同列受理不應重複");
        var sample=new WorldVariableChecks.Sample(root,7);
        int definition=sample.Row(sample.Table(11),3,2526571);
        sample.Set(sample.Field(definition,0),83001);
        var c=new WorldCatalog(sample.FileCopy(),RoleNames.Hero);
        var row=c.Journal.Single(e=>e.TaskData!=null && e.Id==83001);
        Check(row.Name.Contains("來源衝突") && row.Detail.Contains("#8300101") && row.Detail.Contains("完成") &&
            !row.Detail.Contains("加拉瓦") && row.TaskData!.Group>0 && row.MonthSource=="",
            "R06.e 未分派的進度仍使用固定或動態標題與目標");
        Console.WriteLine("R06.e 通過同號進度匿名與目標原值對照。");
    }

    internal static void TaskIsolation(string root)
    {
        var stories=DiscoveryCatalog.Current.Stories;
        // 同版來源拒讀的反例只在此單執行緒測試期間成立，最後復原原值。
        var error=typeof(WorldStories).GetProperty("TaskError",System.Reflection.BindingFlags.Instance|
            System.Reflection.BindingFlags.NonPublic)!;
        string? before=stories.TaskError;
        try
        {
            error.SetValue(stories,"同版任務未核對");
            var partial=Slot(root,7);
            Check(partial.Local?.Tasks.ContainsKey(51302)==true && partial.ResolveTask(51302)==null &&
                partial.Journal.Single(e=>e.Id==51302 && e.TaskData!=null).Name.Contains("來源未核對"),
                "R06.g 固定任務拒讀後誤配委託定義");
        }
        finally { error.SetValue(stories,before); }
    }

    internal static void GuildIsolation(string root)
    {
        var sample=new WorldVariableChecks.Sample(root,5);
        sample.Set(sample.Field(sample.Row(sample.Table(11),3,800006),0),0);
        var broken=new WorldCatalog(sample.FileCopy(),RoleNames.Hero);
        Check(broken.Scanned["任務"]==null && broken.GuildOnly.Any(t=>t.Id==800006),
            "R06.h 根欄 11 定義損壞後遺失獨立行會受理");
        var bad=new WorldVariableChecks.Sample(root,5);
        bad.Set(bad.Field(bad.Row(bad.Table(37),3,800006),0),0);
        var reversed=new WorldCatalog(bad.FileCopy(),RoleNames.Hero);
        Check(reversed.Scanned["任務"]>0 && reversed.Journal.Any(t=>t.Id==800006) &&
            reversed.Scanned.ContainsKey("行會受理") && reversed.Scanned["行會受理"]==null,
            "R06.h 行會拒讀狀態不明或污染任務簿");
        Console.WriteLine("R06.g–h 通過固定設定、任務簿與行會獨立拒讀。");
    }

    internal static void Definitions(string root)
    {
        var c=Slot(root,4);
        Check(c.Scanned.GetValueOrDefault("任務設定")==345 && c.Scanned.GetValueOrDefault("目標設定")==1038,
            "R06.a 同版任務或目標未收齊");
        var s=DiscoveryCatalog.Current.Stories;
        var t=s.Tasks[45301];
        Check(t is {TypeName:"支線任務",Name:"球莖與金幣",Chapter:"北歐",Role:153} && t.Objectives.Length==5 &&
            s.Goals[t.Objectives[0]] is {Id:4530101,Port:104,Group:1} first && first.Name.Contains("阿姆斯特丹") &&
            (first with {TraceType=2}).Port==0,"R06.a 任務、港口目標或非港目標錯接");
        Check(s.Tasks.Values.Count(t=>t.Type==2)==224 && s.Tasks.Values.Count(t=>t.Type==3)==101 &&
            s.Tasks.Values.Where(t=>t.Type==1).GroupBy(t=>t.Role).OrderBy(g=>g.Key)
                .Select(g=>(g.Key,g.Count())).SequenceEqual([(151,4),(152,4),(153,4),(154,4),(155,4)]) &&
            s.Goals.Keys.Except(s.Tasks.Values.SelectMany(t=>t.GoalIds)).Count()==3,"R06.a 五線、支線、懸賞及孤立目標對照不符");
        Console.WriteLine("R06.a 通過 345 筆任務、1038 筆目標與五條主角線對照。");
    }
}
