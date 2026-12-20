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

    internal static void Reverse(string root)
    {
        var g=new StoryIndex();
        StoryNode owner=new("任務",1),ev=new("任務事件",11),a=new("動作",0,"a"),d=new("對話段",12),
            opt=new("選項",121),r=new("獎勵",0,"r"),item=new("物品",5);
        g.Link(owner,ev,"啟用"); g.Link(ev,a,"對話"); g.Link(a,d,"對話段"); g.Link(d,opt,"分支");
        g.Link(opt,r,"成功獎勵"); g.Link(r,item,"獎勵設定"); g.Link(d,d,"循環");
        g.Link(owner,item,"候選尾邊",candidate:true);
        var routes=g.Dependents(item,includeSources:true).ToArray();
        Check(routes.Length==1 && routes[0].Length==6 && routes[0][0].From==owner,"R07.d 對話獎勵反查漏列或含候選");
        var w=new StoryWalk(item);
        foreach (var e in routes[0].Reverse()) w.Move(new(e,true));
        Check(w.Current==owner,"R07.d 反查路徑無法到達");
        Console.WriteLine("R07.d 通過選項獎勵及候選尾邊。");
    }

    internal static void Affected(string root)
    {
        var g=new StoryIndex();
        StoryNode item=new("物品",5),reward=new("獎勵",0,"r");
        foreach (var id in new[]{1,2})
        {
            StoryNode mission=new("任務",id),goal=new("目標",id*10);
            g.Link(mission,goal,"任務目標"); g.Link(goal,item,"需求物品");
        }
        g.Link(new("任務",3),reward,"任務獎勵"); g.Link(reward,item,"獎勵設定");
        var targets=g.Dependents(item,includeSources:false).Select(p=>p[0].From.Id).Order().ToArray();
        Check(targets.SequenceEqual([1,2]),"R07.f 庫存變更誤算同物品獎勵的任務");
        Check(g.Dependents(item,includeSources:true).Count()==3,"R07.f 來源查詢須保留獎勵");
        Console.WriteLine("R07.f 通過獎勵和數量相依分流。");
    }

    internal static void Trigger(string root)
    {
        var c=Slot(root,4);
        Check(c.Scanned.GetValueOrDefault("已觸發任務")==17,"R08.query.trigger 缺少第 4 槽 12 進行 + 5 完成的觸發判讀");
        Console.WriteLine("R08.query.trigger 通過第 4 槽 17 筆已觸發。");
    }

    internal static void Proof(string root)
    {
        var c=Slot(root,4);var later=Slot(root,7);
        var a=c.Status(new("目標",99820101));
        Check(a.Trigger=="已觸發" && a.Progress=="未核對" && a.Active==true &&
            c.Status(new("目標",99820103)).Trigger=="未核對" &&
            later.Status(new("目標",99820103)).Active==true && later.Status(new("目標",99820102)).Done==true,
            "R08.query.branch 父任務、缺欄、啟用與已選混用");
        Check(c.Journal.Single(e=>e.Id==50101 && e.TaskData!=null).TaskData!.Goals.Count(g=>g.Active==true)==4 &&
            later.Status(new("委託",1786120)).Trigger=="未核對","R08.query.branch 多目標或只有定義判讀錯誤");
        var sample=new[]{new StoryProof(Active:true),new StoryProof(Initial:true,Ready:true),new StoryProof(),
            new StoryProof(Done:true),new StoryProof(Initial:true,Active:true)};
        var states=sample.Select(p=>p.Decide(false)).ToArray();
        Check(states.Select(v=>v.Trigger).SequenceEqual(["已觸發","未觸發","未核對","已觸發","未核對"]) &&
            states[3].Progress=="已完成" && states[1].Requirement=="已知前置符合","R08.query.trigger 正負與衝突分布");
        Check(sample[1].Decide(true).Trigger=="未觸發" && sample[2].Decide(true).Trigger=="未核對","R08.query.branch 不得從父項推子項");
        Console.WriteLine("R08.query.trigger/branch 通過五筆、四個並行目標、跨槽與缺欄。");
    }

    internal static void Conditions(string root)
    {
        var c=Slot(root,0);
        var report=c.Status(new("一般事件",52007));
        Check(report.Trigger=="未核對" && report.Evidence.Contains("現值 153") && report.Evidence.Contains("需求 152") &&
            report.Evidence.Contains("不符"),"R08.why #52007 未對照主角或把 V05 當成觸發");
        var unknown=c.Status(new("一般事件",12502));
        Check(unknown.Requirement=="未核對" && unknown.Evidence.Contains("天候"),"R08.why 天候替代關係不可合併");
        Check(Slot(root,7).Status(new("委託目標",513021)) is {Done:true,Requirement:"不適用"},
            "R08.why 已完成目標不得再要求補滿柚木");
        Console.WriteLine("R08.why 通過其他主角、天候及已完成交付對照。");
    }

    internal static void Choice(string root)
    {
        var c=Slot(root,4);
        Check(c.Scanned.GetValueOrDefault("分支與目標")>0,"R08.query.choice 尚未建立可查分支與目標");
        var rows=new[]{new StoryProof(Initial:true,Ready:false,ChoiceRule:true),
            new StoryProof(Initial:true,Excluded:true,ChoiceRule:true),new StoryProof(Initial:true,Ready:true,ChoiceRule:true)};
        int[] Filter(string p,string q)=>rows.Select((Item,Index)=>(Item,Index)).Where(x=>x.Item.Decide(true).Matches("未觸發",p,q)).Select(x=>x.Index).ToArray();
        Check(Filter("尚不可選","尚缺").SequenceEqual([0]),"R08.query.choice 未排除互斥或缺口");
        rows[0]=rows[0] with { Ready=true };
        Check(Filter("可選","已知前置符合").SequenceEqual([0,2]) &&
            new StoryProof(Ready:true).Decide(true).Progress=="未核對","R08.query.choice 已備齊不可代替可選規則");
        Console.WriteLine("R08.query.choice 通過互斥、可選及未核對。");
    }

    internal static void Unknown(string root)
    {
        var c=Slot(root,0);
        var hidden=new StoryNode("選項",900001);
        var hero=DiscoveryCatalog.Current.Stories.Conditions.Values.First(g=>g.Aligned && g.Types is [33] &&
            g.Param is [152] && g.Amount is [1] && g.Param2 is [0]);
        c.Graph.Link(hidden,new("條件",0,hero.Key),"隱藏條件",4);
        var bad=new WorldVariableChecks.Sample(root,5);
        bad.Set(bad.Field(bad.Row(bad.Table(37),3,800006),0),0);
        var partial=new WorldCatalog(bad.FileCopy(),RoleNames.Hero);
        var seven=Slot(root,7);
        var rule=seven.Graph.Out(new("委託目標",513021)).First(e=>e.To.Kind=="委託條件").To;
        string hide=c.Status(hidden).Requirement,parent=seven.Status(rule).Requirement;
        bool complete=partial.Scanned["已觸發任務"]!=null;
        Check(hide=="未核對" && parent=="未核對" && !complete,
            $"R08.d 隱藏條件 {hide}、母任務比較 {parent}、行會拒讀仍完整 {complete}");
        Check(c.Status(new("條件",0,hero.Key)).Requirement=="未核對","R08.d 脫離用途的條件頁誤判正向前置");
        Console.WriteLine("R08.d 通過隱藏條件、第三參數、行會拒讀。");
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
