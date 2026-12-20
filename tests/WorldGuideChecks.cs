using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal static class WorldGuideChecks
{
    private static void Check(bool ok,string why)
    {
        if (!ok) throw new InvalidOperationException("攻略驗收失敗，"+why);
    }

    internal static WorldCatalog Slot(string root,int id)=>new(new WorldVariableChecks.Sample(root,id).FileCopy(),RoleNames.Hero);

    internal static void Dialog(string root)
    {
        var m=Slot(root,4).Graph;
        Check(m.Out(new("對話段",4530104)).Any(e=>e.To.Token=="GetTask_GameAction_45301"),
            "R07.b 對話未連到接任務動作");
        Check(m.Out(new("對話段",5240701)).Count(e=>e.To.Kind=="選項")==2 &&
            m.Out(new("選項",52407011)).Any(e=>e.Relation=="失敗出口" && e.To.Id==5240703) &&
            m.Out(new("選項",52407011)).Any(e=>e.Relation=="成功出口" && e.To.Id==5240704) &&
            m.In(new("任務",45301)).Any(e=>e.Relation=="接受任務") &&
            m.In(new("港口事件",108001)).Select(e=>e.From).Distinct().Count()==5,"R07.b 對話選項、五港或接續漏列");
        Console.WriteLine("R07.b 通過對話接任務、成功和失敗出口、五港掛接。");
        var sample=new StoryIndex();
        StoryNode rootNode=new("任務",2),left=new("目標",21),right=new("目標",22),joined=new("物品",1);
        sample.Link(rootNode,left,"同名");
        sample.Link(rootNode,right,"同名");
        sample.Link(left,joined,"共用");
        sample.Link(right,joined,"共用");
        sample.Link(joined,rootNode,"循環");
        var walk=new StoryWalk(rootNode);
        walk.Move(sample.Moves(rootNode).Single(m=>m.Node==right));
        walk.Move(sample.Moves(right).Single(m=>m.Node==joined));
        walk.Move(sample.Moves(joined).Single(m=>m.Node==rootNode));
        Check(walk.Path.Count==2 && walk.Current==joined && sample.Dependents(joined).Count()==2 &&
            !sample.Dependents(new("物品",2)).Any(),"R07.live 雙向依賴或循環不符");
        walk.Return(1);
        Check(walk.Current==right && m.Dependents(new("物品",10172)).Any(p=>p[0].From.Id==998201),
            "R07.query.path 匯合返回錯路或未反查 #998201");
    }

    internal static void Chain(string root)
    {
        var graph=Slot(root,4).Graph;
        Check(graph.Out(new("任務",53105)).Where(e=>e.To.IsTask).Select(e=>e.To.Id).Distinct().Order().SequenceEqual([53206,53207]) &&
            !graph.Out(new("任務",52201)).Any(e=>e.To==e.From),"R07.c #53105 缺少同對話接續的兩個任務");
        Check(graph.Chain(new("任務",53207),true).Any(x=>x.Edge.From.Id==53105 && x.Edge.Evidence.Contains("5320201")) &&
            graph.In(new("發現物",62003)).Where(e=>e.From.Kind=="書籍").Select(e=>e.From.Id).Distinct().Order().SequenceEqual([70023,70024]),
            "R07.c 反向鏈或共用線索來源不符");
        Console.WriteLine("R07.c 通過同對話雙出口、反向鏈及兩本書共用線索。");
    }

    internal static void Graph(string root)
    {
        var c=Slot(root,7);
        Check(c.Scanned.GetValueOrDefault("任務關聯索引")==353,"R07.a 同版任務及本槽委託沒有關聯索引");
        var m=c.Graph;
        var stories=DiscoveryCatalog.Current.Stories;
        Check(m.Out(new("任務",45301)).Count(e=>e.To.IsGoal)==5 &&
            m.In(new("港口",104)).Any(e=>e.From==new StoryNode("目標",4530101)) &&
            m.In(new("委託",51302)).Count(e=>e.From.Kind=="委託條件")==2 &&
            !Slot(root,4).Graph.In(new("委託",51302)).Any(),"R07.a 目標與當槽依賴錯接");
        var march=stories.Events.Values.Single(e=>e.Id==45609 && e.Conditions.Length==4);
        Check(m.Out(new(march.Source,45609)).Count(e=>e.Ordinal>0)==4 &&
            m.Out(new("一般事件",12502)).Count(e=>e.Ordinal>0)==3 &&
            m.Out(new("一般事件",54011)).Any(e=>e.To.Token=="5400901") &&
            m.Out(new("設施事件",54011)).Any(e=>e.To.Token=="5401101"),"R07.a 組序或事件來源混用");
        Console.WriteLine("R07.a 通過靜態與動態索引、事件組及同號來源對照。");
    }
}
