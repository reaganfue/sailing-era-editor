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

internal static class MarketChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException("交易所驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidDataException("未攔截" + reason);
    }

    // 從 FBMarketDataT 的 PortId 獨立定位 Money，核對整個主檔只改動該值。
    private static int MoneyOffset(byte[] data,int port)
    {
        int Value(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Follow(int p) => p+Value(p);
        int Field(int row,int index) => row+BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(row-Value(row)+4+index*2));
        int list=Follow(Field(Follow(Field(Follow(12),15)),0));
        int match=Enumerable.Range(0,Value(list)).Select(j=>Follow(list+4+4*j)).Single(m=>Value(Field(m,0))==port);
        return Field(match,1);
    }

    private static void CheckFunds(string root)
    {
        SaveFile Load(int n,bool old=false) => new(File.ReadAllBytes(Path.Combine(root,"PlayerData",n+(old ? ".old" : ""))),n);
        // 只採用兩組基準原檔與舊檔作金流對照。杭州另有支出，只核對累計收入。
        foreach (var (slot,port,delta) in new[] { (1,175,9045), (3,212,19280) })
        {
            var prior=Load(slot,true);
            var current=Load(slot);
            var funds=prior.ReadMarketFunds();
            Check(prior.Hero==current.Hero && current.Earned-prior.Earned==delta &&
                (slot!=1 || current.Coins-prior.Coins==delta) &&
                funds.Single(t=>t.Port==port).Money==1_000_000 &&
                current.ReadMarketFunds().SequenceEqual(funds.Select(t=>t.Port==port ? t with { Money=t.Money-delta } : t)),
                $"基準檔金流對照 #{port}");
        }
        var all=new List<MarketFunds>();
        for (int j=0;j<15;j++)
        {
            int slot=j/2;
            var file=Load(slot,j%2!=0);
            var funds=file.ReadMarketFunds();
            Check(funds.Length==153 && funds.All(t=>WorldPorts.Kind(t.Port)==1),"資金混入非商港");
            all.AddRange(funds);
            foreach (var target in funds.Where(t=>t.Protection==null))
            {
                var expected=Packed.Inflate(File.ReadAllBytes(Path.Combine(root,"PlayerData",slot+(j%2!=0?".old":""))),32<<20);
                int p=MoneyOffset(expected,target.Port);
                Check(BinaryPrimitives.ReadInt32LittleEndian(expected.AsSpan(p))==target.Money,"商港原始資金");
                BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(p),1_000_000);
                var changed=file.WithMarketFunds(target);
                var read=new SaveFile(changed,slot);
                Check(Packed.Inflate(changed,32<<20).SequenceEqual(expected) &&
                    read.ReadMarketFunds().SequenceEqual(funds.Select(t=>t==target ? t with { Money=1_000_000 } : t)) &&
                    read.Coins==file.Coins && read.Earned==file.Earned,"回補改到未選商港、金幣或其他資料");
            }
            foreach (var target in funds.Where(t=>t.Money!=1_000_000 && t.Protection!=null))
                Reject(()=>file.WithMarketFunds(target),"負餘額或超出樣本常見值");
        }
        Check(all.Count==2295 && all.Count(t=>t.Protection==null)==22 &&
            all.Count(t=>t.Money==1_000_000)==2262 && all.Count(t=>t.Money<0)==9 &&
            all.Count(t=>t.NegativeTimes>0)==5 && all.Count(t=>t.Money>1_000_000)==2,"資金分布與保護條件");
        var first=Load(0);
        var market=first.ReadMarketFunds().Single(t=>t.Port==175);
        Reject(()=>first.WithMarketFunds(market with { Port=2671 }),"補給港資金");
        Reject(()=>first.WithMarketFunds(market with { Port=WorldPorts.Ids.First(id=>WorldPorts.Kind(id)==3) }),"登陸點資金");
        Reject(()=>first.WithMarketFunds(first.ReadMarketFunds().First(t=>t.Money==1_000_000)),"重複回補");
        var replenished=new SaveFile(first.WithMarketFunds(market),0);
        Check(replenished.ReadMarketStock().SequenceEqual(first.ReadMarketStock()) &&
            replenished.ReadCargoUnits().SequenceEqual(first.ReadCargoUnits()),"資金回補影響在售商品或貨艙");
        Reject(()=>replenished.WithMarketFunds(market),"舊金額重送");
        Reject(()=>first.VerifyMarketFunds(replenished.WithCoins(first.Coins+1),market),"回補時夾帶主角金幣變更");
        var offer=first.ReadMarketStock().First(t=>t.Port==175 && t.Protection==null);
        var stocked=new SaveFile(first.WithMarketRefill([offer]),0);
        Check(replenished.WithMarketRefill([offer]).SequenceEqual(stocked.WithMarketFunds(market)),
            "同港回補與補貨順序影響結果");

        // 合成資料只測拒寫。零餘額、正餘額仍帶負數次數及議價欄異常均須保護。
        foreach (int mode in new[] { 0,1,2 })
        {
            int slot=mode==1 ? 4 : 0, port=mode==1 ? 109 : 175;
            var bytes=Packed.Inflate(File.ReadAllBytes(Path.Combine(root,"PlayerData",slot.ToString())),32<<20);
            int offset=MoneyOffset(bytes,port);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(mode==2 ? offset+4 : offset),mode==0 ? 0 : 2);
            var synthetic=new SaveFile(Packed.Deflate(bytes),slot);
            Reject(()=>synthetic.WithMarketFunds(synthetic.ReadMarketFunds().Single(t=>t.Port==port)),"未核對的交易所欄位 "+mode);
        }
        Console.WriteLine("通過 15 檔 2,295 筆交易所資金、22 筆逐筆回補、兩組金流對照及異常保護。");
    }

    internal static void Run(string root)
    {
        byte[] Load(int n, bool old = false) => File.ReadAllBytes(Path.Combine(root,"PlayerData",n+(old ? ".old" : "")));
        var offers = new List<MarketStock>();
        for (int j=0; j<15; j++)
        {
            var rows = new SaveFile(Load(j/2,j%2!=0),j/2).ReadMarketStock();
            Check(rows.Select(t => t.Port).Distinct().Count() == 153 && rows.All(t => WorldPorts.Kind(t.Port) == 1),
                "商港與其他地點混淆");
            offers.AddRange(rows);
        }
        Check(offers.Count == 6920 && offers.Count(s => s.Protection == null) == 38 &&
            offers.Count(s => s.Protection == null && s.Amount == 0) == 18 && offers.Count(s => s.Amount < 0) == 6,
            "跨檔販售、待補貨、零值與負值筆數");
        var original = Load(0);
        var save = new SaveFile(original,0);
        var goods = save.ReadMarketStock();
        var item = goods.Single(t => t.Port == 173 && t.Item == 23304);
        var empty = goods.Single(t => t.Port == 173 && t.Item == 23313);
        Check(item is { Amount: 7, Storage: 8, Output: 5 } && empty is { Amount: 0, Storage: 8 },"原始庫存與儲量、產量");
        var single = save.WithMarketRefill([item]);
        var after = new SaveFile(single,0);
        var beforeBytes = Packed.Inflate(original,32*1024*1024);
        var afterBytes = Packed.Inflate(single,32*1024*1024);
        Check(beforeBytes.Length == afterBytes.Length && beforeBytes.Zip(afterBytes).Count(pair => pair.First != pair.Second) == 1 &&
            after.ReadMarketStock().Single(s => s.Port == 173 && s.Item == item.Item).Amount == 8,"只改單一現有數量");
        Reject(() => after.WithMarketRefill([item]),"舊數量重送");
        Reject(() => save.WithMarketRefill([]),"零筆");
        Reject(() => save.WithMarketRefill([item,item]),"重複商品");
        Reject(() => save.WithMarketRefill([item,goods.First(s => s.Port == 175 && s.Protection == null)]),"混入另一港口");
        Reject(() => save.WithMarketRefill([item with { Port = 2671 }]),"補給港");
        Reject(() => save.WithMarketRefill([item with { Item = 21100 }]),"非在售商品");
        Reject(() => save.WithMarketRefill([item with { Storage = 1000 }]),"改動儲量");
        Reject(() => save.WithMarketRefill([goods.First(s => s.Storage > 0 && s.Amount > s.Storage)]),"降庫存");
        Reject(() => save.VerifyMarketRefill(after.WithCoins(after.Coins==123 ? 124 : 123),[item]),"補貨時變更金幣");
        var port = goods.Where(t => t.Port == 184 && t.Protection == null).ToArray();
        Check(port.Length == 3 && port.Count(t => t.Amount == 0) == 2,"單港混合數量樣本");
        var batch = new SaveFile(save.WithMarketRefill(port),0);
        Check(batch.ReadMarketStock().SequenceEqual(goods.Select(t => port.Contains(t) ? t with { Amount = t.Storage } : t)) &&
            batch.ReadCalendarPorts().SequenceEqual(save.ReadCalendarPorts()) && batch.ReadPortInvestments().SequenceEqual(save.ReadPortInvestments()),
            "整港補貨改到他港、商情或商會");
        var another = new SaveFile(batch.WithMarketRefill([empty]),0);
        Check(another.ReadMarketStock().Count(t => t.Protection == null) == 2,"先後補建多個零值");
        var fifth = new SaveFile(Load(5),5);
        var special = fifth.ReadMarketStock().Where(t => t.Port == 197).ToArray();
        var negative = special.Single(t => t.Amount < 0);
        Reject(() => fifth.WithMarketRefill([negative]),"負庫存");
        var selected = special.Where(t => t.Protection == null).ToArray();
        Check(new SaveFile(fifth.WithMarketRefill(selected),5).ReadMarketStock().Contains(negative),"同港補貨改到負值");
        Console.WriteLine("通過 15 檔 6,920 筆在售商品，單筆、同港多筆、零值補建、負數及未在售商品保護。");
        CheckFunds(root);
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i=0; i<VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is T match) yield return match;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }

    internal static async Task RunUiAsync(string source, string work)
    {
        string root = Path.Combine(work,"Market","GameData");
        string backups = Path.Combine(work,"Market","Backups");
        foreach (string name in new[] { "PlayerData/0","PlayerData/0.old","PlayerData/1","PlayerDataHistory/0","PlayerDataHistory/0.old" })
        {
            string target = Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(Path.Combine(source,name))) File.Copy(Path.Combine(source,name),target);
        }
        var snapshot = SlotSnapshot.Open(root,0);
        var owner = new BridgeWindow(false,root)
        {
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000,
            ShowInTaskbar = false, ShowActivated = false
        };
        owner.Width = owner.MinWidth;
        owner.Height = owner.MinHeight;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Button Named(Window w,string title) => Find<Button>(w).Single(b => b.IsVisible && Equals(b.Content,title));
        async Task Idle() => await owner.Dispatcher.InvokeAsync(() => {},DispatcherPriority.ApplicationIdle,timeout.Token);
        owner.Show();
        try
        {
            await owner.ScanAsync(root,0);
            owner.Navigate(3,101);
            await Idle();
            var command = Named(owner,"交易所補貨");
            var funds = Named(owner,"資金回補");
            var menu = Find<ComboBox>(owner).Single(c => AutomationProperties.GetName(c) == "港口狀態");
            Check(!command.IsEnabled && command.ToolTip?.ToString()?.Contains("已達基礎儲量") == true,"超過儲量的港口保護說明");
            Check(!funds.IsEnabled,"足額商港可重複回補");
            var controls = new FrameworkElement[][] { [owner.Filter!,menu],
                [command,funds,Named(owner,"貢獻與投資"),Named(owner,"編輯港口")] };
            foreach (var rowControls in controls)
            {
                double right = 0;
                foreach (var control in rowControls)
                {
                    var point = control.TranslatePoint(new Point(),owner);
                    Check(control.ActualWidth > 60 && point.X >= right && point.Y+control.ActualHeight <= owner.ActualHeight &&
                        point.X+control.ActualWidth < owner.ActualWidth,"最小視窗控制項重疊或超出視窗");
                    right = point.X+control.ActualWidth;
                }
            }
            menu.SelectedItem = "補給港";
            owner.Rows!.SelectedIndex = 0;
            Check(!command.IsEnabled && !funds.IsEnabled,"補給港補貨或回補按鈕未停用");
            menu.SelectedItem = "可回補資金";
            Check(owner.Rows.Items.Count==3 && !funds.IsEnabled,"未選取商港時可回補資金");
            menu.SelectedItem = "可補貨";
            Check(owner.Rows.Items.Count == 3 && !command.IsEnabled,"篩選可補貨港口誤選");
            owner.Filter!.Text = "184";
            await Idle();
            Check(command.IsEnabled,"商港補貨入口停用");
            ((IInvokeProvider)new ButtonAutomationPeer(command).GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w => w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            var editor = owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w => w.IsVisible);
            async Task Click(string title)
            {
                var button = Named(editor,title);
                Check(button.IsEnabled,"按鈕停用 " + title);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(20,timeout.Token);
                await Idle();
            }
            await Click("預覽變更");
            Check(Find<TextBlock>(editor).Any(t => t.Text.Contains("請先選擇要補貨的商品")),"空選取未攔截");
            await Click("全選可補貨商品");
            Check(Find<CheckBox>(editor).Count(t => t.IsChecked == true) == 3,"可補貨商品全選");
            await Click("預覽變更");
            Check(Find<TextBlock>(editor).Any(t => t.Text.Contains("#184") && t.Text.Contains("棉花") &&
                t.Text.Contains("原始庫存 0 → 9") && t.Text.Contains("原始庫存 6 → 9")),"數量預覽不符");
            Check(SlotSnapshot.Open(root,0).Fingerprint == snapshot.Fingerprint,"預覽寫入");
            await Click("確認寫回");
            var result = editor.Result ?? throw new InvalidDataException("商港補貨寫回失敗");
            var stock = new SaveFile(SlotSnapshot.Open(root,0).Data,0).ReadMarketStock();
            Check(stock.Count(s => s.Port == 184 && s.Amount == 9) == 3 && stock.Any(s => s.Port == 173 &&
                s.Item == 23313 && s.Amount == 0),"寫回未對應選定港口");
            await Click("完成");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            var restored = result.Restore(result.BackupPath!,backups,
                bytes => Check(bytes.AsSpan().SequenceEqual(snapshot.Data),"還原主檔不符"));
            Check(restored.Fingerprint == snapshot.Fingerprint &&
                File.ReadAllBytes(Path.Combine(root,"PlayerData/1")).SequenceEqual(File.ReadAllBytes(Path.Combine(source,"PlayerData/1"))),
                "還原整組或相鄰槽資料變動");
            Console.WriteLine("通過最小視窗的交易所篩選、補貨選取、預覽、寫回、相鄰槽及整組還原。");
            await owner.ScanAsync(root,0);
            owner.Navigate(3,175);
            await Idle();
            funds=Named(owner,"資金回補");
            Check(funds.IsEnabled && funds.ToolTip?.ToString()?.Contains("990,955")==true,"商港資金提示或入口");
            ((IInvokeProvider)new ButtonAutomationPeer(funds).GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            editor=owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
            await Click("預覽變更");
            Check(Find<TextBlock>(editor).Any(t=>t.Text.Contains("#175") && t.Text.Contains("990,955 → 1,000,000") &&
                t.Text.Contains("樣本常見值") && t.Text.Contains("主角金幣")) &&
                SlotSnapshot.Open(root,0).Fingerprint==snapshot.Fingerprint,"資金預覽內容或預覽誤寫");
            await Click("確認寫回");
            var paid=editor.Result ?? throw new InvalidDataException("交易所資金寫回失敗");
            await Click("完成");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            var fresh=SlotSnapshot.Open(root,0);
            var baseline=new SaveFile(snapshot.Data,0);
            var after=new SaveFile(fresh.Data,0);
            Check(!Named(owner,"資金回補").IsEnabled && after.ReadMarketFunds().SequenceEqual(
                baseline.ReadMarketFunds().Select(t=>t.Port==175 ? t with { Money=1_000_000 } : t)) &&
                fresh.History!.SequenceEqual(snapshot.History!) && after.Earned==baseline.Earned && after.Coins==baseline.Coins &&
                after.ReadMarketStock().SequenceEqual(baseline.ReadMarketStock()),"重掃、主角、共用索引、其他商港或商品資料異動");
            var rollback=paid.Restore(paid.BackupPath!,backups,bytes=>Check(bytes.SequenceEqual(snapshot.Data),"資金還原內容"));
            Check(rollback.Fingerprint==snapshot.Fingerprint &&
                File.ReadAllBytes(Path.Combine(root,"PlayerData/1")).SequenceEqual(File.ReadAllBytes(Path.Combine(source,"PlayerData/1"))),
                "資金還原整組或相鄰槽有變");
            Console.WriteLine("通過最小視窗商港資金篩選、單港預覽、寫回、索引與他港保護及整組還原。");
        }
        finally { owner.Close(); }
    }
}
