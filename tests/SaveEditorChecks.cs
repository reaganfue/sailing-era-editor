using System;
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

internal static class SaveEditorChecks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("角色編輯介面驗收失敗，" + reason);
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T element) yield return element;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    private static Button Command(Window window, string label) =>
        Find<Button>(window).Single(b => b.IsVisible && Equals(b.Content, label));

    internal static async Task Run(string source, string work)
    {
        string root = Path.Combine(work, "RoleEditor", "GameData");
        string backups = Path.Combine(work, "RoleEditor", "Backups");
        foreach (string sub in new[] { "PlayerData", "PlayerDataHistory" })
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, sub)).FullName;
            foreach (string name in new[] { "0", "0.old", "1", "1.old" })
            {
                string path = Path.Combine(source, sub, name);
                if (File.Exists(path)) File.Copy(path, Path.Combine(dir, name));
            }
        }
        var initial = SlotSnapshot.Open(root, 0);
        var neighbor = SlotSnapshot.Open(root, 1);
        var original = new SaveFile(initial.Data, 0).ReadRoles();
        var owner = new BridgeWindow(false, root)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000,
            ShowInTaskbar = false, ShowActivated = false
        };
        owner.Show();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        async Task OpenAsync(string command = "編輯角色數值")
        {
            await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20, timeout.Token);
            owner.UpdateLayout();
            var peer = new ButtonAutomationPeer(Command(owner, command));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w => w.IsVisible))
                await Task.Delay(20, timeout.Token);
            await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }
        BridgeWindow.SaveEditor Editor() => owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w => w.IsVisible);
        TextBox Field(string name) => Find<TextBox>(Editor()).Single(t => AutomationProperties.GetName(t) == name);
        bool Shows(string text) => Find<TextBlock>(Editor()).Any(t => t.Text.Contains(text));
        async Task Click(string label)
        {
            var window = Editor();
            var button = Command(window, label);
            Require(button.IsEnabled, label + " 應可操作");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (window.IsVisible && !window.IsEnabled) await Task.Delay(20, timeout.Token);
            await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        }

        async Task AddItem(string group, string subgroup, string command, int id, string name, int quantity, string image)
        {
            var snapshot = SlotSnapshot.Open(root, 0);
            int count = Directory.GetDirectories(backups).Length;
            owner.UpdateLayout();
            Command(owner, group).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            owner.Subcategory!.SelectedItem = subgroup;
            owner.Filter!.Text = id.ToString();
            await owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            Require(Equals(owner.Category!.SelectedItem, group) && Equals(owner.Subcategory.SelectedItem, subgroup) &&
                owner.Rows!.Items.Count == 1 && Command(owner, command).IsEnabled, group + " 分類與搜尋");
            owner.Rows!.UpdateLayout();
            var line=(DataGridRow)owner.Rows.ItemContainerGenerator.ContainerFromIndex(0);
            static string Tip(FrameworkElement element) =>
                element.ToolTip is ToolTip { Content: TextBlock text }
                    ? new System.Windows.Documents.TextRange(text.ContentStart,text.ContentEnd).Text : "";
            var tip=Tip(line);
            var description=DiscoveryCatalog.Current.ItemDescription(id);
            Require(description.Length>0 && tip.Contains(description) && tip.Contains(name) &&
                tip.Contains($"#{id}") && tip.Contains("持有 0 件") &&
                Tip(Command(owner,command)).Contains(description),group+" 清單及按鈕的物品說明");
            if (group=="船員裝備") Require(tip.Contains("裝備效果"),"未顯示裝備效果");
            if (id==34004) Require(tip.Contains("生命 +200") && tip.Contains("戰鬥獲得歷練值增加"),"聖杯普通及特殊效果");
            Program.Capture(owner, Path.Combine(work, image + "-catalog.png"));
            await OpenAsync(command);
            Require(Tip(Field("加入件數")).Contains(description) &&
                Tip(Command(Editor(),"修改")).Contains(description) &&
                !Find<Button>(Editor()).Any(b=>b.IsVisible && Equals(b.Content,"預覽變更")), group+" 編輯器提示或仍需預覽");
            Field("加入件數").Text="0";
            await Click("修改");
            Require(Shows("請輸入 1 至") && Editor().Result==null && Directory.GetDirectories(backups).Length==count,
                group+" 無效件數不應寫入");
            Field("加入件數").Text = quantity.ToString();
            Program.Capture(Editor(), Path.Combine(work, image + "-editor.png"));
            Require(!Shows("請輸入 1 至") && Shows(name) && Shows("#" + id) && Shows($"持有 0 → {quantity} 件"), group + " 預覽");
            await Click("取消");
            Require(SlotSnapshot.Open(root, 0).Fingerprint == snapshot.Fingerprint &&
                Directory.GetDirectories(backups).Length == count, group + " 取消後不得寫入或備份");

            await OpenAsync(command);
            Field("加入件數").Text = quantity.ToString();
            var added=Editor();
            if (id==34004)
            {
                using var writer=new FileStream(Path.Combine(root,"PlayerData","0"),FileMode.Open,FileAccess.Write,FileShare.ReadWrite);
                await Click("修改");
                Require(Shows("正被占用") && Field("加入件數").Text=="1" && Directory.GetDirectories(backups).Length==count,
                    "聖杯寫回遭占用時應保留輸入並停止");
            }
            await Click("修改");
            Require(Directory.GetDirectories(backups).Length==count+1 && !added.IsVisible,"寫回後應自動關閉");
            string backup = added.Result?.BackupPath ?? throw new IOException(group + " 入庫未建立備份。");
            Require(SlotSnapshot.ReadBackup(backup).Fingerprint == snapshot.Fingerprint, group + " 寫前備份");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20, timeout.Token);
            Require(owner.SelectedSlot == 0 && owner.BagInfo!.Text.Contains($"持有 {quantity} 件") &&
                Equals(owner.Subcategory!.SelectedItem, subgroup), group + " 寫回後畫面重讀");
            var saved = new SaveFile(SlotSnapshot.Open(root, 0).Data, 0);
            Require(saved.ReadEquipment(31000) is { Quantity: 2, Worn: 0 } &&
                saved.ReadEquipment(34004).Quantity == (id==31000 ? 0 : 1) &&
                saved.ReadCargo(21102).Quantity == (id == 21102 ? 3 : 0) &&
                SlotSnapshot.Open(root, 1).Fingerprint == neighbor.Fingerprint, group + " 重讀、對照容器與相鄰槽");
        }

        try
        {
            await owner.ScanAsync(root, 0);
            owner.Navigate(1);
            await OpenAsync();
            await Click("修改");
            Require(Shows("不需寫入或備份"), "無變更時停止");
            Field("身體").Text = "-1";
            await Click("修改");
            Require(Shows("身體 請輸入"), "負值驗證");
            await Click("取消");
            Require(!Directory.Exists(backups), "取消前建立備份");

            await OpenAsync();
            await Click("五維至少 9999");
            Field("掌舵").Text = "９９";
            Field("目前值").Text = "300";
            Field("基礎值").Text = "500";
            Program.Capture(Editor(), Path.Combine(work, "role-editor.png"));
            await Click("核對明細");
            Require(Shows(original[0].Name) && Shows("6,000 → 9,999") && Shows("3 → 99") &&
                Shows("探險體力目前值") && Shows("探險體力基礎值"), "預覽對象與各欄變化");
            Require(SlotSnapshot.Open(root, 0).Fingerprint == initial.Fingerprint && !Directory.Exists(backups),
                "預覽階段不得寫入");
            await Click("返回編輯");
            Require(Field("掌舵").Text == "９９", "返回編輯保留草稿");
            await Click("核對明細");

            string history = Path.Combine(root, "PlayerDataHistory", "0");
            var other = initial.History!;
            other[^1] ^= 1;
            File.WriteAllBytes(history, other);
            try
            {
                await Click("修改");
                Require(Editor().Result == null && Shows("草稿已保留") && !Directory.Exists(backups) &&
                    SlotSnapshot.Open(root, 0).Data.AsSpan().SequenceEqual(initial.Data) &&
                    File.ReadAllBytes(history).AsSpan().SequenceEqual(other), "共用索引變更後未攔截");
                await Click("返回編輯");
                Require(Field("掌舵").Text == "９９", "衝突後保留草稿");
            }
            finally { File.WriteAllBytes(history, initial.History!); }

            using (new FileStream(Path.Combine(root, "PlayerData", "0"), FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            {
                await Click("修改");
                Require(Shows("正被占用") && Field("掌舵").Text == "９９" && !Directory.Exists(backups),
                    "存檔寫入中應保留編輯內容，解除占用後可重新預覽");
            }
            await Click("核對明細");
            using (new FileStream(history, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
            {
                await Click("修改");
                Require(Editor().Result == null && Shows("正被占用") && !Directory.Exists(backups),
                    "預覽後共用索引被占用應停止寫回並保留預覽");
            }
            Require(SlotSnapshot.Open(root, 0).Fingerprint == initial.Fingerprint, "占用時不得修改存檔");
            var roleWrite=Editor();
            await Click("修改");
            Require(!roleWrite.IsVisible,"寫回後應自動關閉");
            var backup = roleWrite.Result?.BackupPath ?? throw new IOException("未建立角色寫入備份。");
            var saved = SlotSnapshot.Open(root, 0);
            var roles = new SaveFile(saved.Data, 0).ReadRoles();
            Require(roles[0].Stats.Where(s => s.Id <= 5).All(s => s.Value == 9999) &&
                roles[0].Skills.Single(s => s.Id == 103).Value == 99 &&
                roles[0].Bars.Single(b => b.Id == 21) is { Current: 300, Base: 500 }, "修改後重讀");
            Require(roles[1].Stats.SequenceEqual(original[1].Stats) && roles[1].Skills.SequenceEqual(original[1].Skills) &&
                SlotSnapshot.ReadBackup(backup).Fingerprint == initial.Fingerprint &&
                SlotSnapshot.Open(root, 1).Fingerprint == neighbor.Fingerprint, "對照角色、寫前備份與相鄰槽位");

            await OpenAsync();
            Require(Field("掌舵").Text == "99", "寫回後重新開啟角色頁");
            await Editor().PreviewAsync(backup);
            Editor().UpdateLayout();
            Require(SlotSnapshot.Open(root, 0).Fingerprint == saved.Fingerprint, "還原預覽不得寫入");
            await Click("確認還原整槽");
            var undo = Editor().Result?.BackupPath ?? throw new IOException("未建立還原前備份。");
            var restored = SlotSnapshot.Open(root, 0);
            Require(SlotSnapshot.ReadBackup(undo).Fingerprint == saved.Fingerprint &&
                restored.Fingerprint == initial.Fingerprint && restored.Data.AsSpan().SequenceEqual(initial.Data) &&
                SlotSnapshot.Open(root, 1).Fingerprint == neighbor.Fingerprint, "還原前備份、完整原檔與相鄰槽位");
            await Click("完成");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20, timeout.Token);
            Console.WriteLine("通過角色介面預覽、取消、索引衝突、占用後重試、寫回、重開、備份與還原。");

            int previousBackups=Directory.GetDirectories(backups).Length;
            await OpenAsync();
            Find<Expander>(Editor()).Single().IsExpanded=true;
            Editor().UpdateLayout();
            Find<CheckBox>(Editor()).Single(b=>Equals(b.Content,"同步修改主角等級與讀檔選單")).IsChecked=true;
            Field("角色等級").Text="26";
            await Click("加入草稿");
            await OpenAsync();
            Find<Expander>(Editor()).Single().IsExpanded=true;
            Editor().UpdateLayout();
            Require(Field("角色等級").Text=="26","重開同一槽未使用草稿值");
            Field("掌舵").Text="18";
            await Click("加入草稿");
            Command(owner,"撤回上一項").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Command(owner,"撤回上一項").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            Require(!owner.DraftReview.IsVisible && owner.DraftRedo.IsVisible &&
                SlotSnapshot.Open(root,0).Fingerprint==initial.Fingerprint,"撤回所有變更後重做狀態不符");
            Command(owner,"重做").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Command(owner,"重做").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await OpenAsync();
            Require(Field("掌舵").Text=="18","重做未依序還原兩份草稿");
            await Click("取消");
            Command(owner,"撤回上一項").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await owner.ScanAsync(root,1);
            Require(owner.SelectedSlot==1 && !owner.DraftUndo.IsEnabled,"在另一槽撤回草稿");
            await OpenAsync();
            Find<Expander>(Editor()).Single().IsExpanded=true;
            Editor().UpdateLayout();
            Find<CheckBox>(Editor()).Single(b=>Equals(b.Content,"同步修改主角等級與讀檔選單")).IsChecked=true;
            Field("角色等級").Text="25";
            await Click("修改");
            Require(Shows("請先寫回或撤回存檔 0 的草稿") && SlotSnapshot.Open(root,1).Fingerprint==neighbor.Fingerprint,
                "跨槽更改索引會使未寫入草稿失效");
            await Click("取消");
            await owner.ScanAsync(root,0);
            owner.Navigate(2);
            Command(owner,"交易貨品").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            owner.Subcategory!.SelectedItem="食品";
            owner.Filter!.Text="21102";
            await OpenAsync("加入艦隊貨艙");
            Field("加入件數").Text="2";
            Require(Shows("持有 0 → 2 件"),"加入草稿前的件數變化");
            await Click("加入草稿");
            Require(!owner.DraftRedo.IsVisible && owner.BagInfo!.Text.Contains("持有 2 件") &&
                SlotSnapshot.Open(root,0).Fingerprint==initial.Fingerprint &&
                Directory.GetDirectories(backups).Length==previousBackups,"草稿未刷新或提前落盤");
            await OpenAsync("草稿總表（2）");
            Require(Shows("第 1 項") && Shows("第 2 項") && Shows("持有 0 → 2 件") && !Shows("3 → 18"),"差異總表與撤回");
            string old=Path.Combine(root,"PlayerData","0.old");
            byte[] aged=File.ReadAllBytes(old);
            File.WriteAllBytes(old,[1,2,3]);
            try
            {
                await Click("整批寫回");
                Require(Editor().Result==null && Shows("草稿已保留") && Directory.GetDirectories(backups).Length==previousBackups,
                    "舊檔變動後未停寫");
            }
            finally { File.WriteAllBytes(old,aged); }
            var draftWrite=Editor();
            await Click("整批寫回");
            Require(!draftWrite.IsVisible,"寫回後應自動關閉");
            string batchBackup=draftWrite.Result?.BackupPath ?? throw new IOException("草稿未備份");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            var batch=new SlotRow(root,0);
            Require(batch.Index!=null && batch.File?.Level==26 && batch.File.ReadCargo(21102).Quantity==2 &&
                batch.File.ReadRoles()[0].Skills.Single(s=>s.Id==103).Value==3 &&
                Directory.GetDirectories(backups).Length==previousBackups+1 && !owner.DraftBar.IsVisible,
                "整批確認、重試或備份次數不符");
            owner.Navigate(1);
            await OpenAsync();
            await Editor().PreviewAsync(batchBackup);
            await Click("確認還原整槽");
            await Click("完成");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            Require(SlotSnapshot.Open(root,0).Fingerprint==initial.Fingerprint &&
                SlotSnapshot.Open(root,1).Fingerprint==neighbor.Fingerprint,"草稿整槽還原或鄰槽不符");
            Console.WriteLine("通過等級及貨品同槽草稿、撤回、切槽、舊檔衝突、一次備份、確認重試及完整還原。");

            owner.Navigate(2);
            await AddItem("船員裝備", "武器", "加入船員背包", 31000, "匕首", 2, "equipment");
            await AddItem("船員裝備", "工具", "加入船員背包", 34004, "聖杯", 1, "grail");
            await AddItem("交易貨品", "食品", "加入艦隊貨艙", 21102, "小麥", 3, "cargo");
            Console.WriteLine("通過船員裝備與交易貨品分類、細類、取消、入庫與重讀。");
            owner.Navigate(0);
            Command(owner,"存檔管理").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            Require(owner.Rows!.Items.Count==2 && owner.Rows.SelectedIndex==0,"搜尋應保留目前槽位");
            owner.Filter!.Text="自動存檔 1";
            Require(owner.Rows.Items.Count==1 && owner.Rows.SelectedIndex==-1 &&
                !Command(owner,"切換到所選存檔").IsEnabled,"篩選排除目前槽時自動改選");
            owner.Rows.SelectedIndex=0;
            Command(owner,"切換到所選存檔").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Require(owner.SelectedSlot==1,"未切換至指定槽");
            await owner.ScanAsync(root,0);
            Command(owner,"存檔管理").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var record=Find<ComboBox>(owner).Single(c=>AutomationProperties.GetName(c)=="本槽備份紀錄");
            Require(record.SelectedItem is SlotSnapshot.BackupRecord { Status:"可核對還原" } &&
                record.Items.Count==Directory.GetDirectories(backups).Length,"備份歷史清單未選到當前版本");
            var beforePreview=SlotSnapshot.Open(root,0);
            await OpenAsync("核對並預覽還原");
            while (!Editor().IsEnabled) await Task.Delay(20,timeout.Token);
            Editor().UpdateLayout();
            var previewDisk=SlotSnapshot.Open(root,0);
            Require(previewDisk.Fingerprint==beforePreview.Fingerprint && new SaveFile(previewDisk.Data,0).ReadCargo(21102).Quantity==3,
                "歷史紀錄預覽期間存檔內容已改變");
            Require(Shows("將還原這個槽位"),"備份還原預覽未顯示還原範圍");
            await Click("確認還原整槽");
            await Click("完成");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            var previous=new SaveFile(SlotSnapshot.Open(root,0).Data,0);
            Require(previous.ReadCargo(21102).Quantity==0 && previous.ReadEquipment(31000).Quantity==2 &&
                SlotSnapshot.Open(root,1).Fingerprint==neighbor.Fingerprint,"還原紀錄目標或同槽前次編輯不符");
            Console.WriteLine("通過存檔搜尋、篩選保護、切換槽位及從當前版本備份預覽還原。");
            var beforeWeather=SlotSnapshot.Open(root,0);
            await OpenAsync("調整天氣");
            var weather=Find<ComboBox>(Editor()).Single(c=>AutomationProperties.GetName(c)=="目標天氣");
            weather.SelectedIndex=2;
            await Click("核對明細");
            Require(Shows("晴天 → 小雨") && SlotSnapshot.Open(root,0).Fingerprint==beforeWeather.Fingerprint,"天氣預覽不符");
            var weatherWrite=Editor();
            await Click("修改");
            Require(!weatherWrite.IsVisible,"寫回後應自動關閉");
            string weatherBackup=weatherWrite.Result?.BackupPath ?? throw new IOException("天氣未備份");
            new SaveFile(beforeWeather.Data,0).VerifyWeather(SlotSnapshot.Open(root,0).Data,4);
            await OpenAsync("調整天氣");
            await Editor().PreviewAsync(weatherBackup);
            await Click("確認還原整槽");
            await Click("完成");
            Require(SlotSnapshot.Open(root,0).Fingerprint==beforeWeather.Fingerprint &&
                SlotSnapshot.Open(root,1).Fingerprint==neighbor.Fingerprint,"天氣還原或對照槽不符");
            Console.WriteLine("通過航行總覽天氣預覽、寫回及備份還原。");
            var cloud=Path.Combine(work,"RoleEditor","userdata","42","remote","GameData");
            foreach (var folder in new[] {"PlayerData","PlayerDataHistory"})
            {
                var dest=Directory.CreateDirectory(Path.Combine(cloud,folder));
                foreach (var path in Directory.GetFiles(Path.Combine(root,folder)))
                    File.Copy(path,Path.Combine(dest.FullName,Path.GetFileName(path)));
            }
            File.Copy(Path.Combine(source,"PlayerData","2"),Path.Combine(cloud,"PlayerData","2"));
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            await owner.ScanAsync(cloud,0);
            owner.Navigate(0);
            Command(owner,"存檔管理").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
            var kind=Find<ComboBox>(owner).Single(c=>AutomationProperties.GetName(c)=="存檔類型");
            kind.SelectedItem="唯讀";
            Require(owner.Rows!.Items.Count==3 && owner.Rows.Items.Cast<object>().All(r=>r.ToString()!.Contains("雲端快取")),
                "雲端快取在索引完整時仍應列入唯讀篩選");
            kind.SelectedItem="自動";
            Require(owner.Rows.Items.Count==2 && owner.Rows.Items.Cast<object>().All(r=>r.ToString()!.Contains("自動存檔")),
                "唯讀狀態不應取代原有的自動類別");
            kind.SelectedItem="手動";
            Require(owner.Rows.Items.Count==1 && owner.Rows.Items[0].ToString()!.Contains("手動存檔 2"),
                "唯讀狀態不應取代原有的手動類別");
            Console.WriteLine("通過模擬雲端目錄的唯讀和自動存檔篩選。");

            foreach (string name in new[] { "2", "2.old" })
                File.Copy(Path.Combine(source, "PlayerData", name), Path.Combine(root, "PlayerData", name));
            await owner.ScanAsync(root, 2);
            owner.Navigate(0);
            var beforePrep = SlotSnapshot.Open(root, 2);
            int prepBackupCount = Directory.GetDirectories(backups).Length;
            await OpenAsync("出航整備");
            var options = Find<CheckBox>(Editor()).ToArray();
            Require(options.Length == 5 && options.All(b => b.IsChecked == false), "出航整備預設應全不勾選");
            await Click("全選可用項目");
            Require(options.Any(b => b.IsChecked == true) && options.All(b => b.IsChecked == b.IsEnabled),
                "出航整備全選應略過停用項目");
            await Click("取消全選");
            Require(options.All(b => b.IsChecked == false), "出航整備未清空勾選");
            await Click("全選可用項目");
            Require(Shows(" → ") && SlotSnapshot.Open(root, 2).Fingerprint == beforePrep.Fingerprint &&
                Directory.GetDirectories(backups).Length == prepBackupCount, "出航整備預覽缺少變化或已提前寫入");
            var prepWrite = Editor();
            Program.Capture(prepWrite, Path.Combine(work, "voyage-preparation.png"));
            await Click("修改");
            Require(!prepWrite.IsVisible && Directory.GetDirectories(backups).Length == prepBackupCount + 1,
                "整備應直接寫回並只備份一次");
            string prepBackup = prepWrite.Result?.BackupPath ?? throw new IOException("整備未備份");
            new SaveFile(beforePrep.Data, 2).VerifyPreparation(SlotSnapshot.Open(root, 2).Data, Preparation.All);
            await OpenAsync("出航整備");
            await Editor().PreviewAsync(prepBackup);
            await Click("確認還原整槽");
            await Click("完成");
            Require(SlotSnapshot.Open(root, 2).Fingerprint == beforePrep.Fingerprint &&
                SlotSnapshot.Open(root, 1).Fingerprint == neighbor.Fingerprint, "整備還原或對照槽不符");
            Console.WriteLine("通過出航整備勾選、取消、預覽、單次寫回與還原。");
        }
        finally { owner.ClearDraft(); owner.Close(); }
    }
}
