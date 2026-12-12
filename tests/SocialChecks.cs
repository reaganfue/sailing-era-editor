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

internal static class SocialChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("酒館與船員驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截酒館或船員異常，" + reason);
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T item) yield return item;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    internal static async Task RunUiAsync(string source, string work)
    {
        string root = Path.Combine(work, "SocialEditor", "GameData");
        foreach (var sub in new[] { "PlayerData", "PlayerDataHistory" })
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, sub)).FullName;
            foreach (string name in new[] { "0", "0.old", "1", "1.old", "7" })
            {
                string path = Path.Combine(source, sub, name);
                if (File.Exists(path)) File.Copy(path, Path.Combine(dir, name));
            }
        }
        var original = SlotSnapshot.Open(root, 0);
        var neighbor = SlotSnapshot.Open(root, 1);
        var owner = new BridgeWindow(false, root)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000,
            ShowInTaskbar = false, ShowActivated = false
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task Idle() => owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
        Button Command(Window w, string name) => Find<Button>(w).Single(b => b.IsVisible && Equals(b.Content, name));
        ComboBox Menu(string name) => Find<ComboBox>(owner).Single(b => AutomationProperties.GetName(b) == name);
        async Task<BridgeWindow.SaveEditor> Open(string command)
        {
            await Idle();
            owner.UpdateLayout();
            var peer = new ButtonAutomationPeer(Command(owner, command));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w => w.IsVisible))
                await Task.Delay(20, timeout.Token);
            await Idle();
            return owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w => w.IsVisible);
        }
        TextBox Field(Window w, string name) => Find<TextBox>(w).Single(b => AutomationProperties.GetName(b) == name);
        async Task Click(Window w, string label)
        {
            var button = Command(w, label);
            Check(button.IsEnabled, label + " 無法使用");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (w.IsVisible && !w.IsEnabled) await Task.Delay(20, timeout.Token);
            await Idle();
            while (!w.IsVisible && !owner.SlotChoice.IsEnabled) await Task.Delay(20, timeout.Token);
        }
        async Task Preview(Window dialog, string field, string value)
        {
            Field(dialog, field).Text = value;
            await Click(dialog, "預覽變更");
            Check(Find<TextBlock>(dialog).Any(t => t.Text.Contains("→ " + value)), field + " 未顯示預覽值");
            await Click(dialog, "返回編輯");
            Check(Field(dialog, field).Text == value, field + " 草稿未保留");
        }
        async Task<string> Commit(BridgeWindow.SaveEditor dialog, SlotSnapshot before)
        {
            await Click(dialog, "預覽變更");
            await Click(dialog, "確認寫回");
            var backup = dialog.Result?.BackupPath ?? throw new IOException("人物寫回未建立備份。");
            Check(SlotSnapshot.ReadBackup(backup).Fingerprint == before.Fingerprint, "寫入前備份不符");
            await Click(dialog, "完成");
            var snapshot = SlotSnapshot.Open(root, before.Slot);
            _ = SlotIndex.Read(snapshot.History, new SaveFile(snapshot.Data, before.Slot));
            Check(owner.SelectedSlot == before.Slot && SlotSnapshot.Open(root, 1).Fingerprint == neighbor.Fingerprint,
                "重掃選錯槽位，或共用索引、相鄰槽位遭改動");
            return backup;
        }
        owner.Show();
        try
        {
            await owner.ScanAsync(root, 0);
            owner.Navigate(8, 145);
            await Idle();
            var category = Menu("人物分類");
            category.SelectedItem = "酒館人物";
            Check(owner.Rows!.Items.Count == 1 && Menu("人物所屬港口").SelectedItem?.ToString()?.Contains("咖啡館") == true,
                "港口跳轉、在地稱呼或酒館分類");
            var pub = await Open("編輯好感度");
            await Preview(pub, "目標好感度", "52");
            var backup = await Commit(pub, original);
            Check(new SaveFile(SlotSnapshot.Open(root, 0).Data, 0).ReadContacts().Single(c => c.Port == 145).Favor == 52,
                "好感寫回錯誤");
            var restore = await Open("編輯好感度");
            await restore.PreviewAsync(backup);
            await Click(restore, "確認還原整槽");
            await Click(restore, "完成");
            Check(SlotSnapshot.Open(root, 0).Fingerprint == original.Fingerprint, "好感備份還原不符");

            Menu("人物所屬港口").SelectedIndex = 0;
            foreach (var (group, count, field, value) in new[] {
                ("已雇用船員", 3, "身體", "367"), ("招募名冊", 299, "掌舵", "77") })
            {
                Menu("人物分類").SelectedItem = group;
                Check(owner.Rows!.Items.Count == count, group + " 名冊數量");
                Check(owner.Rows.SelectedItem==null,"切換名冊不得自動選取其他人");
                owner.Rows.SelectedIndex=0;
                var crew = await Open("編輯船員數值");
                await Preview(crew, field, value);
                await Click(crew, "取消");
                Check(SlotSnapshot.Open(root, 0).Fingerprint == original.Fingerprint, group + " 取消後仍寫入");
            }

            await owner.ScanAsync(root, 7);
            owner.Navigate(1);
            owner.People!.SelectedIndex = 0;
            var hero = await Open("編輯角色數值");
            Find<Expander>(hero).Single().IsExpanded = true;
            hero.UpdateLayout();
            Check(!Field(hero, "角色等級").IsEnabled, "主角等級未保護");
            await Preview(hero, "幸運", "52");
            await Click(hero, "取消");
            var before = SlotSnapshot.Open(root, 7);
            var person = new SaveFile(before.Data, 7).ReadRoles()[1];
            owner.People.SelectedIndex = 1;
            var companion = await Open("編輯角色數值");
            Find<Expander>(companion).Single().IsExpanded = true;
            companion.UpdateLayout();
            Check(Field(companion, "角色等級").IsEnabled, "同伴等級無法編輯");
            Field(companion, "技能點").Text = "12";
            await Preview(companion, "角色等級", "43");
            await Commit(companion, before);
            var after = new SaveFile(SlotSnapshot.Open(root, 7).Data, 7);
            Check(after.ReadRoles().Single(r => r.Id == person.Id).Level == 43 &&
                after.ReadGrowth(person.Id).SkillPoints == 12, "同伴成長寫回錯誤");
            Console.WriteLine("通過酒館好感寫回與還原、船員名冊篩選與取消、主角等級保護和同伴成長寫回。");
        }
        finally { owner.Close(); }
    }

    internal static void Run(string root)
    {
        int files = 0, contacts = 0, people = 0, hired = 0;
        for (int slot = 0; slot < 8; slot++)
        foreach (string suffix in new[] { "", ".old" })
        {
            string path = Path.Combine(root, "PlayerData", slot + suffix);
            if (!File.Exists(path)) continue;
            var bytes = File.ReadAllBytes(path);
            var file = new SaveFile(bytes, slot);
            var list = file.ReadContacts();
            var crew = file.ReadSeamen();
            var ports = file.ReadPortValues().Select(x => x.Id).ToHashSet();
            Check(list.Length == 20 && list.All(p => ports.Contains(p.Port) && p.Favor >= 0 && p.Limit >= p.Favor &&
                WorldPorts.Locations[p.Port].Pub != "-"), "酒館人物及港口對照");
            Check(crew.All(s => ports.Contains(s.Port) && s.Id is >= 6001 and <= 6314) &&
                !crew.Select(s => s.Id).Intersect(file.ReadRoles().Select(r => r.Id)).Any(), "船員名冊與在隊角色");
            foreach (var person in crew.Where(s => s.Employed).Append(crew.First(s => !s.Employed)))
            {
                var values = file.ReadSeamanValues(person);
                Check(values.Count(v => v.Kind == RoleValue.Stat) == 5 && values.Count(v => v.Kind == RoleValue.Skill) == 20,
                    "已雇用及未雇用船員的五維與技能");
            }
            files++;
            contacts += list.Length;
            people += crew.Length;
            hired += crew.Count(s => s.Employed);
        }
        Check(files == 15 && people == 4526 && contacts == 300 && hired == 36, "隔離樣本數量或狀態不符");

        byte[] source = File.ReadAllBytes(Path.Combine(root, "PlayerData", "0"));
        var current = new SaveFile(source, 0);
        var before = current.ReadContacts();
        var pub = before.First(c => c.Favor == 0);
        Check(current.WithFavor(pub, 0).AsSpan().SequenceEqual(source), "無變更重寫好感");
        var changed = new SaveFile(current.WithFavor(pub, 1), 0);
        var changedPub = pub with { Favor = 1 };
        Check(changed.ReadContacts().SequenceEqual(before.Select(p => p == pub ? changedPub : p)), "首次好感變更影響其他人物");
        var limit = new SaveFile(changed.WithFavor(changedPub, pub.Limit), 0);
        Check(limit.ReadContacts().Contains(pub with { Favor = pub.Limit }), "補建好感欄位後再次修改");
        Reject(() => changed.WithFavor(pub, 10), "過期的人物紀錄");
        Reject(() => current.WithFavor(pub, -1), "負好感");
        Reject(() => current.WithFavor(pub, pub.Limit + 1), "超出當前上限");
        Reject(() => current.WithFavor(pub with { Port = 0 }, 5), "錯誤港口");

        var late = new SaveFile(File.ReadAllBytes(Path.Combine(root, "PlayerData", "7")), 7);
        var visited = late.ReadContacts().First(p => p.Favor > 0 && p.ClueMonth > 0);
        var lowered = new SaveFile(late.WithFavor(visited, 0), 7);
        Check(lowered.ReadContacts().Contains(visited with { Favor = 0 }), "已有互動的好感歸零且保留線索月份");

        var members = current.ReadSeamen();
        var employee = members.First(s => s.Employed);
        var candidate = members.First(s => !s.Employed);
        var unchanged = current.ReadSeamanValues(candidate);
        Check(current.WithSeamanChanges(candidate, unchanged).AsSpan().SequenceEqual(source), "無變更重寫船員");
        RoleChange[] edits = [new(RoleValue.Stat, 1, 231), new(RoleValue.Skill, 103, 37)];
        var after = new SaveFile(limit.WithSeamanChanges(employee, edits), 0);
        var valuesAfter = after.ReadSeamanValues(employee);
        Check(edits.All(valuesAfter.Contains) && unchanged.SequenceEqual(after.ReadSeamanValues(candidate)) &&
            after.ReadContacts().SequenceEqual(limit.ReadContacts()), "雇員變更、未雇用船員或酒館人物對照");
        var both = new SaveFile(after.WithSeamanChanges(candidate, [new(RoleValue.Skill, 104, 77)]), 0);
        Check(both.ReadSeamanValues(candidate).Single(v => v.Id == 104).Value == 77 &&
            both.ReadSeamanValues(employee).SequenceEqual(valuesAfter) && members.SequenceEqual(both.ReadSeamen()),
            "招募名冊改動影響既有雇員或雇用狀態");
        Reject(() => current.WithSeamanChanges(employee with { Employed = false }, edits), "失效的雇用狀態");
        Reject(() => current.WithSeamanChanges(employee, [edits[0], edits[0]]), "重複指定船員欄位");
        Reject(() => current.WithSeamanChanges(employee, [new(RoleValue.Stat, 6, 2)]), "未開放的幸運值");
        Reject(() => current.WithSeamanChanges(employee, [new(RoleValue.Skill, 103, -1)]), "負技能");
        Reject(() => current.VerifySeamanChanges(current.WithFavor(pub, 1), employee, edits), "跨人物類別誤寫");
        Console.WriteLine($"通過 {files} 份隔離檔、{contacts} 筆好感與 {people} 筆船員紀錄（含 {hired} 筆已雇用）的讀寫、對照與錯誤攔截。");
    }
}
