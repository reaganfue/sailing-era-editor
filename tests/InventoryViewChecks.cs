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

internal static class InventoryViewChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("容器查閱驗收失敗，"+reason);
    }

    internal static void Run(string root)
    {
        for (int slot=0;slot<=7;slot++)
        foreach (var name in slot==7 ? new[] {"7"} : new[] {slot.ToString(),slot+".old"})
        {
            var file=new SaveFile(File.ReadAllBytes(Path.Combine(root,"PlayerData",name)),slot);
            var bag=file.ReadBagTotals();
            var gear=file.ReadRoleEquipment();
            Check(bag.Used<=bag.Capacity && bag.Items.Values.Sum(i=>i.Worn)==gear.Count(i=>i.Owner>0),
                "背包容量或穿戴筆數 "+name);
            var cargo=file.ReadHoldTotals();
            Check(cargo.Items.Values.Sum(i=>i.Count)==cargo.Used && cargo.Used==file.ReadCargoUnits().Length,
                "貨艙與背包件數混用 "+name);
            if (slot!=7) continue;
            var stored=file.ReadCargoStores().Single(s=>s.PortId==183);
            var warehouse=InventoryTotals.Cargo(stored.Units,stored.Capacity);
            Check(bag.Items.Count==192 && bag.Items[31022]==new InventoryAmount(8,3) &&
                bag.Items[10215]==new InventoryAmount(1,1) && bag.Items[42003]==new InventoryAmount(4),
                "穿戴中裝備重算或圖鑑外物品遺失");
            Check(cargo.Items[21210].Count==1 && cargo.Items[23113].Count==2 &&
                warehouse.Items[23113].Count==11 && warehouse.Used==11,"未核對貨品或同品跨容器");
        }
        Console.WriteLine("通過 15 檔背包、穿戴中裝備、艦隊貨艙與同品跨容器查閱。");
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if (child is T match) yield return match;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }

    internal static async Task RunUiAsync(string source,string work)
    {
        string root=Path.Combine(work,"InventoryView","GameData");
        foreach (string path in new[] {"PlayerData/0","PlayerData/0.old","PlayerData/7","PlayerDataHistory/0","PlayerDataHistory/0.old"})
        {
            string target=Path.Combine(root,path);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(Path.Combine(source,path))) File.Copy(Path.Combine(source,path),target);
        }
        var before=SlotSnapshot.Open(root,7);
        var other=SlotSnapshot.Open(root,0);
        var owner=new BridgeWindow(false,root)
        {
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,
            ShowInTaskbar=false,ShowActivated=false,Width=960,Height=620
        };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle,timeout.Token).Task;
        ComboBox Box(string name)=>Find<ComboBox>(owner).Single(c=>AutomationProperties.GetName(c)==name);
        CheckBox Owned()=>Find<CheckBox>(owner).Single(c=>Equals(c.Content,"只看持有"));
        Button Named(Window w,string title)=>Find<Button>(w).Single(b=>b.IsVisible && Equals(b.Content,title));
        void ReadOnly()
        {
            Check(!Find<Button>(owner).Any(b=>b.IsVisible && b.Content is "存檔數量" or "品質與成本" or
                "加入船員背包" or "加入艦隊貨艙" or "讀取當局背包"),"倉庫或未收錄的物品顯示修改按鈕");
        }
        void Fits(params FrameworkElement[] controls)
        {
            foreach (var control in controls)
            {
                var p=control.TranslatePoint(new Point(),owner.Viewport);
                Check(control.IsVisible && control.ActualWidth>30 && p.X>=0 && p.Y>=0 &&
                    p.X+control.ActualWidth<=owner.Viewport.ActualWidth &&
                    p.Y+control.ActualHeight<=owner.Viewport.ActualHeight,
                    $"最小視窗的 {control} 超出可視範圍 {p}，{control.ActualWidth}×{control.ActualHeight}");
            }
        }
        object? Cell(string header)
        {
            var grid=owner.Rows!;
            var row=grid.SelectedItem ?? throw new InvalidOperationException("未選取物品 "+owner.Filter!.Text);
            string field=grid.Columns.Single(c=>Equals(c.Header,header)).SortMemberPath;
            return row.GetType().GetProperty(field)!.GetValue(row);
        }
        owner.Show();
        try
        {
            await owner.ScanAsync(Path.Combine(work,"missing"));
            owner.Navigate(2);
            owner.Filter!.Text="42003";
            await Idle();
            Check(Cell("持有")==null && owner.BagButton!.IsEnabled,"沒有存檔時誤報為零或停用連線查詢");
            await owner.ScanAsync(root,7);
            await Idle();
            var sourceMenu=Box("存檔容器");
            owner.Filter!.Clear();
            Check(owner.Rows!.Items.Count==569,"預設圖鑑筆數");
            sourceMenu.SelectedItem="背包";
            Owned().IsChecked=true;
            Check(owner.Rows.Items.Count==192,"只看持有遺漏圖鑑外物品");
            owner.Filter.Text="＃３１０２２";
            await Idle();
            Check(Cell("持有") is 8L && Cell("穿戴") is 3 && Cell("未穿戴") is 5L,"裝備穿戴數量");
            Fits(sourceMenu,Owned(),owner.Filter,Named(owner,"加入船員背包"),owner.BagInfo!);
            owner.Filter.Text="10215";
            Check(Cell("穿戴") is 1 && Cell("未穿戴") is 0L,"未收錄穿戴項");
            ReadOnly();
            sourceMenu.SelectedItem="艦隊貨艙";
            owner.Filter.Text="21210";
            Check(Cell("持有") is 1L,"未收錄貨品");
            ReadOnly();
            owner.Filter.Text="紅寶石";
            await Idle();
            Check(Cell("持有") is 2L && Named(owner,"品質與成本").IsEnabled,"艦隊貨艙件數或批次入口");
            Fits(Named(owner,"存檔數量"),Named(owner,"品質與成本"),Named(owner,"加入艦隊貨艙"),owner.BagInfo!);
            sourceMenu.SelectedItem="港口倉庫";
            var stores=Box("倉庫港口");
            Check(stores.Items.Count==153,"應只列商港倉庫");
            stores.SelectedItem=stores.Items.Cast<object>().Single(i=>i.ToString()!.Contains("#183"));
            await Idle();
            Fits(sourceMenu,stores,Owned(),owner.BagInfo!);
            Check(Cell("持有") is 11L && owner.BagInfo!.Text.Contains("#183"),"紅寶石混入艦隊貨艙");
            ReadOnly();
            Named(owner,"交易貨品").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(Cell("持有") is 11L,"交易貨品捷徑誤切容器");
            ReadOnly();
            owner.SlotChoice.SelectedIndex=1-owner.SlotChoice.SelectedIndex;
            await Idle();
            Check(owner.SelectedSlot==0 && Box("倉庫港口").SelectedItem!.ToString()!.Contains("#183") &&
                Owned().IsChecked==true && owner.Rows!.Items.Count==0 && owner.BagInfo!.Text.Contains("為空"),
                "切槽後沿用前槽庫存或改選另一港");
            owner.SlotChoice.SelectedIndex=1-owner.SlotChoice.SelectedIndex;
            Box("存檔容器").SelectedItem="背包";
            owner.Filter!.Text="40002";
            await Idle();
            Check(Cell("持有") is 1L,"切回原槽的背包件數");
            var peer=new ButtonAutomationPeer(Named(owner,"存檔數量"));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            var editor=owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
            Find<TextBox>(editor).Single(c=>AutomationProperties.GetName(c)=="目標件數").Text="2";
            Named(editor,"預覽變更").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!editor.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            Named(editor,"加入草稿").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            Check(Cell("持有") is 2L && Owned().IsChecked==true && Equals(Box("存檔容器").SelectedItem,"背包"),
                "加入草稿後未更新件數或失去篩選");
            owner.DraftUndo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            Check(Cell("持有") is 1L && SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint &&
                SlotSnapshot.Open(root,0).Fingerprint==other.Fingerprint,"撤回草稿後數量未還原或改寫磁碟");
            Console.WriteLine("通過最小視窗容器篩選、圖鑑外保護、同品跨容器、切槽與草稿撤回。");
        }
        finally { owner.ClearDraft(); owner.Close(); }
    }
}
