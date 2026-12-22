using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace SailingEra;

internal static class WorldChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("世界狀態驗收失敗，" + message);
    }

    internal static IEnumerable<T> Find<T>(DependencyObject node) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node,i);
            if (child is T control && control.IsVisible) yield return control;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }

    // 獨立讀取隔離樣本的社交向量，以原始欄位核對差異，不呼叫產品的讀寫規劃器。
    private static int SocialField(byte[] raw, int person, int field)
    {
        int Int(int pos) => BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos));
        int Pointer(int pos) => pos+Int(pos);
        int Field(int row,int index)
        {
            int offset=BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(row-Int(row)+4+index*2));
            Check(offset>0,"對照欄位不存在");
            return row+offset;
        }
        int list=Pointer(Field(Pointer(Field(Pointer(12),30)),0));
        int target=Enumerable.Range(1,Int(list)).Select(i=>Pointer(list+i*4))
            .Single(row=>Int(Field(row,0))==person);
        return field<0 ? target-Int(target) : Field(target,field);
    }

    private static void BranchControls(WorldCatalog c)
    {
        StoryNode owner=new("任務",990001),a=new("目標",990002),b=new("目標",990003),join=new("物品",990004);
        foreach (var child in new[]{a,b})
        {
            c.Graph.Link(owner,child,"同名分支");
            c.Graph.Link(child,join,"匯合");
        }
        c.Graph.Link(join,owner,"循環");
        var w=new StoryWalk(owner);
        var host=new Window {Width=960,Height=620,ShowActivated=false,ShowInTaskbar=false,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000};
        void Refresh()=>host.Content=BridgeWindow.Flow(c,w,Refresh,(_,_)=>throw new InvalidOperationException());
        void Hit(Func<Button,bool> match)
        {
            host.UpdateLayout();
            Find<Button>(host).Single(match).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        try
        {
            Refresh();host.Show();
            Hit(x=>AutomationProperties.GetName(x).Contains("#990003"));
            Hit(x=>AutomationProperties.GetName(x).Contains("#990004"));
            host.UpdateLayout();
            Check(w.Current==join && Find<Button>(host).Single(x=>AutomationProperties.GetName(x).Contains("循環")).IsEnabled==false,
                "R07.query.path 圖未走乙路或循環未停");
            Hit(x=>Equals(x.Content,"上一步"));
            Check(w.Current==b,"R07.query.path 匯合返回錯路");
            Hit(x=>Equals(x.Content,"上一步"));
            Hit(x=>Equals(x.Content,"等價清單"));
            Hit(x=>x.Content is string s && s.Contains("同名分支") && s.Contains("#990003"));
            Check(w.Current==b,"R07.query.path 清單未走乙路");
            Hit(x=>Equals(x.Content,"上一步"));
            host.UpdateLayout();
            Find<ComboBox>(host).Single().SelectedIndex=1;
            Check(w.Current==b,"R07.query.path 下拉未走乙路");
            Console.WriteLine("R07.query.path 通過同名乙路的圖、清單、下拉、匯合與循環。");
        }
        finally {host.Close();}
    }

    internal static async Task Run(string source, string work)
    {
        string root = Path.Combine(work,"World","GameData");
        foreach (var sub in new[] { "PlayerData", "PlayerDataHistory" })
        {
            string dir = Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            foreach (var name in new[] { "0","0.old","4","4.old","5","5.old","7" })
            {
                string path = Path.Combine(source,sub,name);
                if (File.Exists(path)) File.Copy(path,Path.Combine(dir,name));
            }
        }

        await ResearchChecks.QuestList(root,work);
        await ResearchChecks.QuestFork(root,work);
        await ResearchChecks.TreasureKinds(root,work);
        await ResearchChecks.TreasureInstances(root,work);
        await ResearchChecks.QuestReference(root,work);
        await ResearchChecks.QuestUnlinked(root,work);
        ResearchChecks.QuestConditionLinks(root,work);
        await ResearchChecks.QuestPreviewStock(root,work);
        await ResearchChecks.QuestCoinStock(root,work);
        await ResearchChecks.QuestGifts(root,work);
        await ResearchChecks.AtlasMenus(root,work);
        await ResearchChecks.QuestChart(root,work);
        await ResearchChecks.QuestRail(root,work);
        await ResearchChecks.QuestRoute(root,work);
        await ResearchChecks.QuestStock(root,work);
        await ResearchChecks.QuestLive(root,work);
        await ResearchChecks.QuestSavedTreasure(root,work);
        await ResearchChecks.QuestSteps(root,work);
        QuestActionChecks.Run(root);
        QuestGuideChecks.Run(source);
        QuestGuideChecks.AuditChecks(source,work);
        SailingCoordinateChecks.Run(root);
        TreasureArtChecks.Run(root);
        AtlasAcquisitionChecks.Run(root);
        // 這組唯讀對照需要隔離來源的八個主檔。編輯測試的工作副本只含 0、4、5、7。
        LandTreasureChecks.Run(source);
        SeaTreasureChecks.Run(root);
        SeaLootChecks.Run(root);
        await ResearchChecks.QuestMenus(root,work);
        ResearchChecks.Vocabulary(root,work);
        ResearchChecks.Candidates(root,work);
        await ResearchChecks.ResearchPage(root,work);
        ResearchChecks.Routes(root,work);
        ResearchChecks.Exploration(root,work);
        await ResearchChecks.RoutePage(root,work);
        ResearchChecks.Relations(root,work);
        ResearchChecks.Recruitment(root,work);
        await ResearchChecks.CrewPage(root,work);
        ResearchChecks.Paths(root,work);
        await ResearchChecks.PathScreen(root,work);
        ResearchChecks.Observe(root,work);
        ResearchChecks.LiveMaterials(root,work);
        await ResearchChecks.LiveScreen(root,work);
        await ResearchChecks.ReadingGate(root,work);
        await ResearchChecks.FavorGate(root,work);
        ResearchChecks.GateMatrix(root,work);
        await ResearchChecks.GateDraft(root,work);
        await ResearchChecks.ReadingDraft(root,work);
        await ResearchChecks.BatchRows(root,work);
        await ResearchChecks.BatchRecovery(root,work);
        await ResearchChecks.SplitTransaction(root,work);
        await ResearchChecks.VoyageBasis(root,work);
        await ResearchChecks.VoyageStops(root,work);
        ResearchChecks.VoyageWindows(root,work);
        await ResearchChecks.VoyageIsolation(root,work);
        await ResearchChecks.GuideEmpty(root,work);
        await ResearchChecks.GuidePaths(root,work);
        await ResearchChecks.GuideDelivery(root,work);
        await ResearchChecks.GuideVersion(root,work);
        ResearchChecks.OriginalBatches(root,work);
        await ResearchChecks.OriginalScreen(root,work);
        await ResearchChecks.OriginalSelection(root,work);
        ResearchChecks.WorldConditions(root,work);
        await ResearchChecks.WorldApply(root,work);
        await ResearchChecks.WorldInterrupted(root,work);
        await ResearchChecks.WorldCollision(root,work);
        await ApplyChecks.Run(source,work);
        await ImpactChecks.Screen(root,work);
        ImpactChecks.Links(root);
        ImpactChecks.LocalBranch(root);
        ImpactChecks.Shared(root);
        ImpactChecks.Stock(root);
        ImpactChecks.Preview(root);
        WorldGuideChecks.Graph(root);
        WorldGuideChecks.JournalEquality(root);
        WorldGuideChecks.Delivery(root);
        WorldGuideChecks.Increment(root);
        WorldGuideChecks.Season(root);
        WorldGuideChecks.Cargo(root);
        WorldGuideChecks.Trip(root);
        WorldGuideChecks.Questions(root);
        WorldGuideChecks.Stale(root);
        WorldGuideChecks.Follow(root);
        WorldGuideChecks.LiveProjection(root);
        StoryDiffChecks.Run(root);
        WorldGuideChecks.Advice(root);
        WorldGuideChecks.Prepare(root);
        WorldGuideChecks.Unknown(root);
        WorldGuideChecks.Choice(root);
        WorldGuideChecks.Conditions(root);
        WorldGuideChecks.Proof(root);
        WorldGuideChecks.Trigger(root);
        BranchControls(WorldGuideChecks.Slot(root,4));
        WorldGuideChecks.Affected(root);
        WorldGuideChecks.Reverse(root);
        WorldGuideChecks.Chain(root);
        WorldGuideChecks.Dialog(root);
        WorldTaskChecks.Definitions(root);
        WorldTaskChecks.GuildIsolation(root);
        WorldTaskChecks.TaskIsolation(root);
        WorldTaskChecks.Conflict(root);
        WorldTaskChecks.Presence(root);
        WorldTaskChecks.Events(root);
        WorldTaskChecks.Scope(root);
        WorldTaskChecks.Types(root);
        WorldVariableChecks.Roster(root);
        WorldVariableChecks.Readers(root);
        WorldVariableChecks.Places(root);
        WorldVariableChecks.Persons(root);
        WorldVariableChecks.Incomplete(root);
        WorldVariableChecks.CalendarIsolation(root);
        WorldVariableChecks.Position(root);
        WorldAtlasChecks.Index();
        WorldAtlasChecks.Sources();
        WorldAtlasChecks.Positions();
        WorldAtlasChecks.Anomalies();
        WorldVariableChecks.Atlas(root);
        WorldVariableChecks.Journal(root);
        WorldVariableChecks.Events(root);
        WorldVariableChecks.Catalog(root);
        await WorldGuideChecks.Navigation(root);
        await WorldScreen(root,work);
    }

    private static async Task WorldScreen(string root,string work)
    {
        var disk = SlotSnapshot.Open(root,7);
        var person = new SaveFile(disk.Data,7).ReadContacts().Single(c => c.Id == 303);
        var reference=Packed.Inflate(disk.Data,32<<20);
        int Actual(int field)=>BinaryPrimitives.ReadInt32LittleEndian(reference.AsSpan(SocialField(reference,303,field)));
        Check(Actual(1)==200 && Actual(2)==650 && Actual(17)==1,"原始好感與階段對照不符");
        Check(person is { Port:237, Favor:200, Limit:650, CompletedStages:1 }, "第 7 槽樣本與 A 不符");
        var window = new BridgeWindow(false,root) { ShowInTaskbar=false, ShowActivated=false,
            WindowStartupLocation=WindowStartupLocation.Manual, Left=-12000, Top=-12000 };
        async Task Idle()
        {
            await window.Dispatcher.InvokeAsync(() => { },DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }
        async Task Submit(BridgeWindow.SaveEditor editor,string caption)
        {
            await Idle();
            var button=Find<Button>(editor).Single(b=>Equals(b.Content,caption));
            Check(button.IsEnabled,caption+" 意外停用");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
            while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(15,timeout.Token);
            await Idle();
            while (!editor.IsVisible && !window.SlotChoice.IsEnabled) await Task.Delay(15,timeout.Token);
            await Idle();
        }
        T Named<T>(string name) where T:FrameworkElement =>
            Find<T>(window.PageBody).Single(c => AutomationProperties.GetName(c)==name);
        void Click(string caption)
        {
            window.UpdateLayout();
            if (WorldGuideChecks.SelectNavigation(window,caption)) return;
            var button = Find<Button>(window.PageBody).SingleOrDefault(b => Equals(b.Content,caption));
            Check(button?.IsEnabled==true, $"找不到可用的「{caption}」");
            button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        string Text()
        {
            window.UpdateLayout();
            return string.Join("\n",Find<TextBlock>(window.PageBody).Select(t => t.Text));
        }
        void Expect(params string[] parts)
        {
            string text=Text();
            foreach (var part in parts) Check(text.Contains(part),$"缺少「{part}」\n{text}");
        }
        window.Show();
        try
        {
            await window.ScanAsync(root,7);
            var entry=window.Navigation.Children.OfType<Button>().SingleOrDefault(b =>
                AutomationProperties.GetName(b)=="世界狀態與攻略");
            Check(entry != null,"側欄沒有世界狀態與攻略入口");
            entry!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            var pages=new[]{"任務攻略","人物與夥伴","大地圖與尋寶","行程與期限","變數與查證"};
            async Task CheckPages()
            {
                window.Width=960;
                window.Height=620;
                await window.ScanAsync(root,4);
                await Idle();
                foreach (string label in pages)
                {
                    var tab=Find<Button>(window.PageBody).SingleOrDefault(b=>AutomationProperties.GetName(b)==label);
                    Check(tab is {IsEnabled:true,ActualWidth:>0},"缺少可用的子分頁「"+label+"」");
                    var text=Find<TextBlock>(tab!).Single(t=>t.Text==label);
                    var measured=new TextBlock { Text=label,FontFamily=text.FontFamily,FontSize=text.FontSize,
                        FontWeight=text.FontWeight };
                    measured.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
                    var point=text.TranslatePoint(new Point(),window.Viewport);
                    Check(Math.Round(text.ActualWidth,6)>=Math.Round(measured.DesiredSize.Width,6) && point.X>=0 &&
                        point.X+text.ActualWidth<=window.Viewport.ViewportWidth,
                        $"最小視窗裁切 {label} {text.ActualWidth}/{measured.DesiredSize.Width}, {point.X}/{window.Viewport.ViewportWidth}");
                }
                Group("進行中任務");
                Expect("存檔 4","追蹤中","未分類","#45301","進行中","已完成","目標組");
                Program.Capture(window,Path.Combine(work,"world-tasks.png"));
                var input=Named<TextBox>("搜尋世界狀態");
                var list=Named<ComboBox>("世界狀態對象");
                Check(Named<ComboBox>("查詢範圍").Items.Contains("任務與分支"),
                    "R06.query.menu 缺少任務與分支入口");
                Expect("支線任務","阿布杜拉");
                Group("任務與分支");
                int ownTasks=list.Items.Count;
                Check(ownTasks>0 && ownTasks<345,"提示混入全部設定");
                var scope=Named<ComboBox>("劇透層級");
                scope.SelectedIndex=2;
                Check(list.Items.Count==345,"固定任務未逐筆列出");
                window.Width=1300;
                await Idle();
                Click("主線");
                Check(list.Items.Count==20,"主線未按設定篩選");
                void Choose(string field,string value)
                {
                    window.UpdateLayout();
                    var box=Named<ComboBox>(field);
                    Check(box.IsVisible && box.IsEnabled,"找不到可選的 "+field);
                    box.SelectedItem=box.Items.Cast<object>().Single(o=>field is "港區" or "任務類別" or "章節" ?
                        o.ToString()==value : o.ToString()!.Contains(value));
                }
                Click("篩選");
                Check(Find<ComboBox>(window.PageBody).Any(x=>AutomationProperties.GetName(x)=="觸發"),
                    "R08.query.filter 找不到觸發篩選");
                Click("全部");
                Choose("觸發","已觸發");
                Check(list.Items.Count==17,"R08.query.filter 已觸發應為 17");
                Choose("進度","已完成");
                Check(list.Items.Count==5,"R08.query.filter 已完成應為 5");
                Choose("觸發","未觸發");
                Check(list.Items.Count==0 && Text().Contains("未觸發") && Text().Contains("已完成"),"R08.query.filter 空交集或條件不符");
                Click("清除篩選");
                Check(list.Items.Count==345,"R08.query.filter 清除失敗");
                Choose("查詢對象","查分支");
                input.Text="#998201";
                Choose("觸發","已觸發");
                Check(list.Items.Count==1,"R08.query.branch 啟用旗標應僅命中目標 01");
                Click("查看進度與流程");
                Expect("目前節點　目標 #99820101","啟用 是");
                Choose("觸發","未核對");
                input.Text="#99820103";
                Click("查看進度與流程");
                Expect("目前節點　目標 #99820103","啟用 未記錄");
                Check(Find<Border>(window.PageBody).Any(b=>AutomationProperties.GetName(b).StartsWith("預覽步驟 99820103 ") &&
                    Find<TextBlock>(b).Any(t=>t.Text.Contains("待確認"))),"R23.flow 未記錄的旗標被當成明確後續");
                scope.SelectedIndex=0;
                Check(input.Text=="" && !Text().Contains("99820103") &&
                    !Find<ComboBox>(window.PageBody).Any(b=>b.Items.Cast<object>().Any(v=>v.ToString()!.Contains("99820103"))),
                    "R08.query.visibility 降級保留隱藏分支");
                input.Text="#99820103";
                Check(list.Items.Count==0,"R08.query.visibility 提示能查到未核對分支");
                Click("清除篩選");
                scope.SelectedIndex=2;
                Console.WriteLine("R08.query.filter/visibility 通過觸發、進度交集、分支與防劇透。");
                Click("主線");
                Choose("主角路線","#152");
                Check(list.Items.Count==4,"主角路線錯接");
                Choose("章節","海岬歌 第一段");
                Expect("啟航","#52101");
                Click("支線");
                Check(list.Items.Count==224,"主角或章節殘留");
                Choose("港區","港區 #1");
                Choose("港口","阿姆斯特丹 #104");
                input.Text="#45301";
                Click("查看進度與流程");
                Expect("球莖與金幣","追蹤中","阿姆斯特丹","4530101","目標組","條件");
                Check(Find<ComboBox>(window.PageBody).Any(b=>AutomationProperties.GetName(b)=="分支與步驟"),
                    "R07.query.path 缺流程圖路徑選單");
                Choose("分支與步驟","#4530101");
                Expect("任務流程圖","追蹤港口","條件第 1 組");
                Click("相關變數");
                Expect("阿姆斯特丹","港口 #104");
                Click("流程圖");
                Click("上一步");
                Program.Capture(window,Path.Combine(work,"world-query-wide.png"));
                input.Clear();
                window.Width=960;
                await Idle();
                Check(Named<ComboBox>("任務類別").SelectedItem?.ToString()=="支線" &&
                    Named<ComboBox>("港口").SelectedItem!.ToString()!.Contains("#104"),"縮窄視窗後選擇遺失");
                var category=Named<ComboBox>("任務類別");
                Check(category.Focusable && category.IsTabStop,"任務類別不接受鍵盤焦點");
                category.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(category),
                    Environment.TickCount,Key.Down) { RoutedEvent=Keyboard.KeyDownEvent });
                Check(category.SelectedItem?.ToString()=="人物任務","下方向鍵未從支線移到人物任務");
                Console.WriteLine("R06.query.menu 通過窄版 WPF 下方向鍵事件與可聚焦屬性。");
                Choose("人物","#153");
                input.Text="#45301";
                Expect("球莖與金幣","阿布杜拉");
                input.Clear();
                Choose("任務類別","夥伴任務");
                Check(list.Items.Count==69,"上一位人物殘留");
                Choose("夥伴","安德莉亞 #120");
                input.Text="#12001";
                Click("查看進度與流程");
                Expect("海風佳餚","安德莉亞 #120","RoleId");
                Program.Capture(window,Path.Combine(work,"world-query.png"));
                window.Viewport.ScrollToVerticalOffset(390);
                await Idle();
                Program.Capture(window,Path.Combine(work,"world-query-detail.png"));
                window.Viewport.ScrollToTop();
                scope.SelectedIndex=0;
                Check(input.Text=="" && list.Items.Count==ownTasks && !Text().Contains("RoleId"),"降級仍洩漏完整流程查詢");
                Group("變數與條件");
                Group("事件條件");
                Check(list.Items.Count==0,"提示層洩漏事件表");
                scope.SelectedIndex=2;
                input.Text="#54011";
                Check(list.Items.Count==2,"同號事件未分表");
                list.SelectedIndex=0;
                Expect("一般事件","5400901");
                list.SelectedIndex=1;
                Expect("設施事件","5401101","未找到地點掛接");
                input.Text="#55915";
                list.SelectedIndex=0;
                Expect("漢堡","持有狀態未核對","2401890","後續動作");
                Group("任務進度");
                Choose("任務類別","全部");
                input.Text="#998201";
                Click("查看進度與流程");
                Choose("分支與步驟","#99820103");
                Click("相關變數");
                Choose("關聯對象","物品 #10172");
                window.Viewport.ScrollToVerticalOffset(270);
                await Idle();
                double offset=window.Viewport.VerticalOffset;
                Click("查看物品來源");
                Expect("物品來源","#10172");
                Click("依任務查詢");
                Check(Find<ComboBox>(window.PageBody).Any(b=>AutomationProperties.GetName(b)=="相依任務" &&
                    b.SelectedIndex==-1),"R07.query.variable 反查沒有獨立候選選單");
                Choose("相依任務","#99820103");
                Expect("風暴的訊息","目標 #99820103");
                bool rightNode=Text().Contains("目前節點　目標 #99820103");
                Click("返回查詢");
                Click("返回來源");
                await Idle();
                bool returned=offset>0 && Math.Abs(offset-window.Viewport.VerticalOffset)<1;
                Expect("目標 #99820103","關聯對象");
                Click("流程圖");
                window.Viewport.ScrollToVerticalOffset(355);
                await Idle();
                Program.Capture(window,Path.Combine(work,"world-flow.png"));
                Check(Find<Button>(window.PageBody).Any(b=>Equals(b.Content,"看攻略")),"R09.query.guide 未接攻略入口");
                Click("看攻略");
                Expect("下一步","物品 #10172","取得紀錄","回查");
                Click("查來源 #10172");
                Expect("物品來源");
                Click("返回來源");
                Expect("目前節點　目標 #99820103","下一步");
                Click("相關變數");
                Expect("物品 #10172");
                Click("看攻略");
                Group("任務攻略");
                Group("個人化攻略");
                Check(Named<ComboBox>("攻略問題").Items.Count==9,"R09.b 未列九問");
                Check(Find<Button>(window.PageBody).Any(b=>Equals(b.Content,"依任務查詢")),"R09.g 攻略未共享選取");
                Click("依任務查詢");
                Expect("目前節點　目標 #99820103","下一步");
                Group("變數與條件");
                Group("中文變數目錄");
                Click("目前任務的變數");
                Expect("目前節點　目標 #99820103","關聯對象");
                Click("看攻略");
                Expect("目前節點　目標 #99820103","下一步");
                Group("任務攻略");
                Group("個人化攻略");
                Choose("攻略問題","拿到寶物");
                input.Text="#60403";
                Check(list.Items.Count>0,"R09.b 找不到 #60403");
                list.SelectedIndex=0;
                Expect("調查","報告");
                Click("核對來源與位置");
                Expect("海圖格");
                Click("返回來源");
                Check(input.Text=="#60403","R09.b 遺失攻略來源");
                Group("尚未收錄的變數與事件");
                Group("任務與分支");
                Console.WriteLine("R09.query.guide 通過攻略、變數、海圖及原步驟返回。");
                Check(Named<ComboBox>("資料來源").Items.Contains("遊戲當局"),"R09.live.a 缺少遊戲當局入口");
                var frames=System.Threading.Channels.Channel.CreateUnbounded<StoryFrame?>();
                int reads=0;
                bool asked=false;
                window.ReadGuideFrame=async (query,token)=>
                {
                    reads++;
                    asked|=query.Items.Contains(10172);
                    return await frames.Reader.ReadAsync(token);
                };
                var liveId=Guid.NewGuid();
                StoryFrame Frame(int serial,int trace,int count)=>new(Game.Supported,liveId,serial,153,1,4,104,
                    new DateOnly(1455,11,16),0,trace,[new(998201,3,0,[new(99820103,3,1,false,true)],[]),
                    new(45301,1,0,[new(4530101,1,1,false,true)],[])],[],[new(10172,count)],[],[]);
                async Task Until(string key)
                {
                    using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
                    while (!Text().Contains(key))
                    {
                        if (timeout.IsCancellationRequested) throw new InvalidOperationException("當局沒更新 "+key+"\n"+Text());
                        await Task.Delay(35);
                    }
                }
                Click("遊戲當局");
                Check(reads==0,"沒有啟用即開始當局讀取");
                frames.Writer.TryWrite(Frame(1,998201,0));
                Click("跟隨遊戲進度");
                await Until("當局同步中");
                Click("跟隨遊戲追蹤");
                await Until("目前節點　任務 #998201");
                Click("等價清單");
                Expect("跟隨遊戲追蹤　·　任務 #998201");
                Click("看攻略");
                Click("查來源 #10172");
                Expect("當局背包 0");
                frames.Writer.TryWrite(Frame(2,998201,1));
                await Until("背包 1");
                Check(Text().Contains("當局背包 1"),"R09.m 跟隨同任務時來源未保持開啟並更新");
                Click("返回步驟");
                Click("查來源 #10172");
                Expect("當局背包 1");
                var progressed=Frame(3,998201,1);
                frames.Writer.TryWrite(progressed with {Doing=[new(998201,3,0,[new(99820103,3,1,true,false)],[]),progressed.Doing![1]]});
                await Until("目前沒有能唯一核對的啟用目標");
                Check(!Text().Contains("當局背包") && !Find<Button>(window.PageBody).Any(b=>Equals(b.Content,"返回步驟")),
                    "R09.n 已結束步驟仍保留舊攻略的物品來源");
                // 另起一局，固定與跟隨案例使用仍啟用的 #99820103。
                frames.Writer.TryWrite(null);
                await Until("切場中");
                liveId=Guid.NewGuid();
                frames.Writer.TryWrite(Frame(1,998201,1));
                await Until("當局同步中");
                Click("跟隨遊戲追蹤");
                await Until("目前節點　任務 #998201");
                Click("流程圖");
                Choose("分支與步驟","#99820102");
                Expect("目前節點　目標 #99820102","固定查看");
                Named<ComboBox>("劇透層級").SelectedIndex=0;
                Check(!Text().Contains("99820102"),"R09.l 洩漏固定的未啟用目標");
                Named<ComboBox>("劇透層級").SelectedIndex=2;
                Check(Text().Contains("目前節點　目標 #99820102"),"R09.l 恢復完整時遺失固定的未啟用目標");
                Click("跟隨遊戲追蹤");
                Named<ComboBox>("劇透層級").SelectedIndex=0;
                Check(!Text().Contains("99820102"),"R09.l 同任務跟隨仍暴露固定目標");
                Check(Text().Contains("目前步驟"),"R09.l 同任務跟隨後沒有標出目前步驟");
                Named<ComboBox>("劇透層級").SelectedIndex=2;
                Choose("分支與步驟","#99820103");
                Expect("目前節點　目標 #99820103","背包 1","固定查看");
                Click("篩選");
                Choose("觸發","未觸發");
                Expect("選取在篩選外");
                Click("看攻略");
                Click("查來源 #10172");
                Expect("當局背包 1");
                var interval=System.Diagnostics.Stopwatch.StartNew();
                frames.Writer.TryWrite(Frame(2,45301,2));
                await Until("背包 2");
                Expect("當局背包 2");
                Console.WriteLine($"R09.live 模擬更新入列至畫面顯示 {interval.ElapsedMilliseconds} ms，含等待下一次查詢。");
                Click("返回步驟");
                Expect("目前節點　目標 #99820103","選取在篩選外");
                Check(Named<ComboBox>("觸發").SelectedItem!.ToString()=="未觸發","同步改寫篩選");
                Click("查看已觸發");
                Check(Named<ComboBox>("觸發").SelectedItem!.ToString()=="已觸發","調整觸發失敗");
                Check(asked,"R09.d 啟用目標沒有要求查詢關聯物品");
                Named<ComboBox>("劇透層級").SelectedIndex=0;
                Expect("固定查看","99820103");
                Named<ComboBox>("劇透層級").SelectedIndex=2;
                Expect("目前節點　目標 #99820103");
                Click("跟隨遊戲追蹤");
                Expect("目前節點　任務 #45301");
                Program.Capture(window,Path.Combine(work,"world-live.png"));
                bool sameSource=!window.SlotChoice.IsVisible && !window.LiveStatus.IsVisible;
                Named<ComboBox>("劇透層級").SelectedIndex=0;
                Check(!Text().Contains("99820103") && !Text().Contains("分支與步驟"),"當局降級仍洩漏舊分支");
                frames.Writer.TryWrite(null);
                await Until("切場中");
                Check(!Text().Contains("目前節點"),"切場仍顯示舊建議");
                liveId=Guid.NewGuid();
                frames.Writer.TryWrite(Frame(1,998201,0));
                await Until("追蹤 #998201");
                Click("暫停同步");
                int stopped=reads;
                Check(!Text().Contains("目前節點") && Text().Contains("已暫停"),"暫停後仍有舊建議");
                await Idle();
                Check(reads==stopped,"暫停後仍送查詢");
                window.ReadGuideFrame=(_,_)=>Task.FromException<StoryFrame?>(new IOException());
                Click("繼續同步");
                await Until("已斷線");
                Click("返回已存進度");
                window.ReadGuideFrame=null;
                Check(input.Text=="#998201" && Named<ComboBox>("劇透層級").SelectedIndex==2,"當局回本槽混用查詢");
                Check(sameSource && window.SlotChoice.IsVisible && window.LiveStatus.IsVisible,"R09.k 當局頁首仍有舊槽與其他連線狀態");
                Console.WriteLine("R09.live 通過 WPF 改追蹤、固定、改篩選、跟隨、降級、切場、同槽重讀、暫停、斷線及回槽。");
                input.Text="#53105";
                Click("查看進度與流程");
                Expect("後續關聯","任務 #53206","任務 #53207","5320201");
                input.Text="#998201";
                window.Viewport.ScrollToTop();
                Group("變數與條件");
                Console.WriteLine("R07.query 通過下拉步驟、變數、物品來源及原分支返回。");
                scope.SelectedIndex=0;
                Group("中文變數目錄");
                Group("任務進度");
                Group("進行中任務");
                Console.WriteLine("R06.query.menu 通過任務、事件、類別、路線、章節、港口、人物及夥伴切換。");
                input.Text="#998201";
                Check(list.Items.Count==1,"進行中找不到 #998201");
                list.SelectedIndex=0;
                Click("查看進度與流程");
                Expect("#998201","期限未記錄");
                Group("已完成任務");
                Check(list.Items.Count>0,"已完成任務未列出");
                list.SelectedIndex=0;
                string? firstDone=list.SelectedItem!.ToString();
                Click("查看進度與流程");
                Expect("已完成任務","根欄 11");
                Group("變數與條件");
                input.Text="風雅登山士";
                Expect("V04","線索新訊息","原值","未讀","根欄 8","唯讀");
                input.Text="V03";
                list.SelectedIndex=0;
                Expect("追蹤任務","45301","TracingTask");
                Group("大地圖與尋寶");
                input.Text="#90403";
                Expect("奧爾莫茲寶藏","有發現紀錄","座標未核對","根欄 31");
                var atlasMode=Named<ComboBox>("劇透層級");
                var atlasSelector=Named<ComboBox>("尋寶類別");
                Check(atlasSelector.IsVisible && atlasSelector.IsEnabled && atlasSelector.ActualWidth>0 &&
                    new[]{"物品來源","藏寶圖","寶物","沉船","探索發現","線索目錄","世界地圖"}
                        .All(atlasSelector.Items.Contains),"大地圖範圍不可用或缺入口");
                Group("藏寶圖");
                input.Text="地中海藏寶圖";
                Check(list.Items.Cast<object>().Any(x=>x.ToString()!.Contains("#60101")) &&
                    list.Items.Cast<object>().Any(x=>x.ToString()!.Contains("#60102")),"同名地圖被合併");
                input.Text="#60403";
                Expect("印度洋藏寶圖","藏寶圖","取得方式");
                Check(!Text().Contains("23459") && !Text().Contains("Reward_Treasure"),"提示洩漏點位或獎勵");
                atlasMode.SelectedIndex=2;
                Expect("奧爾莫茲","寶物 #90403","23459","9213","有發現紀錄","領取未核對");
                Expect("酒館線索","未核對人物");
                Click("海圖定位");
                Expect("世界地圖","695","184","附近目標","GameObjectLocation","未實機核對");
                var chart=Named<Viewbox>("世界海圖定位");
                Check(chart.ActualWidth>100 && chart.ActualWidth<=window.Viewport.ViewportWidth,"海圖未顯示或過寬");
                chart.BringIntoView();
                await Idle();
                Program.Capture(window,Path.Combine(work,"world-atlas.png"));
                Click("返回來源");
                Check(input.Text=="#60403" && list.SelectedItem!.ToString()!.Contains("#60403"),"定位返回錯位");
                Group("物品來源");
                input.Text="#36005";
                Expect("倫敦","商店","刷新","Population_40000_T_300","背包");
                input.Text="#23118";
                Expect("開箱","寶物 #90403","× 3");
                atlasMode.SelectedIndex=0;
                Check(!Text().Contains("Reward_Treasure") && !Text().Contains("寶物 #90403"),"降級仍顯示未來獎勵");
                input.Text="Reward_Treasure";
                Check(list.Items.Count==0,"提示模式可搜尋未來獎勵");
                atlasMode.SelectedIndex=2;
                Group("探索發現");
                input.Text="#62003";
                Expect("翁法洛斯","來世的寶藏","雅典","閱讀","線索");
                Expect("館藏設定","關鍵詞");
                atlasMode.SelectedIndex=1;
                input.Text="#61002";
                bool detailed=Text().Contains("逐人核對") && Text().Contains("新理論") && !Text().Contains("角色獎勵");
                atlasMode.SelectedIndex=2;
                Expect("新理論","已讀");
                Group("攻略與查證");
                input.Text="RewordFish_50001";
                Expect("錯長");
                Group("大地圖與尋寶");
                Group("寶物");
                input.Text="#95101";
                Expect("陸地探索","無固定海圖座標");
                Expect("0_-6","陸地圖格");
                atlasMode.SelectedIndex=1;
                Check(!Text().Contains("0_-6"),"詳細條件洩漏陸地定位");
                input.Text="0_-6";
                Check(list.Items.Count==0,"詳細條件可搜尋精確陸地圖格");
                atlasMode.SelectedIndex=2;
                input.Text="#94101";
                Expect("打撈沉船","文字提示","無固定海圖座標");
                Group("物品來源");
                input.Text="缺名";
                Check(list.Items.Count==21,"缺名分母錯誤");
                input.Text="未接來源";
                Check(list.Items.Count>0 && list.Items.Count<1267,"缺失來源不能獨立反查");
                Expect("直接設定","僅有線索","未接來源");
                Group("寶物");
                Check(!Find<Viewbox>(window.PageBody).Any(v=>AutomationProperties.GetName(v)=="世界海圖定位"),"替陸地目標亂畫點");
                Group("沉船");
                input.Text="#40101";
                Expect("11350","15473","根欄 33");
                atlasMode.SelectedIndex=0;
                Group("藏寶線索");
                Group("任務進度");
                Expect("已完成任務","根欄 11");
                Check(list.SelectedIndex==0 && list.SelectedItem!.ToString()==firstDone &&
                    Text().Contains("已完成任務　·　符合"),"未回到已完成任務的原選取");
                Group("進行中任務");
                Expect("#998201");
                Check(input.Text=="#998201","任務返回未保留查詢");
                await window.ScanAsync(root,0);
                await Idle();
                Group("變數與條件");
                input=Named<TextBox>("搜尋世界狀態");
                list=Named<ComboBox>("世界狀態對象");
                Check(input.Text=="","換槽仍保留變數篩選");
                var level=Named<ComboBox>("劇透層級");
                Group("人物與地點");
                Check(Named<ComboBox>("查詢範圍").Items.Contains("主角與夥伴"),
                    "R05.d 缺主角與夥伴選單");
                Group("主角與夥伴");
                input.Text="#131";
                Expect("納賽爾","同行","阿拉伯語","觀察 99","地理 1");
                Program.Capture(window,Path.Combine(work,"world-people.png"));
                Group("人物名錄");
                input.Text="安德莉亞";
                Check(list.Items.Count==2,"同名夥伴及酒館角色未分開");
                input.Text="#120";
                Expect("固定夥伴","名冊未列入");
                Check(!Text().Contains("#227") && !Text().Contains("佛蘭西廚師"),"提示混入同名港或角色介紹");
                level.SelectedIndex=2;
                Expect("佛蘭西廚師","加萊 #107","角色獎勵 12001021");
                input.Text="#316";
                list.SelectedIndex=0;
                Expect("酒館角色","#227");
                Group("地點");
                input.Text="#266";
                Expect("補給港","#52302","發現","停靠");
                Group("日期與期限");
                input.Text="#109801";
                Check(list.Items.Count==2,"兩個極光期間被合併");
                list.SelectedIndex=0;
                Expect("1–3 月","本月在窗口內");
                list.SelectedIndex=1;
                Expect("6–9 月","1453-05-31");
                level.SelectedIndex=0;
                Check(input.Text=="" && !list.Items.Cast<object>().Any(i=>i.ToString()!.Contains("#109801")),
                    "降低劇透仍保留資料表事件或公開其查詢鍵");
                bool forgotten=Named<ComboBox>("世界狀態對象").SelectedIndex<0;
                level.SelectedIndex=2;
                forgotten&=list.SelectedIndex<0;
                level.SelectedIndex=0;
                Group("變數與條件");
                input.Text="#116";
                bool geography=list.Items.Cast<object>().Any(i=>i.ToString()!.Contains("地理") && i.ToString()!.Contains("納賽爾"));
                input.Text="V06";
                Check(list.Items.Count>0,"V06 變數無法搜尋");
                input.Text="V09";
                Check(list.Items.Count==4,"V09 世界時間欄位數錯誤");
                level.SelectedIndex=2;
                input.Text="52302";
                Check(list.Items.Cast<object>().Any(i=>i.ToString()!.Contains("烏蘇懷亞")),"完整模式找不到港口事件");
                level.SelectedIndex=0;
                Check(input.Text=="","提示仍保留後續事件的搜尋文字");
                input.Text="52302";
                Check(!list.Items.Cast<object>().Any(i=>i.ToString()!.Contains("烏蘇懷亞")),"提示仍可查到後續事件");
                Group("大地圖與尋寶");
                Group("探索發現");
                level.SelectedIndex=1;
                input.Text="#61002";
                bool change=Text().Contains("納賽爾 #131") && Text().Contains("地理 1/2");
                level.SelectedIndex=2;
                Expect("未讀","新理論");
                level.SelectedIndex=0;
                Check(!Text().Contains("新理論"),"提示洩漏閱讀途徑");
                Check(detailed && forgotten && geography && change,
                    $"R05.h 個人門檻 {detailed}、清除舊選取 {forgotten}、技能編號 {geography}、切槽 {change}");
                Console.WriteLine("R05.d 通過同名角色、語言、地點與季節兩段的 WPF 查詢。");
                // 重建原 R03 的空白搜尋，避免沿用剛才已選取的 V10 地點。
                await window.ScanAsync(root,0);
                await Idle();
                Group("變數與條件");
                input=Named<TextBox>("搜尋世界狀態");
                list=Named<ComboBox>("世界狀態對象");
                level=Named<ComboBox>("劇透層級");
                input.Text="5200701";
                Check(list.Items.Count==0,"提示模式搜尋洩露對話");
                input.Text="#52007";
                Expect("V05","根欄 23","第 1 組","不能據此判定");
                Check(!Text().Contains("威廉"),"提示模式洩露事件動作");
                level.SelectedIndex=1;
                Expect("安德魯","5200601","海上場景");
                Check(!Text().Contains("威廉"),"詳細條件洩露事件動作");
                level.SelectedIndex=2;
                Expect("威廉","對話開場","5200701");
                Program.Capture(window,Path.Combine(work,"world-variable.png"));
                input.Text="5200701";
                Check(list.Items.Count>0,"完整模式未提供動作反查");
                level.SelectedIndex=0;
                Check(input.Text=="" && !Text().Contains("威廉"),"降低劇透層級殘留命中或原查詢");
                input.Text="5200701";
                Check(list.Items.Count==0,"提示層級仍可用原始 ID 反查未公開的對話");
                Group("攻略與查證");
                Expect("查漏範圍","一般事件");
                input.Text="#54011";
                Expect("設施事件表","未找到掛接");
                Click("存檔差異比較");
                Click("返回世界總覽");
                Expect("設施事件表","未找到掛接");
                Check(!window.DraftBar.IsVisible && !Directory.Exists(disk.BackupRoot),"五頁查閱新增草稿或備份");
                var original=SlotSnapshot.Open(root,4).Data;
                byte[] sample=Packed.Inflate(original,32<<20);
                string four=Path.Combine(root,"PlayerData","4");
                int taskRoot=CalendarChecks.RootTable(sample,11);
                BinaryPrimitives.WriteInt32LittleEndian(sample.AsSpan(taskRoot+4),int.MaxValue);
                File.WriteAllBytes(four,Packed.Deflate(sample));
                await window.ScanAsync(root,4);
                await Idle();
                Expect("任務紀錄無法核對");
                Check(!Text().Contains("符合 0 筆") && !Text().Contains("沒有符合"),"拒讀誤報零筆");
                Group("攻略與查證");
                Expect("任務 拒讀");
                File.WriteAllBytes(four,original);
                var invalidClue=new WorldVariableChecks.Sample(root,4);
                invalidClue.Bytes[invalidClue.Field(invalidClue.Row(invalidClue.Table(8),0,10003),2)]=2;
                File.WriteAllBytes(four,Packed.Deflate(invalidClue.Bytes));
                await window.ScanAsync(root,4);
                await Idle();
                Expect("追蹤中","45301");
                Group("大地圖與尋寶");
                Group("線索目錄");
                Named<TextBox>("搜尋世界狀態").Text="#10003";
                Expect("線索紀錄未核對");
                Check(!Text().Contains("本槽任務線索未列入"),"線索拒讀誤判未列入");
                Console.WriteLine("R04.e 通過地圖八頁、來源、定位返回、劇透、拒讀與最小視窗。");
                sample=Packed.Inflate(original,32<<20);
                int date=CalendarChecks.RootTable(sample,25);
                BinaryPrimitives.WriteInt32LittleEndian(sample.AsSpan(date+8),2);
                BinaryPrimitives.WriteInt32LittleEndian(sample.AsSpan(date+12),31);
                var partial=new WorldVariableChecks.Sample(root,4);
                int active=partial.Follow(partial.Child(partial.Table(11),2)+4);
                int timed=partial.Read(partial.Field(active,0)),table=active-partial.Read(active);
                Check(partial.Field(active,2)==active && partial.Field(active,1)>active,"限期副本欄位異常");
                sample.AsSpan(table+6,2).CopyTo(sample.AsSpan(table+8));
                sample.AsSpan(table+6,2).Clear();
                sample.AsSpan(partial.Field(active,1),4).Clear();
                sample[partial.Child(partial.Table(7),2)+4]=2;
                File.WriteAllBytes(four,Packed.Deflate(sample));
                await window.ScanAsync(root,4);
                await Idle();
                Check(Text().Contains("日期未核對") && !Text().Contains("2 月 31 日"),"頁首誤用無效日期");
                Group("人物與地點");
                Group("日期與期限");
                Named<TextBox>("搜尋世界狀態").Text="#"+timed;
                bool deadline=Text().Contains($"任務 #{timed}") && Text().Contains("剩餘 0　·　設定期限");
                Group("大地圖與尋寶");
                Group("探索發現");
                Named<ComboBox>("劇透層級").SelectedIndex=2;
                Named<TextBox>("搜尋世界狀態").Text="#61002";
                bool reader=Text().Contains("逐人核對") && Text().Contains("閱讀紀錄未核對") &&
                    Text().Contains("阿布杜拉 #153") && Text().Contains("地理 1500/2");
                var fallback=new WorldCatalog(partial.FileCopy(),RoleNames.Hero);
                var visible=fallback.PeopleForDisplay(new Dictionary<int,WorldPerson>()).Select(p=>p.Id).ToHashSet();
                bool hired=fallback.Seamen.Count>0 && fallback.Seamen.Keys.All(visible.Contains);
                bool topic=DiscoveryCatalog.Current.Locations.Encounters[120].Any(s=>s.Contains("話題 #1200101"));
                Check(deadline && reader && hired && topic,
                    $"R05.j 日期拒讀保留期限 {deadline}、閱讀拒讀保留門檻 {reader}、雇員 {hired}、話題 {topic}");
                File.WriteAllBytes(four,original);
                async Task ReadTaskSample(int slot,WorldVariableChecks.Sample altered,bool badGuild=false,bool badStatic=false)
                {
                    string target=Path.Combine(root,"PlayerData",slot.ToString());
                    byte[] before=File.ReadAllBytes(target);
                    try
                    {
                        File.WriteAllBytes(target,Packed.Deflate(altered.Bytes));
                        await window.ScanAsync(root,slot);
                        await Idle();
                        Group("任務進度");
                        Group("進行中任務");
                        var mode=Named<ComboBox>("劇透層級");
                        var results=Named<ComboBox>("世界狀態對象");
                        string id=slot==7?"#83001":"#800006";
                        foreach (string page in new[]{"進行中任務","任務與分支"})
                        {
                            Group(page);
                            mode.SelectedIndex=1;
                            Named<TextBox>("搜尋世界狀態").Text=id;
                            Check(results.Items.Count==1,$"R06 {page} 找不到單一進度 {id}");
                            results.SelectedIndex=0;
                            Click("查看進度與流程");
                            if (slot==7)
                            {
                                Expect("來源衝突","#8300101","完成","目標組");
                                Check(!Text().Contains("皇家貢品合約") && !Text().Contains("新人演練") &&
                                    !Text().Contains("加拉瓦"),"R06.e 歧義進度借用單方名稱");
                            }
                            else if (badGuild) Expect("行會受理紀錄未核對","高品質特產合約","目標組");
                            else
                            {
                                Expect("行會已接委託","根欄 37","剩餘日未記錄");
                                if (badStatic) Check(!Text().Contains("高品質特產合約"),"R06.i 行會受理繞過固定來源拒讀檢查");
                            }
                        }
                        mode.SelectedIndex=2;
                        if (slot==7)
                        {
                            Check(results.Items.Count==3 && results.Items.Cast<object>().Any(x=>x.ToString()!.Contains("新人演練")) &&
                                results.Items.Cast<object>().Any(x=>x.ToString()!.Contains("皇家貢品合約")),"R06.e 衝突定義未分列");
                            Named<TextBox>("搜尋世界狀態").Text="#51302";
                            Click("查看進度與流程");
                            Expect("船材採購合約","柚木 #22323","數量：20","條件第 1 組");
                        }
                        else if (badStatic) Check(results.Items.Count==2 &&
                            results.Items.Cast<object>().Count(x=>x.ToString()!.Contains("高品質特產合約"))==1,
                            "R06.i 缺少獨立委託候選");
                        else Check(results.Items.Count==1,"R06.f 已接委託及同一動態定義重複列出");
                        mode.SelectedIndex=0;
                    }
                    finally { File.WriteAllBytes(target,before); }
                }
                var collided=new WorldVariableChecks.Sample(root,7);
                collided.Set(collided.Field(collided.Row(collided.Table(11),3,2526571),0),83001);
                await ReadTaskSample(7,collided);
                async Task<bool> Tracking(WorldVariableChecks.Sample value,int slot)
                {
                    var path=Path.Combine(root,"PlayerData",slot.ToString());
                    var before=File.ReadAllBytes(path);
                    try
                    {
                        File.WriteAllBytes(path,Packed.Deflate(value.Bytes));
                        await window.ScanAsync(root,slot);
                        await Idle();
                        if (slot==7)
                        {
                            Named<ComboBox>("劇透層級").SelectedIndex=2;
                            Named<TextBox>("搜尋世界狀態").Text="#83001";
                            Check(!Find<TextBlock>(window.PageBody).Any(t=>t.Text=="追蹤中"),
                                "R23.list 來源衝突卻以同號標為追蹤");
                        }
                        Group("變數與條件"); Group("中文變數目錄");
                        Named<ComboBox>("劇透層級").SelectedIndex=2;
                        Named<TextBox>("搜尋世界狀態").Text="V03";
                        Named<ComboBox>("世界狀態對象").SelectedIndex=0;
                        window.UpdateLayout();
                        bool opens=Find<Button>(window.PageBody).Any(b=>Equals(b.Content,"依任務查詢"));
                        if (slot==7) return !opens;
                        if (!opens) return false;
                        Click("依任務查詢");
                        return Text().Contains("委託 #800006");
                    }
                    finally {File.WriteAllBytes(path,before);}
                }
                var commission=new WorldVariableChecks.Sample(root,5);
                commission.Set(commission.Field(commission.Table(11),0),800006);
                collided.Set(collided.Field(collided.Table(11),0),83001);
                bool conflict=await Tracking(collided,7),local=await Tracking(commission,5);
                Check(rightNode && returned && conflict && local,
                    $"R07.e 原步驟 {rightNode}、捲動 {returned}、追蹤衝突 {conflict}、當槽委託 {local}");
                Console.WriteLine("R07.e 通過目標、捲動、V03 追蹤衝突及委託。");
                Console.WriteLine("R06.e 通過捷徑與查詢的同號衝突、三列分離及動態交付。");
                var guild=new WorldVariableChecks.Sample(root,5);
                guild.Set(guild.Field(guild.Row(guild.Table(11),2,800006),0),7800006);
                await ReadTaskSample(5,guild);
                Console.WriteLine("R06.f 通過行會獨立受理的兩個入口。");
                var stories=DiscoveryCatalog.Current.Stories;
                var error=typeof(WorldStories).GetProperty("TaskError",System.Reflection.BindingFlags.Instance|
                    System.Reflection.BindingFlags.NonPublic)!;
                string? priorError=stories.TaskError;
                try
                {
                    error.SetValue(stories,"同版設定未核對");
                    await ReadTaskSample(5,guild,badStatic:true);
                }
                finally { error.SetValue(stories,priorError); }
                Console.WriteLine("R06.i 通過固定來源拒讀時的行會受理與動態候選分列。");
                guild.Set(guild.Field(guild.Row(guild.Table(11),3,800006),0),0);
                await ReadTaskSample(5,guild);
                var badGuild=new WorldVariableChecks.Sample(root,5);
                badGuild.Set(badGuild.Field(badGuild.Row(badGuild.Table(37),3,800006),0),0);
                await ReadTaskSample(5,badGuild,true);
                var linkError=typeof(WorldStories).GetProperty("LinkError",System.Reflection.BindingFlags.Instance|
                    System.Reflection.BindingFlags.NonPublic)!;
                string? beforeLinks=stories.LinkError;
                try
                {
                    linkError.SetValue(stories,"對話拒讀");
                    await window.ScanAsync(root,4);
                    await Idle();
                    Group("攻略與查證");
                    Named<ComboBox>("劇透層級").SelectedIndex=0;
                    bool masked=!Text().Contains("分支與目標");
                    Group("任務進度"); Group("任務與分支");
                    Named<ComboBox>("劇透層級").SelectedIndex=2;
                    Click("篩選");
                    Choose("查詢對象","查分支");
                    Named<TextBox>("搜尋世界狀態").Text="#919191919";
                    bool partialGraph=Text().Contains("分支關聯未核對") && !Text().Contains("符合 0 筆");
                    Check(masked && partialGraph,$"R08.e 提示隱藏總數 {masked}、分支拒讀不報零 {partialGraph}");
                    Console.WriteLine("R08.e 通過提示隱藏總數及分支拒讀不報零。");
                }
                finally {linkError.SetValue(stories,beforeLinks);}
                Console.WriteLine("R06.h 通過 WPF 根欄 11 與 37 各自拒讀、剩餘進度與提示。");
                window.Width=1190;
                window.Height=814;
                await window.ScanAsync(root,7);
                await Idle();
                Console.WriteLine("R03.d 通過五頁、最小視窗、任務與線索、劇透、來源與比較返回。");
            }
            await CheckPages();
            Group("人物與地點");
            var search=Named<TextBox>("搜尋世界狀態");
            search.Text="＃３０３";
            Expect("存檔 7","瓦倫蒂娜","哈瓦那","#237","好感度","200 / 650","階段一","唯讀","欄 17");
            search.Text="哈瓦那";
            Expect("#303");
            search.Text="美洲藏寶圖";
            Expect("沒有符合");
            Check(!Text().Contains("#303"),"隱藏獎品洩露關係");
            search.Text="#303";
            Expect("階段一");
            Console.WriteLine("R01.a 通過人物身分、好感、唯讀階段、搜尋與空結果。");
            Check(Find<TextBox>(window.PageBody).Any(c=>AutomationProperties.GetName(c)=="試算好感度"),"沒有好感試算");
            var value=Named<TextBox>("試算好感度");
            void Preview(string target)
            {
                value.Text=target;
                Click("預覽修改");
            }
            Preview("６５０");
            Expect("已存 200","草稿 無","200 → 650　·　已完成階段一任務（不變）","尚未寫入");
            Program.Capture(window,Path.Combine(work,"world-preview.png"));
            Click("取消預覽");
            Check(!Text().Contains("→ 650") && value.Text=="200","取消未清除候選");
            Preview("200");
            Expect("無變更");
            Preview("0");
            Expect("200 → 0");
            foreach (string bad in new[] { "-1","651","2147483648","1.5","" })
            {
                Preview(bad);
                Expect("請輸入 0 至 650");
                Check(!Text().Contains("200 →"),"無效輸入保留舊預覽");
            }
            string history=Path.Combine(root,"PlayerDataHistory","0.old");
            byte[] original=File.ReadAllBytes(history);
            File.AppendAllText(history,"!");
            Preview("650");
            Expect("已變動");
            File.WriteAllBytes(history,original);
            Check(disk.Fingerprint==SlotSnapshot.Open(root,7).Fingerprint && !Directory.Exists(disk.BackupRoot)
                && !window.DraftBar.IsVisible && !window.OwnedWindows.Cast<Window>().Any(),"預覽不應寫回、開啟編輯器或加入草稿");
            Console.WriteLine("R01.b 通過隔離預覽、取消、同值、上下界、錯誤輸入與共用索引變動。");
            Expect("我的航海世界");
            Group("地點");
            Expect("地點","186");
            Group("酒館人物");
            var mode=Named<ComboBox>("劇透層級");
            mode.SelectedIndex=2;
            search.Text="美洲藏寶圖";
            Expect("#303","美洲藏寶圖");
            mode.SelectedIndex=1;
            Check(!Text().Contains("美洲藏寶圖") && !Text().Contains("#303"),"詳細模式洩露獎品");
            mode.SelectedIndex=0;
            Check(!Text().Contains("美洲藏寶圖") && !Text().Contains("#303"),"降低劇透層級未隱藏獎品命中");
            search.Text="#303";
            void Group(string section)
            {
                window.UpdateLayout();
                Check(WorldGuideChecks.SelectNavigation(window,section),"找不到世界範圍 "+section);
            }
            Group("地點");
            search.Text="雷克雅維克";
            Check(Named<ComboBox>("世界狀態對象").Items.Count==2,"同名港未分開");
            search.Text="#267";
            Expect("商港","設施設定　碼頭、酒館");
            search.Text="#2671";
            var place=Named<ComboBox>("世界狀態對象");
            Check(place.SelectedIndex<0,"搜尋篩除原商港後自動代選補給港");
            place.SelectedIndex=0;
            Expect("補給港","設施設定　碼頭");
            Check(!Text().Contains("碼頭、酒館"),"借用了商港設施");
            search.Text="不存在的港";
            search.Clear();
            Expect("補給港","設施設定　碼頭");
            Group("酒館人物");
            Check(search.Text=="#303","分類返回未保留查詢");
            Expect("200 / 650","階段一");
            window.Navigate(9);
            window.Navigate(11);
            await Idle();
            Check(Named<TextBox>("搜尋世界狀態").Text=="#303","頁面返回遺失原選取");
            await window.ScanAsync(root,5);
            await Idle();
            Group("人物與地點");
            search=Named<TextBox>("搜尋世界狀態");
            Check(search.Text=="","換槽沿用舊搜尋");
            search.Text="#303";
            Expect("存檔 5","預設 0","省略");
            Check(!Text().Contains("階段一") && !Text().Contains("200 / 650"),"跨槽污染");
            Group("月份提示");
            search.Text="#64097";
            var options=Named<ComboBox>("世界狀態對象");
            Check(options.Items.Count==1,"提示模式洩露待調查發現物");
            var level=Named<ComboBox>("劇透層級");
            level.SelectedIndex=2;
            Check(options.Items.Count==2,"完整模式應有兩種來源");
            level.SelectedIndex=0;
            options.SelectedItem=options.Items.Cast<object>().Single(o=>o.ToString()!.Contains("現有線索"));
            Expect("現有線索","6 月","1456-05-31","待確認");
            Group("變數與條件");
            Group("行程與期限");
            Expect("現有線索","1456-05-31");
            Check(search.Text=="#64097","返回人物與地點時月份選取遺失");
            window.Width=960;
            window.Height=620;
            await Idle();
            Program.Capture(window,Path.Combine(work,"world-month.png"));
            await window.ScanAsync(root,7);
            Group("人物與地點");
            Group("月份提示");
            Named<TextBox>("搜尋世界狀態").Text="#64097";
            Expect("沒有符合");
            Check(!Text().Contains("1456-05-31"),"舊月份提示殘留");
            await window.ScanAsync(root,7);
            await Idle();
            Group("人物與地點");
            Check(Named<TextBox>("搜尋世界狀態").Text=="","重掃未作廢舊查詢");
            Named<TextBox>("搜尋世界狀態").Text="#303";
            window.Navigate(0);
            int previous=window.SlotChoice.SelectedIndex;
            window.SlotChoice.SelectedIndex=(previous+1)%window.SlotChoice.Items.Count;
            Check(window.SelectedSlot!=7,"未切換到對照槽");
            window.SlotChoice.SelectedIndex=previous;
            window.Navigate(11);
            await Idle();
            Group("人物與地點");
            Check(window.SelectedSlot==7 && Named<TextBox>("搜尋世界狀態").Text=="","離頁往返切槽後沿用舊查詢");
            string path=Path.Combine(root,"PlayerData","7");
            var raw=Packed.Inflate(disk.Data,32<<20);
            int stage=SocialField(raw,303,17), favor=SocialField(raw,303,1);
            foreach (int n in new[] { 0,4 })
            {
                BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(stage),n);
                BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(favor),651);
                File.WriteAllBytes(path,Packed.Deflate(raw));
                await window.ScanAsync(root,7);
                await Idle();
                Group("人物與地點");
                Named<TextBox>("搜尋世界狀態").Text="#303";
                Expect("651 / 650","僅供查閱",n==0 ? "原值 0" : "未核對（4）");
                Check(!Find<Button>(window.PageBody).Any(b=>Equals(b.Content,"預覽修改")),"超額原值可試算");
                Group("變數與條件");
                Named<TextBox>("搜尋世界狀態").Text="#303";
                var vars=Named<ComboBox>("世界狀態對象");
                vars.SelectedItem=vars.Items.Cast<object>().Single(v=>v.ToString()!.Contains("V02"));
                Expect($"原值　{n}",n==0 ? "尚未完成階段任務" : "階段任務紀錄未核對（4）");
            }
            // 將第 1 至 4 欄偏移移到第 2 至 5 欄，模擬缺好感且已有互動的非空白版型。
            int table=SocialField(reference,303,-1);
            Check(BinaryPrimitives.ReadUInt16LittleEndian(reference.AsSpan(table+14))==0,"此樣本第 5 欄非空");
            reference.AsSpan(table+6,8).CopyTo(reference.AsSpan(table+8));
            reference.AsSpan(table+6,2).Clear();
            File.WriteAllBytes(path,Packed.Deflate(reference));
            await window.ScanAsync(root,7);
            await Idle();
            Group("人物與地點");
            Named<TextBox>("搜尋世界狀態").Text="#303";
            Expect("0（省略）","僅供查閱");
            Check(!Find<Button>(window.PageBody).Any(b=>Equals(b.Content,"預覽修改")),"未核對的省略版型仍可操作");
            File.WriteAllBytes(path,disk.Data);
            await window.ScanAsync(root,7);
            async Task StageDate()
            {
                var row=new SlotRow(disk);
                var calendar=window.CalendarEditor(row,row.File!.ReadCalendar());
                calendar.Show();
                await Idle();
                Find<TextBox>(calendar).Single(t=>AutomationProperties.GetName(t)=="日").Text="20";
                Find<CheckBox>(calendar).Single().IsChecked=true;
                await Submit(calendar,"加入草稿");
                Check(calendar.Staged,"日期草稿前置未成立");
                await window.ScanAsync(root,7);
                await Idle();
            }
            await StageDate();
            Expect("1478 年 10 月 20 日","草稿");
            Group("人物與地點");
            Named<TextBox>("搜尋世界狀態").Text="#303";
            value=Named<TextBox>("試算好感度");
            Preview("650");
            Expect("已存 200","草稿 200","200 → 650");
            Click("取消預覽");
            Click("查看已存進度");
            Expect("1478 年 10 月 19 日","已存進度","200 / 650");
            Check(!Text().Contains("預覽修改"),"已存對照頁仍有可試算操作");
            Click("返回草稿");
            Expect("1478 年 10 月 20 日","階段一");
            Check(Equals(window.DraftReview.Content,"草稿總表（1）") && SlotSnapshot.Open(root,7).Fingerprint==disk.Fingerprint
                && !Directory.Exists(disk.BackupRoot),"取消試算改動日期草稿或磁碟");
            Console.WriteLine("R01.c 通過摘要、劇透過濾、返回、切槽、月份與同名港對照。");
            window.ClearDraft();
            await window.ScanAsync(root,7);
            await Idle();
            Group("攻略與查證");
            Click("存檔差異比較");
            var right=Named<TextBox>("對照檔路徑");
            void Compare(string other)
            {
                right.Text=other;
                Click("開始比較");
            }
            Compare(path);
            Expect("同一份主檔內容","不能推斷因果","已存進度");
            string otherDir=Directory.CreateDirectory(Path.Combine(work,"Other","PlayerData")).FullName;
            string otherPath=Path.Combine(otherDir,"7");
            var changed=Packed.Inflate(disk.Data,32<<20);
            BinaryPrimitives.WriteInt32LittleEndian(changed.AsSpan(favor),650);
            File.WriteAllBytes(otherPath,Packed.Deflate(changed));
            Compare(otherPath);
            Expect("已辨識差異 1 項","#303","好感度 200 → 650","任務階段 1 不變","有限查閱","根欄 30");
            Check(!Text().Contains("同一份主檔內容"),"舊結果殘留");
            Program.Capture(window,Path.Combine(work,"world-compare.png"));
            var missing=Packed.Inflate(disk.Data,32<<20);
            missing.AsSpan(table+6,8).CopyTo(missing.AsSpan(table+8));
            missing.AsSpan(table+6,2).Clear();
            var explicitZero=Packed.Inflate(disk.Data,32<<20);
            explicitZero.AsSpan(favor,4).Clear();
            var presence=WorldDiff.Compare(new SaveFile(Packed.Deflate(missing),7),
                new SaveFile(Packed.Deflate(explicitZero),7),id=>$"人物 #{id}");
            Check(presence.Changes.Any(s=>s.Contains("#303 好感度 省略 → 0")),"明零與缺欄誤合併");
            var other=new SaveFile(disk.Data,7);
            File.WriteAllBytes(otherPath,other.WithCoins(other.Coins==1 ? 2 : 1));
            Compare(otherPath);
            Expect("對照檔已變動","上次結果已過期","好感度 200 → 650");
            right.Clear();
            Compare(otherPath);
            Expect("已辨識差異 0 項","根欄 4","未解析資料");
            Check(!Text().Contains("同一份主檔內容"),"尚未收錄的欄位差異被隱藏");
            var actualSource=new SaveFile(disk.Data,7);
            var brokenDate=Packed.Inflate(disk.Data,32<<20);
            int clock=CalendarChecks.RootTable(brokenDate,25);
            BinaryPrimitives.WriteInt32LittleEndian(brokenDate.AsSpan(clock+8),2);
            BinaryPrimitives.WriteInt32LittleEndian(brokenDate.AsSpan(clock+12),31);
            var invalidDay=WorldDiff.Compare(actualSource,new SaveFile(Packed.Deflate(brokenDate),7),id=>id.ToString());
            Check(invalidDay.Changes.Length==0 && invalidDay.Unavailable.Any(s=>s.StartsWith("日期")) &&
                invalidDay.Regions.Any(s=>s.StartsWith("根欄 25")),"2 月 31 日誤列為已確認差異");
            var next=new SaveFile(actualSource.WithCalendar(new DateOnly(1478,10,20)),7);
            var dateDiff=WorldDiff.Compare(actualSource,next,id=>id.ToString());
            Check(dateDiff.Changes.Length==2 && dateDiff.Changes.Any(s=>s.Contains("日期 1478 年 10 月 19 日 → 1478 年 10 月 20 日"))
                && dateDiff.Changes.Any(s=>s.StartsWith("累計日 ")),"日期與累計日應分開比較");
            Compare(Path.Combine(root,"PlayerData","5.old"));
            Expect("舊檔","有限查閱","不同主角","日期 1478 年 10 月 19 日 → 1455 年 10 月 23 日",
                "港口 倫敦 #101 曾停靠 → 已探索","線索 #64097 已完成 → 未讀");
            var unknown=Packed.Inflate(disk.Data,32<<20);
            int clues=CalendarChecks.RootTable(unknown,8);
            int IntAt(int index)=>BinaryPrimitives.ReadInt32LittleEndian(unknown.AsSpan(index));
            int field=clues+BinaryPrimitives.ReadUInt16LittleEndian(unknown.AsSpan(clues-IntAt(clues)+6));
            int done=field+IntAt(field);
            Check(IntAt(done)>0,"缺完成線索對照");
            BinaryPrimitives.WriteInt32LittleEndian(unknown.AsSpan(done+4),987654321);
            var cross=WorldDiff.Compare(new SaveFile(Packed.Deflate(unknown),7),
                new SaveFile(SlotSnapshot.Open(root,5).Data,5),id=>id.ToString());
            Check(cross.Unavailable.Any(s=>s.Contains("#987654321")) && !cross.Changes.Any(s=>s.Contains("#987654321")),
                "跨主角配對了未辨識的線索編號");
            File.WriteAllBytes(otherPath,[1,2,3]);
            Compare(otherPath);
            Expect("無法比較");
            Check(!Text().Contains("不同主角"),"解析失敗卻沿用上次差異");
            Compare(path);
            Expect("同一份主檔內容");
            File.AppendAllText(history,"!");
            Compare(path);
            Expect("基準來源已變動","上次結果已過期","同一份主檔內容");
            File.WriteAllBytes(history,original);
            Check(window.SelectedSlot==7 && !window.DraftBar.IsVisible && !Directory.Exists(disk.BackupRoot) &&
                SlotSnapshot.Open(root,7).Fingerprint==disk.Fingerprint,"雙檔比較改變原進度");
            Click("返回世界總覽");
            Expect("我的航海世界");
            Console.WriteLine("R02.a 通過自比、單欄差異、舊檔、跨主角、損壞及來源過期。");
            async Task<BridgeWindow.SaveEditor> OpenFavor()
            {
                window.Navigate(8,237);
                await Idle();
                Named<ComboBox>("人物分類").SelectedItem="酒館侍女";
                await Idle();
                Check(window.Rows!.Items.Count==1,"未定位哈瓦那酒館人物");
                var button=Find<Button>(window.PageBody).Single(b=>Equals(b.Content,"編輯好感度"));
                Check(button.IsEnabled,"無法編輯哈瓦那酒館人物");
                var peer=new ButtonAutomationPeer(button);
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
                while (!window.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                    await Task.Delay(20,timeout.Token);
                await Idle();
                var editor=window.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
                Check(Find<TextBlock>(editor).Any(t=>t.Text.Contains("#303")),"好感對象不是 #303");
                return editor;
            }
            async Task ShowPerson()
            {
                window.Navigate(11);
                await Idle();
                Group("人物與地點");
                Named<TextBox>("搜尋世界狀態").Text="#303";
                Expect("瓦倫蒂娜","哈瓦那","階段一");
            }
            static void SetFavor(BridgeWindow.SaveEditor editor) =>
                Find<TextBox>(editor).Single(t=>AutomationProperties.GetName(t)=="目標好感度").Text="650";
            await StageDate();
            var pub=await OpenFavor();
            SetFavor(pub);
            await Submit(pub,"加入草稿");
            Check(pub.Staged && Equals(window.DraftReview.Content,"草稿總表（2）"),"兩項未併入同槽草稿");
            await ShowPerson();
            Expect("已存 200","草稿 650","1478 年 10 月 20 日");
            Group("變數與條件");
            Named<TextBox>("搜尋世界狀態").Text="#303";
            var catalogList=Named<ComboBox>("世界狀態對象");
            catalogList.SelectedItem=catalogList.Items.Cast<object>().Single(v=>v.ToString()!.Contains("V01"));
            Expect("原值　650","草稿 · 尚未寫回");
            if (Game.Build()==Game.Supported)
            {
                Click("遊戲當局");
                Click("返回草稿進度");
                Expect("原值　650","草稿 · 尚未寫回");
                Console.WriteLine("UG01 從草稿開唯讀攻略再返回，來源與好感 650 一致。");
            }
            Click("查看已存進度");
            Expect("原值　200","已存進度");
            Click("返回草稿");
            Expect("原值　650","草稿 · 尚未寫回");
            Group("人物與地點");
            Expect("已存 200","草稿 650");
            Click("核對草稿差異");
            Expect("已辨識差異 3 項","日期 1478 年 10 月 19 日 → 1478 年 10 月 20 日","累計日 ",
                "#303 好感度 200 → 650","任務階段 1 不變");
            window.DraftUndo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            Group("人物與地點");
            Named<TextBox>("搜尋世界狀態").Text="#303";
            Click("核對草稿差異");
            Expect("已存 200","草稿 200","已辨識差異 2 項","1478 年 10 月 20 日");
            Check(!Text().Contains("200 → 650"),"撤回後仍有舊差異");
            window.DraftRedo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            Group("人物與地點");
            Named<TextBox>("搜尋世界狀態").Text="#303";
            Click("核對草稿差異");
            Expect("草稿 650","已辨識差異 3 項","#303 好感度 200 → 650","1478 年 10 月 20 日");
            File.AppendAllText(history,"!");
            Click("核對草稿差異");
            Expect("來源已變動");
            Check(!Text().Contains("200 → 650"),"失效時仍顯示草稿差異");
            File.WriteAllBytes(history,original);
            // 在比較途中變更索引舊檔，排除只於按下按鈕時核對的情形。
            bool updated=false, rejected=false;
            string DuringComparison(int id)
            {
                if (!updated) File.AppendAllText(history,"!");
                updated=true;
                return $"人物 #{id}";
            }
            try
            {
                BridgeWindow.WorldDraftChanges(new SlotRow(disk),new SaveFile(Packed.Deflate(changed),7),DuringComparison);
            }
            catch (InvalidDataException ex) when (ex.Message.Contains("來源已變動")) { rejected=true; }
            finally { File.WriteAllBytes(history,original); }
            Check(updated && rejected,"草稿差異計算途中索引變更，卻仍回傳舊合計");
            Check(SlotSnapshot.Open(root,7).Fingerprint==disk.Fingerprint && !Directory.Exists(disk.BackupRoot),
                "草稿、撤回或重做提前寫入");
            Console.WriteLine("R02.b 通過同槽日期與好感草稿、撤回、重做及來源失效。");
            window.DraftUndo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await ShowPerson();
            value=Named<TextBox>("試算好感度");
            Preview("650");
            Expect("草稿與試算合計","已辨識差異 3 項","日期 1478 年 10 月 19 日 → 1478 年 10 月 20 日",
                "累計日 ","#303 好感度 200 → 650","任務階段 1 不變");
            Click("取消預覽");
            Check(!Text().Contains("草稿與試算合計"),"取消後仍顯示合計");
            async Task<BridgeWindow.SaveEditor> InspectFavor(bool staged)
            {
                var editor=await OpenFavor();
                SetFavor(editor);
                await Submit(editor,"核對明細");
                var summary=Find<TextBlock>(editor).Single(t=>AutomationProperties.GetName(t)=="變更明細").Text;
                Check(summary.Contains("好感度　200 → 650") && summary.Contains("階段一任務（保留）") &&
                    summary.Contains("1478-10-19 → 1478-10-20")==staged &&
                    summary.Contains("第 1 項")==staged && summary.Contains("第 2 項")==staged,
                    "編輯器未列出應有的變更明細。"+summary);
                return editor;
            }
            var canceled=await InspectFavor(true);
            await Submit(canceled,"返回編輯");
            await Submit(canceled,"取消");
            Check(Equals(window.DraftReview.Content,"草稿總表（1）") &&
                SlotSnapshot.Open(root,7).Fingerprint==disk.Fingerprint && !Directory.Exists(disk.BackupRoot),
                "取消後未保留原日期草稿或已寫入");
            var conflict=await InspectFavor(true);
            File.AppendAllText(history,"!");
            try
            {
                await Submit(conflict,"修改並寫回草稿");
                Check(conflict.Result==null && Find<TextBlock>(conflict).Any(t=>t.Text.Contains("草稿已保留")) &&
                    File.ReadAllBytes(path).SequenceEqual(disk.Data) && File.ReadAllBytes(history).Length==original.Length+1 &&
                    !Directory.Exists(disk.BackupRoot),"核對後共用索引舊檔變動，未拒絕寫入");
            }
            finally { File.WriteAllBytes(history,original); }
            await Submit(conflict,"返回編輯");
            await Submit(conflict,"取消");
            await ShowPerson();
            Expect("草稿 200","1478 年 10 月 20 日");
            window.ClearDraft();
            await window.ScanAsync(root,7);
            var neighbor=SlotSnapshot.Open(root,5);
            var single=await InspectFavor(false);
            await Submit(single,"修改");
            string backup=single.Result?.BackupPath ?? throw new IOException("未建立 V01 寫回前備份。");
            var written=SlotSnapshot.Open(root,7);
            Check(SlotSnapshot.ReadBackup(backup).Fingerprint==disk.Fingerprint &&
                written.Fingerprint==single.Result.Fingerprint && Packed.Inflate(written.Data,32<<20).SequenceEqual(changed) &&
                !File.Exists(path+".old") && SlotSnapshot.Open(root,5).Fingerprint==neighbor.Fingerprint &&
                Directory.GetDirectories(disk.BackupRoot).Length==1,"寫回未限於 #303 好感、備份或鄰槽不符");
            await ShowPerson();
            Expect("650 / 650","已存 650","草稿 無","1478 年 10 月 19 日");
            Console.WriteLine("R02.c 通過合計、取消、外部異動停寫、隔離單欄寫回與整份原始資料對照。");
            Group("攻略與查證");
            Click("存檔差異比較");
            right=Named<TextBox>("對照檔路徑");
            string savedPath=Path.Combine(backup,"PlayerData","7");
            Compare(savedPath);
            Expect("備份內容已核對","不代表可還原到本槽","#303 好感度 650 → 200","任務階段 1 不變");
            string copy=Path.Combine(work,"WorldBackupCopy");
            foreach (string file in Directory.EnumerateFiles(backup,"*",SearchOption.AllDirectories))
            {
                string target=Path.Combine(copy,Path.GetRelativePath(backup,file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file,target);
            }
            var copied=Path.Combine(copy,"PlayerData","7");
            Compare(copied);
            Expect("備份內容已核對");
            File.AppendAllText(Path.Combine(copy,"PlayerDataHistory","0.old"),"!");
            Compare(copied);
            Expect("上次結果已過期","備份內容已變動");
            right.Clear();
            Compare(copied);
            Expect("無法比較","備份內容已變動");
            Check(!Text().Contains("650 → 200"),"損壞備份沿用前次差異");
            try
            {
                SlotSnapshot.Open(Path.GetDirectoryName(otherDir)!,7).PreviewRestore(backup);
                Check(false,"同槽不同路徑允許還原");
            }
            catch (IOException ex) when (ex.Message.Contains("目標路徑或槽位")) { }
            var restore=await OpenFavor();
            await restore.PreviewAsync(backup);
            await Submit(restore,"確認還原整槽");
            string prior=restore.Result?.BackupPath ?? throw new IOException("復原前未備份。");
            await Submit(restore,"完成");
            void CheckRestored()
            {
                Check(window.SelectedSlot==7 && SlotSnapshot.Open(root,7).Fingerprint==disk.Fingerprint &&
                    File.ReadAllBytes(path).SequenceEqual(disk.Data) && !File.Exists(path+".old") &&
                    SlotSnapshot.Open(root,5).Fingerprint==neighbor.Fingerprint,"原槽或鄰槽未正確復原");
            }
            Check(SlotSnapshot.ReadBackup(prior).Fingerprint==written.Fingerprint,"復原前備份不符");
            CheckRestored();
            await ShowPerson();
            Expect("200 / 650","已存 200","草稿 無");
            // 模擬替換後失去回覆。先查磁碟和交易備份，不再按一次修改。
            var interrupted=await InspectFavor(false);
            int replacements=0;
            void InterruptAfterReplace(string step)
            {
                if (step!="AfterReplace") return;
                replacements++;
                throw new IOException("測試替換後中斷");
            }
            SlotSnapshot.TestHook=InterruptAfterReplace;
            try { await Submit(interrupted,"修改"); }
            finally { SlotSnapshot.TestHook=null; }
            Check(interrupted.Result==null && replacements==1 &&
                Find<TextBlock>(interrupted).Any(t=>t.Text.Contains("無法確認替換結果")),"中斷後宣告成功或重送");
            var actual=SlotSnapshot.Open(root,7);
            var record=actual.BackupRecords().Single(r=>r.Path!=backup && r.Path!=prior);
            Check(actual.Fingerprint==written.Fingerprint && record.Before==disk.Fingerprint &&
                record.After==actual.Fingerprint && actual.PreviewRestore(record.Path).Fingerprint==disk.Fingerprint,
                "無法由主檔、索引和交易紀錄確認結果");
            await Submit(interrupted,"返回編輯");
            await Submit(interrupted,"取消");
            await ShowPerson();
            Expect("已存 650");
            var recovery=await OpenFavor();
            await recovery.PreviewAsync(record.Path);
            await Submit(recovery,"確認還原整槽");
            await Submit(recovery,"完成");
            CheckRestored();
            await ShowPerson();
            Expect("已存 200");
            // 另以正常寫回的副本在還原替換之後中斷，核對回讀與反向備份，不重送還原。
            var again=await InspectFavor(false);
            await Submit(again,"修改");
            string beforeRestore=again.Result?.BackupPath ?? throw new IOException("缺還原中斷案例備份。");
            var savedRecords=SlotSnapshot.Open(root,7).BackupRecords().Select(r=>r.Path).ToHashSet();
            var interruptedRestore=await OpenFavor();
            await interruptedRestore.PreviewAsync(beforeRestore);
            replacements=0;
            SlotSnapshot.TestHook=InterruptAfterReplace;
            try { await Submit(interruptedRestore,"確認還原整槽"); }
            finally { SlotSnapshot.TestHook=null; }
            Check(interruptedRestore.Result==null && replacements==1 &&
                Find<TextBlock>(interruptedRestore).Any(t=>t.Text.Contains("無法確認替換結果")),
                "還原中斷後宣告成功或重送");
            CheckRestored();
            var receipt=SlotSnapshot.Open(root,7).BackupRecords().Single(r=>!savedRecords.Contains(r.Path));
            Check(receipt.Before==written.Fingerprint && receipt.After==disk.Fingerprint &&
                SlotSnapshot.ReadBackup(receipt.Path).Fingerprint==written.Fingerprint,"還原中斷的備份或交易紀錄不符");
            await Submit(interruptedRestore,"返回編輯");
            await Submit(interruptedRestore,"取消");
            await ShowPerson();
            Expect("已存 200");
            Console.WriteLine("R02.d 通過備份反向對照、異路徑拒絕、完整還原、替換後中斷查證與復原。");
            int backups=Directory.GetDirectories(disk.BackupRoot).Length;
            value=Named<TextBox>("試算好感度");
            Preview("650");
            Expect("此頁僅供試算","不會加入草稿或寫回","遊戲內效果尚未驗證");
            Check(!Find<Button>(window.PageBody).Any(b=>b.Content is string caption &&
                    new[] { "寫回","套用","加入草稿","編輯好感度","確認修改" }.Any(caption.Contains)) &&
                !window.DraftBar.IsVisible && !window.OwnedWindows.Cast<Window>().Any() &&
                backups==Directory.GetDirectories(disk.BackupRoot).Length,"世界頁未通過實機驗收即提供寫回");
            CheckRestored();
            Console.WriteLine("R02.e 已確認世界頁未開放套用。隔離遊戲觸發與另存重讀未執行。");
        }
        finally
        {
            window.ClearDraft();
            window.Close();
        }
        Console.WriteLine("R08.live 開始管道與時序檢查。");
        await Task.Run(StoryFeedChecks.Run).WaitAsync(TimeSpan.FromSeconds(30));
        Console.WriteLine("R08.live.a–b 通過模擬當局、管道、取消及同槽重讀。未連接實機。");
    }
}
