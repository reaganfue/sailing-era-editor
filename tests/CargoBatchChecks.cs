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

internal static class CargoBatchChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("貨品品質與成本驗收失敗，"+reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截貨品品質與成本異常，"+reason);
    }

    internal static void Run(string root)
    {
        const int cotton=22101, wheat=21102;
        byte[] Source(string name) => File.ReadAllBytes(Path.Combine(root,"PlayerData",name));
        int count=0, editable=0, stores=0, stored=0;
        for (int slot=0;slot<=7;++slot)
        foreach (string name in slot==7 ? new[] { "7" } : new[] { slot.ToString(),slot+".old" })
        {
            var save = new SaveFile(Source(name),slot);
            var units = save.ReadCargoUnits();
            var warehouses = save.ReadCargoStores();
            Check(warehouses.Length==153 && warehouses.All(s=>WorldPorts.Kind(s.PortId)==1 && s.Capacity==200),
                "商港倉庫與補給港、登陸點區分");
            count += units.Length;
            stores += warehouses.Count(s=>s.Units.Length>0);
            stored += warehouses.Sum(s=>s.Units.Length);
            foreach (var group in units.Where(u=>u.LockReason==null).GroupBy(u=>u.Id))
            {
                editable += group.Count();
                var patch = new CargoBatch(group.ToArray(),1,73);
                var changed = save.WithCargoBatch(patch);
                save.VerifyCargoBatch(changed,patch);
                var read = new SaveFile(changed,slot);
                Check(read.ReadCargoUnits().SequenceEqual(units.Select(u=>patch.Units.Contains(u)
                    ? u with { Quality=1, BuyPrice=73 } : u)) &&
                    read.ReadCargoStores().SelectMany(s=>s.Units).SequenceEqual(warehouses.SelectMany(s=>s.Units)),
                    "整批修改、同品特級、其他品項與港口倉庫對照");
            }
        }
        Check(count==121 && editable==93 && stores==12 && stored==356,"十五份樣本貨品或倉庫數量");
        var crowded = new SaveFile(Source("7"),7);
        var special = crowded.ReadCargoUnits();
        var locked = special.Where(u=>u.LockReason!=null).ToArray();
        Check(locked.Count(u=>u.LockReason=="特級貨品")==27 &&
            locked.Single(u=>u.Id==21210) is { InitialQuality:600, LockReason:"原版圖鑑隱藏，保留既有貨品" },
            "鎖定特級與原版隱藏貨品");
        foreach (var unit in locked) Reject(()=>crowded.WithCargoBatch(new([unit],null,1)),"受保護貨品");
        var warehouse = crowded.ReadCargoStores().Single(s=>s.PortId==126);
        Check(warehouse.Units.Length==39 && warehouse.Units.All(u=>u.Id==21107 && u.BuyPrice==647 && u.Quality==600) &&
            warehouse.CostDate!=null,"港口倉庫實例、買價及品質");
        Reject(()=>crowded.WithCargoBatch(new([warehouse.Units[0]],null,1)),"混入港口倉庫");
        byte[] source = Source("0");
        var file = new SaveFile(source,0);
        var original = file.ReadCargoUnits();
        var first = original[0];
        Check(first is { Id:cotton, Quality:780, InitialQuality:800, BuyPrice:871 } &&
            original.Count(u=>u.Quality==790)==2 && original.Count(u=>u.Quality==800)==6,"同品不同品質");
        Check(ReferenceEquals(file.WithCargoBatch(new([first],780,871)),source),"不變時不改檔");
        var one = new CargoBatch([first],800,0);
        var changedOne = file.WithCargoBatch(one);
        file.VerifyCargoBatch(changedOne,one);
        var single = new SaveFile(changedOne,0);
        var after = single.ReadCargoUnits();
        Check(after[0]==first with { BuyPrice=0, Quality=800 } && after.Skip(1).SequenceEqual(original.Skip(1)) &&
            single.ReadInventoryStock(cotton).Prices.Last()==0,"只變更指定實例及反向扣除成本");
        var back = new SaveFile(single.WithCargoBatch(new([after[0]],780,871)),0);
        Check(back.ReadCargoUnits().SequenceEqual(original),"省略買價回填後復原原值");
        var batch = new SaveFile(file.WithCargoBatch(new(original,null,22)),0);
        Check(batch.ReadCargoUnits().SequenceEqual(original.Select(u=>u with {BuyPrice=22})),"整批買價保留各件品質");
        var add = new SaveFile(batch.WithInventoryStock(wheat,3),0);
        var grains = add.ReadCargoUnits().Where(u=>u.Id==wheat).ToArray();
        var priced = new SaveFile(add.WithCargoBatch(new(grains,null,321)),0);
        var reduced = new SaveFile(priced.WithInventoryStock(wheat,2),0);
        Check(reduced.ReadInventoryStock(wheat).Prices.SequenceEqual(new[]{321,321}) &&
            reduced.ReadCargoUnits().Take(9).SequenceEqual(batch.ReadCargoUnits()) &&
            reduced.Coins==file.Coins && reduced.Earned==file.Earned,"添加、設定成本、減量與錢包對照");
        Reject(()=>file.WithCargoBatch(new([first],0,null)),"零品質");
        Reject(()=>file.WithCargoBatch(new([first],801,null)),"超過資料表初始品質");
        Reject(()=>file.WithCargoBatch(new([first],null,-1)),"負成本");
        Reject(()=>file.WithCargoBatch(new([first],null,null)),"沒有輸入");
        Reject(()=>file.WithCargoBatch(new([],500,null)),"空選取");
        Reject(()=>file.WithCargoBatch(new([first,first],500,null)),"重複實例");
        Reject(()=>add.WithCargoBatch(new([add.ReadCargoUnits()[0],grains[0]],1,null)),"混合品項");
        Reject(()=>single.WithCargoBatch(one),"舊實例覆蓋已變更資料");
        byte[] raw = Packed.Inflate(source,32<<20), result = Packed.Inflate(changedOne,32<<20);
        result[file.CoinOffset] ^= 1;
        Reject(()=>file.VerifyCargoBatch(Packed.Deflate(result),one),"預覽以外的金幣變更");
        result[file.CoinOffset] ^= 1;
        int Read(int p) => BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(p));
        int Field(int p,int n) => p + BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(p-Read(p)+4+2*n));
        int Follow(int p) => p + Read(p);
        int Child(int p,int n) => Follow(Field(p,n));
        int team = Child(Child(Child(Follow(12),18),0),0);
        int field = Field(Child(Child(team,4),0),1);
        foreach (int p in new[]{8,field}) raw.AsSpan(p,4).CopyTo(result.AsSpan(p));
        Check(result.AsSpan(0,raw.Length).SequenceEqual(raw),"原區段僅允許檔頭長度及共用貨艙向量指標變動");
        CheckWarehouseEditing(new SaveFile(Source("4"),4),crowded);
        Console.WriteLine($"通過十五份樣本 {count} 件貨品的品質與成本核對、{editable} 件普通貨品整批修改及 {stores} 港 {stored} 件倉庫對照。");
    }

    private static void CheckWarehouseEditing(SaveFile empty,SaveFile busy)
    {
        const int port=129,cotton=22101,ruby=23113;
        static CargoStore Store(SaveFile file,int id)=>file.ReadCargoStores().Single(s=>s.PortId==id);
        byte[] added=empty.WithWarehouseStock(port,cotton,3);
        empty.VerifyWarehouseStock(added,port,cotton,3);
        var first=new SaveFile(added,4);
        var units=Store(first,port).Units;
        Check(units.Length==3 && units.All(u=>u.Quality==800 && u.BuyPrice==0) &&
            ReferenceEquals(first.WithWarehouseStock(port,cotton,3),added),"指定件數或相同數量重試");
        var batch=new CargoBatch(units,750,120,port);
        byte[] priced=first.WithCargoBatch(batch);
        first.VerifyCargoBatch(priced,batch);
        var second=new SaveFile(priced,4);
        var ordinary=Store(second,port).Units;
        Check(ordinary.SequenceEqual(units.Select(u=>u with {Quality=750,BuyPrice=120})) &&
            ReferenceEquals(second.WithCargoBatch(new(ordinary,750,null,port)),priced),"倉庫整批品質、成本或未變更");
        var single=new SaveFile(second.WithCargoBatch(new([ordinary[2]],null,0,port)),4);
        Check(SaveFile.WarehouseStock(Store(single,port),cotton).Prices.SequenceEqual(new[]{0,120,120}) &&
            Store(single,port).Units[2]==ordinary[2] with {BuyPrice=0},"單件改零成本或反向扣除");
        var reduced=new SaveFile(single.WithWarehouseStock(port,cotton,1),4);
        Check(Store(reduced,port).Units.SequenceEqual(ordinary.Take(1)),"保留首件識別碼與品質");
        var cleared=reduced.WithWarehouseStock(port,cotton,0);
        reduced.VerifyWarehouseStock(cleared,port,cotton,0);
        var last=new SaveFile(cleared,4);
        Check(Store(last,port) is {CostDate:1400,Units.Length:0} && last.ReadGainedItems().Contains(cotton) &&
            last.ReadMarketStock().SequenceEqual(empty.ReadMarketStock()) && last.ReadCargoUnits().SequenceEqual(empty.ReadCargoUnits()) &&
            last.Coins==empty.Coins && last.Earned==empty.Earned &&
            Store(new SaveFile(last.WithWarehouseCargo(port,cotton,1),4),port).Units.Length==1,
            "清空、重新加入、計費及艦隊對照");
        Reject(()=>second.WithCargoBatch(batch),"倉庫過期原值");
        Reject(()=>first.WithCargoBatch(batch with {PortId=183}),"混入其他港口");
        Reject(()=>first.WithCargoBatch(batch with {PortId=null}),"誤寫到艦隊");
        Reject(()=>first.WithCargoBatch(batch with {Quality=801}),"倉庫品質超過初始值");
        Reject(()=>first.WithCargoBatch(batch with {BuyPrice=-1}),"倉庫成本負值");
        Reject(()=>first.VerifyCargoBatch(second.WithCoins(second.Coins+1),batch),"成本夾帶金幣變動");
        Reject(()=>reduced.VerifyWarehouseStock(cleared,183,cotton,0),"清空其他港口");
        Reject(()=>empty.WithWarehouseStock(port,cotton,201),"超過倉庫容量");
        Reject(()=>empty.WithWarehouseStock(port,cotton,-1),"倉庫負數");
        foreach (int id in new[]{21100,22340,21210,99999})
            Reject(()=>empty.WithWarehouseStock(port,id,1),"特殊、DLC、隱藏或未知貨品");
        var original=Store(busy,183);
        var full=new SaveFile(busy.WithWarehouseStock(183,ruby,200),7);
        var mixed=Store(full,183);
        Check(SaveFile.WarehouseStock(mixed,ruby) is {Minimum:11,Maximum:200} && mixed.CostDate==54050,
            "滿倉含特級時的上下限與管理費");
        Reject(()=>full.WithWarehouseStock(183,ruby,10),"誤刪特級貨品");
        Reject(()=>full.WithCargoBatch(new([mixed.Units[0]],1,0,183)),"特級品質與買價");
        var changed=new SaveFile(full.WithCargoBatch(new(mixed.Units.Skip(11).ToArray(),1,7,183)),7);
        var back=new SaveFile(changed.WithWarehouseStock(183,ruby,11),7);
        Check(Store(back,183).Units.SequenceEqual(original.Units) && Store(back,183).CostDate==original.CostDate &&
            back.ReadCargoUnits().SequenceEqual(busy.ReadCargoUnits()) &&
            Store(back,195).Units.SequenceEqual(Store(busy,195).Units),"滿倉減量誤改特級、其他港口或艦隊");
        Console.WriteLine("通過商港倉庫原地增減、品質與成本、清空再加入、滿倉特級、跨港及管理費保護。");
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);++i)
        {
            var child = VisualTreeHelper.GetChild(parent,i);
            if (child is T item) yield return item;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    internal static async Task RunUiAsync(string source, string work)
    {
        string root = Path.Combine(work,"CargoBatch","GameData");
        foreach (string sub in new[] { "PlayerData","PlayerDataHistory" })
        {
            var dir = Directory.CreateDirectory(Path.Combine(root,sub));
            foreach (string name in new[] { "0","0.old","1","1.old","7" })
            {
                string path = Path.Combine(source,sub,name);
                if (File.Exists(path)) File.Copy(path,Path.Combine(dir.FullName,name));
            }
        }
        var before = SlotSnapshot.Open(root,0);
        var neighbor = SlotSnapshot.Open(root,1);
        var owner = new BridgeWindow(false,root) { Width=960, Height=620,
            WindowStartupLocation=WindowStartupLocation.Manual, Left=-16000, Top=-16000,
            ShowInTaskbar=false, ShowActivated=false };
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(50));
        Task Idle() => owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task;
        Button ButtonNamed(Window window,string name) => Find<Button>(window).Single(b=>b.IsVisible && Equals(b.Content,name));
        T Field<T>(Window window,string name) where T : FrameworkElement =>
            Find<T>(window).Single(c=>AutomationProperties.GetName(c)==name);
        async Task<BridgeWindow.SaveEditor> Open(string id)
        {
            owner.Filter!.Text = id;
            await Idle();
            var b = ButtonNamed(owner,"品質與成本");
            Check(b.IsEnabled && b.TranslatePoint(new Point(b.ActualWidth,b.ActualHeight),owner.Viewport).X<=owner.Viewport.ActualWidth,
                "小視窗貨品入口");
            var peer = new ButtonAutomationPeer(b);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            return owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
        }
        async Task Click(Window dialog,string label)
        {
            var b = ButtonNamed(dialog,label);
            Check(b.IsEnabled,"按鈕停用 "+label);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (dialog.IsVisible && !dialog.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            while (!dialog.IsVisible && !owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
        }
        try
        {
            owner.Show();
            await owner.ScanAsync(root,0);
            owner.Navigate(2);
            var preview = await Open("22101");
            await Click(preview,"回復初始品質");
            await Click(preview,"核對明細");
            Check(Find<TextBlock>(preview).Any(t=>t.Text.Contains("變更 3 件") && t.Text.Contains("790 → 800") &&
                t.Text.Contains("871 → 871")),"整批回復品質保留買價");
            await Click(preview,"返回編輯");
            await Click(preview,"取消");
            Check(SlotSnapshot.Open(root,0).Fingerprint==before.Fingerprint,"取消仍寫入");
            var edit = await Open("22101");
            Field<ComboBox>(edit,"貨品批次").SelectedIndex=1;
            Check(Field<TextBox>(edit,"貨品品質").Text=="780","單件品質");
            Field<TextBox>(edit,"買入成本").Text="53";
            await Click(edit,"核對明細");
            Check(Find<TextBlock>(edit).Any(t=>t.Text.Contains("識別碼") && t.Text.Contains("871 → 53")),"指定實例預覽");
            await Click(edit,"修改");
            var backup = edit.Result?.BackupPath ?? throw new IOException("缺少貨品備份");
            var written = new SaveFile(SlotSnapshot.Open(root,0).Data,0).ReadCargoUnits();
            Check(written[0] is { BuyPrice:53, Quality:780 } && written.Skip(1).All(u=>u.BuyPrice==871),"單件寫回");
            var restore = await Open("22101");
            await restore.PreviewAsync(backup);
            await Click(restore,"確認還原整槽");
            await Click(restore,"完成");
            Check(SlotSnapshot.Open(root,0).Fingerprint==before.Fingerprint &&
                SlotSnapshot.Open(root,1).Fingerprint==neighbor.Fingerprint,"整槽還原與相鄰槽");
            await owner.ScanAsync(root,7);
            owner.Navigate(2);
            var special = await Open("21202");
            Check(!Field<TextBox>(special,"買入成本").IsEnabled,"特級貨品可輸入");
            await Click(special,"取消");
            var store = await Open("21107");
            Check(Find<TextBlock>(store).Any(t=>t.Text.Contains("#126") && t.Text.Contains("39 件")) &&
                !Find<TextBox>(store).Any(t=>AutomationProperties.GetName(t)=="買入成本"),"港口倉庫僅供查閱");
            await Click(store,"取消");
            Console.WriteLine("通過貨品整批預覽取消、單件寫回、整槽還原、特級保護與港口倉庫查閱。");
        }
        finally
        {
            foreach (var dialog in owner.OwnedWindows.Cast<Window>().ToArray()) dialog.Close();
            owner.Close();
        }
    }
}
