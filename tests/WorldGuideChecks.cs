using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

internal static class WorldGuideChecks
{
    private static void Check(bool ok,string why)
    {
        if (!ok) throw new InvalidOperationException("攻略驗收失敗，"+why);
    }

    // 既有查閱案例沿用原範圍名稱，由公開工作區和範圍控制項操作。
    internal static bool SelectNavigation(BridgeWindow window,string name)
    {
        var body=window.PageBody;
        ComboBox? Field(string label)=>WorldChecks.Find<ComboBox>(body)
            .SingleOrDefault(c=>c.IsVisible && AutomationProperties.GetName(c)==label);
        var source=Field("資料來源");
        if (source==null) return false;
        string? sourceChoice=name switch
        {
            "查看已存進度"=>"已存進度",
            "返回草稿"=>"草稿 · 尚未寫回",
            "遊戲當局"=>"遊戲當局",
            _=>null
        };
        if (sourceChoice!=null)
        {
            Check(source.Items.Contains(sourceChoice),"缺少來源 "+sourceChoice);
            source.SelectedItem=sourceChoice;
            return true;
        }
        string? area=name switch
        {
            "任務攻略" or "任務進度" or "任務與分支" or "進行中任務" or "已完成任務" or "個人化攻略"=>"任務攻略",
            "人物與夥伴" or "人物與地點" or "主角與夥伴" or "人物名錄" or "酒館人物"=>"人物與夥伴",
            "大地圖與尋寶" or "地點" or "世界地圖" or "藏寶線索" or "線索目錄" or "藏寶圖" or "寶物" or
                "沉船" or "探索發現" or "生成與掉落" or "物品來源"=>"大地圖與尋寶",
            "行程與期限" or "日期與期限" or "月份提示" or "下一站與航程"=>"行程與期限",
            "變數與查證" or "變數與條件" or "攻略與查證" or "中文變數目錄" or "事件條件" or "修改與影響試算" or
                "尚未收錄的變數與事件" or "變數候選"=>"變數與查證",
            _=>null
        };
        if (area==null) return false;
        var compact=Field("工作區");
        if (compact!=null) compact.SelectedItem=area;
        else
        {
            var button=WorldChecks.Find<Button>(body).SingleOrDefault(b=>b.IsVisible && AutomationProperties.GetName(b)==area);
            Check(button!=null,"缺少工作區 "+area);
            button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        window.UpdateLayout();
        string? item=name switch
        {
            "攻略與查證"=>"尚未收錄的變數與事件",
            "變數與條件"=>"中文變數目錄",
            "人物與地點"=>"酒館人物",
            "任務進度"=>null,
            _ when name==area=>null,
            _=>name
        };
        if (item!=null)
        {
            var scope=Field(area=="大地圖與尋寶"?"尋寶類別":"查詢範圍");
            Check(scope!=null && scope.Items.Contains(item),"缺少範圍 "+item);
            scope!.SelectedItem=item;
        }
        return true;
    }

    internal static async Task Navigation(string root)
    {
        var window=new BridgeWindow(false,root) { ShowInTaskbar=false,ShowActivated=false,
            Width=1190,Height=814,WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000 };
        try
        {
            window.Show();
            await window.ScanAsync(root,4);
            window.Navigate(11);
            window.UpdateLayout();
            var body=window.PageBody;
            var choices=new (string Area,string[] Items)[]
            {
                ("任務攻略",["任務與分支","進行中任務","已完成任務","個人化攻略"]),
                ("人物與夥伴",["主角與夥伴","人物名錄","酒館人物"]),
                ("大地圖與尋寶",["藏寶線索","地點","世界地圖","線索目錄","藏寶圖","寶物","沉船","探索發現","物品來源","生成與掉落"]),
                ("行程與期限",["日期與期限","月份提示","下一站與航程"]),
                ("變數與查證",["中文變數目錄","事件條件","修改與影響試算","尚未收錄的變數與事件","變數候選"])
            };
            var source=WorldChecks.Find<ComboBox>(body).SingleOrDefault(c=>AutomationProperties.GetName(c)=="資料來源");
            Check(source!=null,"UG01 缺資料來源選單");
            Check(source!.Items.Cast<string>().SequenceEqual(["已存進度","遊戲當局"]) &&
                Equals(source.SelectedItem,"已存進度"),"UG01 無草稿的資料來源選項錯誤");
            foreach (var (area,items) in choices)
            {
                var button=WorldChecks.Find<Button>(body).SingleOrDefault(b=>b.IsVisible && AutomationProperties.GetName(b)==area);
                Check(button!=null,"UG02 找不到工作區 "+area);
                button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.UpdateLayout();
                string label=area=="大地圖與尋寶"?"尋寶類別":"查詢範圍";
                var menu=WorldChecks.Find<ComboBox>(body).Single(c=>c.IsVisible && AutomationProperties.GetName(c)==label);
                Check(menu.Items.Cast<string>().SequenceEqual(items),"UG02 入口與原功能對照有差異 "+area);
                Check(Equals(menu.SelectedItem,items[0]),"UG02 預設範圍錯誤 "+area);
                foreach (var item in items)
                {
                    menu.SelectedItem=item;
                    Check(WorldChecks.Find<TextBlock>(body).Any(t=>t.IsVisible &&
                        t.Text.StartsWith(item+"　·　",StringComparison.Ordinal)) ||
                        item=="下一站與航程" && WorldChecks.Find<TextBlock>(body).Any(t=>t.IsVisible &&
                            t.Text.Contains("選取任務目標並規劃港序")), "UG02 範圍未切換 "+item);
                }
            }
            Check(WorldChecks.Find<Button>(body).Any(b=>b.IsVisible && Equals(b.Content,"存檔差異比較")),
                "UG02 查證工作區缺獨立差異入口");
            Console.WriteLine("UG01、UG02 來源選單及五區 25 個實際範圍通過。");
        }
        finally { window.Close(); }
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

    internal static void Prepare(string root)
    {
        var c=Slot(root,4);
        var stock=c.Status(new("目標",99820103));
        Check(stock.Evidence.Contains("物品 #10172") && stock.Evidence.Contains("背包") &&
            stock.Evidence.Contains("取得紀錄") && stock.Trigger=="未核對","R09.a 取得條件沒有分開列出庫存與紀錄");
        var done=Slot(root,7).Status(new("委託目標",513021));
        Check(done.Evidence.Contains("22323") && done.Evidence.Contains("20") && !done.Evidence.Contains("缺 20"),
            "R09.a 已完成委託未列原數或重複索取");
        Console.WriteLine("R09.a 通過庫存與取得分列、已完成委託不再索取。");
    }

    internal static void Advice(string root)
    {
        var c=Slot(root,4);
        Check(c.Scanned.GetValueOrDefault("攻略問題")==9,"R09.b 未接九問的玩家攻略");
        Check(new StorySupply(7,1,2,"背包","交付",false).Describe().Contains("缺 1 件") &&
            new StorySupply(7,2,2,"背包","交付",false).Describe().Contains("已備齊") &&
            !new StorySupply(7,0,2,"背包","交付",true).Describe().Contains("缺 2"),"R09.query.guide 需求數或完成回讀錯誤");
        Console.WriteLine("R09.b 通過九問入口和備料模型。");
    }

    internal static void LiveProjection(string root)
    {
        var session=Guid.NewGuid();
        StoryFrame Frame(int count,int sequence)=>new(Game.Supported,session,sequence,153,5,4,104,
            new DateOnly(1455,11,16),1,998201,[new(998201,3,null,[new(99820103,3,1,false,true)],[])],[],
            [new(10172,count)],[new(120,true,17,true)],[]);
        var ctor=typeof(WorldCatalog).GetConstructor(System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic,
            null,[typeof(StoryFrame)],null);
        Check(ctor!=null,"R09.live.a 世界頁沒有按當局批次讀取的入口");
        WorldCatalog Read(StoryFrame f)=>(WorldCatalog)ctor!.Invoke([f]);
        var one=Read(Frame(1,1)); var two=Read(Frame(2,2)); var missing=Read(Frame(2,3) with {Items=[], Doing=null});
        StoryNode step=new("目標",99820103);
        Check(one.Status(step).Evidence.Contains("背包 1") && two.Status(step).Evidence.Contains("背包 2") &&
            one.Status(step).Active==true && missing.Status(step).Active==null &&
            missing.Status(step).Evidence.Contains("背包 未核對") && !two.Status(step).Evidence.Contains("根欄"),
            "R09.live.a 當局缺項混入舊局或已存資料");
        Console.WriteLine("R09.live.a 通過當局進度與背包 1 → 2 → 未核對，未沿用已存資料。");
    }

    internal static void Follow(string root)
    {
        var c=Slot(root,4);
        Check(c.Graph.Dependents(new("物品",10172),includeSources:false).Any(p=>p.Any(e=>e.From.Id==99820103))==false,
            "R09.live 不能把取得事件作為持有門檻");
        Check(typeof(StoryWalk).Assembly.GetType("SailingEra.StoryFollow")!=null,
            "R09.query.follow 尚無固定與跟隨的當局狀態管理");
        var model=new StoryFollow();
        var a=Guid.NewGuid();
        StoryFrame Frame(int seq,int trace,int count)=>new(Game.Supported,a,seq,153,5,4,104,null,null,trace,
            [new(998201,3,0,[new(99820103,3,0,false,true)],[]),new(45301,1,null,[new(4530101,1,0,false,true)],[])],
            [],[new(10172,count)],[],[]);
        Check(model.Accept(Frame(1,998201,1),0) && model.Walk?.Root.Id==998201,"沒有跟隨遊戲追蹤");
        var w=model.Walk!;
        w.Move(c.Graph.Moves(w.Root).Single(m=>m.Node.Id==99820103));
        w.Zoom=1.25;
        model.Pin(w);
        Check(model.Accept(Frame(2,45301,2),0) && model.Walk==w && model.Walk.Current.Id==99820103 && model.Walk.Zoom==1.25 &&
            model.Catalog!.Status(w.Current).Evidence.Contains("背包 2"),"R09.query.pin 固定查看被追蹤覆寫或沒有刷新");
        Check(!model.Accept(Frame(3,45301,2),0) && model.Changes==2,"R09.live.a 未變重畫");
        model.Track();
        Check(model.Walk?.Root.Id==45301 && model.Accept(Frame(4,998201,0),0) && model.Walk.Root.Id==998201,"跟隨未切換");
        model.Stop();
        Check(!model.Accept(Frame(5,45301,2),0) && model.Catalog==null && model.Walk==null,"失效後舊批次復活");
        Check(model.Accept(Frame(1,45301,0) with {SessionId=Guid.NewGuid()},1) && model.Walk?.Root.Id==45301,
            "同槽重讀未取較早基線");
        Console.WriteLine("R09.query.follow/pin 通過改追蹤、固定、恢復、無變更和同槽回退。");
    }

    internal static void Stale(string root)
    {
        var model=new StoryFollow();
        var id=Guid.NewGuid();
        StoryFrame Frame(int n,int trace)=>new(Game.Supported,id,n,153,2,4,104,null,null,trace,
            [new(998201,null,null,null,null)],[45301],[],[],[]);
        Check(model.Accept(Frame(1,998201),0) && model.Walk?.Root.Kind=="當局任務" &&
            model.Catalog!.Proofs.Keys.Count(k=>k.IsTask)==2 && model.Catalog.Status(new("當局完成",45301)).Done==true,
            "R09.c 目標未讀或完成任務原始紀錄遺失");
        Check(!model.Accept(Frame(2,998201),0) && !model.Accept(Frame(2,0),0) && model.Walk?.Root.Id==998201,
            "R09.c 未重畫的批次仍須前移流水號以拒絕同次改值");
        Console.WriteLine("R09.c 通過未讀任務原值及重複流水號。");
    }

    internal static void Questions(string root)
    {
        var c=Slot(root,4);
        using var held=System.IO.File.Open(System.IO.Path.Combine(root,"PlayerData","4"),System.IO.FileMode.Open,
            System.IO.FileAccess.Read,System.IO.FileShare.None);
        var before=c.Proofs.Count;
        var groups=Enumerable.Range(0,9).Select(q=>c.Answers(q,2).ToArray()).ToArray();
        Check(groups[0].Any(r=>r.Node?.Id==99820101) && groups[1].Any(r=>r.Node?.Id==c.StoryPort) &&
            groups[2].All(r=>r.Node!=null && !c.Members.ContainsKey(r.Node.Value.Id)) &&
            groups[3].Any(r=>r.Node?.Kind=="人物") && groups[4].All(r=>!r.Detail.Contains("今天到期")) &&
            groups[5].Any(r=>r.Node?.Id==99820101) && groups[8].Any(r=>r.Detail.Contains("追蹤港口")) &&
            c.Proofs.Count==before,"R09 九問已啟用、當地、持有、人物、期限與行程對照");
        var map=groups[6].Single(r=>r.Resource==new AtlasKey(AtlasKind.Map,60403));
        var hint=c.Answers(6,0).FirstOrDefault(r=>r.Resource==map.Resource);
        Check(map.Detail.Contains("23459") && map.Detail.Contains("9213") && hint?.Detail.Contains("23459")!=true &&
            groups[7].Any(r=>r.Detail.Contains("TaskObjective_Condition_")),"R09.e 攻略未顯示可核對的座標或卡關條件");
        var repeat=Enumerable.Range(0,9).Select(q=>c.Answers(q,2).Count()).ToArray();
        Check(repeat.SequenceEqual(groups.Select(g=>g.Length)),"R09.e 相同快照反覆展開改變結果");
        Console.WriteLine("R09.e 九問索引及反向核對通過。開頁後獨占第 4 槽，連續兩遍九問不再開檔。");
    }

    internal static void Trip(string root)
    {
        var supplies=new[]{new StorySupply(22323,21,20,"船艙","委託設定",false),new StorySupply(22323,21,20,"船艙","委託設定",false)};
        Check(typeof(StorySupply).GetMethod("Together",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)!=null,
            "R09.trip 同港交付未合併消耗與庫存");
        Check(StorySupply.Together(supplies).Contains("21／40　缺 19") &&
            StorySupply.Together(supplies.Select(s=>s with {Purpose="持有"})).Contains("未核對") &&
            StorySupply.Together([supplies[0],supplies[1] with {Completed=true}]).Contains("21／20"),
            "R09.trip 誤合併持有、完成或重複計算庫存");
        Console.WriteLine("R09.trip 通過兩份委託及共用持有對照。");
    }

    internal static void Cargo(string root)
    {
        var c=Slot(root,4);
        var amber=c.Supplies(new("目標",3090101)).Single(v=>v.Item==23301);
        Check(amber.Required==2 && amber.Container=="船艙" && amber.Have==(c.Progress.Stock.GetValueOrDefault(23301)?.Cargo??0),
            "R09.f 龍涎香兩貨艙沒有核對同目標的消耗動作");
        Check(c.Supplies(new("目標",3010101)).Single(x=>x.Item==21309).Required==3 &&
            c.Supplies(new("目標",3030101)).Single(x=>x.Item==36010) is {Required:1,Container:"背包"} &&
            c.Supplies(new("目標",5210109)).All(x=>x.Required==null),"R09.f 錯接貨品、背包或另一物品的消耗量");
        Console.WriteLine("R09.f 通過兩貨艙龍涎香、三單位啤酒、紮營工具與購買砂糖對照。");
    }

    internal static void Season(string root)
    {
        var f=new WorldVariableChecks.Sample(root,5);
        f.Set(f.Field(f.Table(25),1),6);
        var c=new WorldCatalog(f.FileCopy(),RoleNames.Hero);
        var secret=c.Journal.Single(j=>j.Id==64097 && j.Category=="待調查");
        Check(c.StoryDate?.Month==6 && CalendarSeason.Read(secret).Any(h=>h.Includes(c.StoryDate!.Value)),"R09.h 六月樣本不適用");
        int hits(int level)=>c.Answers(4,level).Count(a=>a.Detail.Contains("本月在"));
        Check(hits(2)>hits(0) && hits(1)==hits(0),"R09.h 月份攻略漏遮待調查項");
        Console.WriteLine("R09.h 通過六月待調查與可見線索對照。");
    }

    internal static void Increment(string root)
    {
        var id=Guid.NewGuid();
        StoryFrame Frame(int n,int count)=>new(Game.Supported,id,n,153,1,4,104,null,null,30301,
            [new(30301,1,null,[new(3030101,1,0,false,true)],[])],[],[new(36010,count)],[],[]);
        var model=new StoryFollow();
        model.Accept(Frame(1,0),0);
        var previous=model.Catalog!.Proofs[new("目標",3030101)];
        model.Accept(Frame(2,1),0);
        Check(ReferenceEquals(previous,model.Catalog!.Proofs[new("目標",3030101)]) &&
            model.Catalog.Status(new("目標",3030101)).Evidence.Contains("已備齊"),
            "R09.i 單一背包變動重建任務證據或未更新已知需求");
        Console.WriteLine("R09.i 通過當局紮營工具 0 → 1 僅改庫存、沿用目標。");
    }

    internal static void Delivery(string root)
    {
        var c=Slot(root,4);
        StoryNode n=new("目標",3090101);
        c.Proofs[n]=new(Initial:true,Source:"合成初始旗標");
        StoryStatus Stock(int cargo)
        {
            c.Progress.Stock[23301]=new(99,cargo,true);
            return c.Status(n);
        }
        var a=Stock(1); var b=Stock(2);
        c.Proofs[n]=new(Active:true,Source:"合成啟用");
        var active=Stock(2);
        c.Proofs[n]=new(Done:true,Source:"合成完成");
        var done=Stock(0);
        Check(a.Evidence.Contains("1／2") && a.Evidence.Contains("缺 1") && b.Evidence.Contains("已備齊") &&
            new[]{a,b,active}.Select(s=>s.Matches("未觸發","全部","全部")).SequenceEqual([true,true,false]) &&
            active.Trigger=="已觸發" && done.Requirement=="不適用" && !done.Evidence.Contains("缺 2"),
            "R09.query.pin 初始、備物、觸發與交付混淆");
        Check(a.Requirement=="尚缺" && b.Requirement=="未核對","R09.j 應標出已證單一物品缺口但備齊仍須核對對話");
        Console.WriteLine("R09.j #3090101 實際設定、合成旗標與船艙 1／2 → 2／2 → 交付完成，篩選 1 → 1 → 0。");
    }

    internal static void JournalEquality(string root)
    {
        var file=new WorldVariableChecks.Sample(root,0).FileCopy();
        var rows=file.ReadDiscoveryJournal();
        var repeat=file.ReadDiscoveryJournal();
        var first=rows.First(e=>e.TaskData?.Goals.Length>0);
        var other=repeat.Single(e=>e.Category==first.Category && e.Id==first.Id);
        var a=first.TaskData!;
        var b=other.TaskData!;
        Check(!ReferenceEquals(a.Goals,b.Goals) && a.Goals.SequenceEqual(b.Goals) &&
            a==(b with {Goals=a.Goals}),"R09.o 重讀的目標或原欄位本身不同");
        Check(first==other && a.GetHashCode()==b.GetHashCode() && rows.SequenceEqual(repeat),
            "R09.o 同一份進度重讀，相同目標的兩個陣列被判為任務差異");
        JournalGoal goal=new(11,1,false,null,true,0);
        var task=a with {Goals=[goal,goal with {Id=12}]};
        Check(task!=(task with {Goals=task.Goals.Reverse().ToArray()}) &&
            task!=(task with {Goals=[goal with {Done=false},task.Goals[1]]}) &&
            task!=(task with {Goals=[goal with {Amount=null},task.Goals[1]]}) &&
            task!=(task with {Group=task.Group+1}) && task!=(task with {RawGoals=task.RawGoals+"1"}),
            "R09.o 目標順序、省略旗標、明零、組別或原文有變卻當成相同");
        Console.WriteLine("R09.o 通過任務簿重讀及目標內容、順序與旗標反例。");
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
