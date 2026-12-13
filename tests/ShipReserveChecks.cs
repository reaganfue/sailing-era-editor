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

internal static class ShipReserveChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("港口船務驗收失敗，"+reason);
    }

    private static void Reject(Action action,string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截港口船務異常，"+reason);
    }

    internal static void Run(string root)
    {
        byte[] Source(string name) => File.ReadAllBytes(Path.Combine(root,"PlayerData",name));
        var ships = new List<ShipReserve>();
        var lines = new List<ShipProduction>();
        for (int slot=0;slot<=7;++slot)
        foreach (string name in slot==7 ? new[] { "7" } : new[] { slot.ToString(),slot+".old" })
        {
            var save=new SaveFile(Source(name),slot);
            var fleet=save.ReadFleet();
            var parked=save.ReadShipReserves();
            var built=save.ReadShipProduction();
            Check(parked.All(p=>fleet.All(s=>s.Guid!=p.Guid)) &&
                built.Length==84 && built.GroupBy(l=>l.PortId).Count()==42 && built.All(l=>l.PortId!=267),
                "主角艦隊、港口存船與本局實際造船線");
            ships.AddRange(parked);
            lines.AddRange(built);
        }
        Check(ships.Count==12 && ships.Select(s=>s.Guid).Distinct().Count()==5 &&
            ships.Count(s=>s!=s.Plan(true,false))==2 && ships.Count(s=>s.Crew>0)==1 &&
            lines.Count==1260 && lines.Count(l=>l.Day==0)==232,"十五份存檔的船況與造船線");
        var full=Source("5");
        var twins=new SaveFile(full,5);
        var pair=twins.ReadShipReserves();
        Check(pair.Length==2 && pair[0].Name==pair[1].Name && pair[0].Guid!=pair[1].Guid &&
            ReferenceEquals(twins.WithShipReserve(pair[0],true,true),full),"同名不同實例與滿耐久不改檔");
        var moored=new SaveFile(Source("4"),4);
        var hurt=moored.ReadShipReserves().Single();
        Check(hurt is { PortId:173, SailingDays:244, Rudder.Current:32, Rudder.Base:200,
            Sail.Current:186, Sail.Base:200 },"寄放船的港口、天數及損傷");
        foreach (var (fix,reset) in new[] { (true,false),(false,true),(true,true) })
        {
            var bytes=moored.WithShipReserve(hurt,fix,reset);
            moored.VerifyShipReserve(bytes,hurt,fix,reset);
            var current=new SaveFile(bytes,4);
            var read=current.ReadShipReserves().Single();
            Check(read==hurt with { SailingDays=reset ? 0 : 244, Rudder=hurt.Rudder with { Current=fix ? 200 : 32 },
                Sail=hurt.Sail with { Current=fix ? 200 : 186 } } &&
                current.ReadShipProduction().SequenceEqual(moored.ReadShipProduction()) &&
                ReferenceEquals(current.WithShipReserve(read,fix,reset),bytes),"修復、航行日、造船線及重試");
            Reject(()=>current.WithShipReserve(hurt,true,true),"舊船況");
        }
        Reject(()=>moored.WithShipReserve(hurt with { PortId=175 },true,true),"錯港");
        Reject(()=>moored.WithShipReserve(hurt with { Guid=moored.ReadFleet()[0].Guid },true,true),"誤選出航船");
        var before=new SaveFile(Source("2.old"),2);
        var source=Source("2");
        var after=new SaveFile(source,2);
        var original=before.ReadShipProduction();
        var grown=after.ReadShipProduction();
        Check(original.Zip(grown).All(p=>p.First.PortId==p.Second.PortId && p.First.Line==p.Second.Line &&
            p.First.ShipId==p.Second.ShipId && p.First.Progress(p.First.Day)+p.First.Speed==p.Second.Progress(p.Second.Day)),
            "第 2 槽跨日 84 條線逐日增量");
        var line=grown.Single(l=>l.PortId==175 && l.Line==1);
        Check(line is { ShipId:210, Day:15, Duration:20, ForSale:1 } &&
            ReferenceEquals(after.WithShipProduction(line,15),source),"亞丁存檔進度與不變時保護");
        var changed=after.WithShipProduction(line,19);
        after.VerifyShipProduction(changed,line,19);
        var readBack=new SaveFile(changed,2);
        var last=line with { Day=19 };
        Check(readBack.ReadShipProduction().SequenceEqual(grown.Select(l=>l==line ? last : l)) &&
            Packed.Inflate(readBack.WithShipProduction(last,15),32<<20).SequenceEqual(Packed.Inflate(source,32<<20)),
            "單線提前至最後未完成日、另一線不動及反向逐位元組復原");
        Reject(()=>after.WithShipProduction(line,20),"強制完工");
        Reject(()=>after.WithShipProduction(line,-1),"負日數");
        Reject(()=>after.WithShipProduction(line with { PortId=267 },4),"無本局造船線港口");
        Reject(()=>after.WithShipProduction(line with { Speed=0.1f },4),"速度不符");
        Reject(()=>readBack.WithShipProduction(line,4),"過期的原進度");
        var blank=new SaveFile(Source("3.old"),3);
        var empty=blank.ReadShipProduction().Where(l=>l.PortId==252).ToArray();
        Check(empty.Length==2 && empty.All(l=>l.Day==0),"兩條自然造船線省略初始進度");
        var first=new SaveFile(blank.WithShipProduction(empty[0],7),3);
        var second=new SaveFile(first.WithShipProduction(empty[1],8),3);
        var zeroed=new SaveFile(second.WithShipProduction(empty[0] with { Day=7 },0),3);
        Check(zeroed.ReadShipProduction().SequenceEqual(blank.ReadShipProduction().Select(l=>
            l==empty[1] ? l with { Day=8 } : l)),"兩條省略進度各自補建、回到零日");
        byte[] raw=Packed.Inflate(source,32<<20);
        int Read(int p)=>BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(p));
        int Follow(int p)=>p+Read(p);
        int Field(int row,int id)=>row+BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(row-Read(row)+4+2*id));
        int Child(int row,int id)=>Follow(Field(row,id));
        int ports=Child(Child(Follow(12),29),1);
        int aden=Enumerable.Range(1,Read(ports)).Select(i=>Follow(ports+4*i)).Single(r=>Read(Field(r,1))==175);
        int vector=Child(Child(aden,5),7);
        int progress=Field(Follow(vector+4),2);
        var update=Packed.Inflate(changed,32<<20);
        update[after.CoinOffset]^=1;
        Reject(()=>after.VerifyShipProduction(Packed.Deflate(update),line,19),"其他資料遭修改");
        update[after.CoinOffset]^=1;
        raw.AsSpan(progress,4).CopyTo(update.AsSpan(progress));
        Check(raw.SequenceEqual(update),"明寫進度只改一欄");
        BinaryPrimitives.WriteSingleLittleEndian(raw.AsSpan(progress),float.NaN);
        Reject(()=>new SaveFile(Packed.Deflate(raw),2).WithShipProduction(line,4),"異常進度");
        Console.WriteLine("通過 12 筆港口存船查閱、受損船修復與歸零，以及 1,260 條自然造船線查閱、跨日對照及進度修改。");
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : FrameworkElement
    {
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);++i)
        {
            var child=VisualTreeHelper.GetChild(parent,i);
            if (child is T item) yield return item;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    internal static async Task RunUiAsync(string source,string work)
    {
        string root=Path.Combine(work,"ShipReserve","GameData");
        foreach (string sub in new[] { "PlayerData","PlayerDataHistory" })
        {
            var dir=Directory.CreateDirectory(Path.Combine(root,sub));
            foreach (string name in new[] { "0","0.old","2","2.old","4","4.old" })
            {
                string path=Path.Combine(source,sub,name);
                if (File.Exists(path)) File.Copy(path,Path.Combine(dir.FullName,name));
            }
        }
        var before=SlotSnapshot.Open(root,2);
        var neighbor=SlotSnapshot.Open(root,4);
        var owner=new BridgeWindow(false,root) { Width=960, Height=620,
            WindowStartupLocation=WindowStartupLocation.Manual, Left=-16000, Top=-16000,
            ShowInTaskbar=false, ShowActivated=false };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        Task Idle() => owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task;
        Button ButtonNamed(Window w,string name)=>Find<Button>(w).Single(b=>b.IsVisible && Equals(b.Content,name));
        ComboBox Menu(Window w,string name)=>Find<ComboBox>(w).Single(c=>AutomationProperties.GetName(c)==name);
        async Task<BridgeWindow.SaveEditor> Open()
        {
            await Idle();
            var b=ButtonNamed(owner,"港口船務");
            var peer=new ButtonAutomationPeer(b);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            return owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
        }
        async Task Click(Window dialog,string label)
        {
            var b=ButtonNamed(dialog,label);
            Check(b.IsEnabled,"按鈕停用 "+label);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (dialog.IsVisible && !dialog.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            while (!dialog.IsVisible && !owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
        }
        try
        {
            owner.Show();
            await owner.ScanAsync(root,4);
            owner.Navigate(6);
            var preview=await Open();
            Find<CheckBox>(preview).Single(c=>Equals(c.Content,"重設累計航行日")).IsChecked=true;
            await Click(preview,"預覽變更");
            Check(Find<TextBlock>(preview).Any(t=>t.Text.Contains("#173") && t.Text.Contains("32 → 200") &&
                t.Text.Contains("244 → 0")),"寄放船修復與重設航行日預覽");
            await Click(preview,"返回編輯");
            await Click(preview,"取消");
            Check(SlotSnapshot.Open(root,4).Fingerprint==neighbor.Fingerprint,"取消仍寫入");
            await owner.ScanAsync(root,2);
            owner.Navigate(6);
            var edit=await Open();
            Check(Menu(edit,"自然造船線").SelectedItem.ToString()!.Contains("#175") &&
                Menu(edit,"自然造船進度").SelectedIndex==15,"預選所在港與實際進度");
            Menu(edit,"自然造船進度").SelectedIndex=19;
            await Click(edit,"預覽變更");
            Check(Find<TextBlock>(edit).Any(t=>t.Text.Contains("第 1 線") && t.Text.Contains("15 → 19 日")),"自然造船預覽");
            await Click(edit,"確認寫回");
            var backup=edit.Result?.BackupPath ?? throw new IOException("缺少自然造船備份");
            await Click(edit,"完成");
            var written=new SaveFile(SlotSnapshot.Open(root,2).Data,2).ReadShipProduction();
            Check(written.Single(l=>l.PortId==175 && l.Line==1).Day==19,"進度寫回");
            var restore=await Open();
            await restore.PreviewAsync(backup);
            await Click(restore,"確認還原整槽");
            await Click(restore,"完成");
            Check(SlotSnapshot.Open(root,2).Fingerprint==before.Fingerprint &&
                SlotSnapshot.Open(root,4).Fingerprint==neighbor.Fingerprint,"整槽還原與對照槽");
            Console.WriteLine("通過港口存船介面與取消、自然造船單線寫回與還原。");
        }
        finally
        {
            foreach (var dialog in owner.OwnedWindows.Cast<Window>().ToArray()) dialog.Close();
            owner.Close();
        }
    }
}
