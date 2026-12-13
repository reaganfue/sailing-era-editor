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

internal static class CrewEmploymentChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException("雇用與解僱驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("雇用未攔截" + reason);
    }

    private static PortSeaman Person(SaveFile file, int id) => file.ReadSeamen().Single(p => p.Id == id);
    private static CrewEmployment Plan(SaveFile file, int id) => file.ReadCrewEmployment(Person(file,id));
    private static byte[] Raw(byte[] bytes) => Packed.Inflate(bytes, 32 << 20);

    // 獨立找出指定的角色表，核對只有該表的 vtable 位移與在隊旗標位置可以變動。
    private static int Locate(byte[] data, int id)
    {
        int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at,4));
        int Pointer(int at) => at + Int(at);
        int Field(int row,int index) => row + BinaryPrimitives.ReadUInt16LittleEndian(
            data.AsSpan(row - Int(row) + 4 + index * 2,2));
        IEnumerable<int> Rows(int p)
        {
            int v = Pointer(p);
            return Enumerable.Range(0,Int(v)).Select(i => Pointer(v + 4 + i * 4));
        }
        int owner = Pointer(Field(Pointer(12),19));
        return Rows(Field(owner,4)).SelectMany(r => Rows(Field(r,2))).Single(t => Int(Field(t,2)) == id);
    }

    internal static void Run(string root)
    {
        if (Game.Build() != Game.Supported)
        {
            Console.WriteLine("未執行酒館雇用與解僱，缺少本機同版薪資資料。");
            return;
        }
        var rates = Enumerable.Range(6001,314).Select(CrewEmployment.Monthly).ToArray();
        Check(rates.Count(n => n == 1000) == 224 && rates.Count(n => n == 3000) == 60 &&
            rates.Count(n => n == 5000) == 30, "314 筆船員薪資");
        string path = Path.Combine(root,"PlayerData");
        int files = 0, waiting = 0, working = 0;
        foreach (var name in Enumerable.Range(0,8).SelectMany(i => i == 7 ? new[] { "7" } : new[] { $"{i}", $"{i}.old" }))
        {
            var save = new SaveFile(File.ReadAllBytes(Path.Combine(path,name)), name[0]-'0');
            var people = save.ReadSeamen();
            var employed = people.Where(p => p.Employed).ToArray();
            var first = save.ReadCrewEmployment(people.First(p => !p.Employed));
            Check(first.Count == employed.Length && first.Total == employed.Length * 1000 &&
                (first.LockReason == null) == (employed.Length < CrewEmployment.Limit), "人數上限與名冊月薪");
            foreach (var member in employed)
            {
                var plan = save.ReadCrewEmployment(member);
                if (save.ReadCrewAssignment(member).Current != null)
                {
                    Check(plan.LockReason?.Contains("撤任") == true, "已任職須先撤任");
                    working++;
                }
                else
                {
                    Check(plan.LockReason == null && plan.NextCount == 2, "待命應可解僱");
                    waiting++;
                }
            }
            files++;
        }
        Check(files == 15 && working == 34 && waiting == 2, "隔離樣本雇員狀態");
        byte[] bytes = File.ReadAllBytes(Path.Combine(path,"3"));
        var source = new SaveFile(bytes,3);
        var original = source.ReadSeamen();
        var firstHire = Plan(source,6134);
        Check(firstHire is { Count: 0, NextCount: 1, Salary: 1000, Total: 0, NextTotal: 1000 }, "首次雇用");
        var hired = source.WithCrewEmployment(firstHire);
        source.VerifyCrewEmployment(hired,firstHire);
        var current = new SaveFile(hired,3);
        var raw = Raw(bytes);
        var after = Raw(hired);
        int row = Locate(raw,6134);
        Check(after.Length == raw.Length + 48 && after[row+6] == 1 && after[row+7] == 1 &&
            BinaryPrimitives.ReadInt32LittleEndian(after.AsSpan(row,4)) == row-raw.Length, "首次雇用應追加獨立欄位索引");
        foreach (int address in new[] {8,row}) raw.AsSpan(address,4).CopyTo(after.AsSpan(address,4));
        after[row+6] = raw[row+6];
        Check(after.AsSpan(0,raw.Length).SequenceEqual(raw) &&
            current.ReadSeamen().SequenceEqual(original.Select(p => p.Id == 6134 ? p with { Employed = true } : p)) &&
            Person(current,6052) == Person(source,6052), "雇用應保留同港對照與所有其他位元組");
        Reject(() => current.WithCrewEmployment(firstHire), "原船員已雇用");
        Reject(() => source.WithCrewEmployment(firstHire with { Salary = 1 }), "薪資被竄改");
        Reject(() => source.WithCrewEmployment(firstHire with { Member = firstHire.Member with { Port = 101 } }), "港口不符");
        Reject(() => source.ReadCrewEmployment(firstHire.Member with { Id = source.Hero }), "劇情角色");
        Reject(() => source.VerifyCrewEmployment(current.WithCoins(current.Coins == 1 ? 2 : 1),firstHire), "夾帶金額");
        raw[row+6] = 1;
        Reject(() => new SaveFile(Packed.Deflate(raw),3).WithCrewEmployment(firstHire),"未知旗標占用");
        foreach (int id in new[] {6060,6301}) current = new SaveFile(current.WithCrewEmployment(Plan(current,id)),3);
        var full = Plan(current,6052);
        Check(full.Count == 3 && full.Total == 9000 && full.LockReason != null, "三種月薪合計與人數上限");
        Reject(() => current.WithCrewEmployment(full), "第 4 名雇員");

        // 兩名已有雇用紀錄的待命者與一名已任職者。6060 的空職務帶獨立 vtable。
        var baseline = File.ReadAllBytes(Path.Combine(path,"2.old"));
        var old = new SaveFile(baseline,2);
        Reject(() => old.WithCrewEmployment(Plan(old,6008)), "解僱在職人員");
        var free = new SaveFile(old.WithCrewEmployment(Plan(old,6149)),2);
        Check(Raw(free.WithCrewEmployment(Plan(free,6149))).SequenceEqual(Raw(baseline)), "解僱再雇用應還原原生欄位");
        var added = new SaveFile(free.WithCrewEmployment(Plan(free,6060)),2);
        var job = added.ReadCrewAssignment(Person(added,6060));
        var vacancy = job.Targets.First(t => t.CabinId == 122 && t.PersonId == 0);
        var posted = new SaveFile(added.WithCrewAssignment(job,vacancy),2);
        Reject(() => posted.WithCrewEmployment(Plan(posted,6060)), "新派任的船員");
        var standby = new SaveFile(posted.WithCrewAssignment(posted.ReadCrewAssignment(Person(posted,6060)),null),2);
        var dismissed = new SaveFile(standby.WithCrewEmployment(Plan(standby,6060)),2);
        var again = new SaveFile(dismissed.WithCrewEmployment(Plan(dismissed,6060)),2);
        Check(again.ReadCrewAssignment(Person(again,6060)).Targets.Contains(vacancy) &&
            again.ReadSeamen().SequenceEqual(added.ReadSeamen()) && again.Coins == old.Coins &&
            again.FleetExperience == old.FleetExperience, "雇用、派任、撤任、解僱及再雇用");
        Console.WriteLine("通過 15 檔雇用名冊、314 筆月薪、首次雇用、三人限制、派任與解僱循環及同港對照。");
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); ++i)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is T item) yield return item;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    internal static async Task RunUiAsync(string source, string work)
    {
        string root = Path.Combine(work, "CrewEmployment", "GameData");
        foreach (string sub in new[] { "PlayerData", "PlayerDataHistory" })
        {
            string folder = Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            foreach (string name in new[] { "0", "0.old", "2", "2.old", "3", "3.old" })
            {
                var origin = Path.Combine(source,sub,name);
                if (File.Exists(origin)) File.Copy(origin,Path.Combine(folder,name));
            }
        }
        var owner = new BridgeWindow(false,root)
        {
            Left = -12000, Top = -12000, Width = 960, Height = 620, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        Task Idle() => owner.Dispatcher.InvokeAsync(() => { },DispatcherPriority.ApplicationIdle,timeout.Token).Task;
        Button ButtonNamed(Window w,string name) => Find<Button>(w).Single(b => b.IsVisible && Equals(b.Content,name));
        ComboBox Group() => Find<ComboBox>(owner).Single(c => AutomationProperties.GetName(c) == "人物分類");
        async Task<BridgeWindow.SaveEditor> Open(string name)
        {
            await Idle();
            var button = ButtonNamed(owner,name);
            Check(button.IsEnabled && button.TranslatePoint(new Point(0,button.ActualHeight),owner.Viewport).Y <= owner.Viewport.ActualHeight,
                "最小視窗操作 " + name);
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w => w.IsVisible)) await Task.Delay(20,timeout.Token);
            await Idle();
            return owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w => w.IsVisible);
        }
        async Task Click(Window w,string name)
        {
            var button = ButtonNamed(w,name);
            Check(button.IsEnabled,name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (w.IsVisible && !w.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            while (!w.IsVisible && !owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
        }
        SlotSnapshot Current() => SlotSnapshot.Open(root,3);
        var original = Current();
        var other = SlotSnapshot.Open(root,2);
        try
        {
            owner.Show();
            await owner.ScanAsync(root,2);
            owner.Navigate(8);
            owner.Filter!.Text = "#6149";
            await Idle();
            Check(!ButtonNamed(owner,"解僱船員").IsEnabled, "有職務不得解僱");
            await owner.ScanAsync(root,3);
            owner.Navigate(8);
            Group().SelectedItem = "招募名冊";
            owner.Filter!.Text = "#6134";
            var canceled = await Open("雇用船員");
            await Click(canceled,"預覽變更");
            Check(Find<TextBlock>(canceled).Any(t => t.Text.Contains("#6134") && t.Text.Contains("0 → 1 人") &&
                t.Text.Contains("每月薪資合計")), "雇用預覽");
            await Click(canceled,"返回編輯");
            await Click(canceled,"取消");
            Check(Current().Fingerprint == original.Fingerprint, "取消不應寫回");
            var hire = await Open("雇用船員");
            await Click(hire,"預覽變更");
            await Click(hire,"確認寫回");
            string backup = hire.Result?.BackupPath ?? throw new IOException("未備份雇用前存檔。");
            await Click(hire,"完成");
            Check(Group().SelectedIndex == 2 && owner.Filter?.Text == "#6134" &&
                Person(new SaveFile(Current().Data,3),6134).Employed, "雇用後應跟隨原船員");
            var dismiss = await Open("解僱船員");
            await Click(dismiss,"預覽變更");
            await Click(dismiss,"確認寫回");
            string dismissalBackup = dismiss.Result?.BackupPath ?? throw new IOException("未備份解僱前存檔。");
            await Click(dismiss,"完成");
            Check(Group().SelectedIndex == 3 && !Person(new SaveFile(Current().Data,3),6134).Employed, "解僱後應回到招募名冊");
            var undo = await Open("雇用船員");
            await undo.PreviewAsync(dismissalBackup);
            await Click(undo,"確認還原整槽");
            await Click(undo,"完成");
            Check(Group().SelectedIndex == 2 && Person(new SaveFile(Current().Data,3),6134).Employed, "還原解僱後應重選原人");
            var restore = await Open("解僱船員");
            await restore.PreviewAsync(backup);
            await Click(restore,"確認還原整槽");
            await Click(restore,"完成");
            Check(Current().Fingerprint == original.Fingerprint && SlotSnapshot.Open(root,2).Fingerprint == other.Fingerprint,
                "雇用備份還原或相鄰槽");
            Console.WriteLine("通過雇用與解僱介面、最小視窗、預覽、取消、重選原人、整槽還原及相鄰槽位保護。");
        }
        finally
        {
            foreach (Window child in owner.OwnedWindows.Cast<Window>().ToArray()) child.Close();
            owner.Close();
        }
    }
}
