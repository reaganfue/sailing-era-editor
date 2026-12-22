using System;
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
using System.Windows.Threading;

namespace SailingEra;

internal static partial class ResearchChecks
{
    internal static async Task GuideVersion(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        foreach (string? build in new[]{"12609441",null})
        {
            var toggle=w.Window.VersionGuideButton(()=>build);
            w.Window.PageBody.Children.Add(toggle);
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var menu=w.Field<ComboBox>("功能驗證範圍");
            for (int page=0;page<=6;page++)
            {
                menu.SelectedIndex=page;
                w.Window.UpdateLayout();
                var open=WorldChecks.Find<Button>(w.Window.PageBody).Single(b=>Equals(b.Content,"前往此頁"));
                Expect(!w.Text().Contains("需要可讀存檔"),"有槽時誤報缺存檔");
                Expect(open.IsEnabled==(page==5) && w.Text().Contains("遊戲版本未核對"),"錯版或未知版入口錯誤 "+page);
            }
            toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            w.Window.PageBody.Children.Remove(toggle);
        }
        Console.WriteLine("R20.a 有槽錯版及缺版本，五頁與當局暫停，日期頁仍可查閱。");
    }

    internal static async Task GuideDelivery(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        w.Window.Navigate(4);
        w.Click("版本與導覽");
        var menu=w.Field<ComboBox>("功能驗證範圍");
        Expect(menu.Items.Cast<string>().Contains("版本與回退"),"缺少發行與回退說明");
        menu.SelectedItem="版本與回退";
        Expect(w.Text().Contains("0.2.0 壓縮包") && w.Text().Contains("離線金幣") &&
            w.Text().Contains("保留備份") && w.Text().Contains("開發版") && !w.Text().Contains("1.0 已發行") &&
            !WorldChecks.Find<Button>(w.Window.PageBody).Any(b=>Equals(b.Content,"前往此頁")),"錯認交付版本或回退缺說明");
        menu.SelectedIndex=6;
        w.Click("前往此頁");
        Expect(w.Text().Contains("遊戲當局") && !w.Text().Contains("開發進度") &&
            w.Text().Contains("尚未啟用"),"當局頁仍誤標開發進度或自動連線");
        w.Click("返回已存進度");
        Expect(w.Window.ActiveTab==11 && w.Mode.IsVisible,"未回到世界狀態頁");
        Console.WriteLine("R20.b 原始碼版本、回退說明與當局入口通過，未建置發行包。");
    }

    internal static async Task GuidePaths(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        string[] pages={"任務攻略","人物與夥伴","大地圖與尋寶","行程與期限","變數與查證"};
        string[] names={"任務與分支","主角與夥伴","藏寶線索","日期與期限","中文變數目錄"};
        foreach (var i in Enumerable.Range(0,pages.Length))
        {
            w.Click("版本與導覽");
            var menu=w.Field<ComboBox>("功能驗證範圍");
            menu.SelectedIndex=i;
            Expect(menu.SelectedItem?.ToString()==pages[i] && w.Text().Contains("來源") &&
                w.Text().Contains("限制") && w.Text().Contains("副本"),"導覽缺來源、限制或驗收方式 "+pages[i]);
            w.Click("前往此頁");
            await w.Idle();
            string selector=i==2?"尋寶類別":"查詢範圍";
            Expect(w.Window.ActiveTab==11 && Equals(w.Field<ComboBox>(selector).SelectedItem,names[i]),
                "導覽未到達 "+pages[i]);
            if (i==0) Expect(w.Field<ComboBox>("任務類別").IsVisible,"任務查詢");
            if (i==4)
            {
                w.Search.Text="#303";
                Expect(w.List.Items.Count>0,"從導覽回查人物變數");
            }
            if (i==0)
            {
                w.Click("個人化攻略");
                Expect(w.Field<ComboBox>("攻略問題").Items.Count==9,"攻略九問");
            }
        }
        w.Click("版本與導覽");
        var guide=w.Field<ComboBox>("功能驗證範圍");
        guide.SelectedIndex=5;
        Expect(w.Text().Contains("重送") && w.Text().Contains("還原整槽"),"離線交易說明缺恢復入口");
        guide.SelectedIndex=6;
        Expect(w.Text().Contains("SailingEra.Story/2") && w.Text().Contains("未完成遊戲內驗證"),"當局模擬誤稱實測");
        await w.Idle();
        Program.Capture(w.Window,Path.Combine(work,"guide-slot.png"));
        await w.Window.ScanAsync(source,7);
        await w.Idle();
        Expect(!w.Text().Contains("SailingEra.Story/2") && w.Window.SelectedSlot==7 && w.Search.Text=="",
            "換槽留舊導覽或搜尋");
        Console.WriteLine("R20.a 五頁導覽、任務、中文變數、攻略、離線復原、當局限制與換槽通過。");
    }

    internal static async Task GuideEmpty(string source,string work)
    {
        string empty=Directory.CreateDirectory(Path.Combine(work,"Fresh","GameData")).FullName;
        var window=new BridgeWindow(false,empty) { ShowInTaskbar=false,ShowActivated=false,Width=960,Height=620,
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000 };
        try
        {
            window.Show();
            await window.ScanAsync(empty);
            window.Navigate(4);
            Press(window,"版本與導覽");
            var menu=Named<ComboBox>(window,"功能驗證範圍");
            var version=typeof(BridgeWindow).Assembly.GetName().Version!.ToString(3);
            Expect(Content(window).Contains(version) && Content(window).Contains("12609440") &&
                Content(window).Contains("來源") && Content(window).Contains("需要可讀存檔") &&
                !WorldChecks.Find<Button>(window).Any(b=>Equals(b.Content,"前往此頁") && b.IsEnabled),
                "無檔案時的版本、來源或導覽誤報");
            Expect(menu.Focusable && menu.IsTabStop && menu.SelectedIndex==0,"導覽焦點");
            menu.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(menu),
                Environment.TickCount,Key.Down){RoutedEvent=Keyboard.KeyDownEvent});
            Expect(menu.SelectedIndex==1 && Content(window).Contains("無法保證正在場或可招募"),"方向鍵未切換至人物頁限制");
            await window.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Program.Capture(window,Path.Combine(work,"guide-empty.png"));
            Press(window,"收起導覽");
            window.Navigate(11);
            Press(window,"版本與導覽");
            var toggle=WorldChecks.Find<Button>(window.PageBody).Single(b=>Equals(b.Content,"收起導覽"));
            var chooser=Named<ComboBox>(window,"功能驗證範圍");
            FocusManager.SetFocusedElement(window,toggle);
            toggle.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));
            Expect(FocusManager.GetFocusedElement(window)==chooser,"空目錄世界頁 Tab 跳過導覽選單");
            Expect(Content(window).Contains("需要可讀存檔") && window.Category!.Items.Count==7,"無槽時世界入口或分類變動");
        }
        finally { window.Close(); }
        Expect(!Directory.EnumerateFileSystemEntries(empty).Any(),"空目錄導覽建立資料");
        Console.WriteLine("R20.a 空目錄、版本來源、窄窗與導覽方向鍵通過。");
    }

    internal static async Task VoyageIsolation(string source,string work)
    {
        var actual=VoyageTarget.Choices(WorldGuideChecks.Slot(source,4)).Where(t=>t.Task.Id==45301).ToArray();
        Expect(actual.Single(t=>t.Goal.Id==4530105).Months is [{First:2}] &&
            actual.Single(t=>t.Goal.Id==4530101).Months.Length==0,"第 4 槽二月錯接");
        var stories=DiscoveryCatalog.Current.Stories;
        const System.Reflection.BindingFlags flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        var error=typeof(WorldStories).GetProperty("TaskError",flags)!;
        string? before=stories.TaskError;
        try
        {
            error.SetValue(stories,"同版任務未核對");
            var c=WorldGuideChecks.Slot(source,7);
            typeof(WorldCatalog).GetProperty("Deadlines",flags)!.SetValue(c,
                new CalendarActivity[]{new(51302,true,"對照",7,30)});
            var blocked=VoyageTarget.Choices(c).Single(t=>t.Goal.Id==513021);
            Expect(blocked.Remaining==null && blocked.Block.Contains("來源未核對"),"來源不明仍以裸編號借倒數");
            using var w=new Screen(source);
            await w.Start();
            w.Mode.SelectedIndex=2;
            w.Click("攻略與查證");
            w.Click("下一站與航程");
            Expect(w.Text().Contains("任務設定未核對"),"來源拒讀視為空集合");
        }
        finally { error.SetValue(stories,before); }
        Console.WriteLine("R19.a 目標月份、拒讀與同號倒數隔離通過。");
    }

    internal static void VoyageWindows(string source,string work)
    {
        var c=WorldGuideChecks.Slot(source,0);
        c.Journal[0]=new DiscoveryEntry("進行中任務",45201,"月份對照","","")
        {
            TaskData=new(null,1,null,true,"",[]),MonthSource="等待【二月份】鬱金香花期"
        };
        var targets=VoyageTarget.Choices(c).Where(t=>t.Task.Id==45201).ToArray();
        Expect(targets.Single(t=>t.Goal.Id==4520105).Months is [{First:2,Last:2}] &&
            targets.Single(t=>t.Goal.Id==4520101).Months.Length==0,"同一任務的月份提示套到其他目標");
        Console.WriteLine("R19.b 任務 #45201 各目標月份來源隔離通過。");
    }

    internal static async Task VoyageStops(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        w.Mode.SelectedIndex=2;
        w.Click("攻略與查證");
        w.Click("下一站與航程");
        var june=new CalendarSeason(1,"六月","進行中任務",6,6);
        var april=june with { Id=2,First=4,Last=4 };
        Expect(VoyagePlan.Window([[june],[april]],new(1453,3,23),null).Contains("沒有共同月份") &&
            VoyagePlan.Window([[june,april],[april]],new(1453,3,23),7).Contains("超過期限") &&
            VoyagePlan.Window([[april]],new(1453,12,31),null).Contains("1454-04-01"),"月份聯集、交集、期限或跨年推算");
        var item=new StorySupply(22323,21,20,"船艙","對話消耗",false);
        Expect(VoyagePlan.Materials([item,item]).Single().Contains("缺 19 件") &&
            VoyagePlan.Materials([item,item with {Container="背包"}]).Count()==2 &&
            VoyagePlan.Materials([item,item with {Completed=true}]).Single().Contains("已備齊"),"同物交付、已完成或容器混算");
        var filter=w.Field<TextBox>("搜尋航程目標");
        var scope=w.Field<ComboBox>("航程目標範圍");
        Expect(scope.SelectedIndex==0,"航程未預設本槽已啟用目標");
        scope.SelectedIndex=1;
        void Pick(int id)
        {
            filter.Text="#"+id;
            w.Field<CheckBox>("航程目標 #"+id).IsChecked=true;
        }
        Pick(3090101);
        Pick(99820102);
        Pick(3010101);
        Expect(w.Text().Contains("漢堡 #111　·　2 個目標") && w.Text().Contains("里斯本 #129") &&
            w.Text().Contains("龍涎香") && w.Text().Contains("船艙") && w.Text().Contains("啤酒") &&
            w.Text().Contains("依倒數優先") && w.Text().Contains("直線參考"),"多目標分站、合計備料或比較港序缺漏");
        string Distance()=>w.Text().Split('\n').FirstOrDefault(l=>l.Contains("直線合計"))??"";
        string original=Distance();
        var origin=w.Field<ComboBox>("航程起點");
        origin.SelectedIndex=origin.Items.Cast<string>().ToList().FindIndex(s=>s.Contains("#111　") || s.Contains("#111 "));
        Expect(origin.SelectedIndex>0 && original.Length>0 && original!=Distance() &&
            w.Text().Contains("同一出口座標") && w.Text().Split("直線合計").Length==3,"兩種港序未依變更起點重算");
        w.Window.Viewport.ScrollToVerticalOffset(540);
        await w.Idle();
        Program.Capture(w.Window,Path.Combine(work,"stations.png"));
        var prior=Distance();
        Pick(5310101);
        Expect(w.Text().Contains("已完成，僅供回查") && !w.Text().Contains("第 3 站") &&
            prior==Distance() && w.Text().Contains("未排入行程"),"已完成目標污染港序、距離及月份");
        w.Click("移除目標 #5310101");
        w.Click("提前 #129");
        Expect(w.Text().Contains("第 1 站　里斯本 #129"),"更改順序未重算");
        w.Click("定位 #111");
        Expect(w.Text().Contains("漢堡出港點") && WorldChecks.Find<Viewbox>(w.Window.PageBody).Any(),"缺港口地圖");
        w.Click("查看分支 #3090101");
        Expect(w.Text().Contains("淑女面具之一") && w.Text().Contains("返回港序"),"分支回查失敗");
        w.Click("返回港序");
        Pick(5210102);
        Expect(w.Text().Contains("其他主角路線") && w.Text().Contains("未排入行程") &&
            w.Text().Contains("里斯本 #129　·　1 個目標"),"其他主角專屬主線混入航程");
        var person=WorldChecks.Find<Button>(w.Window.PageBody).Single(b=>b.Content?.ToString()?.StartsWith("人物 ")==true);
        Press(w.Window,(string)person.Content);
        Expect(w.Search.Text=="#152","人物查證未按編號定位");
        w.Click("返回原查詢");
        Expect(w.Text().Contains("第 1 站　里斯本 #129"),"返回後選取遺失");
        w.Click("移除目標 #5210102");
        Pick(99820101);
        Expect(w.Text().Contains("目的地未核對") && w.Text().Contains("第 1 站　里斯本 #129"),"缺港誤配或丟失排序");
        filter.Clear();
        await w.Idle();
        Program.Capture(w.Window,Path.Combine(work,"voyage.png"));
        w.Click("取消規劃");
        Expect(!w.Text().Contains("第 1 站") && w.Text().Contains("尚未選取"),"取消後舊結果殘留");
        scope.SelectedIndex=1;
        Pick(3090101);
        w.Mode.SelectedIndex=0;
        Expect(!w.Text().Contains("淑女面具") && !w.Text().Contains("第 1 站"),"降低劇透後洩漏");
        w.Mode.SelectedIndex=2;
        Expect(w.Text().Contains("尚未選取"),"回到完整流程沿用舊結果");
        Console.WriteLine("R19.b 本槽與設定分流、同港合併、改序、地圖及分支返回、缺港與取消通過。");
    }

    internal static async Task VoyageBasis(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        w.Click("攻略與查證");
        w.Click("下一站與航程");
        Expect(w.Text().Contains("完整流程") && !w.Text().Contains("航速係數"),"航程未遵守防劇透");
        w.Mode.SelectedIndex=2;
        Expect(w.Text().Contains("無法估算抵達日") && w.Text().Contains("水糧"),"航程依據或限制未呈現");
        var ships=w.Field<ComboBox>("比較船艦");
        var all=w.Text();
        ships.SelectedIndex=1;
        Expect(all!=w.Text() && w.Text().Contains("航速係數"),"換船後沿用舊資料");
        w.Field<ComboBox>("航程起點").SelectedIndex=1;
        var limit=w.Field<TextBox>("自訂剩餘日數");
        limit.Text="0";
        Expect(w.Text().Contains("剩 0 日"),"零日誤判無期限");
        limit.Text="-1";
        var sea=new SaveFile(SlotSnapshot.Open(source,7).Data,7);
        var wind=sea.ReadWeather();
        var fleet=sea.ReadFleet();
        var a=sea.ReadAnchorage();
        Expect(wind.Direction?.Degrees==75 && fleet.Length>1,"缺同版風向與不同船對照");
        Expect(VoyagePlan.Segment((65530,0),(-65530,0),wind).Contains("12 座標單位") &&
            VoyagePlan.Segment((0,0),(-1,0),wind).Contains("逆風") &&
            VoyagePlan.Segment((0,0),(1,0),wind).Contains("順風") &&
            VoyagePlan.Segment((0,0),(1,0),null).Contains("風向未核對"),"換日線或風向誤判");
        var context=new VoyagePlan(sea);
        Expect(context.Origin==(a.X,a.Z) && context.Ships.Length==fleet.Length &&
            context.Basis(fleet[0]).Contains(fleet[0].Name) &&
            context.Basis(fleet[0])!=context.Basis(fleet[1]) && context.Basis(null).Contains("無法估算抵達日"),
            "起點、換船或成本限制");
        var date=new DateOnly(1453,12,31);
        Expect(VoyagePlan.Limit(date,0,null).Contains("剩 0 日") &&
            VoyagePlan.Limit(date,1,null).Contains("1454-01-01") &&
            VoyagePlan.Limit(date,null,30).Contains("倒數未核對") &&
            !VoyagePlan.Limit(null,1,null).Contains("1454"),"零日、跨年、設定值或缺日期");
        Console.WriteLine("R19.a 同一海上起點、不同船、逆風、換日線、零日與跨年通過。");
        Expect(w.Text().Contains("非負整數") && !w.Text().Contains("剩 0 日"),"無效期限仍顯示原結果");
    }

    internal static async Task SplitTransaction(string source,string work)
    {
        foreach (bool partial in new[] { true,false })
        {
            string root=Path.Combine(work,partial?"Split":"Unclear","GameData");
            foreach (string sub in new[]{"PlayerData","PlayerDataHistory"})
            {
                string dir=Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
                foreach (string name in new[]{"0","0.old","4","4.old"})
                {
                    string path=Path.Combine(source,sub,name);
                    if (File.Exists(path)) File.Copy(path,Path.Combine(dir,name));
                }
            }
            var before=SlotSnapshot.Open(root,0);
            var adjacent=SlotSnapshot.Open(root,4);
            var file=new SaveFile(before.Data,0);
            var w=new Screen(root);
            FileStream? held=null;
            await w.Start();
            try
            {
                RoleChange[] changes=[new(RoleValue.Level,17,file.Level==1 ? 2 : 1)];
                var level=new BridgeWindow.SaveEditor(w.Window,new SlotRow(before),"索引對照","等級",new TextBlock(),
                    ()=>new("調級",()=>file.WithRoleChanges(file.Hero,changes,true),
                        b=>file.VerifyRoleChanges(b,file.Hero,changes,true),true));
                level.Show();
                await ImpactChecks.Submit(level,"加入草稿");
                await w.Window.ScanAsync(root,0);
                var view=await Review(w);
                Press(view,"批次準備");
                Pending(view,21102,2);
                Press(view,"核對批次");
                Press(view,"確認加入草稿");
                view=await Review(w);
                SlotSnapshot.TestHook=step=>
                {
                    if (step!=(partial?"BetweenReplacements":"BeforeReplace")) return;
                    string path=partial ? Path.Combine(root,"PlayerData","0") :
                        Path.Combine(Directory.GetDirectories(before.BackupRoot).Single(),"manifest.json");
                    held=File.Open(path,FileMode.Open,FileAccess.Read,partial ? FileShare.Read : FileShare.None);
                    throw new IOException("暫時占用");
                };
                await ImpactChecks.Submit(view,"整批寫回");
                SlotSnapshot.TestHook=null;
                Expect(held!=null && Content(view).Contains(partial?"僅部分完成":"未查明"),"中斷分類錯誤 "+Content(view));
                Press(view,"關閉");
                await WaitForScan(w);
                if (!partial)
                {
                    view=await Review(w);
                    Expect(Content(view).Contains("未查明") && !WorldChecks.Find<Button>(view)
                        .Any(b=>Equals(b.Content,"整批寫回") && b.IsEnabled),"重開草稿後未查明仍可重送");
                    var single=w.Window.CalendarEditor(new SlotRow(before),file.ReadCalendar());
                    single.Show();
                    single.UpdateLayout();
                    Expect(!WorldChecks.Find<Button>(single).Any(b=>b.IsEnabled && b.Content is "修改並寫回草稿" or "加入草稿" or "修改"),
                        "同槽其他編輯器仍可重送");
                    single.Close();
                    view.Close();
                }
                held!.Dispose();
                var receipt=before.BackupRecords().Single();
                bool denied=false;
                try { adjacent.PreviewRestore(receipt.Path); } catch (IOException) { denied=true; }
                Expect(denied,"錯槽可還原");
                w.Window.ClearDraft();
                await w.Window.ScanAsync(root,0);
                if (partial)
                {
                    var restore=new BridgeWindow.SaveEditor(w.Window,new SlotRow(root,0),
                        "整槽還原","核對同步",new TextBlock(),null);
                    restore.Show();
                    await restore.PreviewAsync(receipt.Path);
                    await ImpactChecks.Submit(restore,"確認還原整槽");
                    Expect(restore.Result?.Fingerprint==before.Fingerprint && before.BackupRecords().Count()==2,
                        "部分完成後未先備份並還原");
                    restore.Close();
                }
                Expect(SlotSnapshot.Open(root,0).Fingerprint==before.Fingerprint &&
                    SlotSnapshot.Open(root,4).Fingerprint==adjacent.Fingerprint,"部分完成後原槽與鄰槽不符");
            }
            finally
            {
                held?.Dispose();
                SlotSnapshot.TestHook=null;
                foreach (Window v in w.Window.OwnedWindows.Cast<Window>().ToArray()) v.Close();
                w.Window.ClearDraft();
                w.Window.Close();
            }
        }
        Console.WriteLine("R18.b 部分同步、錯槽、還原視窗與重開草稿禁止重送通過。");
    }

    internal static async Task BatchRecovery(string source,string work)
    {
        string root=Path.Combine(work,"Batch","GameData");
        foreach (string sub in new[]{"PlayerData","PlayerDataHistory"})
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            foreach (string name in new[]{"0","0.old","4","4.old"})
            {
                string path=Path.Combine(source,sub,name);
                if (File.Exists(path)) File.Copy(path,Path.Combine(dir,name));
            }
        }
        var before=SlotSnapshot.Open(root,0);
        var adjacent=SlotSnapshot.Open(root,4);
        var file=new SaveFile(before.Data,0);
        var w=new Screen(root);
        await w.Start();
        try
        {
            await ImpactChecks.StageDate(w.Window,root);
            var view=await Review(w);
            Press(view,"批次準備");
            Pending(view,21102,2);
            Pending(view,36010,1);
            Press(view,"核對批次");
            Press(view,"確認加入草稿");
            view=await Review(w);
            var old=Path.Combine(root,"PlayerData","0.old");
            var bytes=File.ReadAllBytes(old);
            File.WriteAllBytes(old,adjacent.Data);
            await ImpactChecks.Submit(view,"整批寫回");
            Expect(Content(view).Contains("已有更新") && !before.BackupRecords().Any(),"外部變動未停寫");
            File.WriteAllBytes(old,bytes);
            int writes=0;
            SlotSnapshot.TestHook=step=>
            {
                if (step=="AfterReplace") { writes++; throw new IOException("模擬寫回後中斷"); }
            };
            await ImpactChecks.Submit(view,"整批寫回");
            SlotSnapshot.TestHook=null;
            Expect(writes==1 && Content(view).Contains("交易核對") && Content(view).Contains("主檔符合預覽") &&
                Content(view).Contains("索引符合預覽") && Content(view).Contains("禁止重送") &&
                !WorldChecks.Find<Button>(view).Any(x=>Equals(x.Content,"整批寫回") && x.IsEnabled),"中斷後未對照實存或仍可重送");
            Program.Capture(view,Path.Combine(work,"receipt.png"));
            Press(view,"關閉");
            await WaitForScan(w);
            var disk=SlotSnapshot.Open(root,0);
            var now=new SaveFile(disk.Data,0);
            var receipt=disk.BackupRecords().Single();
            Expect(receipt.Before==before.Fingerprint && receipt.After==disk.Fingerprint,"收據不符");
            Expect(now.ReadCalendar().Day==file.ReadCalendar().Day.AddDays(1) && now.ReadInventoryStock(21102).Quantity==2 &&
                now.ReadInventoryStock(36010).Quantity==1 && file.Coins==now.Coins,"淨差不符");
            Expect(!w.Window.DraftBar.IsVisible,"確認落盤後仍顯示草稿");
            Expect(adjacent.Data.SequenceEqual(SlotSnapshot.Open(root,4).Data),"鄰槽不符");
            var restored=disk.Restore(receipt.Path,disk.BackupRoot,b=>Expect(b.SequenceEqual(before.Data),"主檔還原錯誤"));
            Expect(restored.Fingerprint==before.Fingerprint && restored.BackupRecords().Count()==2 &&
                adjacent.Fingerprint==SlotSnapshot.Open(root,4).Fingerprint,"還原前未備份或未逐位元組復原");
            Console.WriteLine("R18.b 外部變動拒絕、寫回中斷查單、單次備份與還原通過。");
        }
        finally
        {
            SlotSnapshot.TestHook=null;
            foreach (Window v in w.Window.OwnedWindows.Cast<Window>().ToArray()) v.Close();
            w.Window.ClearDraft();
            w.Window.Close();
        }
    }

    internal static async Task BatchRows(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        var disk=SlotSnapshot.Open(source,0);
        var file=new SaveFile(disk.Data,0);
        int count=file.ReadInventoryStock(36010).Quantity;
        try
        {
            await ImpactChecks.StageDate(w.Window,source);
            var view=await Review(w);
            Press(view,"批次準備");
            Pending(view,36010,file.ReadInventoryStock(36010).Maximum);
            Pending(view,36011,file.ReadInventoryStock(36011).Quantity+1);
            Press(view,"核對批次");
            Expect(Content(view).Contains("第 2 列") && WorldChecks.Find<Button>(view).Any(b=>
                Equals(b.Content,"確認加入草稿") && !b.IsEnabled),"容量不足時仍可加入部分候選");
            Press(view,"移除第 2 列");
            Press(view,"移除第 1 列");
            Pending(view,36010,count+1);
            Pending(view,36010,count+2);
            Press(view,"核對批次");
            Expect(Content(view).Contains("第 1、2 列") && Content(view).Contains("目標件數衝突"),"同鍵異值未指出兩列");
            Press(view,"移除第 2 列");
            Pending(view,36010,count+1);
            Pending(view,21102,2);
            Press(view,"核對批次");
            Expect(Content(view).Contains("共用第 1 列") && Content(view).Contains("淨變更 2 項") &&
                Content(view).Contains("船員背包") && Content(view).Contains("艦隊貨艙") && Content(view).Contains("取得紀錄"),
                "漏合併、容器或取得歷史");
            var last=WorldChecks.Find<CheckBox>(view).Last();
            last.IsChecked=false;
            Expect(!WorldChecks.Find<Button>(view).Single(b=>Equals(b.Content,"確認加入草稿")).IsEnabled,
                "取消勾選後仍可套用舊預覽");
            Press(view,"核對批次");
            Expect(Content(view).Contains("淨變更 1 項"),"取消勾選仍加入");
            last.IsChecked=true;
            Press(view,"核對批次");
            await w.Idle();
            Program.Capture(view,Path.Combine(work,"batch.png"));
            Press(view,"確認加入草稿");
            await w.Idle();
            Expect(Equals(w.Window.DraftReview.Content,"草稿總表（3）"),"批次未分步加入");
            w.Click("撤回上一項");
            Expect(Equals(w.Window.DraftReview.Content,"草稿總表（2）"),"末項撤回錯誤");
            w.Click("重做");
            Expect(Equals(w.Window.DraftReview.Content,"草稿總表（3）"),"重做順序錯誤");
            view=await Review(w);
            Expect(Content(view).Contains("已存至草稿淨差") && Content(view).Contains("僅能從末項撤回") &&
                Content(view).Contains("紮營工具"),"缺整體差異或依賴次序");
            Press(view,"取消");
            Expect(disk.Fingerprint==SlotSnapshot.Open(source,0).Fingerprint && !Directory.Exists(disk.BackupRoot),"準備即寫回");
        }
        finally
        {
            foreach (Window v in w.Window.OwnedWindows.Cast<Window>().ToArray()) v.Close();
            w.Window.ClearDraft(); await w.Window.ScanAsync(source,0); await w.Idle();
        }
        Console.WriteLine("R18.a 同槽候選衝突、去重、淨差、末項撤回與重做通過。");
    }

    private static async Task WaitForScan(Screen w)
    {
        await w.Idle();
        using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(15));
        if (!w.Window.PageBody.IsEnabled) Console.WriteLine("R18.b 關閉後主視窗仍在重掃，等待重掃完成。");
        while (!w.Window.PageBody.IsEnabled) await Task.Delay(15,timeout.Token);
        await w.Idle();
    }

    private static async Task<BridgeWindow.SaveEditor> Review(Screen w)
    {
        await w.Idle();
        ((IInvokeProvider)new ButtonAutomationPeer(w.Window.DraftReview).GetPattern(PatternInterface.Invoke)).Invoke();
        var end=DateTime.UtcNow.AddSeconds(8);
        while (DateTime.UtcNow<end)
        {
            await Task.Delay(30);
            if (w.Window.OwnedWindows.OfType<BridgeWindow.SaveEditor>().FirstOrDefault(x=>x.IsVisible) is { } edit)
            {
                await w.Idle();
                return edit;
            }
        }
        throw new InvalidOperationException("未開啟同槽草稿總表");
    }

    private static T Named<T>(Window view,string key) where T:FrameworkElement
    {
        view.UpdateLayout();
        return WorldChecks.Find<T>(view).SingleOrDefault(c=>AutomationProperties.GetName(c)==key)
            ??throw new InvalidOperationException("找不到 "+key);
    }
    private static string Content(Window view)
    {
        view.UpdateLayout();
        return string.Join("\n",WorldChecks.Find<TextBlock>(view).Select(t=>t.Text));
    }
    private static void Press(Window view,string name)
    {
        view.UpdateLayout();
        var button=WorldChecks.Find<Button>(view).SingleOrDefault(b=>Equals(b.Content,name));
        Expect(button?.IsEnabled==true,"缺少操作 "+name);
        button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void Pending(Window view,int id,int quantity)
    {
        var menu=Named<ComboBox>(view,"批次物品");
        menu.SelectedItem=menu.Items.Cast<object>().Single(x=>x.ToString()!.EndsWith($"#{id}"));
        Named<TextBox>(view,"批次目標件數").Text=quantity.ToString();
        Press(view,"加入候選");
    }
}
