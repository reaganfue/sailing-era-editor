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

internal static class ShipStatChecks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("船艦基礎值驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("應拒絕" + reason);
    }

    internal static async Task RunUiAsync(string source, string work)
    {
        string root = Path.Combine(work, "ShipCurrent", "GameData");
        foreach (string sub in new[] { "PlayerData", "PlayerDataHistory" })
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, sub)).FullName;
            foreach (string name in new[] { "0", "0.old", "7" })
            {
                string path = Path.Combine(source, sub, name);
                if (File.Exists(path)) File.Copy(path, Path.Combine(dir, name));
            }
        }
        var before = SlotSnapshot.Open(root, 7);
        var other = SlotSnapshot.Open(root, 0);
        var owner = new BridgeWindow(false, root)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000,
            ShowInTaskbar = false, ShowActivated = false
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is T item) yield return item;
                foreach (var nested in Find<T>(child)) yield return nested;
            }
        }
        Task Idle() => owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
        Button Command(Window w,string name) => Find<Button>(w).Single(b => b.IsVisible && Equals(b.Content,name));
        async Task<BridgeWindow.SaveEditor> Open(string label="基礎數值")
        {
            await Idle();
            var peer = new ButtonAutomationPeer(Command(owner,label));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            return owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
        }
        owner.Show();
        try
        {
            await owner.ScanAsync(root,7);
            owner.Navigate(6);
            var editor = await Open();
            TextBox Field(string name) => Find<TextBox>(editor).Single(x=>AutomationProperties.GetName(x)==name);
            async Task Click(string name)
            {
                var button = Command(editor,name);
                Require(button.IsEnabled,name+" 無法使用");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(20,timeout.Token);
                await Idle();
                while (!editor.IsVisible && !owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            }
            await Click("水手與船況");
            Require(Field("船舵耐久現值").Text=="0" && Field("水手人數").Text=="0", "省略現值顯示不符");
            await Click("全部補滿");
            Require(Field("船舵耐久現值").Text=="200" && Field("水手人數").Text=="88" &&
                Field("當前士氣").Text=="60" && Field("船帆耐久現值").Text=="200", "補滿數值不符");
            await Click("重設所有輸入");
            Require(Field("水手人數").Text=="0" && Field("船體 HP 現值").Text=="118", "重設未還原現值");
            await Click("全部補滿");
            Field("水手人數").Text="89";
            await Click("預覽變更");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("30 至 88")), "未阻擋超額水手");
            Field("水手人數").Text="８０";
            await Click("預覽變更");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("水手人數 0 → 80") &&
                t.Text.Contains("船舵耐久現值 0 → 200")) &&
                SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint, "現值預覽或原檔不符");
            await Click("確認寫回");
            string backup = editor.Result?.BackupPath ?? throw new InvalidOperationException("未備份原船況。");
            await Click("完成");
            var ship = new SaveFile(SlotSnapshot.Open(root,7).Data,7).ReadFleet()[0];
            Require(ship.Crew==80 && ship.Stats[3].Current==200 && ship.Stats[18].Current==60 &&
                owner.SelectedSlot==7 && owner.Ships?.SelectedIndex==0, "船況回讀或選船不符");
            editor = await Open();
            await editor.PreviewAsync(backup);
            await Click("確認還原整槽");
            await Click("完成");
            Require(SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint &&
                SlotSnapshot.Open(root,0).Fingerprint==other.Fingerprint,"船況備份還原、鄰槽或索引不符");
            Console.WriteLine("通過水手與船況的補滿、重設、上限、單船寫回與還原。");
            editor=await Open("分配水手與士氣");
            Field("第 1 艘水手").Text="３０";
            await Click("預覽變更");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("總數必須保持 711 人")) &&
                SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint,"應阻擋無來源補員");
            await Click("補足缺員");
            Require(Field("第 1 艘水手").Text=="30" && Field("第 2 艘水手").Text=="117","補足缺員分配錯誤");
            await Click("重設人數");
            Require(Field("第 1 艘水手").Text=="0" && Field("第 2 艘水手").Text=="147","重設人數失敗");
            await Click("補足缺員");
            await Click("預覽變更");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("水手 0 → 30 人") &&
                t.Text.Contains("水手 147 → 117 人") && t.Text.Contains("士氣 20 → 20")),"調配不應自動改士氣");
            await Click("返回編輯");
            Find<CheckBox>(editor).Single(c=>Equals(c.Content,"補滿各船士氣")).IsChecked=true;
            await Click("預覽變更");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("711 → 711 人") && t.Text.Contains("士氣 20 → 60")) &&
                SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint,"分配預覽或士氣提示");
            await Click("確認寫回");
            var allocation=editor.Result?.BackupPath ?? throw new IOException("全隊調配未備份");
            await Click("完成");
            var assigned=new SaveFile(SlotSnapshot.Open(root,7).Data,7).ReadFleet();
            Require(assigned.Select(s=>s.Crew).SequenceEqual(new[] {30,117,188,188,188}) &&
                assigned.All(s=>s.Stats[18].Current==60),"調配與士氣寫回不符");
            editor=await Open("分配水手與士氣");
            await editor.PreviewAsync(allocation);
            await Click("確認還原整槽");
            await Click("完成");
            Require(SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint &&
                SlotSnapshot.Open(root,0).Fingerprint==other.Fingerprint,"調配還原或另一槽不符");
            Console.WriteLine("通過整隊 711 名水手守恆、補足缺員、士氣獨立預覽、寫回與還原。");
            owner.Ships!.SelectedIndex=2;
            editor=await Open("修復全艦隊");
            await Click("預覽變更");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("修復 3 / 5 艘") &&
                t.Text.Contains("船體 HP 118 → 1,110") && t.Text.Contains("船舵耐久 0 → 200")) &&
                SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint,"全隊預覽須顯示實際受損數與原值");
            await Click("返回編輯");
            await Click("取消");
            Require(SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint,"取消全隊修復卻寫入");
            editor=await Open("修復全艦隊");
            await Click("預覽變更");
            await Click("確認寫回");
            string repairBackup=editor.Result?.BackupPath ?? throw new InvalidOperationException("未備份原艦隊。");
            await Click("完成");
            var reread=SlotSnapshot.Open(root,7);
            new SaveFile(before.Data,7).VerifyFleetRepair(reread.Data);
            Require(owner.Ships?.SelectedIndex==2 && owner.SelectedSlot==7,"全隊修復後換船或換槽");
            editor=await Open("修復全艦隊");
            await Click("預覽變更");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("不需寫入或備份")),"滿耐久不應再寫入");
            await editor.PreviewAsync(repairBackup);
            await Click("確認還原整槽");
            await Click("完成");
            Require(SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint &&
                SlotSnapshot.Open(root,0).Fingerprint==other.Fingerprint,"全隊還原、相鄰槽或索引不符");
            Console.WriteLine("通過全艦隊修復預覽、取消、寫回、重試、還原與保留選船。");
            editor=await Open("修復全艦隊");
            var checkboxes=Find<CheckBox>(editor).ToArray();
            var repair=checkboxes.Single(c=>c.Content is string s && s.StartsWith("修復 "));
            var reset=checkboxes.Where(b=>AutomationProperties.GetName(b).StartsWith("重設航行日 ")).ToArray();
            Require(reset.Length==5 && reset.All(b=>b.IsChecked==false),"航行日必須由玩家選擇");
            await Click("全選航行日");
            Require(reset.All(b=>b.IsChecked==true),"第 7 槽應能全選");
            await Click("取消全選");
            repair.IsChecked=false;
            reset[2].IsChecked=true;
            await Click("預覽變更");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("修復 0 / 5 艘") &&
                t.Text.Contains("累計航行日 230 → 0") && !t.Text.Contains("船體 HP 118 →")),"獨立重設航行日預覽");
            await Click("確認寫回");
            string daysBackup=editor.Result?.BackupPath ?? throw new InvalidOperationException("重設航行日未備份。");
            await Click("完成");
            var ageFleet=new SaveFile(SlotSnapshot.Open(root,7).Data,7).ReadFleet();
            Require(ageFleet.Select(s=>s.SailingDays).SequenceEqual([181,232,0,227,225]) &&
                ageFleet[0].Stats[1].Current==118,"航行日影響其他船或補了耐久");
            editor=await Open("修復全艦隊");
            await editor.PreviewAsync(daysBackup);
            await Click("確認還原整槽");
            await Click("完成");
            Require(SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint &&
                SlotSnapshot.Open(root,0).Fingerprint==other.Fingerprint,"航行日備份還原及對照");
            Console.WriteLine("通過累計航行日逐船選擇、全選、預覽、單獨歸零及整槽還原。");
            Require(!Command(owner,"編隊").IsEnabled,"海上不應開放編隊");
            owner.Width=960;
            owner.Height=620;
            await owner.ScanAsync(root,0);
            owner.Navigate(6);
            owner.Ships!.SelectedIndex=0;
            editor=await Open("編隊");
            await Click("預覽變更");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("請先選擇另一艘船")),"缺少對象仍可編隊");
            Find<ComboBox>(editor).Single(c=>AutomationProperties.GetName(c)=="交換船隻").SelectedIndex=1;
            await Click("預覽變更");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("更換旗艦") && t.Text.Contains("船長室")) &&
                SlotSnapshot.Open(root,0).Fingerprint==other.Fingerprint,"旗艦及職務預覽");
            await Click("確認寫回");
            string orderBackup=editor.Result?.BackupPath ?? throw new InvalidOperationException("編隊未備份。");
            await Click("完成");
            var ships=new SaveFile(other.Data,0).ReadFleet();
            new SaveFile(other.Data,0).VerifyFleetOrder(SlotSnapshot.Open(root,0).Data,ships[0].Guid,ships[1].Guid);
            Require(owner.Ships?.SelectedIndex==1,"編隊後須按船隻識別碼回選原船");
            editor=await Open("編隊");
            await editor.PreviewAsync(orderBackup);
            await Click("確認還原整槽");
            await Click("完成");
            Require(owner.Ships?.SelectedIndex==0 && SlotSnapshot.Open(root,0).Fingerprint==other.Fingerprint &&
                SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint,"編隊還原、選船或對照槽不符");
            Console.WriteLine("通過旗艦職務預覽、未選對象、換船後回選與整槽還原。");
            editor=await Open("更換船型");
            var model=Find<ComboBox>(editor).Single(c=>AutomationProperties.GetName(c)=="船艦型號");
            model.SelectedItem=model.Items.OfType<ShipType>().Single(s=>s.Id==262);
            await Click("修改");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("不會自動套用") && t.Text.Contains("包銅船底")),
                "換型時未提示原廠詞條差異");
            await Click("加入草稿");
            var panel=Find<Expander>(owner).Single(e=>AutomationProperties.GetName(e)=="船隻詞條");
            panel.IsExpanded=true;
            await Idle();
            Require(Find<TextBlock>(panel).Any(t=>t.Text.Contains("與船型固定詞條不同")),"詞條原值對照");
            editor=await Open("補回固定詞條");
            await Click("預覽變更");
            Require(Find<TextBlock>(editor).Any(t=>t.Text.Contains("固定詞條　無 → 5 項") && t.Text.Contains("隨船酒窖")) &&
                SlotSnapshot.Open(root,0).Fingerprint==other.Fingerprint,"空詞條補建預覽");
            await Click("確認寫回");
            string entryBackup=editor.Result?.BackupPath ?? throw new IOException("船型與詞條未備份。");
            await Click("完成");
            var changed=new SaveFile(SlotSnapshot.Open(root,0).Data,0);
            Require(changed.ReadFleet()[0].ShipId==262 && changed.ReadShipEntries(ships[0].Guid).MatchesFactory &&
                !Find<Button>(owner).Any(b=>Equals(b.Content,"補回固定詞條")),"詞條回讀及重複補建");
            editor=await Open();
            await editor.PreviewAsync(entryBackup);
            await Click("確認還原整槽");
            await Click("完成");
            Require(SlotSnapshot.Open(root,0).Fingerprint==other.Fingerprint &&
                SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint,"換型與詞條整批還原");
            Console.WriteLine("通過跨船系換至 #262、草稿後補回五個固定詞條、重複保護與整槽還原。");
        }
        finally { owner.ClearDraft(); owner.Close(); }
    }

    internal static void Run(string root)
    {
        byte[] Read(string name) => File.ReadAllBytes(Path.Combine(root, "PlayerData", name));
        var source = Read("0");
        var file = new SaveFile(source, 0);
        var fleet = file.ReadFleet();
        var ship = fleet[2];
        var other = fleet[3];
        Require(ship.ShipId == 210 && other.ShipId == 210 && ship.Guid != other.Guid &&
            ship.Stats[1] is { Current: 600, Base: 600, Origin: 600 } &&
            ship.Stats[2] is { Current: 0, Base: 0, Origin: 0 } && ship.Crew == 63, "原船、同型船及省略的護甲值");

        // 從主表獨立找到所選船，逐項核對原值。未選取的船、船裝與其他區段應完全相同。
        var expected = Packed.Inflate(source, 32 << 20);
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(expected.AsSpan(p));
        int Follow(int p) => p + Int(p);
        int Field(int row, int n)
        {
            int table = row - Int(row);
            int U16(int p) => BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(p));
            int offset = 4 + n * 2 < U16(table) ? U16(table + 4 + n * 2) : 0;
            return offset == 0 ? 0 : row + offset;
        }
        int Child(int row, int n) => Follow(Field(row, n));
        int[] Rows(int row, int n)
        {
            int vector = Child(row, n);
            return Enumerable.Range(0, Int(vector)).Select(i => Follow(vector + 4 + i * 4)).ToArray();
        }
        int Property(int owner, int group, int id) =>
            Rows(owner, group).Single(r => Int(Field(Child(r, 0), 0)) == id);
        void Set(int row, int n, int before, int value)
        {
            int p = Field(row, n);
            Require(p != 0 && Int(p) == before, $"第 {n} 欄原值應為 {before}");
            BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(p), value);
        }
        int team = Child(Child(Child(Follow(12), 18), 0), 0);
        var ships = Rows(team, 2);
        Require(ship.SailingDays == 22 && other.SailingDays == 22, "兩艘同型船的累計日樣本");
        Set(ships[2], 8, 22, 0);
        var resetOne = file.WithFleetRepair(false, [ship.Guid]);
        Require(Packed.Inflate(resetOne, 32 << 20).AsSpan().SequenceEqual(expected), "單船歸零只能改指定的航行日");
        Reject(()=>file.VerifyFleetRepair(resetOne, false, [other.Guid]), "將同型船的航行日套在錯誤位置");
        Reject(()=>file.WithFleetRepair(false, [ship.Guid, ship.Guid]), "重複船隻");
        Reject(()=>file.WithFleetRepair(false, [0]), "不存在的船隻");
        Set(ships[2], 8, 0, -1);
        var invalidDays = new SaveFile(Packed.Deflate(expected),0);
        Reject(()=>invalidDays.WithFleetRepair(true,[ship.Guid]), "負航行日");
        Set(ships[2], 8, -1, 22);
        int owner = Child(ships[2], 0);
        int armor = Property(owner, 1, 2);
        Require(Enumerable.Range(1, 3).All(i => Field(armor, i) == 0), "護甲測例原本應無三個數值欄位");
        var noBase = new Dictionary<int,int>();
        var actual = new Dictionary<int,int> { [1] = 543, [3] = 160, [4] = 179, [8] = 25, [18] = 58 };
        var prior = (byte[])expected.Clone();
        foreach (var (id, value) in actual)
            Set(Property(owner, 1, id), 1, ship.Stats[id].Current!.Value, value);
        var condition = file.WithShipStats(ship.Guid, noBase, actual);
        Require(Packed.Inflate(condition, 32 << 20).AsSpan().SequenceEqual(expected), "現值改動不應影響原始值、船員名冊或其他船");
        var repaired = new SaveFile(condition, 0);
        Require(repaired.ReadFleet()[2].Crew == 25 &&
            repaired.ReadSeamen().SequenceEqual(file.ReadSeamen()) &&
            ReferenceEquals(condition, repaired.WithShipStats(ship.Guid, noBase, actual)), "最低水手數、名冊或重試不符");
        Reject(() => file.VerifyShipStats(condition, other.Guid, noBase, actual), "現值套用至另一艘同型船");
        foreach (var (id, n) in new[] { (1,0), (1,601), (2,1), (3,-1), (4,201), (8,24), (8,64), (18,61), (20,1) })
            Reject(() => file.WithShipStats(ship.Guid, noBase, new Dictionary<int,int> { [id] = n }), $"現值 #{id} 超界");
        var jointly = new SaveFile(file.WithShipStats(ship.Guid,
            new Dictionary<int,int> { [1]=800, [8]=50, [18]=12, [45]=23 },
            new Dictionary<int,int> { [1]=700, [8]=23, [18]=9 }), 0).ReadFleet()[2];
        Require(jointly.Stats[1] is { Current:700, Base:800, Origin:800 } &&
            jointly.Stats[8] is { Current:23, Base:50 } && jointly.Stats[18] is { Current:9, Base:12 },
            "同時設定現值與基礎值時未按本次上限及最低人數驗證");
        expected = prior;
        for (int n = 1; n <= 3; n++) Set(Property(owner, 1, 1), n, 600, 650);
        for (int n = 2; n <= 3; n++) Set(Property(owner, 1, 8), n, 63, 70);
        foreach (var (id, old, value) in new[] { (14, 4, 6), (16, 120, 128), (17, 399, 408),
                     (20, 12, 13), (38, 12, 13), (45, 25, 24) })
            for (int n = 1; n <= 2; n++) Set(Property(owner, 2, id), n, old, value);
        Set(Property(Child(Child(Child(team, 4), 0), 2), 2, 1), 1, 26, 28);
        var edits = new Dictionary<int,int>
            { [1] = 650, [8] = 70, [14] = 6, [16] = 128, [17] = 408, [20] = 13, [45] = 24 };
        var changed = file.WithShipStats(ship.Guid, edits);
        file.VerifyShipStats(changed, ship.Guid, edits);
        Require(Packed.Inflate(changed, 32 << 20).SequenceEqual(expected), "既有欄位與艦隊載量以外的資料有變動");
        var edited = new SaveFile(changed, 0);
        var current = edited.ReadFleet()[2];
        Require(current.ShipId == ship.ShipId && current.Guid == ship.Guid && current.Crew == 63 &&
            current.Stats[1].Current == 650 && current.Stats[8].Current == 63 &&
            edits.All(e => current.Stats[e.Key].Base == e.Value && current.Stats[e.Key].Origin == e.Value) &&
            current.Space.Base == 28, "滿耐久同步、水手上限與船帆基礎值回讀");
        Require(ReferenceEquals(source, file.WithShipStats(ship.Guid, new Dictionary<int,int>())) &&
            ReferenceEquals(changed, edited.WithShipStats(ship.Guid, edits)), "空白或相同設定應保留原壓縮資料");
        Reject(() => file.VerifyShipStats(changed, other.Guid, edits), "把另一艘同型船當成目標");
        Set(Property(Child(ships[3], 0), 2, 16), 1, 120, 128);
        Reject(() => file.VerifyShipStats(Packed.Deflate(expected), ship.Guid, edits), "同型船數值遭到連帶改寫");

        // 首次建立省略的欄位，重開後再改同一欄位及已調整過的橫帆。
        var add = new Dictionary<int,int> { [2] = 90 };
        var expanded = edited.WithShipStats(ship.Guid, add);
        edited.VerifyShipStats(expanded, ship.Guid, add);
        var padded = new SaveFile(expanded, 0);
        var rebuilt = padded.ReadFleet();
        Require(Packed.Inflate(expanded, 32 << 20).Length > expected.Length &&
            rebuilt[2].Stats[2] is { Current: 90, Base: 90, Origin: 90 } &&
            rebuilt[2].Gear.Select(g => g.Id).SequenceEqual(ship.Gear.Select(g => g.Id)) &&
            rebuilt[3].Stats[2] is { Current: 0, Base: 0, Origin: 0 }, "新增護甲值與另一艘船或船裝受影響");
        var again = new Dictionary<int,int> { [2] = 110, [16] = 135 };
        var second = padded.WithShipStats(ship.Guid, again);
        padded.VerifyShipStats(second, ship.Guid, again);
        Reject(() => padded.VerifyShipStats(expanded, ship.Guid, again), "第二次修改仍回傳前次的候選檔");
        var updated = new SaveFile(second, 0);
        var beforeGear = updated.ReadFleet()[2];
        Require(beforeGear.Stats[2] is { Current: 110, Base: 110, Origin: 110 } &&
            beforeGear.Stats[16] is { Base: 135, Origin: 135 } && beforeGear.Stats[17].Base == 408,
            "重開後再次修改基礎值");
        var sail = updated.WithShipChanges(ship.Guid, ship.ShipId, new Dictionary<long,int>(),
            gear: new Dictionary<int,int> { [5] = 13108 });
        var afterGear = new SaveFile(sail, 0).ReadFleet()[2];
        Require(afterGear.Gear[4].Id == 13108 && beforeGear.Stats.All(pair =>
            afterGear.Stats[pair.Key].Current == pair.Value.Current && afterGear.Stats[pair.Key].Base == pair.Value.Base &&
            afterGear.Stats[pair.Key].Origin == pair.Value.Origin), "重新換帆不應覆寫自訂的船艦基礎值");

        foreach (var (id, value, reason) in new[] { (int.MaxValue, 10, "未知屬性"), (16, -1, "負值"),
                     (1, 0, "耐久歸零"), (8, 62, "水手上限低於現有人數"), (38, 13, "單獨更改連動值") })
            Reject(() => file.WithShipStats(ship.Guid, new Dictionary<int,int> { [id] = value }), reason);
        var loaded = new SaveFile(Read("1.old"), 1);
        var crowded = loaded.ReadFleet()[2];
        Reject(() => loaded.WithShipStats(crowded.Guid, new Dictionary<int,int> { [14] = 2 }), "降低基礎載量造成超載");
        Console.WriteLine("通過單船基礎值、耐久與載量連動、護甲欄位新增、同型船對照、再次修改與換帆回讀。");

        // 每艘船都從原副本開始，一次調整全套基礎值。沿用上方獨立欄位解析，直接核對公式位元組。
        var names = ShipStat.Names.Keys.Order().ToArray();
        int[] omitted = [7, 13, 26, 28];
        int[] formulas = [27, 29, 35, 36, 37, 46, 50];
        int checkedShips = 0;
        int repairedShips = 0;
        foreach (int slot in Enumerable.Range(0, 8))
        foreach (string suffix in slot == 7 ? new[] { "" } : new[] { "", ".old" })
        {
            string sample = slot + suffix;
            byte[] bytes = Read(sample);
            var sampleFile = new SaveFile(bytes, slot);
            var sampleFleet = sampleFile.ReadFleet();
            var daysGuids = sampleFleet.Select(s=>s.Guid).ToArray();
            var resetBytes = sampleFile.WithFleetRepair(true,daysGuids);
            var resetFile = new SaveFile(resetBytes,slot);
            Require(resetFile.ReadFleet().All(s=>s.SailingDays==0) &&
                ReferenceEquals(resetBytes,resetFile.WithFleetRepair(true,daysGuids)),sample+" 歸零、修復與重試");
            var repairedBytes = sampleFile.WithFleetRepair();
            var repairedFile = new SaveFile(repairedBytes,slot);
            var repairedFleet = repairedFile.ReadFleet();
            Require(repairedFleet.Select(s=>s.Guid).SequenceEqual(sampleFleet.Select(s=>s.Guid)) &&
                ReferenceEquals(repairedBytes,repairedFile.WithFleetRepair()), $"槽 {sample} 重複修復或艦隊順序不符");
            if (sample=="3") Require(ReferenceEquals(bytes,repairedBytes),"全隊完好須保留原壓縮檔");
            if (sample=="7")
            {
                Reject(()=>sampleFile.VerifyFleetRepair(bytes),"漏修受損船隻");
                Reject(()=>sampleFile.VerifyFleetRepair(repairedFile.WithCoins(repairedFile.Coins==1 ? 2 : 1)),"修復夾帶金幣變動");
            }
            var original = Packed.Inflate(bytes, 32 << 20);
            expected = original;
            int sampleTeam = Child(Child(Child(Follow(12), 18), 0), 0);
            var shipRows = Rows(sampleTeam, 2);
            for (int index = 0; index < sampleFleet.Length; index++)
            {
                var target = sampleFleet[index];
                string where = $"槽 {sample} 第 {index + 1} 艘";
                var fixedShip = repairedFleet[index];
                Require(target.SailingDays == fixedShip.SailingDays, "預設修復不能重設航行日");
                Require(target.ShipId==fixedShip.ShipId && target.Crew==fixedShip.Crew && target.Space==fixedShip.Space &&
                    target.Stats.All(p=>fixedShip.Stats[p.Key]==(p.Key is 1 or 3 or 4 ?
                        p.Value with { Current=Math.Max(p.Value.Current!.Value,p.Value.Base) } : p.Value)) &&
                    target.Gear.Select(g=>g.Id).SequenceEqual(fixedShip.Gear.Select(g=>g.Id)),where+" 全隊修復誤改其他數值");
                if (target.Stats.Any(p=>p.Value!=fixedShip.Stats[p.Key])) repairedShips++;
                Require(target.Stats.Keys.Order().SequenceEqual(names) &&
                    target.Stats.All(p => p.Value.Id == p.Key && p.Value.Name == ShipStat.Names[p.Key]),
                    $"{where} 的屬性名稱與編號不完整");
                expected = original;
                int parent = Child(shipRows[index], 0);
                foreach (int id in omitted)
                {
                    int point = Property(parent, 2, id);
                    Require(Field(point, 1) == 0 && Field(point, 2) == 0, $"{where} 屬性 {id} 應省略兩個零值");
                }
                byte Formula(int id)
                {
                    int offset = Field(Property(parent, 2, id), 3);
                    Require(offset != 0, $"{where} 屬性 {id} 缺少公式欄位");
                    return expected[offset];
                }
                var formulaBytes = formulas.ToDictionary(id => id, Formula);
                Require(formulaBytes.Values.All(b => b == 2), $"{where} 原始公式值不符");

                var all = target.Stats.Where(p => p.Key != 38).ToDictionary(p => p.Key, p => p.Value.Base + 1);
                var candidate = sampleFile.WithShipStats(target.Guid, all);
                var read = new SaveFile(candidate, slot).ReadFleet();
                var result = read[index];
                Require(result.Guid == target.Guid && result.Stats.Keys.Order().SequenceEqual(names) &&
                    result.Space.Base == target.Space.Base + 1, $"{where} 屬性或艦隊載量回讀錯誤");
                foreach (int id in names)
                {
                    var before = target.Stats[id];
                    var after = result.Stats[id];
                    int requested = all[id == 38 ? 20 : id];
                    int? now = (id is 1 or 2 or 3 or 4) && before.Current == before.Base ? requested : before.Current;
                    Require(after.Base == requested && after.Origin == requested && after.Current == now,
                        $"{where} 屬性 {id} 基礎值、原值或現值錯誤");
                }
                expected = Packed.Inflate(candidate, 32 << 20);
                Require(formulaBytes.All(p => Formula(p.Key) == p.Value),
                    $"{where} 公式欄位遭到覆寫");
                Require(result.Stats[2].Base == 1 && read.SelectMany(s => s.Gear).Select(g => g.Id)
                    .SequenceEqual(sampleFleet.SelectMany(s => s.Gear).Select(g => g.Id)), $"{where} 護甲值與船裝混用");
                checkedShips++;
            }
        }
        Require(checkedShips == 57, "十五份隔離主舊檔應涵蓋 57 艘船");
        Require(repairedShips>0 && repairedShips<checkedShips,"應同時涵蓋受損及完好船");
        Console.WriteLine($"通過全隊修復，{checkedShips} 艘中修復 {repairedShips} 艘，其他船及非耐久數值不變。");

        // 七號槽旗艦的船體與帆受損，舵耐久已歸零，士氣僅 20。增加上限不得修復或補滿。
        var seven = new SaveFile(Read("7"), 7);
        var damaged = seven.ReadFleet()[0];
        Require(damaged.Stats[1].Current == 118 && damaged.Stats[3].Current == 0 &&
            damaged.Stats[4].Current == 123 && damaged.Stats[18].Current == 20, "受損旗艦的現值");
        var unusual = damaged.Stats.ToDictionary(p=>p.Key,p=>p.Value);
        unusual[1]=unusual[1] with { Current=unusual[1].Base+1 };
        var boosted = damaged with { Stats=unusual };
        Require(boosted.PlanRepair().All(c=>c.Id!=1),"修復不得降低已超過基礎值的 HP");
        unusual.Remove(4);
        Reject(()=>boosted.PlanRepair(),"缺少船帆耐久時進行部分修復");
        var full = ShipStat.CurrentNames.Keys.ToDictionary(id => id, id => damaged.Stats[id].Base);
        var restored = new SaveFile(seven.WithShipStats(damaged.Guid, noBase, full), 7);
        var intact = restored.ReadFleet()[0];
        Require(damaged.Crew == 0 && intact.Crew == 88 && full.All(p => intact.Stats[p.Key].Current == p.Value) &&
            damaged.Stats.All(p => p.Value.Base == intact.Stats[p.Key].Base && p.Value.Origin == intact.Stats[p.Key].Origin),
            "補建零水手與零船舵後的回讀及其他欄位");
        var changedAgain = new SaveFile(restored.WithShipStats(damaged.Guid, noBase,
            new Dictionary<int,int> { [3]=100, [8]=55 }), 7).ReadFleet()[0];
        Require(changedAgain.Crew == 55 && changedAgain.Stats[3].Current == 100, "補建後再次編輯水手與船舵");
        var flagship = fleet.Single(x => x.Flagship);
        var morale = new SaveFile(file.WithShipStats(flagship.Guid, noBase, new Dictionary<int,int> { [18]=60 }), 0);
        Require(flagship.Stats[18].Current == 0 && morale.ReadFleet().Single(x => x.Flagship).Stats[18].Current == 60,
            "補建零士氣");
        var raised = seven.WithShipStats(damaged.Guid, new Dictionary<int,int>
            { [1] = 1200, [3] = 250, [4] = 250, [18] = 80 });
        var preserved = new SaveFile(raised, 7).ReadFleet()[0];
        Require(preserved.Stats[1].Current == 118 && preserved.Stats[3].Current == 0 &&
            preserved.Stats[4].Current == 123 && preserved.Stats[18].Current == 20, "增加上限不能修船或補士氣");
        var lowered = seven.WithShipStats(damaged.Guid, new Dictionary<int,int> { [1] = 100, [4] = 110 });
        var clipped = new SaveFile(lowered, 7).ReadFleet()[0];
        Require(clipped.Stats[1].Current == 100 && clipped.Stats[4].Current == 110, "耐久現值應取較低的新上限");
        var four = new SaveFile(Read("4"), 4);
        var rudder = four.ReadFleet()[2];
        Require(rudder.Stats[3] is { Current: 81, Base: 200 }, "船舵受損樣本");
        var limited = four.WithShipStats(rudder.Guid, new Dictionary<int,int> { [3] = 80 });
        Require(new SaveFile(limited, 4).ReadFleet()[2].Stats[3] is { Current: 80, Base: 80, Origin: 80 },
            "降低船舵上限應同步限制耐久現值");
        Reject(() => seven.WithShipStats(damaged.Guid, new Dictionary<int,int> { [18] = 19 }), "士氣上限低於現值");
        Reject(() => file.WithShipStats(ship.Guid, new Dictionary<int,int> { [14] = int.MaxValue }), "艦隊載量溢位");
        Console.WriteLine($"通過 15 份隔離檔、{checkedShips} 艘船的 {names.Length} 項屬性、公式、受損耐久與士氣限制。");
    }
}
