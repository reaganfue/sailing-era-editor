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

internal static class RoleTalentChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("角色特性驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截特性異常，" + reason);
    }

    internal static void Run(string source)
    {
        string path = Path.Combine(source, "PlayerData");
        var all = new List<RoleTalent>();
        for (int slot = 0; slot < 8; slot++)
        foreach (string suffix in slot == 7 ? new[]{""} : new[]{"",".old"})
        {
            var file = new SaveFile(File.ReadAllBytes(Path.Combine(path, slot + suffix)), slot);
            foreach (var role in file.ReadRoles())
            {
                var recorded = file.ReadRoleTalents(role.Id);
                all.AddRange(recorded);
                int[] pending = recorded.Where(t=>t.CanUnlock).Select(t=>t.Id).ToArray();
                if (pending.Length == 0) continue;
                var edited = new SaveFile(file.UnlockRoleTalents(role.Id,pending),slot);
                Check(edited.ReadRoleTalents(role.Id).SequenceEqual(recorded.Select(t => t.CanUnlock
                    ? t with { Unlocked=true } : t)), "只解鎖當事人的一般條件特性");
            }
        }
        Check(all.Count == 201 && all.Count(t => t.Unlocked) == 140, "十五檔原生的已解鎖和省略狀態");
        var original = File.ReadAllBytes(Path.Combine(path, "0"));
        var save = new SaveFile(original, 0);
        var hero = save.ReadRoleTalents(153);
        var other = save.ReadRoleTalents(131);
        Reject(() => save.UnlockRoleTalents(131, [1312]), "劇情特性");
        Reject(() => save.UnlockRoleTalents(153, [1531]), "初始特性");
        Reject(() => save.UnlockRoleTalents(153, [1532,1312]), "其他角色的特性");
        Reject(() => save.UnlockRoleTalents(154, [1542]), "不在隊角色");
        Reject(() => save.UnlockRoleTalents(153, [1532,1532]), "重複編號");
        if (Game.Build() != Game.Supported)
        {
            Check(!all.Any(t => t.CanUnlock), "缺少本機資料表時只能查閱編號與狀態");
            Console.WriteLine("未執行特性解鎖寫入檢查，本機安裝版本不符。");
            return;
        }
        Check(all.Count(t => t.CanUnlock) == 28 && hero[1].Name == "奪船戰術" && hero[1].Condition.Contains("15")
            && hero[2].Name == "劫掠" && other[1].Condition.Contains("狐狸的安排"), "特性名稱、解鎖條件與劇情限制");
        var catalog = RoleTalentCatalog.Local.Value!;
        Check(catalog.Definitions[1183].Kind == TalentKind.Unknown &&
            catalog.Definitions[1553].Condition.Contains("貢獻值") && catalog.Definitions[1554].Condition.Contains("3個商會"),
            "未核對效果需保護，解鎖條件須按實際鍵值讀取");
        var single = new SaveFile(save.UnlockRoleTalents(153, [1532]), 0);
        Check(single.ReadRoleTalents(153).SequenceEqual(new[]{hero[0], hero[1] with { Unlocked=true }, hero[2]})
            && single.ReadRoleTalents(131).SequenceEqual(other), "單項解鎖或其他人物被更改");
        Reject(() => single.UnlockRoleTalents(153, [1532]), "已解鎖不得再次變更");
        var repeated = new SaveFile(single.UnlockRoleTalents(153, [1533]), 0);
        var data = save.UnlockRoleTalents(153, [1533,1532]);
        var batch = new SaveFile(data, 0);
        Check(batch.ReadRoleTalents(153).All(t => t.Unlocked)
            && batch.ReadRoleTalents(153).SequenceEqual(repeated.ReadRoleTalents(153))
            && batch.ReadRoleTalents(131).SequenceEqual(other), "連續與批次解鎖的狀態不符");
        Reject(() => save.VerifyRoleTalents(batch.WithCoins(batch.Coins == 1 ? 2 : 1),153,[1532,1533]), "夾帶金額變更");
        Reject(() => save.VerifyRoleTalents(data,153,[1532]), "夾帶第二項特性");

        // 獨立定位兩個向量元素。除長度和兩個指標外，原檔所有位元組都須保留。
        var before = Packed.Inflate(original, 32 << 20);
        var after = Packed.Inflate(data, 32 << 20);
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(before.AsSpan(p));
        int Follow(int p) => p + Int(p);
        int Field(int t, int n) => t + BinaryPrimitives.ReadUInt16LittleEndian(before.AsSpan(t - Int(t) + 4 + 2*n));
        int roster = Follow(Field(Follow(Field(Follow(12),19)),1));
        int list = Follow(Field(Follow(roster+4),14));
        Check(Int(list) == 3 && Int(Field(Follow(list+8),0)) == 1532, "隔離樣本定位");
        Check(after.Length == before.Length + 48 && before.AsSpan(0,8).SequenceEqual(after.AsSpan(0,8))
            && before.AsSpan(12,list-4).SequenceEqual(after.AsSpan(12,list-4))
            && before.AsSpan(list+16).SequenceEqual(after.AsSpan(list+16,before.Length-list-16)), "變動超出特性欄位");
        var damaged = (byte[])before.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(Field(Follow(list+8),0)), 1312);
        Reject(() => new SaveFile(Packed.Deflate(damaged),0).UnlockRoleTalents(153,[1533]), "清單含他人特性");
        damaged = (byte[])before.Clone();
        damaged[Field(Follow(list+4),1)] = 2;
        Reject(() => new SaveFile(Packed.Deflate(damaged),0).ReadRoleTalents(153), "未知布林值");
        foreach (int count in new[]{0, int.MaxValue})
        {
            damaged = (byte[])before.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(damaged.AsSpan(list),count);
            Reject(() => new SaveFile(Packed.Deflate(damaged),0).ReadRoleTalents(153), "特性向量長度異常");
        }
        after[before.Length] ^= 1;
        Reject(() => new SaveFile(Packed.Deflate(after),0).ReadRoleTalents(153), "新增特性歸屬欄位不符");
        Console.WriteLine("通過 15 檔共 201 筆特性、單項與批次解鎖、原始差異、劇情保護及錯誤引用。");
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int j = 0; j < VisualTreeHelper.GetChildrenCount(parent); j++)
        {
            var item = VisualTreeHelper.GetChild(parent,j);
            if (item is T typed) yield return typed;
            foreach (var inner in Find<T>(item)) yield return inner;
        }
    }

    internal static async Task RunUiAsync(string source, string work)
    {
        string root = Path.Combine(work, "RoleTalent", "GameData");
        foreach (var sub in new[]{"PlayerData","PlayerDataHistory"})
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, sub)).FullName;
            foreach (string name in new[]{"0","0.old","1","1.old"})
            {
                string file = Path.Combine(source,sub,name);
                if (File.Exists(file)) File.Copy(file, Path.Combine(dir,name));
            }
        }
        var before = SlotSnapshot.Open(root,0);
        var neighbor = SlotSnapshot.Open(root,1);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var owner = new BridgeWindow(false,root)
        {
            ShowActivated=false, ShowInTaskbar=false, WindowStartupLocation=WindowStartupLocation.Manual,
            Left=-16000, Top=-16000
        };
        Task Idle() => owner.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle).Task;
        Button Command(Window w,string label) => Find<Button>(w).Single(b => b.IsVisible && Equals(b.Content,label));
        async Task<BridgeWindow.SaveEditor> Open()
        {
            await Idle();
            var peer = new ButtonAutomationPeer(Command(owner,"特性"));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w => w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            return owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w => w.IsVisible);
        }
        async Task Click(Window w,string label)
        {
            var button = Command(w,label);
            Check(button.IsEnabled,label + " 無法操作");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (w.IsVisible && !w.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            while (!w.IsVisible && !owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
        }
        try
        {
            owner.Show();
            await owner.ScanAsync(root,0);
            owner.Navigate(1);
            owner.People!.SelectedIndex=1;
            var locked = await Open();
            Check(Find<CheckBox>(locked).All(b => !b.IsEnabled) && !Command(locked,"選取可解鎖特性").IsEnabled,
                "劇情與已解鎖項目應受保護");
            await Click(locked,"取消");
            owner.People.SelectedIndex=0;
            var dialog = await Open();
            var choice = Find<CheckBox>(dialog).Single(b => AutomationProperties.GetName(b) == "解鎖特性 1532");
            choice.IsChecked = true;
            await Click(dialog,"預覽變更");
            Check(Find<TextBlock>(dialog).Any(t => t.Text.Contains("奪船戰術") && !t.Text.Contains("劫掠")), "單項預覽");
            await Click(dialog,"返回編輯");
            Check(choice.IsChecked==true && SlotSnapshot.Open(root,0).Fingerprint==before.Fingerprint,"草稿及原檔");
            await Click(dialog,"選取可解鎖特性");
            await Click(dialog,"預覽變更");
            await Click(dialog,"確認寫回");
            string backup = dialog.Result?.BackupPath ?? throw new IOException("未建立特性備份");
            await Click(dialog,"完成");
            var written = new SaveFile(SlotSnapshot.Open(root,0).Data,0);
            Check(written.ReadRoleTalents(153).All(t=>t.Unlocked) && !written.ReadRoleTalents(131)[1].Unlocked,
                "批次寫回與他人劇情特性");
            var restore = await Open();
            await restore.PreviewAsync(backup);
            await Click(restore,"確認還原整槽");
            await Click(restore,"完成");
            Check(SlotSnapshot.Open(root,0).Fingerprint==before.Fingerprint &&
                SlotSnapshot.Open(root,1).Fingerprint==neighbor.Fingerprint,"特性還原或相鄰槽改變");
            Console.WriteLine("通過角色特性的介面選取、預覽返回、批次寫回及整槽還原。");
        }
        finally
        {
            foreach (var child in owner.OwnedWindows.Cast<Window>().ToArray()) child.Close();
            owner.Close();
        }
    }
}
