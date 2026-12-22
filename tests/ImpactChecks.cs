using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SailingEra;

internal static class ImpactChecks
{
    private static void Check(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException("連動試算驗收失敗，"+message);
    }

    internal static void Preview(string root)
    {
        var file=new WorldVariableChecks.Sample(root,0).FileCopy();
        var slot=SlotSnapshot.Open(root,0);
        StoryNode latin=new("語言",11),geo=new("技能",116);
        BridgeWindow.SavePlan Trial(params StoryNode[] changes)=>BridgeWindow.PrepareReadingTrial(file,70001,131,changes);
        var one=Trial(geo);
        var copy=new SaveFile(one.Build(),0);
        Check(one.Summary.Contains("仍缺") && one.Summary.Contains("拉丁語") &&
            copy.ReadRoles().Single(r=>r.Id==131).Skills.Single(s=>s.Id==116).Value==2 &&
            copy.ReadRoleLanguages().Single(r=>r.RoleId==131).Known.SequenceEqual([15]),"R10.b 單選地理應仍缺拉丁語");
        var speech=Trial(latin);
        Check(speech.Summary.Contains("地理 1/2") && speech.Summary.Contains("仍缺"),"R10.b 單選語言卻拼入另一個人的地理");
        var both=Trial(geo,latin);
        var bytes=both.Build();
        both.Verify(bytes);
        var after=new SaveFile(bytes,0);
        var other=after.ReadRoles().Single(r=>r.Id==153);
        Check(both.Summary.Contains("試算後　個人已知門檻符合") && both.Summary.Contains("共用門檻") &&
            both.Summary.Contains("#61002") && after.ReadDiscoveryJournal().SequenceEqual(file.ReadDiscoveryJournal()) &&
            after.ReadGrowth(131)==file.ReadGrowth(131) && after.ReadRoles().Single(r=>r.Id==131).Skills.Single(s=>s.Id==113).Value==99 &&
            other.Skills.SequenceEqual(file.ReadRoles().Single(r=>r.Id==153).Skills) &&
            after.ReadBookEntries().Single(b=>b.Id==70001).State=="未讀 · 缺少線索" &&
            SlotSnapshot.Open(root,0).Fingerprint==slot.Fingerprint,"R10.b 兩項門檻或技能點、他人、閱讀與磁碟改變");
        void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("R10.b 接受重複、錯欄、空選、已達門檻或不同隊員");
        }
        Reject(()=>Trial());
        Reject(()=>Trial(geo,geo));
        Reject(()=>Trial(new StoryNode("屬性",116)));
        Reject(()=>Trial(new StoryNode("技能",113)));
        Reject(()=>BridgeWindow.PrepareReadingTrial(file,70001,999999,[latin]));
        Reject(()=>BridgeWindow.PrepareReadingTrial(new WorldVariableChecks.Sample(root,4).FileCopy(),70002,153,[latin]));
        Check(after.ReadRoleLanguages().Single(r=>r.RoleId==131).Known.SequenceEqual([15,11]),"R10.b 丟失原語言");
        Console.WriteLine("R10.b 通過納賽爾語言、地理、合併缺口、異常輸入與其他隊員對照。");
    }

    internal static async Task Submit(BridgeWindow.SaveEditor editor,string caption)
    {
        editor.UpdateLayout();
        var button=WorldChecks.Find<Button>(editor).Single(b=>Equals(b.Content,caption));
        Check(button.IsEnabled,caption+" 已停用");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(15,timeout.Token);
        await editor.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
    }

    internal static async Task StageDate(BridgeWindow window,string root)
    {
        var row=new SlotRow(SlotSnapshot.Open(root,0));
        var current=row.File!.ReadCalendar();
        var editor=window.CalendarEditor(row,current);
        editor.Show();
        editor.UpdateLayout();
        var day=current.Day.AddDays(1);
        foreach (var (name,value) in new[]{("年",day.Year),("月",day.Month),("日",day.Day)})
            WorldChecks.Find<TextBox>(editor).Single(t=>AutomationProperties.GetName(t)==name).Text=value.ToString();
        WorldChecks.Find<CheckBox>(editor).Single().IsChecked=true;
        await Submit(editor,"加入草稿");
        Check(editor.Staged,"日期草稿前置");
        await window.ScanAsync(root,0);
        await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
    }

    internal static async Task Screen(string root,string work)
    {
        var window=new BridgeWindow(false,root) {ShowInTaskbar=false,ShowActivated=false,Width=960,Height=620,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000};
        void Click(string name)
        {
            window.UpdateLayout();
            if (WorldGuideChecks.SelectNavigation(window,name)) return;
            var button=WorldChecks.Find<Button>(window).SingleOrDefault(b=>AutomationProperties.GetName(b)==name || Equals(b.Content,name));
            Check(button?.IsEnabled==true,"R10.c 缺可用入口 "+name);
            button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        T Field<T>(string name) where T:FrameworkElement
        {
            window.UpdateLayout();
            return WorldChecks.Find<T>(window.PageBody).Single(c=>AutomationProperties.GetName(c)==name);
        }
        string Text()
        {
            window.UpdateLayout();
            return string.Join("\n",WorldChecks.Find<TextBlock>(window.PageBody).Select(t=>t.Text));
        }
        var baseline=SlotSnapshot.Open(root,0);
        window.Show();
        try
        {
            await window.ScanAsync(root,0);
            await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Click("世界狀態與攻略");
            Click("變數與條件");
            Click("修改與影響試算");
            Check(!Text().Contains("新理論") && Text().Contains("完整流程"),"R10.c 提示層洩漏");
            var mode=Field<ComboBox>("劇透層級");
            mode.SelectedIndex=2;
            var input=Field<TextBox>("搜尋世界狀態");
            input.Text="#70001";
            Check(Text().Contains("自然準備") && Text().Contains("里斯本"),"R10.c 未先提供自然行動");
            var member=Field<ComboBox>("試算隊員");
            Check(member.SelectedIndex==-1 && member.Items.Count==2,"R10.c 自動選錯隊員");
            member.SelectedIndex=1;
            Field<CheckBox>("試算技能 116").IsChecked=true;
            Click("查看準備差異");
            Check(Text().Contains("仍缺") && Text().Contains("納賽爾") && Text().Contains("拉丁語"),"R10.c 單欄缺口");
            Check(Text().Contains("尚未開放直接套用") && Text().Contains("另存重讀") &&
                Text().Contains("準備閱讀") && !WorldChecks.Find<Button>(window.PageBody).Any(b=>b.Content is string label &&
                new[]{"確認修改","套用","寫回","加入草稿","準備閱讀"}.Any(label.Contains)) &&
                !window.OwnedWindows.Cast<Window>().Any() && !window.DraftBar.IsVisible && !Directory.Exists(baseline.BackupRoot),
                "R11.c 世界頁未說明實機缺口或提前提供套用");
            Console.WriteLine("R11.c 通過世界頁維持查詢試算、無寫回入口。隔離遊戲閱讀及另存重讀未執行。");
            Field<CheckBox>("試算新增語言 11").IsChecked=true;
            Check(!Text().Contains("試算後　"),"勾選後沿用舊預覽");
            Click("查看準備差異");
            Check(Text().Contains("試算後　個人已知門檻符合") && Text().Contains("未讀") && Text().Contains("技能點"),
                "R10.c 沒有連動明細或不變項");
            window.Viewport.ScrollToVerticalOffset(340);
            await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Program.Capture(window,Path.Combine(work,"world-impact.png"));
            Click("取消試算");
            Check(!Text().Contains("試算後　") && !window.DraftBar.IsVisible && !Directory.Exists(baseline.BackupRoot) &&
                SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint,"取消更動磁碟、草稿或備份");
            Click("大地圖與尋寶");
            Click("探索發現");
            input.Text="#61002";
            Click("試算閱讀門檻 #70001");
            Check(input.Text=="#70001" && Text().Contains("新理論"),"R10.c 發現物反查錯書");
            Click("返回原查詢");
            Check(input.Text=="#61002","R10.c 遺失來源");
            input.Text="#62003";
            foreach (int book in new[]{70023,70024})
            {
                Click($"試算閱讀門檻 #{book}");
                Check(input.Text=="#"+book && Field<ComboBox>("試算隊員").SelectedIndex==-1,"R10.c 同線索兩書共用了選取");
                Click("返回原查詢");
                Check(input.Text=="#62003","R10.c 兩書返回遺失來源");
            }
            input.Text="#61002";
            Click("試算閱讀門檻 #70001");
            mode.SelectedIndex=0;
            Check(input.Text=="" && !Text().Contains("新理論") && Field<ComboBox>("世界狀態對象").Items.Count==0,
                "R10.c 降劇透仍留有預覽標題或書號");
            mode.SelectedIndex=2;
            Click("任務進度");
            Click("任務與分支");
            input.Text="#30901";
            Click("查看進度與流程");
            var branch=Field<ComboBox>("分支與步驟");
            branch.SelectedItem=branch.Items.Cast<object>().First(o=>o.ToString()!.Contains("#3090101"));
            Check(WorldChecks.Find<TextBox>(window.PageBody).Any(b=>AutomationProperties.GetName(b)=="試算物品 23301"),
                "R10.d 任務目標缺少物品試算");
            var amount=Field<TextBox>("試算物品 23301");
            amount.Text="2";
            Click("試算持有量 #23301");
            Check(Text().Contains("已備齊") && Text().Contains("取得紀錄不變"),"R10.d 顯示錯誤");
            amount.Text="-1";
            Click("試算持有量 #23301");
            Check(Text().Contains("請輸入") && !Text().Contains("取得紀錄不變"),"R10.d 無效輸入沿用結果");
            Click("大地圖與尋寶");
            Click("物品來源");
            input.Text="#10172";
            Field<TextBox>("試算物品 10172").Text="5";
            Click("試算持有量 #10172");
            Check(Text().Contains("取得紀錄不變"),"R10.d 物品頁");
            await StageDate(window,root);
            Click("變數與條件");
            Click("修改與影響試算");
            Field<ComboBox>("劇透層級").SelectedIndex=2;
            Field<TextBox>("搜尋世界狀態").Text="#70001";
            Field<ComboBox>("試算隊員").SelectedIndex=1;
            Field<CheckBox>("試算技能 116").IsChecked=true;
            Click("查看準備差異");
            Check(Text().Contains("草稿與試算合計") && Text().Contains("遊戲日期") && Text().Contains("試算後　"),"R10.c 草稿合計缺漏");
            string history=Path.Combine(root,"PlayerDataHistory","0.old");
            byte[] original=File.ReadAllBytes(history);
            try
            {
                File.AppendAllText(history,"!");
                Click("查看準備差異");
                Check(Text().Contains("已變動") && !Text().Contains("試算後　"),"R10.c 索引變動沿用預覽");
            }
            finally {File.WriteAllBytes(history,original);}
            Click("取消試算");
            Check(Equals(window.DraftReview.Content,"草稿總表（1）") && !Directory.Exists(baseline.BackupRoot) &&
                SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint,"R10.c 取消後日期草稿或磁碟已改動");
            Console.WriteLine("R10.c 通過同線索兩書、同槽日期草稿及外部變更。");
            await window.ScanAsync(root,7);
            Click("人物與地點");
            Field<TextBox>("搜尋世界狀態").Text="#303";
            Field<ComboBox>("劇透層級").SelectedIndex=2;
            Field<TextBox>("試算好感度").Text="650";
            Click("預覽修改");
            Check(Text().Contains("跨過好感門檻") && Text().Contains("階段一任務（不變）"),"R10.d 門檻未分列");
            Console.WriteLine("R10.d 通過任務分支及物品頁輸入、錯值清除與好感門檻。");
            Console.WriteLine("R10.c 通過窄版選人、自然步驟、單項及合併預覽、取消、反查、降劇透與磁碟不變。");
        }
        finally {window.ClearDraft();window.Close();}
    }

    internal static void Stock(string root)
    {
        var sample=WorldGuideChecks.Slot(root,4);
        string Project(int item,int count)=>sample.StockImpact(item,count);
        StoryNode goal=new("目標",3090101);
        sample.Proofs[goal]=new(Initial:true);
        sample.Progress.Stock[23301]=new(99,1,true);
        var original=sample.Status(goal);
        string impact=Project(23301,2);
        Check(impact.Contains("任務 #30901") && impact.Contains("目標 #3090101") && impact.Contains("船艙 1 → 2") &&
            impact.Contains("前置 尚缺 → 未核對") && impact.Contains("未觸發") &&
            impact.Contains("已備齊") && sample.Status(goal)==original && sample.Progress.Stock[23301].Cargo==1,
            "R10.d 預計量未重算或當成已觸發");
        Check(!Project(10172,2).Contains("目標 #99820103") && Project(10172,2).Contains("取得紀錄不變"),
            "R10.d 把取得事件當成持有");
        Console.WriteLine("R10.d 通過 #3090101 船艙重算、未觸發與歷史取得分離。");
    }

    internal static void Shared(string root)
    {
        var sample=WorldGuideChecks.Slot(root,4);
        var graph=sample.Graph;
        var rules=sample.Local!.Conditions;
        sample.Progress.Stock[23301]=new(99,1,true);
        StoryNode talk=new("對話段",990123);
        foreach (int task in new[]{990301,990302}) graph.Link(new("委託",task),talk,"對話");
        foreach (int i in new[]{1,2})
        {
            var key="test128_"+i;
            rules.Add(key,new(key,[128],[23301],[i+2],[0],null));
            StoryNode choice=new("選項",990210+i);
            graph.Link(talk,choice,"選項",i);
            graph.Groups(choice,[key],rules,true,i==1?"需要":"排除");
        }
        var summary=sample.StockImpact(23301,2);
        Check(summary.Contains("委託 #990301") && summary.Contains("委託 #990302") &&
            summary.Contains("選項 #990211") && summary.Contains("選項 #990212") &&
            summary.Contains("需要") && summary.Contains("排除") &&
            summary.Contains("test128_1 · 項 1") && summary.Contains("test128_2 · 項 1") &&
            summary.Contains("現值 1") && summary.Contains("現值 2") &&
            summary.Contains("差額 3") && summary.Contains("差額 1") && summary.Contains("比較方式未核對"),
            "R10.d 同物品共用條件被合併或缺少前後數值欄差額");
        Console.WriteLine("R10.d 通過兩委託共用正反選項及條件 128 數值欄差額。");
    }

    internal static void LocalBranch(string root)
    {
        var file=new WorldVariableChecks.Sample(root,0).FileCopy();
        var sample=new WorldCatalog(file,RoleNames.Hero);
        sample.Graph.Link(new("委託",990304),new("委託條件",0,"test34"),"正向引用",1);
        sample.Graph.Link(new("委託",990304),new("委託條件",0,"test34"),"反向引用",2);
        sample.Graph.Link(new("委託條件",0,"test34"),new("發現物",61002),"登錄");
        var plan=BridgeWindow.PrepareReadingTrial(file,70001,131,[new("技能",116)],sample);
        Check(plan.Summary.Contains("委託 #990304") && plan.Summary.Contains("test34") &&
            plan.Summary.Contains("正向引用 1") && plan.Summary.Contains("反向引用 2") &&
            !DiscoveryCatalog.Current.Stories.Links.In(new("發現物",61002)).Any(e=>e.From.Token=="test34"),
            "R10.b 本槽委託條件未列入試算或汙染其他槽");
        Console.WriteLine("R10.b 通過本槽委託與全域分離。");
    }

    internal static void Links(string root)
    {
        var graph=WorldGuideChecks.Slot(root,0).Graph;
        StoryNode book=new("書籍",70001),geo=new("技能",116);
        var terms=graph.Out(book).Where(e=>e.To==geo).ToArray();
        Check(terms.Length==2 && terms.Select(e=>e.Ordinal).SequenceEqual([1,2]) &&
            terms.All(e=>e.Evidence.Contains("需求 2")) && terms[0].Evidence.Contains("北非偉大巨岩") &&
            terms[1].Evidence.Contains("駐足西望"),"R10.a 地理兩個詞條缺引用或門檻錯誤");
        Check(graph.In(new("語言",11)).Any(e=>e.From==book) && !graph.In(new("屬性",11)).Any(e=>e.From==book)
            && graph.In(geo).Select(e=>e.From).Distinct().Count()>1,"R10.a 共用地理、語言與同號屬性");
        Console.WriteLine("R10.a 通過兩個關鍵詞、共用技能與同號識別。");
    }
}
