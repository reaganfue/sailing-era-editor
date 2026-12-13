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

internal static class FleetEditorChecks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("船艦介面驗收失敗，" + reason);
    }

    private static HashSet<int> CheckImages()
    {
        var types = FleetCatalog.Types.Values.ToLookup(t => t.ModelId);
        var models = types.Select(group => group.Key).ToArray();
        Require(FleetCatalog.Types.Count == 206 && models.Length == 23 && types[350].Any(t => t.Id == 360),
            "206 款船型、23 個模型及維京長船");
        var decoded = new HashSet<int>();
        foreach (int id in models)
        {
            ShipImages image;
            try { image = ShipImages.Load(id); }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                Console.WriteLine($"未執行船圖 #{id} 解碼，缺少本機遊戲檔案。");
                continue;
            }
            Require(image.Places.All(p => p.X >= 0 && p.Y >= 0 && p.X < image.Picture.PixelWidth &&
                p.Y < image.Picture.PixelHeight), $"模型 #{id} 的位置超出圖片");
            if (id == 350) Require(image.Places.Length == 10 && image.DeckCount == 4, "模型 #350 的艙位數");
            foreach (var type in types[id])
                Require(image.Places.Length == type.CabinCount + 1 && image.DeckCount == type.DeckCount,
                    $"船型 #{type.Id} 的艙室、甲板和船首像數量");
            decoded.Add(id);
        }
        Console.WriteLine($"船圖解碼及位置核對 {decoded.Count} / {models.Length} 款。");
        var parts = FleetCatalog.Cabins.Keys.Where(id => id > 102).Concat(FleetCatalog.Figureheads.Keys)
            .Union(ShipGearCatalog.Items.Keys).ToArray();
        int available = 0;
        foreach (int id in parts)
        {
            try
            {
                var image = ShipImages.Icon(id);
                Require(image.PixelWidth > 0 && image.PixelHeight > 0, $"裝潢圖示 #{id}");
                available++;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                Console.WriteLine($"未執行裝潢圖示 #{id} 解碼，缺少本機遊戲檔案。");
            }
        }
        Console.WriteLine($"艙室、船首像與其他船裝圖示 {available} / {parts.Length} 款。");
        return decoded;
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T element && element.IsVisible) yield return element;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    private static Button Command(Window window, string label) =>
        Find<Button>(window).Single(b => AutomationProperties.GetName(b) == label || Equals(b.Content, label));

    internal static async Task Run(string source, string work)
    {
        if (Game.Build() != Game.Supported)
        {
            Console.WriteLine("未執行船圖與船艦介面驗收，找不到對應版本的遊戲。");
            return;
        }
        var models = CheckImages();
        string root = Path.Combine(work, "FleetEditor", "GameData");
        foreach (string sub in new[] { "PlayerData", "PlayerDataHistory" })
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, sub)).FullName;
            foreach (string name in new[] { "0", "0.old", "1", "1.old" })
            {
                string path = Path.Combine(source, sub, name);
                if (File.Exists(path)) File.Copy(path, Path.Combine(dir, name));
            }
        }
        var current = SlotSnapshot.Open(root, 0);
        var initial = current;
        var backups = new Stack<string>();
        var neighbor = SlotSnapshot.Open(root, 1);
        var fleet = new SaveFile(current.Data, 0).ReadFleet();
        Require(fleet[0] is { Flagship: true, ShipId: 1005, Type.Family: "蓋倫帆船" } &&
            fleet[0].Cabins[7].Id == 104 && fleet[0].Cabins[8].Id == 117 && fleet[2].ShipId == 210 &&
            fleet[3].ShipId == 210 && fleet[2].Guid != fleet[3].Guid, "旗艦、艙位與同型船樣本");
        var owner = new BridgeWindow(false, root)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000,
            ShowInTaskbar = false, ShowActivated = false
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task Idle() => owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
        BridgeWindow.SaveEditor? Dialog() => owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>()
            .SingleOrDefault(w => w.IsVisible);
        async Task<BridgeWindow.SaveEditor> Open(string label)
        {
            await Idle();
            owner.UpdateLayout();
            var button = Command(owner, label);
            Require(button.IsEnabled, label + " 應可操作");
            var peer = new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (Dialog() == null) await Task.Delay(20, timeout.Token);
            await Idle();
            return Dialog()!;
        }

        async Task Change<T>(string command, string field, Func<T, int> id, int before, int after,
            string target, int index, string screenshot)
        {
            bool fallback = (command is "第 9 艙" or "船首像") && !models.Contains(fleet[index].Type.ModelId);
            var editor = await Open(fallback ? "編輯船艦" : command);
            ComboBox Menu(string name) => Find<ComboBox>(editor).Single(b => AutomationProperties.GetName(b) == name);
            if (fallback)
            {
                Console.WriteLine($"未執行船圖「{command}」點選，改用船艦位置清單檢查。");
                Menu("船艦位置").SelectedIndex = command == "船首像" ? 0 : 9;
                await Idle();
            }
            if (command == "第 9 艙")
            {
                var places = Menu("船艦位置");
                Require(places.SelectedIndex == 9, "點選船圖後應定位至第 9 艙");
                places.SelectedIndex = 8;
                await Idle();
                var locked = Menu("艙室類型");
                Require(!locked.IsEnabled && locked.SelectedItem is CabinType { Id: 104 }, "第 8 艙副官室應鎖定");
                places.SelectedIndex = 9;
                await Idle();
            }
            if (command == "更換船型" && after == 180)
            {
                var family = Menu("船系篩選");
                var types=Menu(field);
                var save = new SaveFile(current.Data,current.Slot);
                var selectedShip = save.ReadFleet()[index];
                var replaceable = save.ReadShipModelChoices(selectedShip.Guid).Types;
                var vetted = replaceable.Prepend(selectedShip.Type).ToArray();
                void CheckFilter(Func<ShipType,bool> matches,string reason)
                {
                    var expected=vetted.Where(matches).Select(t=>t.Id).Order().ToArray();
                    Require(types.Items.Cast<ShipType>().Select(t=>t.Id).Order().SequenceEqual(expected),reason);
                    Require(expected.Contains(before) ? types.SelectedItem is ShipType selected && selected.Id==before :
                        types.SelectedIndex==-1,reason+"，篩選不得自動換型");
                }
                Require(family.IsEnabled && family.SelectedIndex==0 &&
                    family.Items.Cast<string>().Skip(1).Order().SequenceEqual(replaceable.Select(t=>t.RefitGroup).Distinct().Order()) &&
                    !family.Items.Contains("安宅船") && !family.Items.Contains("混合船"),
                    "只顯示有可換款式的船系，排除安宅船及混合用途篩選");
                CheckFilter(_=>true,"目前船型與全部可換入船型");
                types.IsDropDownOpen=true;
                await Idle();
                Require(FleetCatalog.Types[1005].Description.Contains('\n') &&
                    FleetCatalog.Types[1005].Description!=FleetCatalog.Types[180].Description,
                    "北回歸線與蓋倫帆船的原版說明及換行");
                foreach (var type in types.Items.Cast<ShipType>())
                {
                    var container=types.ItemContainerGenerator.ContainerFromItem(type) as ComboBoxItem;
                    Require(container?.ToolTip is string tip && tip==type.Tip &&
                        tip.Contains("基礎縱帆") && tip.Contains("基礎橫帆") &&
                        (type.DescriptionOffset==0 || tip.Contains(type.Description)),
                        $"型號 #{type.Id} 的懸停說明與本機資料一致");
                }
                types.IsDropDownOpen=false;
                foreach (string group in new[] {"特殊船","風帆戰列艦","蓋倫帆船"})
                {
                    family.SelectedItem=group;
                    await Idle();
                    CheckFilter(t=>t.RefitGroup==group,group+"篩選");
                }
                family.SelectedIndex=0;
                await Idle();
                CheckFilter(_=>true,"清除船系並復原原型號");
            }
            var choice = Menu(field);
            Require(choice.IsEnabled && choice.SelectedItem is T item && id(item) == before, field + " 原值");
            choice.SelectedItem = choice.Items.Cast<T>().Single(o => id(o) == after);
            await Idle();
            Program.Capture(editor, Path.Combine(work, screenshot + ".png"));
            async Task Click(string label)
            {
                var button = Command(editor, label);
                Require(button.IsEnabled, label + " 應可操作");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(20, timeout.Token);
                await Idle();
            }
            await Click("修改");
            Require(Find<TextBlock>(editor).Any(t => t.Text.Contains(target)) &&
                !Find<TextBlock>(editor).Any(t=>t.Text.Contains("寫入位置") || t.Text.Contains("備份位置")) &&
                SlotSnapshot.Open(root, 0).Fingerprint == current.Fingerprint, field + " 預覽與未寫入狀態");
            var previous=owner.Ships;
            await Click("確認修改");
            Require(!editor.IsVisible,field + " 寫回即關閉，無須再按完成");
            var backup = editor.Result?.BackupPath ?? throw new IOException(field + " 未建立備份。");
            backups.Push(backup);
            Require(SlotSnapshot.ReadBackup(backup).Fingerprint == current.Fingerprint, field + " 寫前備份");
            current = SlotSnapshot.Open(root, 0);
            Require(current.Fingerprint == editor.Result.Fingerprint &&
                SlotSnapshot.Open(root, 1).Fingerprint == neighbor.Fingerprint, field + " 寫後重讀及相鄰槽");
            while (!owner.SlotChoice.IsEnabled || owner.Ships == previous) await Task.Delay(20, timeout.Token);
            await Idle();
            owner.UpdateLayout();
            Require(owner.SelectedSlot == 0 && owner.Ships?.SelectedIndex == index, field + " 重掃後選取");
        }

        async Task EditStats(bool reset)
        {
            var editor = await Open("基礎數值");
            TextBox Input(string name) => Find<TextBox>(editor).Single(t => AutomationProperties.GetName(t) == name);
            async Task Click(string label)
            {
                var button = Command(editor,label);
                Require(button.IsEnabled, label + " 不可用");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(20,timeout.Token);
                await Idle();
            }
            Require(Input("船體 HP").Text == (reset ? "1500" : "1200") &&
                Input("基礎橫帆").Text == (reset ? "399" : "319") &&
                Input("基礎縱帆").Text == (reset ? "355" : "200") &&
                Input("基礎護甲值").Text == (reset ? "30" : "0"), "重新開啟旗艦基礎值");
            if (reset)
            {
                await Click("套用換型基準");
                Require(Input("船體 HP").Text == "1200" && Input("基礎橫帆").Text == "319" &&
                    Input("基礎縱帆").Text == "200", "回填船型標準值");
                Input("基礎護甲值").Text = "0";
            }
            else
            {
                Input("船體 HP").Text = "0";
                await Click("預覽變更");
                Require(Find<TextBlock>(editor).Any(t => t.Text.Contains("正整數")) &&
                    current.Fingerprint == SlotSnapshot.Open(root,0).Fingerprint, "HP 零值阻擋");
                Input("船體 HP").Text = "1500";
                Input("基礎橫帆").Text = "399";
                Input("基礎縱帆").Text = "３５５";
                Input("基礎護甲值").Text = "30";
                await Click("戰鬥與恢復");
                Require(Input("接舷速度").Text == "12", "接舷速度存檔基礎值");
                await Click("船體與航行");
                Require(!Find<TextBlock>(editor).Any(t => t.Text.Contains("正整數")), "更正後不保留過期錯誤");
                Program.Capture(editor,Path.Combine(work,"fleet-stats.png"));
            }
            await Click("預覽變更");
            Require(current.Fingerprint == SlotSnapshot.Open(root,0).Fingerprint &&
                Find<TextBlock>(editor).Any(t => t.Text.Contains("基礎橫帆") && t.Text.Contains("基礎縱帆") &&
                    t.Text.Contains("不改裝甲防護機率")), "基礎數值預覽與未寫入狀態");
            await Click("確認寫回");
            var backup = editor.Result?.BackupPath ?? throw new IOException("基礎值未備份。");
            backups.Push(backup);
            Require(SlotSnapshot.ReadBackup(backup).Fingerprint == current.Fingerprint, "修改基礎值前備份");
            current = SlotSnapshot.Open(root,0);
            var check = new SaveFile(current.Data,0).ReadFleet();
            Require(check[0].Stats[16].Base == (reset ? 319 : 399) &&
                check[0].Gear.Select(g => g.Id).SequenceEqual(fleet[0].Gear.Select(g => g.Id)) &&
                check[1].Stats[16] == fleet[1].Stats[16] && SlotSnapshot.Open(root,1).Fingerprint == neighbor.Fingerprint,
                "船裝、相鄰船及對照檔");
            var previous = owner.Ships;
            await Click("完成");
            while (!owner.SlotChoice.IsEnabled || owner.Ships == previous) await Task.Delay(20,timeout.Token);
        }

        async Task Restore(BridgeWindow.SaveEditor restore,string backup)
        {
            await restore.PreviewAsync(backup);
            await Idle();
            Require(SlotSnapshot.Open(root, 0).Fingerprint == current.Fingerprint, "還原預覽不得寫入");
            Command(restore, "確認還原整槽").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!restore.IsEnabled) await Task.Delay(20, timeout.Token);
            var saved = restore.Result?.BackupPath ?? throw new IOException("還原前未備份船艦。");
            var restored = SlotSnapshot.Open(root, 0);
            Require(SlotSnapshot.ReadBackup(saved).Fingerprint == current.Fingerprint &&
                restored.Fingerprint == SlotSnapshot.ReadBackup(backup).Fingerprint &&
                SlotSnapshot.Open(root, 1).Fingerprint == neighbor.Fingerprint, "換型還原及相鄰槽核對");
            current = restored;
            var previous = owner.Ships;
            Command(restore, "完成").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            while (owner.Ships == previous || !owner.SlotChoice.IsEnabled) await Task.Delay(20, timeout.Token);
        }

        owner.Show();
        try
        {
            await owner.ScanAsync(root, 0);
            owner.Navigate(6);
            await Idle();
            Require(owner.Ships?.Items.Count == fleet.Length && owner.Ships.SelectedIndex == 0, "船艦列表與預設旗艦");
            Require(Command(owner,"同步船型名稱").IsEnabled == (fleet[0].Name != fleet[0].Type.Name) &&
                !Find<Button>(owner).Any(b => Equals(b.Content,"修改旗艦名稱")), "獨特船僅可同步船型名稱");
            Program.Capture(owner, Path.Combine(work, "fleet.png"));
            await Change<ShipType>("更換船型", "船艦型號", x => x.Id, 1005, 262,
                $"船名　{fleet[0].Name} → 皇家太陽號", 0, "fleet-royal");
            var royal = new SaveFile(current.Data, 0).ReadFleet();
            Require(royal[0] is { Flagship: true, ShipId: 262, Name: "皇家太陽號" } &&
                royal[0].Name == royal[0].Type.Name && royal[0].Guid == fleet[0].Guid &&
                royal[0].Captain == fleet[0].Captain && royal[0].Crew == fleet[0].Crew &&
                owner.Ships!.SelectedItem is string selected && selected.Contains("皇家太陽號") &&
                !Command(owner,"同步船型名稱").IsEnabled &&
                royal.Skip(1).Select(s => (s.Guid,s.ShipId,s.Name)).SequenceEqual(
                    fleet.Skip(1).Select(s => (s.Guid,s.ShipId,s.Name))), "旗艦換型後船名、選船及僚艦對照");
            var royalEditor = await Open("更換船型");
            var royalTypes = Find<ComboBox>(royalEditor).Single(box=>AutomationProperties.GetName(box)=="船艦型號");
            var royalIds = royalTypes.Items.Cast<ShipType>().Select(t=>t.Id).ToArray();
            Require(royalIds.Contains(180) && royalIds.Contains(262) && !royalIds.Contains(320) && !royalIds.Contains(110),
                "皇家太陽號可換入蓋倫帆船，排除跨划槳的安宅船和容量不足的單桅縱帆船");
            royalEditor.Close();
            await Restore(await Open("編輯船艦"),backups.Pop());
            Require(current.Fingerprint == initial.Fingerprint && current.Data.AsSpan().SequenceEqual(initial.Data) &&
                owner.Ships!.SelectedItem is string restored && restored.Contains(fleet[0].Name),
                "還原皇家太陽號後的原旗艦名稱及檔案");
            await EditStats(false);
            await EditStats(true);
            await Change<CabinType>("第 9 艙", "艙室類型", x => x.Id, 117, 106, "廚房", 0, "fleet-cabin");
            var remodeled = new SaveFile(current.Data, 0).ReadFleet();
            Require(remodeled[0].Guid == fleet[0].Guid && remodeled[0].Cabins[7].Id == 104 &&
                remodeled[0].Cabins[8].Id == 106, "旗艦第 9 艙改建廚房並保留副官室");

            owner.Ships!.SelectedIndex = 2;
            await Change<ShipType>("編輯船艦", "船艦型號", x => x.Id, 210, 214, "蘇哈爾號", 2, "fleet-model");
            var swapped = new SaveFile(current.Data, 0);
            Require(swapped.ReadFleet()[2] is { ShipId: 214, Name: "蘇哈爾號", Figurehead.Id: 12103 } &&
                swapped.ReadCargo(22101) is { Quantity: 9, Room: 5 }, "更換船型及貨艙容量連動");
            await Change<Figurehead>("船首像", "更換船首像", x => x.Id, 12103, 12102, "海豚像", 2, "fleet-figurehead");
            var result = new SaveFile(current.Data, 0).ReadFleet();
            Require(result[0].Cabins[8].Id == 106 && result[2].Guid == fleet[2].Guid &&
                result[2] is { ShipId: 214, Name: "蘇哈爾號", Figurehead.Id: 12102 }, "保留改建艙位、船名、型號及船首像");
            Require(result[3].Guid == fleet[3].Guid && result[3].ShipId == 210 && result[3].Name == fleet[3].Name &&
                result[3].Figurehead == fleet[3].Figurehead &&
                result[3].Cabins.Select(c => (c.Guid, c.Id)).SequenceEqual(fleet[3].Cabins.Select(c => (c.Guid, c.Id))),
                "第 4 艘同型船受影響");

            owner.Ships!.SelectedIndex = 0;
            await Change<ShipType>("更換船型", "船艦型號", x => x.Id, 1005, 180, "蓋倫帆船", 0, "fleet-flagship");
            var changed = new SaveFile(current.Data, 0).ReadFleet()[0];
            Require(changed.ShipId == 180 && changed.Guid == fleet[0].Guid && changed.Name == changed.Type.Name &&
                Command(owner,"修改旗艦名稱").IsEnabled &&
                changed.Gear.Select(g => g.Id).SequenceEqual(changed.Type.EquipmentIds) &&
                changed.Cabins.Select(c=>c.Id).SequenceEqual(changed.Type.CabinIds) &&
                changed.Cabins.All(c=>c.HeroId==(c.Id==103 ? fleet[0].Captain : 0)),
                "旗艦應換成新船型名稱、出廠裝備及艙位");
            await Change<ShipGearType>("船帆 1", "更換船裝", x => x.Id, 13101, 13108, "罕見翼帆", 0, "fleet-sail");
            await Change<ShipGearType>("裝甲 1", "更換船裝", x => x.Id, 16101, 16114, "重型改良裝甲", 0, "fleet-armor");
            var equipped = new SaveFile(current.Data, 0).ReadFleet();
            Require(equipped[0].ShipId == 180 && equipped[0].Gear.Select(g => g.Id)
                .SequenceEqual(new[] { 11103,12106,17107,14101,13108,15102,16114,16101 }),
                "旗艦更換船帆與第一格裝甲後應保留第二格裝甲及其他船裝");
            Require(equipped[2] is { ShipId: 214, Figurehead.Id: 12102 } && equipped[3].ShipId == 210,
                "旗艦換型及更換船裝後僚艦應維持原狀");
            Program.Capture(owner, Path.Combine(work, "fleet-updated.png"));
            await Change<ShipType>("編輯船艦", "船艦型號", x => x.Id, 180, 260, "風帆戰列艦", 0, "fleet-expand");
            var larger = new SaveFile(current.Data, 0).ReadFleet()[0];
            Require(larger is { ShipId: 260, Cabins.Length: 24, Gear.Length: 10 } && larger.Name == larger.Type.Name &&
                larger.Cabins.Select(c=>c.Id).SequenceEqual(larger.Type.CabinIds) &&
                larger.Gear.Select(g=>g.Id).SequenceEqual(larger.Type.EquipmentIds),"跨船系換型重設為出廠配置");
            await Change<ShipType>("編輯船艦","船艦型號",x=>x.Id,260,180,"出廠配置",0,"fleet-shrink");
            var smaller=new SaveFile(current.Data,0).ReadFleet()[0];
            Require(smaller is { ShipId:180,Cabins.Length:13,Gear.Length:8 } &&
                smaller.Gear.Select(g=>g.Id).SequenceEqual(smaller.Type.EquipmentIds),"由 24 艙換至 13 艙");
            // 每筆備份只對應寫入前後兩組雜湊。不得跳過中間的改動。
            var restore = await Open("編輯船艦");
            await restore.PreviewAsync(backups.Last());
            await Idle();
            Require(Find<TextBlock>(restore).Any(t => t.Text.Contains("這次未寫入")) &&
                SlotSnapshot.Open(root, 0).Fingerprint == current.Fingerprint, "拒絕直接跨越其他改裝還原");
            while (backups.TryPop(out string? backup))
            {
                await Restore(restore,backup);
                if (backups.Count > 0) restore = await Open("編輯船艦");
            }
            Require(current.Fingerprint == initial.Fingerprint && current.Data.AsSpan().SequenceEqual(initial.Data),
                "逐次還原後與原始壓縮檔完全相同");
            Console.WriteLine("通過單船數值、分類與懸停說明、改艙、船系篩選、旗艦與僚艦換型、皇家太陽號自動更名、固定名稱保護、船裝、貨艙、備份與還原。");
        }
        finally { owner.Close(); }
    }
}
