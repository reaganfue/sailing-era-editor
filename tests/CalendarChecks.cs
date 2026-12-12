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

internal static class CalendarChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException($"日期與港口驗收失敗，{reason}");
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException($"未攔截{reason}");
    }

    private static byte[] Unpack(byte[] data) => Packed.Inflate(data, 32 * 1024 * 1024);
    private static int RootTable(byte[] data,int index)
    {
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int root = 12 + Int(12);
        int field = root + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(root - Int(root) + 4 + index * 2));
        return field + Int(field);
    }

    internal static void Run(string root)
    {
        int files = 0, pairs = 0, popular = 0, plague = 0, tasks = 0, events = 0, titled = 0;
        for (int slot = 0; slot < 8; slot++)
        {
            string path = Path.Combine(root, "PlayerData",slot.ToString());
            CalendarDate? current = null;
            foreach (string item in new[] { path, path + ".old" }.Where(File.Exists))
            {
                var file = new SaveFile(File.ReadAllBytes(item),slot);
                var time = file.ReadCalendar(out var activities);
                var titles = file.ReadCalendarTaskTitles();
                var active = activities.Where(a => a.IsTask).ToArray();
                tasks += active.Length;
                events += time.Events;
                titled += active.Count(a => titles.TryGetValue(a.Id,out var title) && title.Name != "未核對");
                Check(activities.Length == active.Length + time.Events && active.Count(a => a.State.StartsWith("追蹤中")) == 1 &&
                    activities.All(a => a.Id > 0 && !a.Remaining.HasValue) && !time.TimedTask,
                    "進行中任務、追蹤、事件數或期限辨識");
                Check(!active.Any(a => titles.TryGetValue(a.Id,out var title) && title.Duration > 0),
                    "混入非進行中任務的期限");
                if (current != null)
                {
                    Check(current.Day.DayNumber - time.Day.DayNumber == current.Total - time.Total,
                        "同槽日期差與累計日差不符");
                    pairs++;
                }
                current = time;
                var ports = file.ReadCalendarPorts();
                Check(ports.Length == 168 && ports.Count(p => p.CanDevelop) == 153 &&
                    ports.All(p => p.Issue == null) && ports.Select(p => p.Values).SequenceEqual(file.ReadPortValues()),
                    "商港辨識、狀態結構或既有發展值不符");
                Check(ports.All(p => p.Status != 5 || p.Culture > 0), "大流行缺少文化");
                popular += ports.Count(p => p.Status == 5);
                plague += ports.Count(p => p.Status == 4);
                files++;
            }
        }
        Check(files == 15 && pairs == 7 && popular > 0 && plague > 0, "樣本不足");
        Check(tasks == 67 && events == 3118 && (titled == 0 || titled == tasks),"任務與事件樣本或本機名稱對照不符");
        Console.WriteLine($"通過 {tasks} 筆進行中任務與 {events} 筆事件查閱。本機任務名稱對照 {titled} 筆。");
        var original = File.ReadAllBytes(Path.Combine(root,"PlayerData","2"));
        var source = new SaveFile(original,2);
        var before = source.ReadCalendar();
        Check(source.WithCalendar(before.Day).AsSpan().SequenceEqual(original), "相同日期改寫壓縮資料");
        var next = before.Day.AddMonths(1);
        byte[] dateCandidate = source.WithCalendar(next);
        var dateFile = new SaveFile(dateCandidate,2);
        int delta = next.DayNumber - before.Day.DayNumber;
        Check(dateFile.ReadCalendar() == (before with { Day = next, Total = before.Total + delta }), "跨月日期與累計日");
        CheckActivities(original,next);
        byte[] expected = Unpack(original);
        int clock = RootTable(expected,25);
        int offset = clock + 4;
        foreach (int field in new[] { next.Year, next.Month, next.Day, before.Total + delta })
        {
            BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(offset),field);
            offset += 4;
        }
        Check(expected.AsSpan().SequenceEqual(Unpack(dateCandidate)), "日期以外資料變更");
        Reject(() => source.WithCalendar(before.Day.AddDays(-1)), "日期倒退");
        Reject(() => (before with { TimedTask = true }).Advance(next), "任務期限");
        Reject(() => (before with { Total = int.MaxValue }).Advance(next), "累計日溢位");
        BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(clock+8),2);
        BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(clock+12),31);
        Reject(() => new SaveFile(Packed.Deflate(expected),2).ReadCalendar(), "無效月日");

        var all = source.ReadCalendarPorts();
        var port = all.First(p => p.Status == 5 && p.CanExtend && p.CanAdjustWeight);
        var values = port.Values;
        Check(source.WithCalendarPort(values,port.Remaining,port.PopularWeight).AsSpan().SequenceEqual(original),
            "相同港口資料改寫壓縮資料");
        var changed = new PortValues(port.Id, values.Population + 1, values.Technology + 2, values.Trade + 3);
        int? remaining = port.Remaining + 1, weight = port.PopularWeight + 1;
        var bytes = source.WithCalendarPort(changed,remaining,weight);
        var edited = new SaveFile(bytes,2);
        Check(edited.ReadCalendar() == before && edited.ReadCalendarPorts().SequenceEqual(
            all.Select(p => p.Id == port.Id ? p with { Values = changed, Remaining = remaining, PopularWeight = weight } : p)),
            "狀態與發展變更或其他港口對照不符");
        Check(Unpack(edited.WithCalendarPort(values,port.Remaining,port.PopularWeight)).AsSpan().SequenceEqual(Unpack(original)),
            "調回原值未還原原始內容");
        Reject(() => source.VerifyCalendarPort(edited.WithCalendar(next),changed,remaining,weight), "港口以外變更");
        Reject(() => source.VerifyCalendar(bytes,before.Day), "日期以外變更");
        Reject(() => source.WithCalendarPort(values,0,port.PopularWeight), "零期數");
        Reject(() => source.WithCalendarPort(values,remaining,int.MaxValue), "大流行權重合計溢位");
        var blocked = all.First(p => p.CanDevelop && p.Disabled);
        Reject(() => source.WithCalendarPort(blocked.Values,blocked.Remaining,blocked.PopularWeight+1), "已停用權重");
        var normal = all.First(p => p.Status == 1 && p.CanDevelop);
        Reject(() => source.WithCalendarPort(normal.Values,2,normal.PopularWeight), "一般狀態強設期限");
        var supply = all.First(p => !p.CanDevelop);
        Reject(() => source.WithCalendarPort(supply.Values with { Trade = supply.Values.Trade+1 },supply.Remaining,supply.PopularWeight),
            "補給港改貿易");
        CheckTrend(source,original,all);
        Console.WriteLine($"通過 {pairs} 組日期差、跳日與跨月、異常日期、限期保護、商港發展、狀態期限及權重。{files} 檔有 {popular} 筆大流行、{plague} 筆瘟疫。");
    }

    private static void CheckActivities(byte[] original, DateOnly next)
    {
        byte[] bytes = Unpack(original);
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(p));
        int Follow(int p) => p + Int(p);
        int Field(int p,int n) => p + BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(p - Int(p) + 4 + 2 * n));
        int First(int p,int n) => Follow(Follow(Field(p,n)) + 4);
        // 隔離樣本沒有進行中倒數。在記憶體將目標組欄位改作 RemianDays，驗證明記 0 也不可跳日。
        int row = First(RootTable(bytes,11),2);
        int id = Int(Field(row,0)), days = Field(row,1);
        int v = row - Int(row);
        Check(Field(row,2) == row && days > row,"合成限期任務欄位錯誤");
        bytes.AsSpan(v + 6,2).CopyTo(bytes.AsSpan(v + 8,2));
        bytes.AsSpan(v + 6,2).Clear();
        foreach (int n in new[] { 15, 0 })
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(days),n);
            var limited = new SaveFile(Packed.Deflate(bytes),2);
            var time = limited.ReadCalendar(out var entries);
            Check(time.TimedTask && entries.Single(a => a.IsTask && a.Id == id).Remaining == n,"有期限任務辨識錯誤");
            Reject(() => limited.WithCalendar(next),"有記錄期限的任務跳日");
        }
        bytes = Unpack(original);
        int entry = First(RootTable(bytes,23),1);
        int flags = Follow(Field(First(entry,1),0));
        Check(Int(flags) > 0,"事件條件缺少標記");
        bytes[flags + 4] = 2;
        Reject(() => new SaveFile(Packed.Deflate(bytes),2).WithCalendar(next),"無法辨識的事件條件");
    }

    private static void CheckTrend(SaveFile source, byte[] original, CalendarPort[] all)
    {
        var local = all.First(p => p.TrendLock == null && p.Culture == 0 && p.Status == 1);
        int[] choices = CalendarPort.TradeCultures.Keys.Where(id => id != local.ExcludedCulture).ToArray();
        Check(choices.Length >= 22 && local.Remaining < 0,"可用外來文化與一般狀態");
        byte[] bytes = source.WithCalendarPort(local.Values,2,local.PopularWeight,choices[0]);
        var changed = new SaveFile(bytes,2);
        var expected = local with { Status = 5, Culture = choices[0], Remaining = 2 };
        Check(changed.ReadCalendarPorts().SequenceEqual(all.Select(p => p.Id == local.Id ? expected : p)),
            "指定大流行後文化或其他港口不符");

        // 原檔前段只容許長度、目前狀態、期限和本港文化向量項四處差異。
        byte[] before = Unpack(original), after = Unpack(bytes);
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(before.AsSpan(p));
        int Field(int p,int n) => p + BinaryPrimitives.ReadUInt16LittleEndian(before.AsSpan(p - Int(p) + 4 + n * 2));
        int Follow(int p) => p + Int(p);
        int vector = Follow(Field(RootTable(before,29),1));
        int row = Enumerable.Range(0,Int(vector)).Select(i => Follow(vector+4+4*i)).Single(r => Int(Field(r,1)) == local.Id);
        int weights = Follow(Field(Follow(Field(row,0)),5));
        int status = Field(Follow(weights+4),4);
        int duration = Field(Follow(Field(row,10)),1);
        int culturePointer = weights+8;
        Check(after.Length > before.Length && culturePointer + BinaryPrimitives.ReadInt32LittleEndian(after.AsSpan(culturePointer)) > before.Length,
            "缺少文化欄時應建立本港的新表");
        foreach (int p in new[] { 8, status, duration, culturePointer }) after.AsSpan(p,4).CopyTo(before.AsSpan(p));
        Check(before.AsSpan().SequenceEqual(after.AsSpan(0,before.Length)),"原有文化表或其他資料遭覆寫");
        var second = changed.WithCalendarPort(local.Values,3,local.PopularWeight,choices[1]);
        Check(Unpack(second).Length == after.Length && new SaveFile(second,2).ReadCalendarPorts().Single(p => p.Id == local.Id)
            == (expected with { Culture = choices[1], Remaining = 3 }),"再次指定文化重複新增資料或讀回不符");
        Reject(() => source.WithCalendarPort(local.Values,2,local.PopularWeight,local.ExcludedCulture),"同港文化");
        Reject(() => source.WithCalendarPort(local.Values,2,local.PopularWeight,24),"沒有對應貨品的文化");
        Reject(() => source.WithCalendarPort(local.Values,2,local.PopularWeight,999),"圖鑑外文化");
        var blocked = all.First(p => p.Status == 4 && p.CanExtend);
        Reject(() => source.WithCalendarPort(blocked.Values,blocked.Remaining,blocked.PopularWeight,choices[0]),"覆蓋未結束的瘟疫");
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is T element) yield return element;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    internal static async Task RunUiAsync(string source, string work)
    {
        string root = Path.Combine(work,"Calendar","GameData");
        string backups = Path.Combine(work,"Calendar","Backups");
        foreach (string name in new[] { "PlayerData/2", "PlayerData/2.old", "PlayerDataHistory/0", "PlayerDataHistory/0.old" })
        {
            string target = Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(Path.Combine(source,name))) File.Copy(Path.Combine(source,name),target);
        }
        var snapshot = SlotSnapshot.Open(root,2);
        var file = new SaveFile(snapshot.Data,2);
        var port = file.ReadCalendarPorts().First(p => p.Status == 5 && p.CanAdjustWeight && p.CanExtend);
        var normal = file.ReadCalendarPorts().First(p => p.TrendLock == null && p.Culture == 0 && p.Status == 1);
        var voyage = file.ReadVoyageResources();
        var owner = new BridgeWindow(false,root)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000,
            ShowInTaskbar = false, ShowActivated = false
        };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Button ButtonNamed(Window w,string label) => Find<Button>(w).Single(b => b.IsVisible && Equals(b.Content,label));
        async Task Idle() => await owner.Dispatcher.InvokeAsync(() => {},DispatcherPriority.ApplicationIdle,timeout.Token);
        owner.Show();
        try
        {
            foreach (string field in new[] { "年", "大流行權重", "大流行期數", "艦隊歷練", "補給艙數" })
            {
                await owner.ScanAsync(root,2);
                if (field == "年")
                {
                    owner.Navigate(9,normal.Id);
                    await Idle();
                    var panel = Find<Expander>(owner).Single(c => AutomationProperties.GetName(c) == "跳日前核對");
                    panel.IsExpanded = true;
                    await Idle();
                    var list = Find<DataGrid>(panel).Single();
                    var kind = Find<ComboBox>(panel).Single();
                    var query = Find<TextBox>(panel).Single();
                    var time = file.ReadCalendar(out var activities);
                    Check(list.IsReadOnly && list.Items.Count == activities.Length,"任務與事件唯讀清單");
                    kind.SelectedItem = "事件";
                    Check(list.Items.Count == time.Events,"事件篩選筆數");
                    kind.SelectedItem = "有期限資料的任務";
                    Check(list.Items.Count == 0,"無限期資料時誤判");
                    kind.SelectedItem = "任務";
                    int task = activities.First(a => a.IsTask).Id;
                    query.Text = "#" + task;
                    Check(list.Items.Count == 1,"任務編號篩選");
                    if (file.ReadCalendarTaskTitles().TryGetValue(task,out var title))
                    {
                        query.Text = title.Name;
                        Check(list.Items.Count == 1,"任務名稱篩選");
                    }
                    query.Text = "不存在的任務";
                    Check(list.Items.Count == 0 && owner.Rows!.Items.Count == 168,"任務篩選誤改港口清單");
                    panel.IsExpanded = false;
                    var menu = Find<ComboBox>(owner).Single(c => AutomationProperties.GetName(c) == "港口狀態");
                    menu.SelectedItem = "補給港";
                    await Idle();
                    var grid = owner.Rows!;
                    Check(grid.Items.Count > 1 && grid.SelectedItem == null && !ButtonNamed(owner,"編輯港口").IsEnabled,
                        "篩選移除原港口時誤選其他地點");
                    var place = grid.Items[0];
                    Check(new[] { "Population","Technology","Trade" }.All(k => place.GetType().GetProperty(k)!.GetValue(place) == null),
                        "補給港不應顯示發展欄位");
                }
                if (field is "大流行權重" or "大流行期數")
                {
                    owner.Navigate(3);
                    owner.Filter!.Text = (field == "大流行權重" ? port.Id : normal.Id).ToString();
                    await Idle();
                    ButtonNamed(owner,"發展與商情").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Check(owner.ActiveTab == 9 && owner.Rows!.Items.Count == 168,"從港口開啟商情");
                }
                else owner.Navigate(field == "年" ? 9 : 0);
                await Idle();
                string command = field switch { "年" => "調整日期", "大流行權重" or "大流行期數" => "編輯港口", _ => "補給與歷練" };
                var peer = new ButtonAutomationPeer(ButtonNamed(owner,command));
                ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
                while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w => w.IsVisible))
                    await Task.Delay(20,timeout.Token);
                await Idle();
                var editor = owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w => w.IsVisible);
                async Task Click(string label)
                {
                    var button = ButtonNamed(editor,label);
                    Check(button.IsEnabled,"停用按鈕 " + label);
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(20,timeout.Token);
                    await Idle();
                }
                var input = Find<TextBox>(editor).Single(t => AutomationProperties.GetName(t) == field);
                if (field == "大流行期數")
                {
                    Check(!input.IsEnabled,"尚未指定文化就能修改期數");
                    Find<ComboBox>(editor).Single(c => AutomationProperties.GetName(c) == "指定大流行文化").SelectedIndex = 1;
                    Check(input.IsEnabled,"選擇文化後期數未啟用");
                }
                input.Text = (int.Parse(input.Text)+1).ToString();
                if (field == "年")
                {
                    await Click("預覽變更");
                    Check(Find<TextBlock>(editor).Any(t => t.Text.Contains("請先確認跳日風險")),"未確認跳日風險");
                    Find<CheckBox>(editor).Single().IsChecked = true;
                }
                if (field == "補給艙數") await Click("依艙位補滿");
                await Click("預覽變更");
                Check(SlotSnapshot.Open(root,2).Fingerprint == snapshot.Fingerprint,"預覽不得寫入");
                await Click("確認寫回");
                var result = editor.Result ?? throw new InvalidDataException(field+" 寫回失敗");
                var read = new SaveFile(SlotSnapshot.Open(root,2).Data,2);
                Check(field switch
                {
                    "年" => read.ReadCalendar().Day == file.ReadCalendar().Day.AddYears(1),
                    "大流行權重" => read.ReadCalendarPorts().Single(p => p.Id == port.Id).PopularWeight == port.PopularWeight+1,
                    "大流行期數" => read.ReadCalendarPorts().Single(p => p.Id == normal.Id) is { Status: 5, Culture: > 0, Remaining: 2 },
                    "艦隊歷練" => read.FleetExperience == voyage.Experience+1,
                    _ => read.Supplies == voyage.Capacity + VoyageResources.PerSlot
                },field + " 寫回與讀回");
                await Click("完成");
                while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
                var restored = result.Restore(result.BackupPath!,backups,
                    bytes => Check(bytes.AsSpan().SequenceEqual(snapshot.Data),field + " 備份還原"));
                Check(restored.Fingerprint == snapshot.Fingerprint,field + " 還原後整組比對");
            }
            Console.WriteLine("通過日期、商港定位、指定大流行文化與期數、抽選權重、歷練與補給艙分配的介面預覽、寫回和還原。");
        }
        finally { owner.Close(); }
    }
}
