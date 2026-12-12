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
            Program.Capture(owner, Path.Combine(work, image + "-catalog.png"));
            await OpenAsync(command);
            Field("加入件數").Text = quantity.ToString();
            Program.Capture(Editor(), Path.Combine(work, image + "-editor.png"));
            await Click("預覽變更");
            Require(Shows(name) && Shows("#" + id) && Shows($"持有 0 → {quantity} 件"), group + " 預覽");
            await Click("返回編輯");
            await Click("取消");
            Require(SlotSnapshot.Open(root, 0).Fingerprint == snapshot.Fingerprint &&
                Directory.GetDirectories(backups).Length == count, group + " 取消後不得寫入或備份");

            await OpenAsync(command);
            Field("加入件數").Text = quantity.ToString();
            await Click("預覽變更");
            await Click("確認寫回");
            string backup = Editor().Result?.BackupPath ?? throw new IOException(group + " 入庫未建立備份。");
            Require(SlotSnapshot.ReadBackup(backup).Fingerprint == snapshot.Fingerprint, group + " 寫前備份");
            await Click("完成");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20, timeout.Token);
            Require(owner.SelectedSlot == 0 && owner.BagInfo!.Text.Contains($"持有 {quantity} 件") &&
                Equals(owner.Subcategory!.SelectedItem, subgroup), group + " 寫回後畫面重讀");
            var saved = new SaveFile(SlotSnapshot.Open(root, 0).Data, 0);
            Require(saved.ReadEquipment(31000) is { Quantity: 2, Worn: 0 } &&
                saved.ReadCargo(21102).Quantity == (id == 21102 ? 3 : 0) &&
                SlotSnapshot.Open(root, 1).Fingerprint == neighbor.Fingerprint, group + " 重讀、對照容器與相鄰槽");
        }

        try
        {
            await owner.ScanAsync(root, 0);
            owner.Navigate(1);
            await OpenAsync();
            await Click("預覽變更");
            Require(Shows("不需寫入或備份"), "無變更時停止");
            Field("身體").Text = "-1";
            await Click("預覽變更");
            Require(Shows("身體 請輸入"), "負值驗證");
            await Click("取消");
            Require(!Directory.Exists(backups), "取消前建立備份");

            await OpenAsync();
            await Click("五維至少 9999");
            Field("掌舵").Text = "９９";
            Field("目前值").Text = "300";
            Field("基礎值").Text = "500";
            Program.Capture(Editor(), Path.Combine(work, "role-editor.png"));
            await Click("預覽變更");
            Require(Shows(original[0].Name) && Shows("6,000 → 9,999") && Shows("3 → 99") &&
                Shows("探險體力目前值") && Shows("探險體力基礎值"), "預覽對象與各欄變化");
            Require(SlotSnapshot.Open(root, 0).Fingerprint == initial.Fingerprint && !Directory.Exists(backups),
                "預覽階段不得寫入");
            await Click("返回編輯");
            Require(Field("掌舵").Text == "９９", "返回編輯保留草稿");
            await Click("預覽變更");

            string history = Path.Combine(root, "PlayerDataHistory", "0");
            var other = initial.History!;
            other[^1] ^= 1;
            File.WriteAllBytes(history, other);
            try
            {
                await Click("確認寫回");
                Require(Editor().Result == null && Shows("草稿已保留") && !Directory.Exists(backups) &&
                    SlotSnapshot.Open(root, 0).Data.AsSpan().SequenceEqual(initial.Data) &&
                    File.ReadAllBytes(history).AsSpan().SequenceEqual(other), "共用索引變更後未攔截");
                await Click("返回編輯");
                Require(Field("掌舵").Text == "９９", "衝突後保留草稿");
            }
            finally { File.WriteAllBytes(history, initial.History!); }

            await Click("預覽變更");
            await Click("確認寫回");
            var backup = Editor().Result?.BackupPath ?? throw new IOException("未建立角色寫入備份。");
            var saved = SlotSnapshot.Open(root, 0);
            var roles = new SaveFile(saved.Data, 0).ReadRoles();
            Require(roles[0].Stats.Where(s => s.Id <= 5).All(s => s.Value == 9999) &&
                roles[0].Skills.Single(s => s.Id == 103).Value == 99 &&
                roles[0].Bars.Single(b => b.Id == 21) is { Current: 300, Base: 500 }, "修改後重讀");
            Require(roles[1].Stats.SequenceEqual(original[1].Stats) && roles[1].Skills.SequenceEqual(original[1].Skills) &&
                SlotSnapshot.ReadBackup(backup).Fingerprint == initial.Fingerprint &&
                SlotSnapshot.Open(root, 1).Fingerprint == neighbor.Fingerprint, "對照角色、寫前備份與相鄰槽位");
            await Click("完成");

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
            Console.WriteLine("通過角色介面預覽、取消、索引衝突、寫回、重開、備份與還原。");

            owner.Navigate(2);
            await AddItem("船員裝備", "武器", "加入船員背包", 31000, "匕首", 2, "equipment");
            await AddItem("交易貨品", "食品", "加入艦隊貨艙", 21102, "小麥", 3, "cargo");
            Console.WriteLine("通過船員裝備與交易貨品分類、細類、取消、入庫與重讀。");
        }
        finally { owner.Close(); }
    }
}
