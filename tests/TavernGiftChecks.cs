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

internal static class TavernGiftChecks
{
    internal static async Task RunUiAsync(string source,string work)
    {
        if (Game.Build()!=Game.Supported)
        {
            Console.WriteLine("未執行準備送禮介面驗收，無法核對本機遊戲版本。");
            return;
        }
        static void Check(bool ok,string message)
        {
            if (!ok) throw new InvalidDataException("準備送禮驗收失敗，"+message);
        }
        static IEnumerable<T> Find<T>(DependencyObject parent) where T:FrameworkElement
        {
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);
                if (child is T element && element.IsVisible) yield return element;
                foreach (var nested in Find<T>(child)) yield return nested;
            }
        }
        string root=Path.Combine(work,"TavernGift","GameData");
        foreach (string name in new[]{"PlayerData/4","PlayerData/4.old","PlayerData/5","PlayerData/5.old",
            "PlayerData/7","PlayerDataHistory/0","PlayerDataHistory/0.old"})
        {
            string target=Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(source,name),target);
        }
        var baseline=SlotSnapshot.Open(root,4);
        var neighbor=SlotSnapshot.Open(root,5);
        var stocked=SlotSnapshot.Open(root,7);
        var before=new SaveFile(baseline.Data,4);
        var journal=before.ReadTavernJournal();
        var person=journal.Single(t=>t.Person.Id==301).Person;
        var bag=before.ReadBagTotals();
        Check(bag.Items[40001].Count==2 && !bag.Items.ContainsKey(40020) && !bag.Items.ContainsKey(40025),
            "第 4 槽應有兩件犢皮紙，缺彩繪木偶及機械鐘擺");
        var owner=new BridgeWindow(false,root)
        {
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,
            Width=960,Height=620,ShowInTaskbar=false,ShowActivated=false
        };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle,timeout.Token).Task;
        Button ButtonOf(Window w,string label)=>Find<Button>(w).Single(b=>Equals(b.Content,label));
        bool Shows(Window w,string text)=>Find<TextBlock>(w).Any(t=>t.Text.Contains(text));
        CheckBox Gift(Window w,int id)=>Find<CheckBox>(w).Single(b=>AutomationProperties.GetName(b)==$"禮物 {id}");
        async Task Click(BridgeWindow.SaveEditor w,string label)
        {
            var button=ButtonOf(w,label);
            Check(button.IsEnabled,label+" 按鈕停用");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (w.IsVisible && !w.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
        }
        async Task<BridgeWindow.SaveEditor> Open(int slot)
        {
            await owner.ScanAsync(root,slot);
            owner.Navigate(9);
            await Idle();
            ButtonOf(owner,"發現與任務").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            Find<ComboBox>(owner).Single(c=>AutomationProperties.GetName(c)=="發現與任務類別").SelectedItem="酒館互動";
            owner.Filter!.Text="#301";
            await Idle();
            Check(owner.Rows!.SelectedItem is DiscoveryEntry { Category:"酒館互動",Id:301,Contact.Id:301 },
                $"第 {slot} 槽未指向酒館人物 #301");
            var open=ButtonOf(owner,"準備送禮");
            Check(open.IsEnabled,"準備送禮按鈕停用");
            ((IInvokeProvider)new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            return owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
        }
        owner.Show();
        try
        {
            const string puppet="彩繪木偶 #40020　0 → 1";
            const string pendulum="機械鐘擺 #40025　0 → 1";
            var editor=await Open(4);
            Check(Shows(editor,"#301　·　里斯本・酒館"),"人物與酒館名稱應各列一次");
            Check(Shows(editor,"犢皮紙 #40001　背包 2 件") && Find<CheckBox>(editor).Count()==2 &&
                Gift(editor,40020) is { IsEnabled:true,IsChecked:false } &&
                Gift(editor,40025) is { IsEnabled:true,IsChecked:false },"只能勾選缺少的兩項，預設不勾選");
            await Click(editor,"核對明細");
            Check(Shows(editor,"請先勾選至少一件缺少的禮物") && ButtonOf(editor,"核對明細").IsEnabled &&
                editor.Result==null && !Directory.Exists(baseline.BackupRoot),"未選禮物應拒絕預覽與寫入");
            Gift(editor,40020).IsChecked=true;
            await Click(editor,"核對明細");
            string single=Find<TextBlock>(editor).Single(t=>t.IsVisible && AutomationProperties.GetName(t)=="變更明細").Text;
            Check(single.Contains("#301") && single.Contains(puppet) && !single.Contains("#40025") &&
                !single.Contains("#40001") && single.Contains("新增 1 件") && ButtonOf(editor,"修改").IsEnabled &&
                SlotSnapshot.Open(root,4).Fingerprint==baseline.Fingerprint,"單勾預覽只能列出彩繪木偶");
            await Click(editor,"返回編輯");
            Check(Gift(editor,40020).IsChecked==true && Gift(editor,40025).IsChecked==false,"返回編輯應保留原勾選");
            Gift(editor,40025).IsChecked=true;
            await Click(editor,"核對明細");
            string combined=Find<TextBlock>(editor).Single(t=>t.IsVisible && AutomationProperties.GetName(t)=="變更明細").Text;
            Check(combined.Contains(puppet) && combined.Contains(pendulum) && combined.Contains("新增 2 件") &&
                !combined.Contains("#40001") && !Directory.Exists(baseline.BackupRoot) &&
                SlotSnapshot.Open(root,4).Fingerprint==baseline.Fingerprint,"雙勾預覽與寫入前保護");
            await Click(editor,"修改");
            var result=editor.Result ?? throw new InvalidDataException("準備送禮未寫回。");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            var disk=SlotSnapshot.Open(root,4);
            var after=new SaveFile(disk.Data,4);
            before.VerifyGifts(disk.Data,person,[40020,40025]);
            var updated=after.ReadBagTotals();
            Check(updated.Used==bag.Used+2 && updated.Capacity==bag.Capacity &&
                updated.Items.Count==bag.Items.Count+2 && updated.Items[40020].Count==1 && updated.Items[40025].Count==1 &&
                bag.Items.All(p=>updated.Items[p.Key]==p.Value) &&
                after.ReadGainedItems().SequenceEqual(before.ReadGainedItems().Union([40020,40025])),
                "僅補兩種缺少禮物各一件及其取得紀錄，保留原物品及穿戴狀態");
            var records=after.ReadTavernJournal();
            Check(records.Length==journal.Length && journal.Zip(records).All(pair=>
                pair.First.Person==pair.Second.Person && pair.First.Gifts.SequenceEqual(pair.Second.Gifts) &&
                pair.First.Rewards.SequenceEqual(pair.Second.Rewards) && pair.First.GiftYear==pair.Second.GiftYear &&
                pair.First.GiftMonth==pair.Second.GiftMonth && pair.First.CompleteTask==pair.Second.CompleteTask),
                "好感、線索、贈禮年月、歷次贈禮及人物獎勵紀錄應維持原值");
            Check(result.Fingerprint==disk.Fingerprint && disk.History.AsSpan().SequenceEqual(baseline.History) &&
                SlotSnapshot.Open(root,5).Fingerprint==neighbor.Fingerprint,"寫回結果、共用索引或相鄰槽不符");
            var restored=result.Restore(result.BackupPath!,baseline.BackupRoot,
                bytes=>Check(bytes.AsSpan().SequenceEqual(baseline.Data),"還原主檔位元組"));
            Check(restored.Fingerprint==baseline.Fingerprint,"整組還原不符");

            var full=await Open(7);
            var held=new SaveFile(stocked.Data,7).ReadBagTotals();
            Check(new[]{40001,40020,40025}.All(id=>held.Items[id].Count>0 && Shows(full,$"#{id}　背包 {held.Items[id].Count} 件")) &&
                !Find<CheckBox>(full).Any() && Shows(full,"目前沒有可補入的偏好禮物"),"第 7 槽已有全部禮物，不得重複補入");
            await Click(full,"核對明細");
            Check(ButtonOf(full,"核對明細").IsEnabled && full.Result==null,"沒有可補禮物時應阻擋寫回");
            await Click(full,"取消");
            Check(SlotSnapshot.Open(root,7).Fingerprint==stocked.Fingerprint &&
                SlotSnapshot.Open(root,4).Fingerprint==baseline.Fingerprint && SlotSnapshot.Open(root,5).Fingerprint==neighbor.Fingerprint,
                "取消與還原後的目標槽、相鄰槽或索引有變動");
            Console.WriteLine("通過準備送禮單件與雙件預覽、寫回還原、已有禮物、好感及贈禮紀錄保護。");
        }
        finally { owner.Close(); }
    }
}
