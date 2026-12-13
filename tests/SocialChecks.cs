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
            foreach (string name in new[] { "0", "0.old", "1", "1.old", "2", "2.old", "4", "4.old", "7" })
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
        void CheckSharedExperience(Window editor)
        {
            Check(!Find<TextBox>(editor).Any(t => AutomationProperties.GetName(t) is "經驗" or "艦隊歷練") &&
                Find<TextBlock>(editor).Any(t => t.Text.Contains("航行總覽 → 補給與歷練")),
                "角色成長頁應指向共用的艦隊歷練，不應提供個人經驗輸入");
        }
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
            category.SelectedItem = "酒館侍女";
            Check(owner.Rows!.Items.Count == 1 && Menu("人物所屬港口").SelectedItem?.ToString()?.Contains("咖啡館") == true,
                "港口跳轉、在地稱呼或酒館分類");
            var gift = await Open("準備送禮");
            Check(Find<TextBlock>(gift).Any(t => t.Text.Contains("#306")) &&
                SlotSnapshot.Open(root, 0).Fingerprint == original.Fingerprint, "未從酒館頁帶入同一名侍女");
            await Click(gift, "取消");
            var pub = await Open("編輯好感度");
            await Preview(pub, "目標好感度", "52");
            var stageButtons = new[] { "設為階段一", "設為階段二", "設為階段三" };
            var stageValues = new[] { "50", "250", "650" };
            for (int i = 0; i < stageButtons.Length; i++)
            {
                Check(Command(pub, stageButtons[i]).ToolTip is string hint && hint.Contains(stageValues[i]),
                    "好感階段缺少對應的提示");
                await Click(pub, stageButtons[i]);
                Check(Field(pub, "目標好感度").Text == stageValues[i], "好感階段填入錯誤");
            }
            await Click(pub, stageButtons[1]);
            await Click(pub, "預覽變更");
            Check(Find<TextBlock>(pub).Any(t => t.Text.Contains("好感度　0 → 250") &&
                t.Text.Contains("尚未完成階段任務（保留）")) && SlotSnapshot.Open(root, 0).Fingerprint == original.Fingerprint,
                "階段預覽未顯示目標值和原任務狀態，或預覽提前寫回");
            await Click(pub, "返回編輯");
            var backup = await Commit(pub, original);
            Check(new SaveFile(SlotSnapshot.Open(root, 0).Data, 0).ReadContacts().Single(c => c.Port == 145)
                is { Favor: 250, CompletedStages: 0 }, "好感階段寫回錯誤或改動任務狀態");
            var restore = await Open("編輯好感度");
            await restore.PreviewAsync(backup);
            await Click(restore, "確認還原整槽");
            await Click(restore, "完成");
            Check(SlotSnapshot.Open(root, 0).Fingerprint == original.Fingerprint, "好感備份還原不符");
            Console.WriteLine("通過酒館侍女分類、直接準備送禮、三階段捷徑、保留任務的預覽寫回及還原。");

            Menu("人物所屬港口").SelectedIndex = 0;
            foreach (var (group, count, field, value) in new[] {
                ("已雇用船員", 3, "身體", "367"), ("招募名冊", 299, "掌舵", "77") })
            {
                Menu("人物分類").SelectedItem = group;
                Check(owner.Rows!.Items.Count == count, group + " 名冊數量");
                Check(owner.Rows.SelectedItem==null,"切換名冊不得自動選取其他人");
                owner.Rows.SelectedIndex=0;
                if (group == "招募名冊")
                    Check(!Find<Button>(owner).Any(b => b.IsVisible && Equals(b.Content, "艙室派任")), "未雇用船員不得派任");
                var crew = await Open("編輯船員數值");
                await Preview(crew, field, value);
                await Click(crew, "取消");
                Check(SlotSnapshot.Open(root, 0).Fingerprint == original.Fingerprint, group + " 取消後仍寫入");
            }

            owner.Navigate(1);
            owner.People!.SelectedIndex = 0;
            var initial = await Open("編輯角色數值");
            Find<Expander>(initial).Single().IsExpanded = true;
            initial.UpdateLayout();
            CheckSharedExperience(initial);
            Check(!Field(initial, "角色等級").IsEnabled && Field(initial, "技能點").Text == "0",
                "初始角色應保護主角等級並可輸入技能點");
            Field(initial, "技能點").Text = "7";
            await Click(initial, "預覽變更");
            Check(Find<TextBlock>(initial).Any(t => t.Text.Contains("技能點　未記錄（補建欄位） → 7")),
                "技能點預覽應區分省略與已寫入的零");
            await Click(initial, "返回編輯");
            var pointsBackup = await Commit(initial, original);
            var updated = new SaveFile(SlotSnapshot.Open(root, 0).Data, 0);
            Check(updated.ReadGrowth(updated.Hero).SkillPoints == 7 &&
                updated.FleetExperience == new SaveFile(original.Data, 0).FleetExperience, "技能點補建後回讀不符或艦隊歷練變動");
            var undo = await Open("編輯角色數值");
            await undo.PreviewAsync(pointsBackup);
            await Click(undo, "確認還原整槽");
            await Click(undo, "完成");
            Check(SlotSnapshot.Open(root, 0).Fingerprint == original.Fingerprint, "技能點補建還原不符");

            var levelEditor=await Open("編輯角色數值");
            Find<Expander>(levelEditor).Single().IsExpanded=true;
            levelEditor.UpdateLayout();
            var sync=Find<CheckBox>(levelEditor).Single(b=>Equals(b.Content,"同步修改主角等級與讀檔選單"));
            sync.IsChecked=true;
            Check(Field(levelEditor,"角色等級").IsEnabled,"未能啟用主角等級");
            Field(levelEditor,"角色等級").Text="24";
            sync.IsChecked=false;
            Check(!Field(levelEditor,"角色等級").IsEnabled && Field(levelEditor,"角色等級").Text=="1",
                "取消同步沒有恢復原等級");
            sync.IsChecked=true;
            Field(levelEditor,"角色等級").Text="24";
            await Click(levelEditor,"預覽變更");
            Check(Find<TextBlock>(levelEditor).Any(t=>t.Text.Contains("共用索引　存檔 0 主角等級 1 → 24")) &&
                SlotSnapshot.Open(root,0).Fingerprint==original.Fingerprint,"預覽同步等級");
            await Click(levelEditor,"確認寫回");
            string levelBackup=levelEditor.Result?.BackupPath ?? throw new IOException("等級未備份");
            await Click(levelEditor,"完成");
            Check(new SlotRow(root,0) is { Index:not null, File.Level:24 } &&
                new SlotRow(root,1).Index!=null && SlotSnapshot.Open(root,1).Data.SequenceEqual(neighbor.Data),
                "主角等級未同步或其他槽受影響");
            var undoLevel=await Open("編輯角色數值");
            await undoLevel.PreviewAsync(levelBackup);
            await Click(undoLevel,"確認還原整槽");
            await Click(undoLevel,"完成");
            Check(SlotSnapshot.Open(root,0).Fingerprint==original.Fingerprint &&
                SlotSnapshot.Open(root,1).Fingerprint==neighbor.Fingerprint,"主角等級還原主檔與共用索引");
            Console.WriteLine("通過同步主角等級選項、取消、雙檔預覽、寫回、鄰槽與還原。");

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
            var sourceFile = new SaveFile(before.Data, 7);
            var person = sourceFile.ReadRoles()[1];
            owner.People.SelectedIndex = 1;
            var companion = await Open("編輯角色數值");
            Find<Expander>(companion).Single().IsExpanded = true;
            companion.UpdateLayout();
            CheckSharedExperience(companion);
            Check(Field(companion, "角色等級").IsEnabled, "同伴等級無法編輯");
            Field(companion, "技能點").Text = "12";
            await Preview(companion, "角色等級", "43");
            await Commit(companion, before);
            var after = new SaveFile(SlotSnapshot.Open(root, 7).Data, 7);
            Check(after.ReadRoles().Single(r => r.Id == person.Id).Level == 43 &&
                after.ReadGrowth(person.Id).SkillPoints == 12 && after.FleetExperience == sourceFile.FleetExperience,
                "同伴成長寫回錯誤或艦隊歷練變動");
            Console.WriteLine("通過酒館好感寫回與還原、船員名冊篩選與取消、技能點補建與還原、主角等級保護和同伴成長寫回。");

            owner.Width = 960;
            owner.Height = 620;
            await owner.ScanAsync(root, 4);
            owner.Navigate(1);
            var gearBefore = SlotSnapshot.Open(root, 4);
            var gearSource = new SaveFile(gearBefore.Data, 4);
            int index = Array.FindIndex(gearSource.ReadRoles(), r => r.Id == 131);
            owner.People!.SelectedIndex = index;
            await Idle();
            var gearCommand = Command(owner, "換裝");
            Check(gearCommand.TranslatePoint(new Point(gearCommand.ActualWidth, 0),owner.Viewport).X <= owner.Viewport.ActualWidth,
                "最小視窗須完整顯示換裝");
            RadioButton Slot(Window w,int number) => Find<RadioButton>(w).Single(b =>
                AutomationProperties.GetName(b) == $"裝備欄 {number}");
            var dialog = await Open("換裝");
            Check(Slot(dialog,3).IsChecked == true && !Command(dialog,"卸下此欄").IsEnabled, "空欄不得卸下");
            Slot(dialog,1).IsChecked = true;
            var items = Find<ListBox>(dialog).Single(b => AutomationProperties.GetName(b) == "未穿戴裝備");
            Check(!items.IsEnabled && !Command(dialog,"卸下此欄").IsEnabled, "航海家之戒應受保護");
            Slot(dialog,2).IsChecked = true;
            Find<ComboBox>(dialog).Single(c => AutomationProperties.GetName(c) == "換裝分類").SelectedItem = "武器";
            Field(dialog,"搜尋換裝").Text = "＃３１００５";
            Check(items.IsEnabled && items.Items.Count == 2, "篩選只列出兩件未穿戴的同款裝備");
            var desired = gearSource.ReadRoleEquipment().Where(g => g.Id == 31005 && g.Owner == 0).Max(g => g.Guid);
            items.SelectedItem = items.Items.Cast<ListBoxItem>().Single(b => AutomationProperties.GetName(b) == $"裝備實例 {desired}");
            await Click(dialog,"預覽變更");
            Check(Find<TextBlock>(dialog).Any(t => t.Text.Contains("第 2 欄") && t.Text.Contains("#31000") &&
                t.Text.Contains(desired.ToString())), "換裝預覽遺漏原裝備或新實例");
            await Click(dialog,"返回編輯");
            Check(items.SelectedItem != null && SlotSnapshot.Open(root,4).Fingerprint == gearBefore.Fingerprint, "換裝草稿或原檔");
            var gearBackup = await Commit(dialog,gearBefore);
            SaveFile GearSave() => new(SlotSnapshot.Open(root,4).Data,4);
            Check(owner.People!.SelectedIndex == index &&
                GearSave().ReadRoleEquipment().Single(g => g.Guid == desired) is { Owner:131, Slot:1 }, "換裝寫回或重選角色");
            var unload = await Open("換裝");
            Slot(unload,2).IsChecked = true;
            await Click(unload,"卸下此欄");
            await Click(unload,"預覽變更");
            Check(Find<TextBlock>(unload).Any(t => t.Text.Contains("卸下") && t.Text.Contains("→ 空欄")), "卸下預覽");
            await Click(unload,"返回編輯");
            await Click(unload,"取消");
            Check(GearSave().ReadRoleEquipment().Single(g => g.Guid == desired).Owner == 131, "取消仍卸下裝備");
            var undoGear = await Open("換裝");
            await undoGear.PreviewAsync(gearBackup);
            await Click(undoGear,"確認還原整槽");
            await Click(undoGear,"完成");
            Check(SlotSnapshot.Open(root,4).Fingerprint == gearBefore.Fingerprint &&
                SlotSnapshot.Open(root,1).Fingerprint == neighbor.Fingerprint, "裝備整槽還原與對照槽位");
            Console.WriteLine("通過四格換裝、同款篩選、指定實例、卸下預覽與取消、角色重選及整槽還原。");

            await owner.ScanAsync(root, 2);
            owner.Navigate(8);
            Menu("人物分類").SelectedItem = "已雇用船員";
            owner.Filter!.Text = "#6149";
            await Idle();
            var assign = Command(owner, "艙室派任");
            Check(owner.Rows!.Items.Count == 1 && assign.IsEnabled &&
                assign.TranslatePoint(new Point(0, assign.ActualHeight), owner.Viewport).Y <= owner.Viewport.ActualHeight,
                "最小視窗須可選擇已雇用船員及操作艙室派任");
            SlotSnapshot Snapshot() => SlotSnapshot.Open(root, 2);
            CrewPost? Current(int id)
            {
                var save = new SaveFile(Snapshot().Data, 2);
                return save.ReadCrewAssignment(save.ReadSeamen().Single(s => s.Id == id && s.Employed)).Current;
            }
            ComboBox Operations(Window w) => Find<ComboBox>(w).Single(b => AutomationProperties.GetName(b) == "派任操作");
            var originalCrew = Snapshot();
            var first = Current(6149) ?? throw new InvalidDataException("第 2 槽缺少船員 #6149 的派任樣本");
            var second = Current(6258) ?? throw new InvalidDataException("第 2 槽缺少船員 #6258 的派任樣本");
            var witness = Current(6008) ?? throw new InvalidDataException("第 2 槽缺少船員 #6008 的對照樣本");
            var exchange = await Open("艙室派任");
            var choices = Operations(exchange);
            Check(choices.SelectedIndex == 0, "不得自動選定交換對象");
            await Click(exchange, "預覽變更");
            Check(Find<TextBlock>(exchange).Any(t => t.Text.Contains("請先選擇派任操作")), "未選操作仍可預覽");
            string swap = choices.Items.Cast<string>().Single(s => s.Contains("#6258"));
            choices.SelectedItem = swap;
            await Click(exchange, "預覽變更");
            Check(Find<TextBlock>(exchange).Any(t => t.Text.Contains("#6149") && t.Text.Contains("#6258") &&
                t.Text.Count(c => c == '→') == 2), "交換預覽須列出雙方及各自去向");
            await Click(exchange, "返回編輯");
            Check(Equals(Operations(exchange).SelectedItem, swap), "返回編輯後派任選擇遺失");
            await Click(exchange, "取消");
            Check(Snapshot().Fingerprint == originalCrew.Fingerprint, "取消派任仍修改存檔");
            exchange = await Open("艙室派任");
            Operations(exchange).SelectedItem = swap;
            var swapBackup = await Commit(exchange, originalCrew);
            Check(Current(6149)?.Guid == second.Guid && Current(6258)?.Guid == first.Guid &&
                Current(6008) == witness && owner.Filter!.Text == "#6149", "派任交換或原船員重選失敗");

            var remove = await Open("艙室派任");
            var removeOptions = Operations(remove);
            removeOptions.SelectedItem = removeOptions.Items.Cast<string>().Single(s => s.StartsWith("撤任"));
            await Commit(remove, Snapshot());
            Check(Current(6149) == null && Current(6258)?.Guid == first.Guid && Current(6008) == witness, "撤任未保留雇用或連動其他船員");
            var reassign = await Open("艙室派任");
            var openings = Operations(reassign);
            Check(!openings.Items.Cast<string>().Any(s => s.StartsWith("交換") || s.StartsWith("撤任")), "待命船員不能交換或重複撤任");
            openings.SelectedItem = openings.Items.Cast<string>().Single(s => s.Contains($"第 {second.Position} 艙") && s.Contains("空位"));
            await Commit(reassign, Snapshot());
            Check(Current(6149)?.Guid == second.Guid && Current(6008) == witness, "待命船員無法派回原艙室");
            var reset = await Open("艙室派任");
            await reset.PreviewAsync(swapBackup);
            await Click(reset, "確認還原整槽");
            await Click(reset, "完成");
            Check(Snapshot().Fingerprint == originalCrew.Fingerprint && SlotSnapshot.Open(root, 1).Fingerprint == neighbor.Fingerprint,
                "派任整槽還原或對照槽位有差異");
            Console.WriteLine("通過旗艦派任介面保護、預覽與取消、互換、撤任、待命派回、對照船員及整槽還原。");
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
        Check(pub.CompletedStages == 0 && DiscoveryCatalog.Current.TavernThresholds.SequenceEqual([50, 250, 650]),
            "同版好感階段門檻或未互動的任務階段錯誤");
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
        var lateContacts = late.ReadContacts();
        var first = lateContacts.Single(c => c.Id == 303);
        Check(first.CompletedStages == 1 && lateContacts.Single(c => c.Id == 308).CompletedStages == 2 &&
            lateContacts.Single(c => c.Id == 301).CompletedStages == 3, "未從存檔辨認三種完成階段");
        var staged = new SaveFile(late.WithFavor(first, 650), 7);
        Check(staged.ReadContacts().SequenceEqual(lateContacts.Select(c => c == first ? c with { Favor = 650 } : c)),
            "改為最高好感時影響既有完成階段或其他侍女");
        Reject(() => late.WithFavor(first with { CompletedStages = 2 }, 650), "過期的階段任務紀錄");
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
