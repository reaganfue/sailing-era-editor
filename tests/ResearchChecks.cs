using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SailingEra;

internal static partial class ResearchChecks
{
    internal static void Vocabulary(string source,string work)
    {
        var s=DiscoveryCatalog.Current.Stories;
        Expect(StoryCondition.Label(41)=="酒館人物好感" && StoryCondition.Label(114)=="陸地探索目標" &&
            StoryCondition.Label(18)=="補給取得" && StoryCondition.Label(45)=="條件類型 #45","R12.a 條件名稱缺漏或臆測");
        Expect(s.Actions["RoleLeave_GameAction_1139"].Name=="人物離隊" &&
            s.Actions["RoleBack_GameAction_1139"].Name=="人物重新入隊" &&
            s.Actions["CostItem_GameAction_5200301"].Name=="消耗物品" &&
            s.Actions.Values.All(a=>!a.Name.Contains("未核對")),"R12.a 動作未按同版列舉中文化");
        Console.WriteLine("R12.a 通過同版條件與動作中文化，保留未知 45。");
    }

    internal static void Candidates(string source,string work)
    {
        var c=WorldGuideChecks.Slot(source,0);
        var missing=new StoryNode("條件",0,"Port_GameEvent_Condition_55580");
        c.Graph.Link(new("選項",700),missing,"啟用",2,"同鍵對照",true);
        c.Graph.Link(new("選項",700),missing,"啟用",2,"同鍵對照",true);
        c.Graph.Link(new("選項",700),missing,"隱藏",4,"反向對照",true);
        c.Local!.Conditions.Add("short",new("short",[41,45],[1],[1],[0],null));
        var rows=c.Candidates;
        var port=rows.Single(x=>x.Key==missing);
        Expect(port.Links.Length==3 && port.Sources.Contains("港口事件 #55580") && !port.Sources.Contains("設施事件") &&
            port.Sources.Contains("位置 2") && port.Sources.Contains("位置 4"),"R12.b 缺鍵多來源或重複項錯誤");
        Expect(rows.Any(x=>x.Key==new StoryNode("動作",0,"GameFinish_155") && x.Sources.Contains("#5599999")) &&
            rows.Any(x=>x.Key==new StoryNode("一般事件",54011) && x.Detail.Contains("5400901")) &&
            rows.Any(x=>x.Key==new StoryNode("設施事件",54011) && x.Group=="未掛接" && x.Detail.Contains("5401101")),
            "R12.b 同號誤接或漏動作");
        Expect(rows.Any(x=>x.Key.Token=="vessels_leak_process_cond" && x.Detail.Contains("111 / 3 / 0") && x.Next.Contains("重讀")) &&
            rows.Any(x=>x.Key.Kind=="委託條件" && x.Key.Token=="short" && x.Group=="欄位錯長" && x.Detail.Contains("停止配對")) &&
            !c.Variables.Any(v=>v.Code=="V11"),"R12.b 原值、錯長或候選誤入正式目錄");
        Expect(rows.Count(x=>x.Group=="語意待驗" && x.Origins.Contains(new StoryNode("一般事件",12502)))==3 &&
            WorldGuideChecks.Slot(source,7).Candidates.Any(x=>x.Key==new StoryNode("委託條件",0,"513021")),
            "具名條件的判讀仍待驗");
        Console.WriteLine($"R12.b 通過跨表、缺鍵、同鍵多來源、原值、短向量及未升格，含合成對照 {rows.Length} 列。");
    }

    private sealed class Screen(string root):IDisposable
    {
        internal readonly BridgeWindow Window=new(false,root) {ShowInTaskbar=false,ShowActivated=false,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,Width=960,Height=620};
        private readonly SlotSnapshot before=SlotSnapshot.Open(root,0);
        internal async Task Start()
        {
            Window.Show();
            await Window.ScanAsync(before.GameDataPath,0);
            await Idle();
            Click("世界狀態與攻略");
        }
        internal Task Idle()=>Window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task;
        internal T Field<T>(string name) where T:FrameworkElement
        {
            Window.UpdateLayout();
            return WorldChecks.Find<T>(Window.PageBody).SingleOrDefault(t=>AutomationProperties.GetName(t)==name)
                ?? throw new InvalidOperationException("找不到 "+name);
        }
        internal ComboBox Mode=>Field<ComboBox>("劇透層級");
        internal TextBox Search=>Field<TextBox>("搜尋世界狀態");
        internal ComboBox List=>Field<ComboBox>("世界狀態對象");
        internal void Click(string name)
        {
            Window.UpdateLayout();
            if (WorldGuideChecks.SelectNavigation(Window,name)) return;
            var b=WorldChecks.Find<Button>(Window).SingleOrDefault(b=>AutomationProperties.GetName(b)==name || Equals(b.Content,name));
            Expect(b?.IsEnabled==true,"缺少入口 "+name);
            b!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        internal string Text()
        {
            Window.UpdateLayout();
            return string.Join("\n",WorldChecks.Find<TextBlock>(Window.PageBody).Select(t=>t.Text));
        }
        public void Dispose()
        {
            bool changed=Window.DraftBar.IsVisible || Window.OwnedWindows.Count!=0 ||
                SlotSnapshot.Open(before.GameDataPath,0).Fingerprint!=before.Fingerprint;
            Window.ClearDraft();
            Window.Close();
            Expect(!changed,"查詢意外開啟編輯、改動草稿或存檔");
        }
    }

    internal static async Task ResearchPage(string source,string work)
    {
        using var screen=new Screen(source);
        await screen.Start();
        screen.Click("攻略與查證");
        screen.Click("變數候選");
        Expect(screen.List.Items.Count==0 && screen.Text().Contains("完整流程"),"候選提前可見");
        screen.Mode.SelectedIndex=2;
        Expect(screen.List.Items.Count>0,"無輸入未掃描");
        screen.Field<ComboBox>("查證類別").SelectedItem="引用待查";
        screen.Search.Text="#55580";
        Expect(screen.List.Items.Count==1 && screen.Text().Contains("Port_GameEvent_Condition_55580") &&
            screen.Text().Contains("僅供查證"),"R12.c 缺鍵不唯一或混入其他表");
        Expect(screen.Text().Contains("單一引用") && screen.Text().Contains("本槽未核對"),"缺少證據分級或本槽可見性");
        screen.Click("回查港口事件 #55580");
        Expect(screen.Text().Contains("港口事件　#55580") && !screen.Text().Contains("PortFacility_GameEvent_Condition_55580"),"跳錯來源表");
        screen.Click("返回原查詢");
        Expect(screen.Search.Text=="#55580" && screen.List.SelectedIndex==0 &&
            Equals(screen.Field<ComboBox>("查證類別").SelectedItem,"引用待查"),"返回遺失候選");
        screen.Field<ComboBox>("查證類別").SelectedItem="跨表同號";
        screen.Search.Text="#54011";
        Expect(screen.List.Items.Count==2,"同號篩選缺少未掛接的一端");
        screen.Field<ComboBox>("查證類別").SelectedItem="語意待驗";
        screen.Search.Text="#12502";
        screen.List.SelectedIndex=0;
        Expect(screen.Text().Contains("具存檔對照") && screen.Text().Contains("原始標記"),"一般事件缺少對照");
        screen.Field<ComboBox>("查證類別").SelectedIndex=0;
        screen.Search.Text="vessels_leak_process_cond";
        Expect(screen.Text().Contains("111 / 3 / 0"),"原鍵查不到候選");
        await screen.Idle();
        Program.Capture(screen.Window,Path.Combine(work,"research.png"));
        screen.Field<ComboBox>("查證類別").SelectedItem="語意待驗";
        screen.Mode.SelectedIndex=0;
        Expect(screen.Search.Text=="" && screen.List.Items.Count==0 && !screen.Text().Contains("vessels_leak_process_cond"),"降劇透洩漏");
        screen.Mode.SelectedIndex=2;
        screen.Search.Text="#55580";
        await screen.Window.ScanAsync(source,7);
        await screen.Idle();
        screen.Click("攻略與查證");
        screen.Click("變數候選");
        screen.Mode.SelectedIndex=2;
        Expect(screen.Search.Text=="","候選換槽未清除");
        screen.Field<ComboBox>("查證類別").SelectedItem="語意待驗";
        screen.Search.Text="#513021";
        bool Expanded()
        {
            screen.Window.UpdateLayout();
            return WorldChecks.Find<TextBlock>(screen.Window.PageBody).Any(t=>t.IsVisible && t.Text.Contains("位置 1　→　委託條件 513021"));
        }
        Expect(!Expanded(),"目標引用提前展開");
        screen.Click("回查委託目標 #513021");
        Expect(Expanded(),"未精確列出目標引用");
        Console.WriteLine("R12.c 通過窄窗、分類、來源往返、降劇透與切槽。");
    }

    internal static void Routes(string source,string work)
    {
        var a=DiscoveryCatalog.Current.Atlas;
        var items=a.Entries.Values.Where(e=>e.Key.Kind==AtlasKind.Item).ToArray();
        AtlasSource[] For(int id)=>a.Sources.GetValueOrDefault(new(AtlasKind.Item,id))?.ToArray()??[];
        Expect(a.Loaded && items.Length==1267 && items.Count(e=>e.Name.Length==0)==21,"物品基線缺失 "+a.Issues.FirstOrDefault());
        Expect(For(11011).Any(r=>r.Method=="艦隊配置" && r.Reference.Contains("#1010027") &&
            r.Requirement.Contains("100") && r.Amount==null) && For(109949).Any(r=>r.Method=="艦隊配置") &&
            !For(30001).Any(r=>r.Reference.Contains("NpcShipTeam #101 ")), "R13.a 艦隊來源錯漏");
        Expect(For(151).Any(r=>r.Method=="主角信物" && r.Candidate) &&
            For(96001).Any(r=>r.Method=="航行事件" && r.Reference.Contains("#50") && r.Amount==1) &&
            For(96002).Count(r=>r.Method=="航行事件")==2 &&
            !a.Sources.Values.SelectMany(x=>x).Any(r=>r.Method=="航行事件" && r.Amount<=0) &&
            a.Issues.Any(s=>s.Contains("選項 #31 失敗") && s.Contains("錯長")),"航行選項成功／失敗、向量或信物誤判");
        Expect(For(64101).Any(r=>r.ViaClue==40101 && r.Reference.Contains("雙向")) &&
            For(60301).Any(r=>r.ViaClue==90301 && r.Reference.Contains("雙向")) &&
            For(64302).Any(r=>r.ViaClue!=null && r.Reference.Contains("反向未核對")) &&
            !For(5300701).Any(r=>r.ViaClue==61001),"圖與線索方向或衝突處理錯誤");
        var conflict=new WorldAtlas();
        conflict.Load(new AtlasTables(
            root=>root switch {38050980=>[1],158012=>[2],38151124=>[3],2420316=>[4],_=>[]},
            (r,i)=>(r,i) switch {(1,1)=>2,(1,2)=>3,(1,3)=>2,(2,4)=>3,(2,9)=>3,(2,10)=>99,(4,0)=>1,(_,0)=>r,_=>0},
            (r,i)=>(r,i) switch {(2,6)=>"Barmaid_Get_TreasureClue",(2,1)=>"other",_=>""},
            (_,_)=>[],(_,_)=>[],new Dictionary<string,string>{{"other","錯誤名稱"}},(_,_)=>0));
        var map=new AtlasKey(AtlasKind.Map,1);
        Expect(conflict.Loaded && !conflict.Related[map].Contains(new(AtlasKind.Clue,2)) &&
            !conflict.Sources.ContainsKey(map) && conflict.Entries[new(AtlasKind.Wreck,3)].Name=="" &&
            conflict.Issues.Any(s=>s.Contains("反向指向藏寶圖 #99")),"同目標的反向矛盾仍借用了線索");
        var failed=new WorldAtlas();
        failed.Load(new AtlasTables(
            root=>root switch {6828180=>throw new InvalidDataException(),2420316=>[4],_=>[]},
            (r,i)=>i==0?r:0,(_,_)=>"",(_,_)=>[],(_,_)=>[],new Dictionary<string,string>(),(_,_)=>0));
        Expect(failed.Loaded && failed.Entries.ContainsKey(new(AtlasKind.Item,4)) &&
            failed.Issues.Any(x=>x.Contains("航行") && x.Contains("拒讀")),"航行選項拒讀影響無關物品");
        var repeated=new WorldAtlas();
        repeated.Load(new AtlasTables(
            root=>root switch {1757528=>[1],6828180=>[2,2],2420316=>[4],_=>[]},
            (r,i)=>i==0?r:0,(_,_)=>"", (r,i)=>(r,i)==(1,9)?[2]:[],(_,_)=>[],
            new Dictionary<string,string>(),(_,_)=>0));
        Expect(repeated.Loaded && repeated.Entries.ContainsKey(new(AtlasKind.Item,4)) &&
            repeated.Issues.Any(x=>x.Contains("選項 #2") && x.Contains("重號")),"航行選項重號影響無關物品");
        int Count(string key)=>items.Count(e=>a.Evidence(e.Key)==key);
        Expect(Count("直接設定")==856 && Count("僅有線索")==227 && Count("未接來源")==184 &&
            items.Count(e=>For(e.Id).Any(r=>r.ViaClue!=null && r.Reference.Contains("雙向對應")))==88 &&
            items.Count(e=>For(e.Id).Any(r=>r.Reference.Contains("反向未核對")))==10,"新增來源分母有變，請核對引用");
        Console.WriteLine($"R13.a 物品 {items.Length}，直接 {Count("直接設定")}，間接 {Count("僅有線索")}，未接 {Count("未接來源")}，缺名 21。");
    }

    internal static void Exploration(string source,string work)
    {
        var a=DiscoveryCatalog.Current.Atlas;
        var boxes=a.Entries.Keys.Where(k=>k.Kind==AtlasKind.Treasure).ToArray();
        AtlasSource[] For(int id)=>a.Sources.GetValueOrDefault(new(AtlasKind.Treasure,id))?.ToArray()??[];
        var land=boxes.SelectMany(k=>For(k.Id)).Where(r=>r.Method=="陸地探索").ToArray();
        Expect(land.Length==15 && land.All(r=>r.Port>0 && r.Requirement.Contains("十字鎬") && r.Requirement.Contains("線索欄 0")) &&
            For(95101).Any(r=>r.Port==279 && r.Requirement.Contains("0_-6")) &&
            new[]{(95113,"-2_4"),(95114,"5_-1"),(95115,"7_5")}.All(p=>For(p.Item1).Any(r=>r.Port==267 && r.Requirement.Contains(p.Item2))),
            "R13.b 陸地入口、格位或前置不完整");
        Expect(boxes.Length==132 && boxes.Count(a.Points.ContainsKey)==67 &&
            a.Points.ContainsKey(new(AtlasKind.Treasure,90403)) &&
            !new[]{95101,94101,10093,96001,10151}.Any(id=>a.Points.ContainsKey(new(AtlasKind.Treasure,id))) &&
            For(94101).All(r=>r.Owner?.Kind!=AtlasKind.Wreck) && a.Issues.Any(x=>x.Contains("#94101") && x.Contains("90809")),
            "固定座標與設定關聯混用");
        Expect(For(10093).Any(r=>r.Candidate && r.Reference.Contains("Reward_Wreck_10093") &&
            r.Requirement.Contains("Wreck_10093_Find")) && For(96001).Any(r=>r.Candidate && r.Reference.Contains("#50")),
            "已知取得來源未回接到無固定地點寶物");
        Console.WriteLine("R13.b 通過 67 海圖、15 陸地格、50 待定位，三圖同入口及沉船反例。");
    }

    internal static async Task RoutePage(string source,string work)
    {
        using var screen=new Screen(source);
        await screen.Start();
        screen.Click("大地圖與尋寶");
        screen.Click("物品來源");
        screen.Mode.SelectedIndex=2;
        screen.Search.Text="#23118";
        string Link(AtlasKind kind,int id)
        {
            var key=new AtlasKey(kind,id);
            return $"{key.Label}　{DiscoveryCatalog.Current.Atlas.Entries[key].Title}";
        }
        Expect(screen.Text().Contains("直接設定") && screen.Text().Contains("開箱") &&
            screen.Text().Contains("根欄 5、6、18"),"R13.c 未分列直接來源、庫存與取得");
        screen.Click(Link(AtlasKind.Treasure,90403));
        Expect(screen.Text().Contains("世界座標") && screen.Text().Contains("根欄 31"),"漏固定位置或本槽紀錄");
        screen.Click("海圖定位");
        screen.Click("返回來源");
        screen.Click("返回來源");
        Expect(screen.Search.Text=="#23118" && screen.List.SelectedIndex==0,"未回原物品");
        screen.Search.Text="#64101";
        Expect(screen.Text().Contains("間接線索") && screen.Text().Contains("雙向"),"未分圖與線索");
        screen.Click(Link(AtlasKind.Map,64101));
        Expect(screen.Text().Contains("引用線索 #40101"),"同號物品與圖混淆");
        screen.Click("返回來源");
        screen.Search.Text="#96001";
        Expect(screen.Text().Contains("白鯨") && screen.Text().Contains("GameEvent_Sailing_Whale_1") &&
            screen.Text().Contains("航行事件條件"),"未列航行事件及原條件");
        screen.Click("寶物");
        screen.Search.Text="#95101";
        Expect(screen.Text().Contains("十字鎬") && screen.Text().Contains("0_-6") &&
            !screen.Text().Contains("世界座標"),"陸地圖誤定位");
        await screen.Idle();
        WorldChecks.Find<TextBlock>(screen.Window.PageBody).First(t=>t.Text.Contains("0_-6")).BringIntoView();
        await screen.Idle();
        Program.Capture(screen.Window,Path.Combine(work,"atlas-routes.png"));
        screen.Search.Text="#94101";
        Expect(screen.Text().Contains("90809") && !screen.Text().Contains("世界座標"),"沉船箱缺鍵或錯借點位");
        screen.Search.Text="十字鎬";
        Expect(screen.List.Items.Count>=15,"未索引探索條件");
        screen.Mode.SelectedIndex=0;
        Expect(screen.Search.Text=="" && !screen.Text().Contains("十字鎬"),"降劇透留下探索條件");
        screen.Click("物品來源");
        screen.Search.Text="GameEvent_Sailing_Whale_1";
        Expect(screen.List.Items.Count==0,"隱藏途徑仍可搜尋");
        // 此版正向航行物品皆為 NoCondition。另以合成來源核對兩個選項共用條件。
        var routes=DiscoveryCatalog.Current.Atlas.Sources[new(AtlasKind.Item,96001)];
        var a=new AtlasSource("航行事件","合成甲",OptionCondition:"SharedOptionRule");
        var b=a with {Reference="合成乙"};
        try
        {
            routes.Add(a);
            routes.Add(b);
            screen.Mode.SelectedIndex=2;
            screen.Search.Text="SharedOptionRule";
            Expect(screen.List.Items.Count==1 && screen.Text().Split('\n').Count(line=>
                line.Contains("合成") && line.Contains("SharedOptionRule"))==2,"兩條途徑共用選項條件未逐列顯示及索引");
            screen.Mode.SelectedIndex=1;
            Expect(!screen.Text().Contains("SharedOptionRule") && screen.Search.Text=="","選項條件降級後未撤下");
        }
        finally { routes.Remove(a); routes.Remove(b); }
        var issues=DiscoveryCatalog.Current.Atlas.Issues;
        const string failure="航行事件與選項拒讀，僅列其他可讀來源（合成）";
        issues.Add(failure);
        try
        {
            screen.Mode.SelectedIndex=2;
            screen.Search.Text="#96001";
            Expect(screen.Text().Contains("航行事件與選項拒讀"),"圖鑑未揭露來源拒讀");
            screen.Mode.SelectedIndex=0;
            Expect(screen.Text().Contains("部分來源拒讀") && !screen.Text().Contains("航行事件與選項拒讀"),"低層級未隱藏拒讀細節");
            screen.Click("世界地圖");
            Expect(screen.Text().Contains("部分來源拒讀"),"海圖未揭露拒讀");
            screen.Mode.SelectedIndex=2;
            Expect(screen.Text().Contains("航行事件與選項拒讀"),"海圖未揭露拒讀來源");
        }
        finally { issues.Remove(failure); }
        Console.WriteLine("R13.c 通過物品、海圖、線索、陸地圖與條件、降劇透與返回。");
    }

    internal static void Relations(string source,string work)
    {
        var s=DiscoveryCatalog.Current.Stories;
        var a=s.Relations(111).Single(b=>b.Event==new StoryNode("港口事件",10804) && b.To==108);
        Expect(a.From==111 && a.Part==1080401 && a.Reward=="10804011" && a.Condition=="Port_GameEvent_Condition_10804" &&
            s.Relations(108).Contains(a) && s.Relations(108).Count(r=>r.From==111 && r.To==108)==5,
            "R14.a 在隊前置、原始條件、角色獎勵或反向連結錯漏");
        Expect(s.Speakers(107).Where(x=>x.Part==5200701).Select(x=>x.Other).Order().SequenceEqual([101,152]) &&
            !s.Relations(107).Any(x=>x.Part==5200701) && !s.Relations(128).Any(x=>x.To is >=201 and <=205) &&
            s.Relations(int.MaxValue).Length==0 && !s.Speakers(int.MaxValue).Any(),"同場、同名或孤立人物誤連");
        var reverse=a with {From=108,To=111,Event=new("合成事件",1)};
        Expect(a.Describe(n=>$"#{n}").Contains("#111 在隊 → 獎勵 #108") &&
            reverse.Describe(n=>$"#{n}").Contains("合成事件 #1　#108 在隊 → 獎勵 #111"),"反向關係被合併");
        Console.WriteLine("R14.a 通過雙向人物、事件來源、五條在隊前置、共同發言與孤立人物對照。");
    }

    internal static void Recruitment(string source,string work)
    {
        var s=DiscoveryCatalog.Current.Stories;
        Expect(s.Links.In(new("人物",111)).Any(e=>e.From.Token=="RoleLeave_GameAction_1139") &&
            s.Links.In(new("人物",111)).Any(e=>e.From.Token=="RoleBack_GameAction_1139"),"R14.b 未連到對話中的離隊與回歸動作");
        var group=Enumerable.Range(101,32).Concat(Enumerable.Range(201,5)).ToArray();
        Expect(group.SelectMany(s.Grants).Select(x=>(x.Role,x.Part,x.Reward)).Distinct().Count()==167 &&
            group.All(id=>s.Grants(id).Length>0),"對話角色獎勵覆蓋錯誤");
        Expect(s.Links.In(new("人物",151)).Any(e=>e.From.Kind=="獎勵") && s.Grants(151).Length==0,
            "主角獎勵應保留於原圖且不推定招募");
        var ids=DiscoveryCatalog.Current.Locations.People.Keys.Where(id=>s.Grants(id).Length>0).Order();
        Expect(ids.SequenceEqual(group) && group.SelectMany(s.Grants).Count(g=>g.Event==null && g.Meeting==null)==22,
            "招募索引混入非夥伴或入口不明分母不符");
        var calais=s.Grants(120).Where(x=>x.Meeting?.Topic==1200101).OrderBy(x=>x.Part).ToArray();
        Expect(calais.Length==5 && calais.All(x=>x.Meeting is {Port:107,Npc:1200101,Role:120} m &&
            m.Appearance.Contains("PortFacility_Topic_Condition_12001") && m.Open.Contains("PortFacility_Topic_Condition_12001")) &&
            calais.Select(x=>x.Part).SequenceEqual(Enumerable.Range(1200102,5)) &&
            calais.Select(x=>s.Conditions[x.Steps.Last().Evidence].Param.Single()).SequenceEqual([152L,153,154,151,155]),
            "加萊話題、出現或各主角分支錯配");
        Expect(Enumerable.Range(201,5).All(id=>s.Grants(id).Any(x=>x.Meeting is {Role:128,Port:155,Topic:1280901})) &&
            !s.Grants(128).Any(x=>x.Meeting?.Topic==1280901) &&
            s.Grants(131).Any(x=>x.Event is {Source:"設施事件",Id:53003} && x.Part==5300302) &&
            s.Grants(131).Any(x=>x.Part==1520601),"同名角色誤發、非直接入口或未掛接獎勵遺失");
        Expect(s.Changes(111).Any(x=>x.Part==113901 && x.Action.Type==17 && x.Action.Args[1]=="0") &&
            s.Changes(111).Any(x=>x.Part==114001 && x.Action.Type==20) &&
            s.Changes(201).Where(x=>x.Action.Type==17).Select(x=>x.Action.Args[1]).Distinct().Order().SequenceEqual(["0","1"]),
            "離隊、永久欄與回歸混合");
        var local=WorldGuideChecks.Slot(source,0);
        Expect(local.RosterState(131)=="同行" && local.RosterState(120)=="名冊未列入","當前與未列入混用");
        local.Scanned["持有角色"]=null;
        Expect(local.RosterState(131)=="名冊未核對" && local.RosterState(120)=="名冊未核對","拒讀沿用名冊");
        Console.WriteLine("R14.b 通過 37 名角色、167 組對話獎勵、同名 NPC、五主角及離隊與回歸。");
    }

    internal static async Task CrewPage(string source,string work)
    {
        using var screen=new Screen(source);
        await screen.Start();
        screen.Click("人物與地點");
        screen.Click("主角與夥伴");
        screen.Search.Text="#111";
        Expect(!screen.Text().Contains("RoleLeave_GameAction_1139"),"提示提前顯示人物後續");
        screen.Mode.SelectedIndex=2;
        Expect(screen.Text().Contains("RoleLeave_GameAction_1139") && screen.Text().Contains("RoleBack_GameAction_1139") &&
            screen.Text().Contains("港口事件 #10804"),"R14.c 缺人物前置或隊伍變化");
        Expect(screen.Text().Split('\n').Count(line=>line.Contains("港口事件 #1080") &&
            line.Contains("#111 在隊 → 獎勵") && line.Contains("#108　·"))==5,
            "每個事件須獨立列出前置與獎勵兩端方向");
        screen.Field<ComboBox>("招募路徑").SelectedIndex=1;
        screen.Click("查看關聯人物 #108");
        Expect(screen.Search.Text=="#108" && screen.Text().Contains("帕爾馬 #125") &&
            screen.Text().Contains("Port_GameEvent_Condition_10804") && screen.Text().Contains("10804011"),
            "關聯導向錯誤或未保留方向");
        screen.Click("返回原查詢");
        Expect(screen.Search.Text=="#111" && screen.Field<ComboBox>("招募路徑").SelectedIndex==1,"未返回原人和路徑");
        screen.Search.Text="#115";
        var phases=screen.Field<ComboBox>("招募路徑").Items.Cast<string>().Where(t=>t.Contains("#4510702")).ToArray();
        Expect(phases.Distinct().Count()==2 && phases.Any(t=>t.Contains("開場")) && phases.Any(t=>t.Contains("結束後")),
            "同一話題的不同入口無法辨識");
        screen.Search.Text="#120";
        var routes=screen.Field<ComboBox>("招募路徑");
        Expect(routes.Items.Count==5 && screen.Text().Contains("NPC #1200101") && screen.Text().Contains("23306") &&
            screen.Text().Contains("Talkpart_Condition_1200102") && screen.Text().Contains("名冊未列入") &&
            !screen.Text().Contains("未招募"),"招募入口、當前狀態或候選條件錯判");
        routes.SelectedIndex=4;
        Expect(screen.Text().Contains("Talkpart_Condition_1200106") && screen.Text().Contains("12001061"),"主角分支未更新");
        Expect(Enumerable.Range(1200102,5).All(part=>screen.Text().Contains($"對話 #{part} 入口條件　Talkpart_Condition_{part}") &&
            screen.Text().Contains($"Talkpart_Condition_{part} · 項 1　主角身分")),
            "前段接續只列原鍵，無法逐段核對主角條件");
        routes.BringIntoView();
        await screen.Idle();
        Program.Capture(screen.Window,Path.Combine(work,"crew-routes.png"));
        screen.Click("人物名錄");
        screen.Search.Text="#201";
        Expect(screen.Text().Contains("人物 #128") && screen.Text().Contains("人物 #201"),"同名人物兩端不明");
        Expect(screen.Text().Contains("本槽名冊　名冊未列入"),"同名角色獎勵對象的名冊狀態缺漏");
        screen.Click("查看話題人物 #128");
        Expect(screen.Search.Text=="#128" && screen.Text().Contains("話題 #1280901") && screen.Text().Contains("角色獎勵對象"),"話題人物未列實際角色獎勵");
        screen.Click("查看獎勵人物 #205");
        Expect(screen.Search.Text=="#205" && screen.Text().Contains("1280906"),"未跳至同名獎勵人物");
        screen.Click("返回原查詢");
        screen.Click("返回原查詢");
        Expect(screen.Search.Text=="#201","同頁連續返回錯人");
        screen.Mode.SelectedIndex=0;
        Expect(screen.Search.Text=="" && !screen.Text().Contains("1280902"),"降劇透仍保留隱藏人物編號");
        screen.Mode.SelectedIndex=2;
        screen.Search.Text="#107";
        var shared=screen.Field<ComboBox>("共同發言");
        shared.SelectedItem=shared.Items.Cast<string>().Single(t=>t.Contains("#5200701"));
        Expect(screen.Text().Contains("共同發言") && screen.Text().Contains("#5200701"),"共現來源遺失");
        screen.Search.Text="#111";
        screen.Click("查看關聯人物 #108");
        screen.Mode.SelectedIndex=0;
        Expect(!screen.Text().Contains("10804011") && !screen.Text().Contains("返回原查詢") &&
            !WorldChecks.Find<ComboBox>(screen.Window.PageBody).Any(t=>AutomationProperties.GetName(t)=="招募路徑"),"降級殘留人物後續");
        screen.Mode.SelectedIndex=2;
        await screen.Window.ScanAsync(source,7);
        await screen.Idle();
        screen.Click("人物與地點");
        screen.Click("人物名錄");
        Expect(screen.Search.Text=="" && !screen.Text().Contains("10804011"),"換槽殘留招募路徑");
        Console.WriteLine("R14.c 通過人物雙向返回、路徑保留、五主角、同名、降劇透及換槽。");
    }

    private static void Expect(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException("世界查證失敗，"+message);
    }
}
