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

internal static class ReadingPreparationChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("準備閱讀驗收失敗，"+reason);
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T:FrameworkElement
    {
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if (child is T item) yield return item;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    internal static async Task RunUiAsync(string source,string work)
    {
        if (Game.Build()!=Game.Supported)
        {
            Console.WriteLine("未執行準備閱讀介面驗收，無法核對本機遊戲版本。");
            return;
        }
        string root=Path.Combine(work,"ReadingPreparation","GameData");
        string backups=Path.Combine(work,"ReadingPreparation","Backups");
        foreach (string name in new[]{"PlayerData/0","PlayerData/0.old","PlayerData/4","PlayerData/4.old",
            "PlayerDataHistory/0","PlayerDataHistory/0.old"})
        {
            string target=Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(source,name),target);
        }
        var baseline=SlotSnapshot.Open(root,0);
        var neighbor=SlotSnapshot.Open(root,4);
        var before=new SaveFile(baseline.Data,0);
        var initial=before.ReadRoles();
        Check(initial.Select(r=>r.Id).SequenceEqual(new[]{153,131}) &&
            initial[1].Skills.Single(s=>s.Id==116).Value==1 && initial[1].Skills.Single(s=>s.Id==113).Value==99 &&
            before.ReadRoleLanguages().Single(r=>r.RoleId==131).Known.SequenceEqual(new[]{15}),
            "第 0 槽名冊、原語言或技能不符");
        var owner=new BridgeWindow(false,root)
        {
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,
            Width=960,Height=620,ShowInTaskbar=false,ShowActivated=false
        };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle,timeout.Token).Task;
        Button ButtonOf(Window window,string label)=>Find<Button>(window).Single(b=>b.IsVisible && Equals(b.Content,label));
        T Named<T>(Window window,string label) where T:FrameworkElement=>
            Find<T>(window).Single(c=>c.IsVisible && AutomationProperties.GetName(c)==label);
        bool Shows(Window window,string text)=>Find<TextBlock>(window).Any(t=>t.IsVisible && t.Text.Contains(text));
        async Task Click(BridgeWindow.SaveEditor window,string label)
        {
            var button=ButtonOf(window,label);
            Check(button.IsEnabled,label+" 按鈕不可用");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (window.IsVisible && !window.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
        }
        async Task<BridgeWindow.SaveEditor> Open(int slot,int book)
        {
            await owner.ScanAsync(root,slot);
            owner.Navigate(9);
            await Idle();
            ButtonOf(owner,"發現與任務").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            Named<ComboBox>(owner,"發現與任務類別").SelectedItem="閱讀找線索";
            owner.Filter!.Text=book.ToString();
            await Idle();
            Check(owner.Rows!.SelectedItem is DiscoveryEntry entry && entry.Id==book && entry.Edit==JournalEdit.None,
                $"未指向選定書籍 #{book}");
            var open=ButtonOf(owner,"準備閱讀");
            Check(open.IsEnabled,"準備閱讀按鈕停用");
            var peer=new ButtonAutomationPeer(open);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            return owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
        }
        owner.Show();
        try
        {
            var editor=await Open(0,70001);
            var roster=Named<ComboBox>(editor,"閱讀隊員");
            Check(roster.Items.Cast<BookReader>().Select(r=>r.Role.Id).SequenceEqual(new[]{153,131}) &&
                roster.SelectedIndex==-1,"隊員應依原名冊排序，初次開啟不能自動選人");
            await Click(editor,"核對明細");
            Check(roster.SelectedIndex==-1 && ButtonOf(editor,"核對明細").IsEnabled && Shows(editor,"請先選擇一名閱讀隊員"),
                "未選隊員應停止預覽且提示選擇");
            roster.SelectedIndex=0;
            await Idle();
            Named<CheckBox>(editor,"新增語言 11").IsChecked=true;
            roster.SelectedIndex=1;
            await Idle();
            var language=Named<CheckBox>(editor,"新增語言 11");
            var skill=Named<CheckBox>(editor,"技能 116");
            Check(language.IsEnabled && skill.IsEnabled && language.IsChecked==false && skill.IsChecked==false,
                "納賽爾的拉丁語和地理須能逐項選取，不沿用阿布杜拉的勾選");
            await Click(editor,"核對明細");
            Check(ButtonOf(editor,"核對明細").IsEnabled && Shows(editor,"請勾選至少一項") &&
                editor.Result==null && !Directory.Exists(backups),
                "未勾選不應進入寫回或建立備份");
            skill.IsChecked=true;
            await Click(editor,"核對明細");
            string single=Find<TextBlock>(editor).Single(t=>t.IsVisible && AutomationProperties.GetName(t)=="變更明細").Text;
            Check(single.Contains("地理") && single.Contains("1 → 2") && single.Contains("納賽爾") && !single.Contains("拉丁語") &&
                ButtonOf(editor,"修改").IsEnabled && SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint,
                "單勾技能預覽及磁碟保護");
            await Click(editor,"返回編輯");
            Check(Named<CheckBox>(editor,"技能 116").IsChecked==true && Named<CheckBox>(editor,"新增語言 11").IsChecked==false,
                "返回編輯應保留勾選，未選語言維持原狀");
            Named<CheckBox>(editor,"新增語言 11").IsChecked=true;
            await Click(editor,"核對明細");
            string combined=Find<TextBlock>(editor).Single(t=>t.IsVisible && AutomationProperties.GetName(t)=="變更明細").Text;
            Check(combined.Contains("拉丁語") && combined.Contains("1 → 2") && combined.Contains("新理論") &&
                !Directory.Exists(backups) && SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint,
                "兩項預覽、指定書籍及寫入前保護");
            await Click(editor,"修改");
            var result=editor.Result ?? throw new InvalidOperationException("準備閱讀未寫回。");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            var disk=SlotSnapshot.Open(root,0);
            var after=new SaveFile(disk.Data,0);
            var learned=new SaveFile(before.WithRoleLanguages([new(131,[11])]),0);
            learned.VerifyRoleChanges(disk.Data,131,[new(RoleValue.Skill,116,2)]);
            Check(result.Fingerprint==disk.Fingerprint && disk.History!.AsSpan().SequenceEqual(baseline.History) &&
                after.ReadRoleLanguages().Single(r=>r.RoleId==131).Known.SequenceEqual(new[]{15,11}) &&
                after.ReadRoleLanguages().Single(r=>r.RoleId==153).Known.SequenceEqual(new[]{15}),
                "語言應新增至納賽爾，保留原語言、阿布杜拉與共用索引");
            var roles=after.ReadRoles();
            Check(roles[0].Skills.SequenceEqual(initial[0].Skills) && roles[1].Skills.Single(s=>s.Id==116).Value==2 &&
                roles[1].Skills.Single(s=>s.Id==113).Value==99 && after.ReadGrowth(131)==before.ReadGrowth(131) &&
                after.FleetExperience==before.FleetExperience,"技能只補足地理，保留高值、其他人、技能點及艦隊歷練");
            Check(after.ReadBookEntries().Single(b=>b.Id==70001) is { State:"未讀 · 缺少線索",ReadingGaps:ReadingGap.Clue } &&
                after.ReadDiscoveryJournal().SequenceEqual(before.ReadDiscoveryJournal()),"準備不應代為讀書、補發線索或登錄發現物");
            Check(SlotSnapshot.Open(root,4).Fingerprint==neighbor.Fingerprint,"寫入不得影響其他槽");
            var restored=result.Restore(result.BackupPath!,backups,
                bytes=>Check(bytes.AsSpan().SequenceEqual(baseline.Data),"還原主檔內容"));
            Check(restored.Fingerprint==baseline.Fingerprint,"還原整組備份");

            // 第 4 槽阿布杜拉已學五種語言且技能高於需求，不能覆蓋既有語言或降低技能。
            var teammate=new SaveFile(neighbor.Data,4);
            Check(teammate.ReadRoleLanguages().Single(r=>r.RoleId==153).Known.Length==5 &&
                teammate.ReadRoles().Single(r=>r.Id==153).Skills.Single(s=>s.Id==116).Value==1500,
                "第 4 槽高值與已滿語言樣本");
            var full=await Open(4,70002);
            Named<ComboBox>(full,"閱讀隊員").SelectedIndex=0;
            await Idle();
            Check(Shows(full,"沒有可用空位") && Shows(full,"已達需求 1500") &&
                Find<CheckBox>(full).All(b=>!b.IsVisible || !b.IsEnabled),"語言已滿、技能足夠不得再勾選變更");
            await Click(full,"核對明細");
            Check(ButtonOf(full,"核對明細").IsEnabled && full.Result==null,"零可用項目時阻擋寫回");
            await Click(full,"取消");
            Check(SlotSnapshot.Open(root,4).Fingerprint==neighbor.Fingerprint &&
                SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint,"滿額角色取消及整組還原");
            Console.WriteLine("通過準備閱讀逐人選取、單勾技能與合併語言預覽、寫回還原、滿額及高值保護。");
        }
        finally { owner.Close(); }
    }
}
