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

internal static class ExplorationChecks
{
    private static void Check(bool condition, string reason)
    {
        if (!condition) throw new InvalidOperationException($"探索測試失敗，{reason}");
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"應拒絕{reason}");
    }

    internal static void Run(string root)
    {
        var dir = Path.Combine(root,"PlayerData");
        for (int slot=0;slot<8;slot++)
        foreach (var suffix in slot==7 ? new[]{""} : new[]{"",".old"})
        {
            var source=File.ReadAllBytes(Path.Combine(dir,slot+suffix));
            var file=new SaveFile(source,slot);
            var history=file.ReadExploration();
            var routes=file.ReadSeaRoutes();
            var chart=file.ReadSeaChart();
            Check(history.Ports.Length==168 && history.Ports.Count(p=>WorldPorts.Kind(p.Id)==2)==15 &&
                history.Ports.Any(p=>p.Id==267) && history.Ports.All(p=>p.Id!=2671),"商港、補給港或表外地點混淆");
            Check(history.Discovered.ToHashSet().SetEquals(WorldPorts.Ids) && history.Stayed.All(history.Discovered.Contains),
                "樣本發現與停靠紀錄不符");
            Check(routes.Owned.Length==61 && routes.Owned.ToHashSet().SetEquals(routes.Active),"航線與航路圖未對上");
            Check(chart.First.Image.PixelWidth==512 && chart.Second.Image.PixelHeight==512,"海圖遮罩尺寸");
            if (slot==0 && suffix=="") CheckEdits(source,file,history,routes,chart);
            if (slot==7) CheckVoyage(file);
        }
        ChartChecks.Run(dir);
        Console.WriteLine("通過 15 份隔離檔的港口紀錄、海圖雙遮罩與航線核對，包含單港／批次編輯、保護位置及異常資料。");
    }

    // 同一槽依序操作各頁，包含多種會在原資料後方補建欄位的變更。
    private static void CheckVoyage(SaveFile original)
    {
        SaveFile Load(byte[] data) => new(data,original.Slot);
        var contact = original.ReadContacts().First(c => c.Port>0 && c.Favor==0 && c.Limit>0);
        var harbor = original.ReadCalendarPorts().Where(p => p.TrendLock==null)
            .OrderBy(p=>p.Status).ThenBy(p=>p.Culture).First();
        int culture = CalendarPort.TradeCultures.Keys.First(id => id!=harbor.ExcludedCulture && id!=harbor.Culture);
        var time = original.ReadCalendar();
        var expected = time.Advance(time.Day.AddDays(1));
        var edited = Load(original.WithFavor(contact,1));
        edited = Load(edited.WithCalendarPort(harbor.Values,2,harbor.PopularWeight,culture));
        edited = Load(edited.WithExploration(new ExplorationChange.Chart(true,true)));
        var destination = edited.ReadExploration().Ports.First(p=>p.Lock==null && p.Visit!=PortVisit.Stayed);
        edited = Load(edited.WithExploration(new ExplorationChange.Ports(new[]{destination.Id},PortVisit.Stayed)));
        edited = Load(edited.WithCalendar(expected.Day));
        edited = Load(edited.WithAnchorage(contact.Port));
        var market = edited.ReadCalendarPorts().Single(p=>p.Id==harbor.Id);
        var chart = edited.ReadSeaChart();
        Check(edited.ReadContacts().Contains(contact with { Favor=1 }) &&
            market.Status==5 && market.Culture==culture && market.Remaining==2 &&
            edited.ReadCalendar()==expected && chart.First.Full && chart.Second.Full &&
            edited.ReadExploration().Stayed.Contains(destination.Id) && edited.ReadAnchorage().Anchored &&
            edited.Port==0 && edited.Coins==original.Coins,"接續編輯不得遺失前一頁寫入的變更");
        Console.WriteLine("通過同一海上槽依序修改好感、指定大流行、開圖、改停靠、跳日與下錨的交叉回讀。");
    }

    private static void CheckEdits(byte[] source, SaveFile file, PortHistory original, SeaRoutes routes, SeaChart chart)
    {
        var sample=original.Ports.Where(p=>p.Lock==null && p.Visit==PortVisit.Discovered).Take(3).ToArray();
        var ids=sample.Select(p=>p.Id).ToArray();
        var single=new ExplorationChange.Ports(new[]{ids[0]},PortVisit.Unseen);
        var hidden=new SaveFile(file.WithExploration(single),file.Slot);
        var first=hidden.ReadExploration();
        Check(first.Ports.Single(p=>p.Id==ids[0]).Visit==PortVisit.Unseen &&
            first.Discovered.SequenceEqual(original.Discovered.Except(new[]{ids[0]})) &&
            first.Stayed.SequenceEqual(original.Stayed),"只移除單港的發現狀態");
        var batch=new ExplorationChange.Ports(ids,PortVisit.Stayed);
        var data=hidden.WithExploration(batch);
        var visited=new SaveFile(data,file.Slot);
        var after=visited.ReadExploration();
        Check(after.Discovered.SequenceEqual(first.Discovered.Union(ids)) && after.Stayed.SequenceEqual(original.Stayed.Concat(ids)) &&
            after.Ports.Count(p=>ids.Contains(p.Id) && p.Visit==PortVisit.Stayed && !p.IsNew)==3 &&
            after.Ports.Where(p=>!ids.Contains(p.Id)).SequenceEqual(original.Ports.Where(p=>!ids.Contains(p.Id))) &&
            file.Port==visited.Port && ReferenceEquals(visited.WithExploration(batch),data),"批次加入、重複操作及對照港口");
        var removed=new SaveFile(visited.WithExploration(new ExplorationChange.Ports(ids,PortVisit.Discovered)),file.Slot);
        Check(removed.ReadExploration().Stayed.SequenceEqual(original.Stayed) &&
            removed.ReadExploration().Ports.SequenceEqual(original.Ports),"改回已發現未停靠");
        var mixed = new ExplorationChange.Ports([(ids[0],PortVisit.Unseen),(ids[1],PortVisit.Stayed)]);
        var edited = new SaveFile(removed.WithExploration(mixed),file.Slot);
        var mixedHistory = edited.ReadExploration();
        Check(mixedHistory.Ports.Single(p=>p.Id==ids[0]).Visit==PortVisit.Unseen &&
            mixedHistory.Ports.Single(p=>p.Id==ids[1]).Visit==PortVisit.Stayed &&
            mixedHistory.Ports.Where(p=>p.Id!=ids[0] && p.Id!=ids[1])
                .SequenceEqual(original.Ports.Where(p=>p.Id!=ids[0] && p.Id!=ids[1])) &&
            edited.ReadSeaRoutes().Active.SequenceEqual(routes.Active),"同批套用不同狀態並保留其他地點及航線");
        Reject(()=>file.WithExploration(new ExplorationChange.Ports(new[]{file.Port},PortVisit.Unseen)),"修改當港");
        Reject(()=>file.WithExploration(new ExplorationChange.Ports(new[]{2671},PortVisit.Stayed)),"表外地點混入港口圖鑑");
        Reject(()=>file.WithExploration(new ExplorationChange.Ports(new[]{ids[0],ids[0]},PortVisit.Stayed)),"重複地點");
        Reject(()=>file.VerifyExploration(data,single),"使用其他變更冒充單港寫回");
        var dismiss=new ExplorationChange.Routes(routes.New.Take(1).ToArray(),true);
        var read=new SaveFile(removed.WithExploration(dismiss),file.Slot);
        Check(read.ReadSeaRoutes().New.SequenceEqual(routes.New.Skip(1)) &&
            read.ReadSeaRoutes().Active.SequenceEqual(routes.Active),"清除一條新航線提示不變更航線");
        Reject(()=>read.WithExploration(new ExplorationChange.Routes(new[]{62},false)),"未核對的航線");
        Check(ReferenceEquals(file.WithExploration(new ExplorationChange.Routes(routes.Active,false)),source),"同航線不可重複開通");
        var reveal=new ExplorationChange.Chart(true,false);
        var open=new SaveFile(read.WithExploration(reveal),file.Slot);
        Check(open.ReadSeaChart().First.Full && open.ReadSeaChart().Second.Png.SequenceEqual(chart.Second.Png) &&
            open.ReadExploration().Ports.SequenceEqual(original.Ports),"只揭開單一遮罩");
        var all=new ExplorationChange.Chart(true,true);
        var both=open.WithExploration(all);
        var full=new SaveFile(both,file.Slot);
        Check(full.ReadSeaChart().Second.Full && ReferenceEquals(full.WithExploration(all),both) &&
            full.ReadSeaRoutes().New.SequenceEqual(routes.New.Skip(1)),"海圖全開、重複操作與其他紀錄保留");
        Reject(()=>file.WithExploration(new ExplorationChange.Chart(false,false)),"未選擇遮罩");

        // 只在記憶體造出有航路圖、尚未啟用航線的邊界案例。實機樣本均已啟用 61 條。
        int missing=routes.Active.First(id=>!routes.New.Contains(id));
        using var writer=new InventoryWriter(Packed.Inflate(source,32<<20));
        writer.BaseStream.Position=writer.Vector(routes.ActiveField,routes.Active.Length-1);
        foreach (int id in routes.Active.Where(id=>id!=missing)) writer.Write(id);
        var incomplete=new SaveFile(Packed.Deflate(writer.Finish()),file.Slot);
        var enabled=new SaveFile(incomplete.WithExploration(new ExplorationChange.Routes(new[]{missing},false)),file.Slot);
        Check(enabled.ReadSeaRoutes().Active.Order().SequenceEqual(routes.Owned),"只補缺少的航線");

        byte[] bytes=Packed.Inflate(source,32<<20);
        int Read(int pos)=>BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(pos));
        var alias=(byte[])bytes.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(alias.AsSpan(original.StayField),
            original.DiscoverField+Read(original.DiscoverField)-original.StayField);
        Reject(()=>new SaveFile(Packed.Deflate(alias),file.Slot).WithExploration(single),"停靠與發現共用向量");
        var omitted=(byte[])bytes.Clone();
        int table=12+Read(12);
        int field=table+BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(table-Read(table)+4+3*2));
        int port=field+Read(field);
        omitted.AsSpan(port-Read(port)+4+2*2,2).Clear();
        Reject(()=>new SaveFile(Packed.Deflate(omitted),file.Slot).WithExploration(single),"省略發現向量");
        bytes[chart.Field+Read(chart.Field)+8+32]^=1;
        var badMask=new SaveFile(Packed.Deflate(bytes),file.Slot);
        Reject(()=>badMask.WithExploration(all),"遮罩校驗損壞");
        Check(badMask.ReadExploration().Stayed.SequenceEqual(original.Stayed),"遮罩異常不鎖住港口檢視");
    }

    private static IEnumerable<T> Children<T>(DependencyObject parent) where T:FrameworkElement
    {
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if (child is T element) yield return element;
            foreach (var descendant in Children<T>(child)) yield return descendant;
        }
    }

    internal static async Task RunUiAsync(string source,string work)
    {
        string root=Path.Combine(work,"Exploration","GameData");
        foreach (var sub in new[]{"PlayerData","PlayerDataHistory"})
        {
            var dir=Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            foreach (var name in sub=="PlayerData" ? new[]{"0","0.old","7"} : new[]{"0","0.old"})
            {
                string path=Path.Combine(source,sub,name);
                if (File.Exists(path)) File.Copy(path,Path.Combine(dir,name));
            }
        }
        var initial=SlotSnapshot.Open(root,0);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var owner=new BridgeWindow(false,root)
        {
            ShowInTaskbar=false,ShowActivated=false,WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000
        };
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task;
        static Button ButtonNamed(Window win,string label) =>
            Children<Button>(win).Single(b=>b.IsVisible && Equals(b.Content,label));
        static T Field<T>(Window win,string name) where T:FrameworkElement =>
            Children<T>(win).Single(c=>AutomationProperties.GetName(c)==name);
        async Task Preview(string label,Action<Window> prepare,string expected)
        {
            await Idle();
            owner.UpdateLayout();
            var command=ButtonNamed(owner,label);
            Check(command.IsEnabled,label+" 應可操作");
            var peer=new ButtonAutomationPeer(command);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            var editor=owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
            try
            {
                await Idle();
                editor.UpdateLayout();
                prepare(editor);
                if (label!="存檔數量")
                {
                    ButtonNamed(editor,"核對明細").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    while (!editor.IsEnabled) await Task.Delay(20,timeout.Token);
                    await Idle();
                }
                Check(ButtonNamed(editor,"修改").IsEnabled && Children<TextBlock>(editor).Any(t=>t.Text.Contains(expected)),
                    label+" 未列出 "+expected);
                if (label!="存檔數量")
                {
                    ButtonNamed(editor,"返回編輯").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Idle();
                }
                ButtonNamed(editor,"取消").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            finally { if (editor.IsVisible) editor.Close(); }
            await Idle();
        }
        try
        {
            owner.Show();
            await owner.ScanAsync(root,0);
            owner.Width=owner.MinWidth;
            owner.Height=owner.MinHeight;
            void Visible(FrameworkElement item) =>
                Check(item.TranslatePoint(new Point(0,item.ActualHeight),owner.Viewport).Y<=owner.Viewport.ActualHeight,
                    "最小視窗需看得到地點用途與操作");
            owner.Navigate(3);
            owner.Filter!.Text="補給港";
            Check(owner.Rows!.Items.Count==15,"世界表補給港數量");
            owner.Filter.Text="254";
            owner.Rows.SelectedIndex=0;
            await Idle();
            Visible(ButtonNamed(owner,"探索與海圖"));
            Check(!ButtonNamed(owner,"酒館與船員").IsEnabled && !ButtonNamed(owner,"編輯港口").IsEnabled &&
                Children<TextBlock>(owner).Any(t=>t.Text.Contains("補給港只有碼頭")),"補給港不提供商港功能");
            ButtonNamed(owner,"探索與海圖").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(owner.Rows!.SelectedItem is BridgeWindow.ChartPlace {Id:254},"切頁依 ID 選回補給港");
            await Idle();
            Visible(Children<TextBlock>(owner).Single(t=>t.Text.Contains("補給港只有碼頭")));
            ButtonNamed(owner,"港口管理").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(owner.ActiveTab==3 && owner.Rows!.SelectedItem?.GetType().GetProperty("Id")?.GetValue(owner.Rows.SelectedItem) is 254,
                "由探索頁返回港口管理須依港口 ID 選回補給港");
            owner.Navigate(7,267);
            await Idle();
            var grid=owner.Rows!;
            Check(grid.Items.Count==186 && grid.SelectedItem is BridgeWindow.ChartPlace { Id:267 },"依港口 ID 開啟探索紀錄");
            Check(!ButtonNamed(owner,"港外下錨").IsEnabled,"港內槽不可強制出港");
            owner.Filter!.Text="10";
            Check(grid.Items.Count>1 && grid.SelectedItem==null && !ButtonNamed(owner,"港外下錨").IsEnabled &&
                !ButtonNamed(owner,"編輯探索紀錄").IsEnabled,"篩選排除原港時不得自動改選第一筆");
            owner.Filter.Text="＃２６７１";
            Check(grid.Items.Count==1 && grid.SelectedItem==null,"只剩一筆也要由玩家明確選擇");
            grid.SelectedIndex=0;
            Check(grid.SelectedItem is BridgeWindow.ChartPlace {Id:2671,Protection:not null} &&
                !ButtonNamed(owner,"編輯探索紀錄").IsEnabled,"保護表外補給港");
            owner.Filter.Clear();
            var types=Field<ComboBox>(owner,"地點類型");
            types.SelectedIndex=3;
            Check(grid.Items.Count==17 && grid.SelectedItem==null && !ButtonNamed(owner,"編輯篩選結果").IsEnabled,
                "登陸點不套用港口規則");
            types.SelectedIndex=2;
            Check(grid.Items.Count==16 && grid.SelectedItem is BridgeWindow.ChartPlace { Id:2671 },"重新顯示以 ID 保留選取");
            owner.Navigate(7,103);
            await Preview("海圖迷霧",w=>Field<ComboBox>(w,"寫入範圍").SelectedIndex=1,"只揭開遮罩一");
            await Preview("海圖迷霧",w=>
            {
                Field<ComboBox>(w,"寫入範圍").SelectedIndex=3;
                Field<ComboBox>(w,"定位地點").SelectedItem=WorldPorts.Locations[101];
                Field<ComboBox>(w,"揭霧半徑").SelectedIndex=2;
            },"倫敦");
            await Preview("航線",w=>Field<ComboBox>(w,"航線操作").SelectedIndex=1,"新航線提示");
            await Preview("航線",w=>
            {
                Field<ComboBox>(w,"航線操作").SelectedIndex=2;
                Field<ComboBox>(w,"航路圖").SelectedIndex=56;
            },"12007");
            await Preview("編輯探索紀錄",w=>
            {
                var explored=Field<CheckBox>(w,"已探索");
                var stayed=Field<CheckBox>(w,"已停靠");
                explored.IsChecked=false;
                Check(stayed.IsChecked==false,"清除探索時也清除停靠");
                stayed.IsChecked=true;
                Check(explored.IsChecked==true,"設定停靠時也設定探索");
            },"#103");
            owner.Filter!.Text="10";
            await Preview("編輯篩選結果",w=>
            {
                var explored=Field<CheckBox>(w,"已探索");
                var stayed=Field<CheckBox>(w,"已停靠");
                Check(explored.IsThreeState && stayed.IsThreeState && explored.IsChecked==null && stayed.IsChecked==null,
                    "批次操作預設保留每個港口的狀態");
                stayed.IsChecked=true;
            },"篩選結果中的");
            owner.Navigate(2);
            owner.Filter!.Text="22101";
            await Preview("存檔數量",w=>Field<TextBox>(w,"目標件數").Text="2","持有 9 → 2");
            owner.Filter.Text="36005";
            await Preview("存檔數量",w=>Field<TextBox>(w,"目標件數").Text="2","持有 0 → 2");
            owner.Filter.Text="42003";
            Check(!ButtonNamed(owner,"存檔數量").IsEnabled && owner.BagInfo!.Text.Contains("僅供查閱"),
                "不可丟棄物品僅供查閱");
            Check(initial.Fingerprint==SlotSnapshot.Open(root,0).Fingerprint &&
                !Directory.Exists(Path.Combine(work,"Exploration","Backups")),"預覽取消不得寫入或建立備份");
            Console.WriteLine("通過探索地點選取與篩選保護、港口單筆與批次、海圖、航線、貨品及一般物品的介面預覽與取消。");
            await owner.ScanAsync(root,7);
            var before=SlotSnapshot.Open(root,7);
            owner.Navigate(7);
            Check(owner.Rows!.SelectedItem==null,"切槽後不得沿用其他存檔的探索目標");
            owner.Navigate(7,2671);
            await Preview("港外下錨",_=>{},"雷克雅維克  #2671");
            owner.Navigate(7,270);
            await Idle();
            var move=new ButtonAutomationPeer(ButtonNamed(owner,"港外下錨"));
            ((IInvokeProvider)move.GetPattern(PatternInterface.Invoke)).Invoke();
            while(!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            var dialog=owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
            async Task Press(string text)
            {
                await Idle();
                ButtonNamed(dialog,text).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while(dialog.IsVisible && !dialog.IsEnabled) await Task.Delay(20,timeout.Token);
                await Idle();
            }
            await Press("核對明細");
            Check(before.Fingerprint==SlotSnapshot.Open(root,7).Fingerprint,"海上預覽不得寫入");
            await Press("修改");
            var moved=dialog.Result ?? throw new InvalidDataException("港外移動寫入失敗");
            new SaveFile(before.Data,7).VerifyAnchorage(moved.Data,270);
            while(!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            var restored=moved.Restore(moved.BackupPath!,Path.Combine(work,"Exploration","Backups"),
                bytes=>Check(bytes.AsSpan().SequenceEqual(before.Data),"港外移動還原"));
            Check(before.Fingerprint==restored.Fingerprint && initial.Fingerprint==SlotSnapshot.Open(root,0).Fingerprint,
                "移動後還原及對照槽");
            Console.WriteLine("通過補給港移動取消、登陸點海上下錨寫回、備份還原與相鄰槽對照。");
        }
        finally { owner.Close(); }
    }
}
