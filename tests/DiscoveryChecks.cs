using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SailingEra;

internal static class DiscoveryChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidDataException("發現與任務驗收失敗，" + message);
    }

    private static void Reject(Action action, string message)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException("未攔截" + message);
    }

    private static void GiftCases(SaveFile file)
    {
        var journal=file.ReadTavernJournal();
        var choices=journal.SelectMany(t=>file.ReadGiftChoices(t.Person)).ToArray();
        Check(choices.Length==60 && choices.Select(g=>g.Id).Distinct().Count()==35,"酒館人物的三種偏好或共用禮物對照");
        var person=journal.Single(t=>t.Person.Id==301).Person;
        int[] gifts=[40001,40020,40025];
        Check(file.ReadGiftChoices(person).All(g=>g.Quantity==0 && g.Reason==""),"未持有的偏好禮物");
        var candidate=file.WithGifts(person,gifts);
        var after=new SaveFile(candidate,file.Slot);
        Check(after.ReadGainedItems().SequenceEqual(file.ReadGainedItems().Union(gifts)) &&
            after.ReadGiftChoices(person).All(g=>g.Quantity==1 && g.Gained && g.Reason!="") &&
            after.ReadDiscoveryJournal().SequenceEqual(file.ReadDiscoveryJournal()) && after.Coins==file.Coins &&
            after.ReadTavernJournal().Zip(journal).All(pair=>
                pair.First.Gifts.SequenceEqual(pair.Second.Gifts) && pair.First.Rewards.SequenceEqual(pair.Second.Rewards) &&
                (pair.First with { Gifts=pair.Second.Gifts, Rewards=pair.Second.Rewards })==pair.Second),
            "三件贈禮準備影響好感、任務、實際贈送或獎勵紀錄");
        Reject(()=>file.WithGifts(person,[]),"沒有指定禮物");
        Reject(()=>file.WithGifts(person,[40001,40001]),"重複勾選同種禮物");
        Reject(()=>file.WithGifts(person,[40001,40002]),"混入另一人的偏好");
        Reject(()=>file.WithGifts(person with { Port=101 },gifts),"人物地點不符");
        Reject(()=>after.WithGifts(person,gifts),"重複加入已持有的禮物");
        Reject(()=>file.VerifyGifts(candidate,person,[40001]),"預覽外的禮物");
        var removed=new SaveFile(after.WithInventoryStock(40001,0),file.Slot);
        var restored=new SaveFile(removed.WithGifts(person,[40001]),file.Slot);
        Check(restored.ReadGainedItems().SequenceEqual(after.ReadGainedItems()),"再次取得不可重複追加歷史");
        int max=file.ReadInventoryStock(36000).Maximum;
        var last=new SaveFile(file.WithInventoryStock(36000,max-1),file.Slot);
        Reject(()=>last.WithGifts(person,[40020,40025]),"只有一個空位時部分加入");
        var full=new SaveFile(last.WithGifts(person,[40020]),file.Slot);
        Reject(()=>full.WithGifts(person,[40025]),"背包滿額後仍加入");
        Check(full.ReadInventoryStock(36000).Quantity==max-1 && full.ReadInventoryStock(40020).Quantity==1,
            "最後空位擠掉既有背包物品");
        Console.WriteLine("通過 20 人 60 項偏好、35 種禮物、選擇與批次入庫、首次及再次取得、滿背包與整批拒絕。");
    }

    internal static void Run(string root)
    {
        byte[] Load(int n, bool old = false) =>
            File.ReadAllBytes(Path.Combine(root,"PlayerData",n+(old ? ".old" : "")));
        var all = new List<DiscoveryEntry>();
        var tavern = new List<TavernJournal>();
        for (int i=0; i<15; i++)
        {
            var save = new SaveFile(Load(i/2,i%2!=0),i/2);
            var entries = save.ReadDiscoveryJournal();
            Check(entries.All(e => e.Id > 0) && entries.Count(e => e.TrackedId == e.Id) == 1,
                "清單結構不符或任務追蹤不唯一");
            all.AddRange(entries);
            tavern.AddRange(save.ReadTavernJournal());
        }
        Check(all.Count(e => e.Category == "進行中任務") == 67 && all.Count(e => e.Category == "已完成任務") == 125,
            "任務階段筆數");
        Check(all.Count(e => e.Category == "現有線索") == 274 && all.Count(e => e.Edit == JournalEdit.ReadClue) == 215,
            "線索數量與未讀數");
        Check(all.Count(e => e.Category == "發現物") == 186 && all.Count(e => e.Category == "藏寶線索") == 46,
            "發現物與藏寶紀錄混淆");
        Check(all.Count(e => e.Category == "待調查") == 185 && all.Where(e => e.Category == "待調查")
            .All(e => e.Edit == JournalEdit.None),"有線索但未登錄的發現物");
        Check(tavern.Count == 300 && tavern.Sum(t => t.Gifts.Length) == 80 && tavern.Sum(t => t.Rewards.Length) == 297,
            "酒館人物、重複贈禮或獎勵紀錄數");
        var first = new SaveFile(Load(0),0);
        var unresolved = first.ReadDiscoveryJournal().Single(r => r.Category == "待調查");
        Check(unresolved.Id == 64077 && !first.ReadDiscoveryJournal().Any(r => r.Category == "發現物"),
            "未解鎖圖鑑誤判為發現紀錄");
        Reject(() => first.WithDiscoveryJournal(unresolved with { Edit = JournalEdit.ReadClue }),"誤改待調查目標");
        var seventh = new SaveFile(Load(7),7);
        if (Game.Build()==Game.Supported)
        {
            GiftCases(first);
            var june=new SaveFile(Load(5),5).ReadDiscoveryJournal().Single(e=>e.Category=="現有線索" && e.Id==64097);
            Check(june.HasMonth && june.Detail.Contains("每年在六月"),"六月的季節線索在月份提示篩選中遺漏");
            Check(CalendarSeason.Read(june).Single().Eve(new DateOnly(1455,10,30))==new DateOnly(1456,5,31),
                "跨年帶入六月前一天");
            Check(!seventh.ReadDiscoveryJournal().Any(e=>e.Id==64097 && e.HasMonth),
                "第七槽完成的六月線索不可當成待處理月份");
            var catalog=DiscoveryCatalog.Current;
            int[] Months(int id)=>CalendarSeason.Read(june with { Detail=catalog.Clue(id).Detail }).Select(x=>x.First).ToArray();
            Check(Months(10018).SequenceEqual([2,3]) && Months(63036).SequenceEqual([11]) &&
                Months(61023).SequenceEqual([5]) && Months(64101).Length==0,"雙月份、阿拉伯數字、每逢或回憶文字");
            var way=june with { Category="待調查",Id=63039,MonthSource=catalog.Investigation(63039) };
            var lastQuarter=CalendarSeason.Read(way).Single();
            Check(lastQuarter.First==10 && lastQuarter.Last==12 && lastQuarter.Eve(new DateOnly(1455,11,1))==null &&
                lastQuarter.Eve(new DateOnly(1455,9,30))==new DateOnly(1455,9,30),"期間內或前一天不可跳到下一年");
            var march=new CalendarSeason(1,"日期邊界","現有線索",3,3);
            Check(march.Eve(new DateOnly(1600,1,3))==new DateOnly(1600,2,29) &&
                march.Eve(new DateOnly(1500,1,3))==new DateOnly(1500,2,28) && march.Eve(DateOnly.MaxValue)==null,
                "閏年、平年或最後一年");
            string skipped=CalendarSeason.Preview(new DateOnly(1454,11,16),new DateOnly(1457,4,1),[march]);
            Check(skipped.Contains("跨月 29 次") && skipped.Contains("跨季度 10 次") &&
                skipped.Contains("跨年 3 次") && skipped.Contains("略過 3 次提示期間"),"跨多年的提示次數");
            Check(!CalendarSeason.Read(june with { Detail="某年四月到望月府，等十三月" }).Any() &&
                !CalendarSeason.Read(june with { Category="進行中任務", Detail="過去在二月份", MonthSource="前往望月府" }).Any(),
                "歷史描述、地名或已完成目標誤判為有效月份");
        }
        var contacts = seventh.ReadTavernJournal();
        var partial = contacts.Single(t => t.Person.Id == 301);
        Check(partial.ThisMonth == null && partial.Person.ClueMonth == 2 && partial.Gifts.Count(g => g == 40020) == 5 &&
            partial.Rewards.Single() == 60106 && partial.CompleteTask == 3,"缺年份卻推定當月或獎勵已領");
        var npc = contacts.Single(t => t.Person.Id == 318);
        Check(npc.ThisMonth == false && npc.Rewards.Length == 0,"跨年線索月份或空獎勵清單");
        var adjusted = new SaveFile(seventh.WithFavor(npc.Person,npc.Person.Favor-1),7).ReadTavernJournal().Single(t => t.Person.Id == 318);
        Check(adjusted.Gifts.SequenceEqual(npc.Gifts) && adjusted.Rewards.SequenceEqual(npc.Rewards) &&
            adjusted.Obtained == npc.Obtained && adjusted.Held == npc.Held && adjusted.CompleteTask == npc.CompleteTask,
            "調整好感影響贈禮、獎勵或任務");
        var source = Load(4);
        var file = new SaveFile(source,4);
        var journal = file.ReadDiscoveryJournal();
        var current = journal.Single(r => r.Id == 45301 && r.TrackedId == r.Id);
        var target = journal.Single(r => r.Id == 998201 && r.Edit == JournalEdit.Track);
        var clue = journal.Single(r => r.Id == 10003 && r.Edit == JournalEdit.ReadClue);
        var treasure = journal.Single(r => r.Id == 90403 && r.Category == "藏寶線索");
        if (Game.Build() == Game.Supported)
        {
            Check(current.HasMonth && current.Detail.Contains("#4530105") && current.Detail.Contains("二月份"),
                "月份須取自啟用目標");
            Check(clue.Name == "風雅登山士" && treasure.Name == "奧爾莫茲寶藏","跨編號鍵或藏寶名稱");
            Check(unresolved.Detail.Contains("阿拉伯海的沉船") && unresolved.Detail.Contains("馬斯喀特") &&
                unresolved.Detail.Contains("修理"),"待調查指引應依本機文字配對已有線索");
            Check(contacts.Where(t => t.Obtained && t.Held == 1 && t.Rewards.Length == 0)
                .Select(t => t.Person.Id).Order().SequenceEqual(new[] {305,306,318}) &&
                npc.RewardItem == 60402 && partial.RewardItem == 60106 && !partial.Obtained,
                "人物設定獎勵、獎勵清單、歷史取得與當前持有混淆");
        }
        var changed = file.WithDiscoveryJournal(target);
        var tracked = new SaveFile(changed,4);
        var next = tracked.ReadDiscoveryJournal();
        Check(next.Single(e => e.Id == target.Id && e.Category == target.Category).TrackedId == target.Id &&
            next.Single(e => e.Id == current.Id && e.Category == current.Category).Edit == JournalEdit.Track,
            "追蹤未切換或原任務被結束");
        byte[] Inflate(byte[] bytes) => Packed.Inflate(bytes,32*1024*1024);
        var expected = Inflate(source);
        int Follow(int p) => p + BinaryPrimitives.ReadInt32LittleEndian(expected.AsSpan(p));
        int rootTable = Follow(12);
        int vtable = rootTable-BinaryPrimitives.ReadInt32LittleEndian(expected.AsSpan(rootTable));
        int tasks = Follow(rootTable+BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(vtable+4+11*2)));
        BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(tasks+4),target.Id);
        Check(expected.SequenceEqual(Inflate(changed)),"追蹤以外資料變動");
        // 用當月年月覆蓋隔離記憶體內的既有日期，測出本月有明確線索紀錄時的判讀。
        expected = Inflate(source);
        int Field(int row,int index) => row+BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(
            row-BinaryPrimitives.ReadInt32LittleEndian(expected.AsSpan(row))+4+index*2));
        int contactsList = Follow(Field(Follow(Field(rootTable,30)),0));
        int contact = Enumerable.Range(0,20).Select(i => Follow(contactsList+4+4*i))
            .Single(r => BinaryPrimitives.ReadInt32LittleEndian(expected.AsSpan(Field(r,0))) == 318);
        var today = file.ReadCalendar().Day;
        BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(Field(contact,5)),today.Year);
        BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(Field(contact,6)),today.Month);
        Check(new SaveFile(Packed.Deflate(expected),4).ReadTavernJournal().Single(t => t.Person.Id == 318).ThisMonth == true,
            "當月線索未辨認");
        var readBytes = file.WithDiscoveryJournal(clue);
        var read = new SaveFile(readBytes,4);
        Check(Inflate(source).Zip(Inflate(readBytes)).Count(d => d.First != d.Second) == 1 &&
            read.ReadDiscoveryJournal().SequenceEqual(journal.Select(e => e == clue ?
                clue with { Edit = JournalEdit.None,State = "已讀" } : e)),"只允許清除所選線索的未讀標記");
        Reject(() => read.WithDiscoveryJournal(clue),"已讀線索重播");
        Reject(() => tracked.WithDiscoveryJournal(target),"過期追蹤");
        Reject(() => file.WithDiscoveryJournal(treasure with { Edit = JournalEdit.ReadClue }),"改藏寶旗標");
        Reject(() => file.WithDiscoveryJournal(journal.First(e => e.Category == "已完成任務") with
            { Edit = JournalEdit.Track }),"追蹤已完成任務");
        Reject(() => file.VerifyDiscoveryJournal(tracked.WithDiscoveryJournal(clue),target),"追蹤夾帶線索變更");
        Console.WriteLine("通過 15 檔任務目標、發現物、藏寶與線索查閱，切換追蹤及單筆標為已讀保留其餘資料。");
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is T match) yield return match;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }

    internal static async Task RunUiAsync(string source, string work)
    {
        string root = Path.Combine(work,"Discovery","GameData");
        string backups = Path.Combine(work,"Discovery","Backups");
        foreach (string name in new[] { "PlayerData/4","PlayerData/4.old","PlayerData/5","PlayerData/5.old",
            "PlayerDataHistory/0","PlayerDataHistory/0.old" })
        {
            string target = Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(Path.Combine(source,name))) File.Copy(Path.Combine(source,name),target);
        }
        var snapshot = SlotSnapshot.Open(root,4);
        var owner = new BridgeWindow(false,root)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000,
            ShowInTaskbar = false, ShowActivated = false
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Button Named(Window w,string title) => Find<Button>(w).Single(b => b.IsVisible && Equals(b.Content,title));
        async Task Idle() => await owner.Dispatcher.InvokeAsync(() => {},DispatcherPriority.ApplicationIdle,timeout.Token);
        owner.Show();
        try
        {
            foreach (bool track in new[] { true,false })
            {
                await owner.ScanAsync(root,4);
                owner.Navigate(9);
                await Idle();
                Named(owner,"發現與任務").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Idle();
                var category = Find<ComboBox>(owner).Single(c => AutomationProperties.GetName(c) == "發現與任務類別");
                category.SelectedItem = "待調查";
                Check(owner.Rows!.Items.Count == 34,"待調查清單含已登錄發現物");
                owner.Filter!.Text = "64077";
                Check(owner.Rows.SelectedItem is DiscoveryEntry { Id: 64077 } &&
                    Find<TextBlock>(owner).Any(t => t.Text.Contains("阿拉伯海的沉船") && t.Text.Contains("修理")),
                    "待調查線索指引");
                category.SelectedItem = "酒館互動";
                owner.Filter.Text = "318";
                await Idle();
                Check(owner.Rows.SelectedItem is DiscoveryEntry { Id: 318 } && Named(owner,"編輯好感度").IsEnabled &&
                    Find<TextBlock>(owner).Any(t => t.Text.Contains("十二單衣") && t.Text.Contains("印度洋藏寶圖 #60402")),
                    "酒館人物偏好與設定獎勵");
                owner.Filter.Text = "";
                Check(owner.Rows.SelectedItem is DiscoveryEntry { Category:"酒館互動",Id:318 },
                    "放寬篩選時切換了原本的酒館人物");
                category.SelectedItem="閱讀找線索";
                Check(owner.Rows.SelectedItem==null &&
                    !Find<Button>(owner).Any(b=>b.IsVisible && b.Content is "準備送禮" or "準備閱讀"),
                    "篩選排除原人物後誤選第一本書");
                category.SelectedItem = "月份提示";
                Check(owner.Rows!.Items.Count == 1 && owner.Rows.SelectedItem is DiscoveryEntry { Id: 45301 } &&
                    Find<TextBlock>(owner).Any(t => t.Text.Contains("二月份")),"季節目標篩選");
                category.SelectedItem = track ? "進行中任務" : "未讀線索";
                owner.Filter!.Text = track ? "998201" : "風雅登山士";
                await Idle();
                string command = track ? "切換追蹤" : "標為已讀";
                var open = Named(owner,command);
                Check(open.IsEnabled,command);
                ((IInvokeProvider)new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke)).Invoke();
                while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w => w.IsVisible))
                    await Task.Delay(20,timeout.Token);
                await Idle();
                var editor = owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w => w.IsVisible);
                async Task Click(string title)
                {
                    var button = Named(editor,title);
                    Check(button.IsEnabled,"按鈕停用 " + title);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(20,timeout.Token);
                    await Idle();
                }
                await Click("預覽變更");
                Check(Find<TextBlock>(editor).Any(t => t.Text.Contains(track ? "#45301 →" : "未讀 → 已讀")) &&
                    SlotSnapshot.Open(root,4).Fingerprint == snapshot.Fingerprint,"預覽與原檔");
                await Click("確認寫回");
                var result = editor.Result ?? throw new InvalidDataException("紀錄寫回失敗");
                var journal = new SaveFile(SlotSnapshot.Open(root,4).Data,4).ReadDiscoveryJournal();
                Check(track ? journal.Any(r => r is { Id: 998201, TrackedId: 998201 }) :
                    journal.Any(r => r is { Id: 10003, State: "已讀" }),"寫回讀值");
                await Click("完成");
                while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
                var restored = result.Restore(result.BackupPath!,backups,
                    bytes => Check(bytes.AsSpan().SequenceEqual(snapshot.Data),"還原內容不符"));
                Check(restored.Fingerprint == snapshot.Fingerprint,"還原整組雜湊");
            }
            Console.WriteLine("通過發現與任務頁的季節提示、追蹤切換、線索已讀、預覽、寫回及整組還原。");
            await JournalFlagUiAsync();
            async Task JournalFlagUiAsync()
            {
                var neighbor=SlotSnapshot.Open(root,5);
                var file=new SaveFile(snapshot.Data,4);
                var flags=file.ReadJournalFlags();
                await owner.ScanAsync(root,4);
                owner.Navigate(9);
                await Idle();
                Named(owner,"發現與任務").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Idle();
                ((IInvokeProvider)new ButtonAutomationPeer(Named(owner,"圖鑑新提示"))
                    .GetPattern(PatternInterface.Invoke)).Invoke();
                while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                    await Task.Delay(20,timeout.Token);
                await Idle();
                var editor=owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
                async Task Click(string title)
                {
                    Named(editor,title).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(20,timeout.Token);
                    await Idle();
                }
                bool Has(string text)=>Find<TextBlock>(editor).Any(t=>t.Text.Contains(text));
                var boxes=Find<CheckBox>(editor).ToArray();
                var category=Find<ComboBox>(editor).Single(b=>AutomationProperties.GetName(b)=="圖鑑新提示類別");
                var search=Find<TextBox>(editor).Single(b=>AutomationProperties.GetName(b)=="圖鑑名稱或編號");
                Check(boxes.Length==200 && boxes.All(b=>b.IsChecked!=true),"圖鑑新提示預選");
                await Click("預覽變更");
                Check(Has("請先勾選") && SlotSnapshot.Open(root,4).Fingerprint==snapshot.Fingerprint,"空選取預覽");
                search.Text="＃１９０";
                category.SelectedItem="港口";
                var only=boxes.Single(b=>b.IsVisible);
                Check(AutomationProperties.GetName(only).StartsWith("港口"),"同號船型與港口混淆");
                only.IsChecked=true;
                category.SelectedItem="書籍";
                search.Clear();
                await Click("全選篩選結果");
                Check(Has("含篩選外 1 筆") && boxes.Count(b=>b.IsChecked==true)==20,"跨類別選取提示");
                await Click("取消全部勾選");
                Check(boxes.All(b=>b.IsChecked!=true),"隱藏勾選未清空");
                only.IsChecked=true;
                await Click("全選篩選結果");
                var selected=flags.Where(f=>f.Category=="書籍" || f is {Category:"港口",Id:190}).ToArray();
                await Click("預覽變更");
                Check(Has("200 → 180") && Has("港口　1 筆") && Has("書籍　19 筆") && Has("#190") &&
                    SlotSnapshot.Open(root,4).Fingerprint==snapshot.Fingerprint,"圖鑑預覽內容或原檔異動");
                await Click("確認寫回");
                var saved=editor.Result ?? throw new InvalidDataException("圖鑑新提示寫回失敗");
                file.VerifyJournalFlags(saved.Data,selected);
                Check(new SaveFile(saved.Data,4).ReadJournalFlags().Any(f=>f is {Category:"船型",Id:190}),
                    "同號船型提示應保留");
                await Click("完成");
                while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
                var restored=saved.Restore(saved.BackupPath!,backups,
                    bytes=>Check(bytes.AsSpan().SequenceEqual(snapshot.Data),"圖鑑還原內容不符"));
                Check(restored.Fingerprint==snapshot.Fingerprint && SlotSnapshot.Open(root,5).Fingerprint==neighbor.Fingerprint,
                    "圖鑑還原或相鄰槽不符");
                Console.WriteLine("通過圖鑑新提示跨類別篩選、同號保護、空選取、取消、預覽、寫回 20 筆與整槽還原。");
            }
            foreach (int slot in new[] {4,5})
            {
                var original=SlotSnapshot.Open(root,slot);
                var neighbor=SlotSnapshot.Open(root,9-slot);
                var file=new SaveFile(original.Data,slot);
                int id=slot==4 ? 45301 : 64097;
                var eve=slot==4 ? new DateOnly(1455,1,31) : new DateOnly(1456,5,31);
                await owner.ScanAsync(root,slot);
                owner.Navigate(9);
                await Idle();
                Named(owner,"發現與任務").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Idle();
                Find<ComboBox>(owner).Single(c=>AutomationProperties.GetName(c)=="發現與任務類別").SelectedItem="月份提示";
                owner.Rows!.SelectedItem=owner.Rows.Items.Cast<DiscoveryEntry>().Single(e=>e.Id==id &&
                    e.Category==(slot==4 ? "進行中任務" : "現有線索"));
                await Idle();
                var open=Named(owner,"安排日期");
                ((IInvokeProvider)new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke)).Invoke();
                while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                    await Task.Delay(20,timeout.Token);
                var editor=owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
                await Idle();
                async Task ClickSeason(string label)
                {
                    var button=Named(editor,label);
                    Check(button.IsEnabled,label+" 停用");
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(20,timeout.Token);
                    await Idle();
                }
                TextBox Field(string label)=>Find<TextBox>(editor).Single(b=>AutomationProperties.GetName(b)==label);
                bool Has(string value)=>Find<TextBlock>(editor).Any(b=>b.Text.Contains(value));
                var selection=Find<ComboBox>(editor).Single(c=>AutomationProperties.GetName(c)=="本槽月份提示");
                Check(selection.SelectedItem is CalendarSeason hint && hint.Id==id,"未帶入所選月份");
                Field("年").Text=eve.Year.ToString();
                Check(Has($"略過 {eve.Year} 年的提示月份"),"略過當期的提示遺漏");
                var accept=Find<CheckBox>(editor).Single();
                accept.IsChecked=true;
                await ClickSeason("帶入前一天");
                Check(Field("月").Text==eve.Month.ToString() && Field("日").Text==eve.Day.ToString() &&
                    accept.IsChecked==false,"帶入後須重新確認跳日風險");
                accept.IsChecked=true;
                await ClickSeason("預覽變更");
                Check(Has("已選提示月份前一天") && Has($"#{id}") && SlotSnapshot.Open(root,slot).Fingerprint==original.Fingerprint,
                    "季節目標預覽或寫回時機");
                await ClickSeason("確認寫回");
                var changed=editor.Result ?? throw new InvalidDataException("日期未寫回");
                file.VerifyCalendar(changed.Data,eve);
                Check(new SaveFile(changed.Data,slot).ReadDiscoveryJournal().SequenceEqual(file.ReadDiscoveryJournal()),
                    "跳日前後任務或線索異動");
                await ClickSeason("完成");
                while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
                var restored=changed.Restore(changed.BackupPath!,backups,b=>Check(b.AsSpan().SequenceEqual(original.Data),"日期原檔"));
                Check(restored.Fingerprint==original.Fingerprint && SlotSnapshot.Open(root,9-slot).Fingerprint==neighbor.Fingerprint,
                    "季節日期還原或相鄰槽不符");
            }
            Console.WriteLine("通過鬱金香與六月線索的月份安排、跨年預覽、日期寫回、任務不變及還原。");
        }
        finally { owner.Close(); }
    }
}
