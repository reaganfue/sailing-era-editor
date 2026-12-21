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

internal static class OfficerChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException("同伴派任驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("同伴派任未攔截" + reason);
    }

    private static byte[] Raw(byte[] data) => Packed.Inflate(data, 32 << 20);

    internal static void Run(string root)
    {
        int captains = 0, assigned = 0, free = 0;
        var duties = new HashSet<int>();
        byte[] Slot(string name) => File.ReadAllBytes(Path.Combine(root,"PlayerData",name));
        for (int i = 0; i < 8; i++)
        foreach (var suffix in i == 7 ? new[] { "" } : new[] { "", ".old" })
        {
            var file = new SaveFile(Slot(i + suffix), i);
            var fleet = file.ReadFleet();
            var dutiesById = file.ReadShipDuties();
            Check(dutiesById.Count == fleet.Sum(s => s.Cabins.Count(c => c.HeroId != 0)), "漏列現役職務");
            foreach (var (id, duty) in dutiesById)
            {
                var ship = fleet[duty.Index];
                Check(duty.Ship.Guid == ship.Guid && ship.Cabins.Any(c => c.Guid == duty.Cabin.Guid && c.HeroId == id) &&
                    duty.JobId > 0 && duty.Title != "職務未核對", "船隻、艙位、角色與職稱對照");
            }
            foreach (var member in file.ReadRoles())
            {
                var plan = file.ReadOfficerAssignment(member.Id);
                if (fleet.Any(s => s.Captain == member.Id))
                {
                    Check(plan.LockReason != null && plan.Targets.Length == 0, "主角或僚艦船長未保護");
                    var duty = dutiesById[member.Id];
                    Check(duty.Cabin.Id == 103 && duty.Ship.Captain == member.Id &&
                        duty.Title == (member.Id == file.Hero ? "旗艦船長" : "僚艦艦長"), "船長職務與船隻不符");
                    captains++;
                    continue;
                }
                Check(plan.LockReason == null && plan.Targets.All(p => p.PersonId < 6001 &&
                    !fleet.Any(s => s.Captain > 0 && s.Captain == p.PersonId) && p.CabinId is not (103 or 118)),
                    "原生職務、雇員或非職務艙位");
                Check(dutiesById.GetValueOrDefault(member.Id)?.Cabin.Guid == plan.Current?.Guid, "職務與派任預覽不同");
                if (plan.Current == null) free++;
                else { assigned++; duties.Add(plan.Current.JobId); }
            }
        }
        Check((captains,assigned,free,duties.Count) == (23,45,2,14), "角色與艙位樣本數");
        var original = Slot("4");
        var source = new SaveFile(original,4);
        var before = source.ReadOfficerAssignment(131);
        var target = before.Targets.Single(p => p.PersonId == 119);
        var crew = source.ReadSeamen().First(p => p.Employed);
        var witness = source.ReadCrewAssignment(crew);
        var leader = source.ReadOfficerAssignment(source.Hero);
        Reject(() => source.WithOfficerAssignment(leader,null), "主角撤任");
        Reject(() => source.WithOfficerAssignment(before,leader.Current), "船長室");
        Reject(() => source.WithOfficerAssignment(before,witness.Current), "酒館雇員");
        Reject(() => source.WithOfficerAssignment(before with { ShipGuid = 0 },target), "船隻識別不符");
        var swapped = source.WithOfficerAssignment(before,target);
        var read = new SaveFile(swapped,4);
        var back = read.ReadOfficerAssignment(131);
        Check(back.Current == (target with { PersonId = 131 }) &&
            read.ReadOfficerAssignment(119).Current == (before.Current! with { PersonId = 119 }) &&
            read.ReadCrewAssignment(crew).Current == witness.Current && read.FleetExperience == source.FleetExperience,
            "交換雙方、雇員或共用歷練");
        Reject(() => read.WithOfficerAssignment(before,target), "重放原交換");
        Reject(() => source.VerifyOfficerAssignment(read.WithCoins(1),before,target), "夾帶金額修改");
        var reversed = read.WithOfficerAssignment(back,back.Targets.Single(p => p.PersonId == 119));
        Check(Raw(reversed).SequenceEqual(Raw(original)), "交換兩次應還原原檔資料");
        var off = new SaveFile(source.WithOfficerAssignment(before,null),4);
        var standby = off.ReadOfficerAssignment(131);
        Check(standby.Current == null && standby.Targets.All(p => p.PersonId == 0), "撤任後只可選空位");
        Reject(() => off.WithOfficerAssignment(standby,null), "重複撤任");
        var restored = off.WithOfficerAssignment(standby,standby.Targets.Single(p => p.Guid == before.Current!.Guid));
        Check(Raw(restored).SequenceEqual(Raw(original)), "派回原職未復原");
        var prior = Raw(original);
        var next = Raw(swapped);
        var changed = Enumerable.Range(0,prior.Length/4).Select(i=>4*i)
            .Where(p => !prior.AsSpan(p,4).SequenceEqual(next.AsSpan(p,4))).ToArray();
        Check(changed.Length == 4 && changed.Select(p => BinaryPrimitives.ReadInt32LittleEndian(prior.AsSpan(p)))
            .Order().SequenceEqual([3,15,119,131]), "只改兩筆職務與兩筆艙室人員");
        int pos = changed.Single(p => BinaryPrimitives.ReadInt32LittleEndian(prior.AsSpan(p)) == 15);
        BinaryPrimitives.WriteInt32LittleEndian(prior.AsSpan(pos), 8);
        Reject(() => new SaveFile(Packed.Deflate(prior),4).WithOfficerAssignment(before,target), "錯誤職務引用");

        // 第 3 槽原生待命、特性鎖定、缺省技能點，三項都會在檔尾建立獨立資料。
        var start = new SaveFile(Slot("3"),3);
        Check(start.ReadOfficerAssignment(124).Current == null && start.ReadGrowth(124).SkillPoints == null,
            "待命角色與成長樣本");
        var first = start.ReadOfficerAssignment(124);
        var opening = first.Targets.Single(p => p.CabinId == 119);
        var firstBytes = start.WithOfficerAssignment(first,opening);
        var body = Raw(firstBytes);
        int end = Raw(Slot("3")).Length;
        body[end] ^= 1;
        var corrupt = new SaveFile(Packed.Deflate(body),3);
        Reject(() => corrupt.ReadOfficerAssignment(124), "補建職務的來源標記");
        Reject(() => corrupt.ReadRoleTalents(124), "特性跨用錯誤職務引用");
        Check(corrupt.MissingSkillPointsIssue(124) != null, "技能點跨用錯誤職務引用");
        Console.WriteLine("通過 15 檔 70 筆固定角色、14 類職務、交換、撤任、派回、身分與錯誤引用攔截。");
        if (Game.Build() != Game.Supported)
        {
            Console.WriteLine("未執行同伴派任與特性、技能點交叉驗收，缺少相符的本機資料表。");
            return;
        }
        foreach (string order in new[] { "JTP","JPT","TJP","TPJ","PTJ","PJT" })
        {
            var current = start;
            foreach (char task in order)
            {
                byte[] result = task switch
                {
                    'J' => current.WithOfficerAssignment(current.ReadOfficerAssignment(124), opening),
                    'T' => current.UnlockRoleTalents(124,[1242]),
                    _ => current.WithRoleChanges(124,[new(RoleValue.SkillPoints,20,7)])
                };
                current = new SaveFile(result,3);
            }
            Check(current.ReadOfficerAssignment(124).Current == (opening with { PersonId = 124 }) &&
                current.ReadRoleTalents(124).Single(t => t.Id == 1242).Unlocked &&
                current.ReadGrowth(124).SkillPoints == 7 && current.ReadRoleEquipment().SequenceEqual(start.ReadRoleEquipment()) &&
                current.ReadOfficerAssignment(113).Current == start.ReadOfficerAssignment(113).Current,
                "交叉修改次序 " + order);
        }
        Console.WriteLine("通過待命同伴首次派任、特性解鎖與補建技能點六種順序，保留其他同伴與裝備。");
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
        string root = Path.Combine(work,"Officer","GameData");
        foreach (var sub in new[] { "PlayerData","PlayerDataHistory" })
        {
            var dir = Directory.CreateDirectory(Path.Combine(root,sub));
            foreach (string name in new[] { "0","0.old","3","3.old","4","4.old","7" })
            {
                string path = Path.Combine(source,sub,name);
                if (File.Exists(path)) File.Copy(path,Path.Combine(dir.FullName,name));
            }
        }
        var before = SlotSnapshot.Open(root,4);
        var neighbor = SlotSnapshot.Open(root,3);
        var owner = new BridgeWindow(false,root) { Width=960, Height=620,
            WindowStartupLocation=WindowStartupLocation.Manual, Left=-16000, Top=-16000,
            ShowInTaskbar=false, ShowActivated=false };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        Task Idle() => owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task;
        Button ButtonNamed(Window window,string name) => Find<Button>(window).Single(b=>b.IsVisible && Equals(b.Content,name));
        async Task<BridgeWindow.SaveEditor> Open()
        {
            await Idle();
            var button = ButtonNamed(owner,"職務派任");
            Check(button.TranslatePoint(new Point(0,button.ActualHeight),owner.Viewport).Y <= owner.Viewport.ActualHeight,
                "小視窗派任入口");
            var peer = new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w => w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            return owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w => w.IsVisible);
        }
        async Task Click(Window dialog,string label)
        {
            var b = ButtonNamed(dialog,label);
            Check(b.IsEnabled,"按鈕停用 " + label);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (dialog.IsVisible && !dialog.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            while (!dialog.IsVisible && !owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
        }
        ComboBox Menu(Window editor) => Find<ComboBox>(editor).Single(c => AutomationProperties.GetName(c) == "固定同伴派任");
        try
        {
            owner.Show();
            await owner.ScanAsync(root,7);
            owner.Navigate(1);
            var last = new SaveFile(SlotSnapshot.Open(root,7).Data,7);
            var roles = last.ReadRoles();
            foreach (var ship in last.ReadFleet().Where(s => !s.Flagship))
            {
                owner.People!.SelectedIndex = Array.FindIndex(roles, r => r.Id == ship.Captain);
                await Idle();
                Check(Find<TextBlock>(owner).Any(t => t.IsVisible && t.Text.Contains("僚艦艦長") &&
                    t.Text.Contains(ship.Name) && t.Text.Contains(ship.Type.Name) && t.Text.Contains(ship.Guid.ToString()) &&
                    t.Text.Contains("船長室")) && !Find<Button>(owner).Any(b => b.IsVisible && Equals(b.Content,"職務派任")),
                    "切換僚艦艦長後應顯示該船詳情且不可調職");
            }
            await owner.ScanAsync(root,4);
            owner.Navigate(1);
            owner.People!.SelectedIndex = 0;
            await Idle();
            Check(!Find<Button>(owner).Any(b=>Equals(b.Content,"職務派任")) &&
                Find<TextBlock>(owner).Any(t => t.Text.Contains("旗艦船長")), "主角應顯示旗艦船長且不可調職");
            owner.People.SelectedIndex = 1;
            var cancel = await Open();
            var choices = Menu(cancel);
            choices.SelectedItem = choices.Items.Cast<string>().Single(s => s.StartsWith("撤任"));
            await Click(cancel,"核對明細");
            Check(Find<TextBlock>(cancel).Any(t => t.Text.Contains("瞭望台 → 待命")), "撤任預覽");
            await Click(cancel,"返回編輯");
            await Click(cancel,"取消");
            Check(SlotSnapshot.Open(root,4).Fingerprint == before.Fingerprint, "取消仍撤任");
            var swap = await Open();
            var posts = Menu(swap);
            posts.SelectedItem = posts.Items.Cast<string>().Single(s => s.Contains("#119"));
            await Click(swap,"核對明細");
            Check(Find<TextBlock>(swap).Any(t => t.Text.Contains("#119") && t.Text.Contains("#131") &&
                t.Text.Contains("操舵室") && t.Text.Contains("瞭望台")), "交換須預覽雙方");
            await Click(swap,"修改");
            var backup = swap.Result?.BackupPath ?? throw new IOException("缺少同伴派任備份");
            var written = new SaveFile(SlotSnapshot.Open(root,4).Data,4);
            // 重掃已重新選人，但新角色卡的文字可能還沒進入視覺樹。
            owner.UpdateLayout();
            Check(written.ReadOfficerAssignment(131).Current?.CabinId == 105 &&
                written.ReadOfficerAssignment(119).Current?.CabinId == 119 && owner.People!.SelectedIndex == 1 &&
                Find<TextBlock>(owner).Any(t => t.Text.Contains("舵手") && t.Text.Contains("操舵室")),
                "交換寫回與重選角色");
            var reset = await Open();
            await reset.PreviewAsync(backup);
            await Click(reset,"確認還原整槽");
            await Click(reset,"完成");
            Check(SlotSnapshot.Open(root,4).Fingerprint == before.Fingerprint &&
                SlotSnapshot.Open(root,3).Fingerprint == neighbor.Fingerprint, "整槽還原與對照槽");
            Console.WriteLine("通過固定同伴職務介面、撤任預覽取消、雙人交換、角色重選與整槽還原。");
        }
        finally
        {
            foreach (var child in owner.OwnedWindows.Cast<Window>().ToArray()) child.Close();
            owner.Close();
        }
    }
}
