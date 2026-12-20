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
