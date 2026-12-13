using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SailingEra;

internal static class RoleLanguageChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("語言驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截語言異常，" + reason);
    }

    internal static void Run(string source)
    {
        string dir = Path.Combine(source,"PlayerData");
        int count = 0, files = 0;
        for (int slot = 0; slot <= 7; slot++)
        foreach (string suffix in new[] { "", ".old" })
        {
            string path = Path.Combine(dir,slot+suffix);
            if (!File.Exists(path)) continue;
            var file = new SaveFile(File.ReadAllBytes(path),slot);
            var roster = file.ReadRoleLanguages();
            Check(roster.Select(p => p.RoleId).SequenceEqual(file.ReadRoles().Select(r => r.Id)) &&
                roster.All(r => r.InTeam && r.Known.Length is >= 1 and <= 5 && r.Known.All(RoleLanguages.Recognized)),
                "固定隊員與招募名冊混淆，或出現無法辨識的語言");
            files++;
            count += roster.Length;
        }
        Check(files == 15 && count == 70, "隔離樣本不符");
        var zero = File.ReadAllBytes(Path.Combine(dir,"0"));
        var original = new SaveFile(zero,0);
        var members = original.ReadRoleLanguages();
        Check(members.Length == 2 && members.All(m => m.Known is [15]) &&
            RoleLanguages.Missing(members).Length == 30, "0 號固定隊員應只會阿拉伯語");
        Reject(() => RoleLanguages.CompleteTeam(members), "全隊空位不足");
        Check(original.WithRoleLanguages(Array.Empty<LanguageAddition>()).SequenceEqual(zero), "無變更不應重寫");

        // 單人新增再補滿，對照另一位隊員。原有的語言永遠排在新增項目之前。
        var changes = new[] { new LanguageAddition(131,new[] { 27, 1, 19 }) };
        var first = original.WithRoleLanguages(changes);
        var edited = new SaveFile(first,0);
        var after = edited.ReadRoleLanguages();
        Check(after.Single(m => m.RoleId == 131).Known is [15,27,1,19] &&
            after.Single(m => m.RoleId == 153).Known is [15], "順序或對照隊員不符");
        byte[] Add(SaveFile save, int role, params int[] ids) =>
            save.WithRoleLanguages(new[] { new LanguageAddition(role,ids) });
        var full = new SaveFile(Add(edited,131,5),0);
        Check(full.ReadRoleLanguages().Single(m => m.RoleId == 131).Known is [15,27,1,19,5], "第 4 → 5 種");
        Reject(() => Add(full,131,6), "第六種語言");
        Reject(() => Add(original,131,15), "已學語言");
        Reject(() => Add(original,131,7,7), "重複語言");
        Reject(() => Add(original,131,32), "未知編號");
        Reject(() => Add(original,6008,1), "修改招募船員");
        Reject(() => original.WithRoleLanguages(changes.Concat(changes).ToArray()), "同一人重複指定");
        Reject(() => original.VerifyRoleLanguages(edited.WithCoins(edited.Coins == 1 ? 2 : 1),changes), "夾帶金額變更");
        CheckPointers(zero,first);

        var large = new SaveFile(File.ReadAllBytes(Path.Combine(dir,"7")),7);
        var team = large.ReadRoleLanguages();
        Check(RoleLanguages.Missing(team) is [10,30,31], "第 7 槽應缺日耳曼語、玻里尼西亞土語及盧恩文");
        var plan = RoleLanguages.CompleteTeam(team);
        var bytes = large.WithRoleLanguages(plan);
        var done = new SaveFile(bytes,7).ReadRoleLanguages();
        Check(plan.Sum(p => p.Ids.Length) == 3 && RoleLanguages.CompleteTeam(done).Length == 0 &&
            done.Zip(team).All(p => p.First.Known.Length <= 5 && p.First.Known.Take(p.Second.Known.Length)
                .SequenceEqual(p.Second.Known)), "全隊分配、保留已學或再次操作不符");
        Console.WriteLine($"通過 {files} 檔 {count} 筆固定隊員語言、保留原值、單人上限、全隊補齊及欄位衝突。");
    }

    private static void CheckPointers(byte[] original, byte[] first)
    {
        byte[] data = Packed.Inflate(original,32 << 20);
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Follow(int p) => p + Int(p);
        int Field(int t, int index) => t + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(t-Int(t)+4+index*2));
        int team = Follow(Field(Follow(Field(Follow(12),19)),1));
        int field = Field(Follow(team+8),16);
        var changed = Packed.Inflate(first,32 << 20);
        Check(data.AsSpan(0,8).SequenceEqual(changed.AsSpan(0,8)) &&
            data.AsSpan(12,field-12).SequenceEqual(changed.AsSpan(12,field-12)) &&
            data.AsSpan(field+4).SequenceEqual(changed.AsSpan(field+4,data.Length-field-4)),
            "主檔原區段僅可改變長度及所選角色的語言指標");
        // 模擬既有超額存檔。只改另一名角色必須完整保留原有六種語言。
        using var writer = new InventoryWriter(data);
        writer.Write(field);
        writer.Point(field,writer.Position);
        writer.Write(6);
        foreach (int id in new[] { 15,5,8,9,10,31 }) writer.Write(id);
        var high = new SaveFile(Packed.Deflate(writer.Finish()),0);
        var check = new SaveFile(high.WithRoleLanguages(new[] { new LanguageAddition(153,new[] { 27 }) }),0);
        Check(check.ReadRoleLanguages()[1].Known is [15,5,8,9,10,31],"原有高值遭截斷");
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(field),Follow(Field(Follow(team+4),16))-field);
        Reject(() => new SaveFile(Packed.Deflate(data),0).ReadRoleLanguages(), "語言向量跨角色");
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is T item) yield return item;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    internal static async Task RunUiAsync(string source, string work)
    {
        string root = Path.Combine(work,"Languages","GameData");
        foreach (var sub in new[] { "PlayerData","PlayerDataHistory" })
        {
            var folder = Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            foreach (var name in new[] { "0","0.old","7" })
            {
                string path = Path.Combine(source,sub,name);
                if (File.Exists(path)) File.Copy(path,Path.Combine(folder,name));
            }
        }
        var original = SlotSnapshot.Open(root,0);
        var before = SlotSnapshot.Open(root,7);
        var owner = new BridgeWindow(false,root)
        {
            ShowInTaskbar = false, ShowActivated = false, Left = -12000, Top = -12000,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        Task Idle() => owner.Dispatcher.InvokeAsync(() => {},DispatcherPriority.ApplicationIdle).Task;
        static Button Command(Window w,string title) =>
            Find<Button>(w).Single(b => b.IsVisible && Equals(b.Content,title));
        static CheckBox Language(Window w,string language) =>
            Find<CheckBox>(w).Single(b => Equals(b.Content,language));
        static RadioButton All(Window w) => Find<RadioButton>(w).Single(b => Equals(b.Content,"全隊補齊缺少語言"));
        async Task<BridgeWindow.SaveEditor> Open()
        {
            await Idle();
            var peer = new ButtonAutomationPeer(Command(owner,"語言"));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w => w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            return owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w => w.IsVisible);
        }
        async Task Click(Window w, string button)
        {
            var action = Command(w,button);
            Check(action.IsEnabled,button + "未啟用");
            action.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (w.IsVisible && !w.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            while (!w.IsVisible && !owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
        }
        try
        {
            owner.Show();
            await owner.ScanAsync(root,0);
            owner.Navigate(1);
            owner.People!.SelectedIndex = 1;
            var one = await Open();
            Check(!All(one).IsEnabled && !Language(one,"阿拉伯語").IsEnabled, "空位不足與已學語言保護");
            foreach (string name in new[] { "日語","漢語","葡萄牙語","英語" })
                Language(one,name).IsChecked = true;
            Check(!Language(one,"德語").IsEnabled, "已滿額不得再加");
            await Click(one,"預覽變更");
            Check(Find<TextBlock>(one).Any(t => t.Text.Contains("納賽爾") && t.Text.Contains("1 → 5 種")), "單人預覽");
            await Click(one,"返回編輯");
            Check(Language(one,"漢語").IsChecked == true, "保留語言草稿");
            await Click(one,"取消");
            Check(SlotSnapshot.Open(root,0).Fingerprint == original.Fingerprint, "取消後有寫入");

            await owner.ScanAsync(root,7);
            owner.Navigate(1);
            var batch = await Open();
            Check(All(batch).IsEnabled, "全隊分配未啟用");
            All(batch).IsChecked = true;
            await Click(batch,"預覽變更");
            Check(Find<TextBlock>(batch).Any(t => t.Text.Contains("28 → 31 種") && t.Text.Contains("盧恩文")), "全隊預覽");
            await Click(batch,"確認寫回");
            var backup = batch.Result?.BackupPath ?? throw new IOException("語言寫回未建立備份");
            await Click(batch,"完成");
            var after = new SaveFile(SlotSnapshot.Open(root,7).Data,7);
            Check(RoleLanguages.Missing(after.ReadRoleLanguages()).Length == 0 && owner.SelectedSlot == 7,
                "寫回後隊伍語言或槽位不符");
            var restore = await Open();
            Check(!All(restore).IsEnabled, "已補齊仍能重複分配");
            await restore.PreviewAsync(backup);
            await Click(restore,"確認還原整槽");
            await Click(restore,"完成");
            Check(SlotSnapshot.Open(root,7).Fingerprint == before.Fingerprint &&
                SlotSnapshot.Open(root,0).Fingerprint == original.Fingerprint,"還原或對照槽位不符");
            Console.WriteLine("通過單人語言預覽與取消、全隊補齊寫回、重讀、還原及對照槽位保護。");
        }
        finally { owner.Close(); }
    }
}
