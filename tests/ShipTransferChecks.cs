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

internal static class ShipTransferChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("跨槽船艦數值測試失敗，"+reason);
    }

    private static void Reject(Action run,string reason)
    {
        try { run(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("應拒絕"+reason);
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
        string root=Path.Combine(work,"ShipTransfer","GameData");
        string backups=Path.Combine(work,"ShipTransfer","Backups");
        foreach (var sub in new[]{"PlayerData","PlayerDataHistory"})
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            foreach (string file in sub=="PlayerData" ? new[]{"0","0.old","1","1.old","3","3.old","7"} : new[]{"0","0.old"})
                File.Copy(Path.Combine(source,sub,file),Path.Combine(dir,file));
        }

        SlotRow Row(int slot)=>new(root,slot);
        var target=Row(0);
        var other=Row(3);
        var dest=target.File!.ReadFleet()[0];
        var origin=other.File!.ReadFleet()[0];
        var baseline=target.Snapshot!;
        var neighbor=SlotSnapshot.Open(root,7);
        Check(origin.ShipId==dest.ShipId && origin.Guid!=dest.Guid,"同型船樣本不符");
        Reject(()=>new ShipTransfer(target,dest.Guid,target,dest.Guid,[1]),"同槽");
        Reject(()=>new ShipTransfer(target,dest.Guid,other,other.File.ReadFleet()[1].Guid,[1]),"不同船型");
        Reject(()=>new ShipTransfer(target,dest.Guid,other,origin.Guid,[38]),"單改連動欄位");
        Reject(()=>new ShipTransfer(target,dest.Guid,other,origin.Guid,[1,1]),"重複欄位");
        Reject(()=>new ShipTransfer(target,dest.Guid,other,origin.Guid,[16]),"勾選相同值");
        var voyage=target.File.ReadVoyageResources();
        int count=dest.Space.Total-dest.Space.Used;
        var full=new SlotRow(baseline.Stage(target.File.WithVoyageResources(voyage.Experience,count*VoyageResources.PerSlot,count),baseline.History));
        var reduced=new SlotRow(other.Snapshot!.Stage(other.File.WithShipStats(origin.Guid,
            new Dictionary<int,int>{{14,origin.Stats[14].Base-1}}),other.Snapshot.History));
        Reject(()=>new ShipTransfer(full,dest.Guid,reduced,origin.Guid,[14]),"降低載量造成目的艦隊超載");
        // 只修改測試目錄的來源槽，製造同型不同設定。目的槽現有船員及船況須獨立保留。
        string path=Path.Combine(root,"PlayerData","3");
        string old=path+".old";
        var originalOld=File.ReadAllBytes(old);
        var values=new Dictionary<int,int>{{1,1456},{14,13},{16,456},{17,321},{20,27}};
        var customized=other.File.WithShipStats(origin.Guid,values,new Dictionary<int,int>{{1,901},{8,80}});
        var sourceStats=new SaveFile(customized,3);
        var bow=origin.FigureheadOptions.First(f=>f!=origin.Figurehead && f!=dest.Figurehead);
        var gear=new Dictionary<int,int>{{5,13108},{7,16114}};
        var rooms=new Dictionary<long,int>{{origin.Cabins[8].Guid,118}};
        var layoutData=sourceStats.WithShipChanges(origin.Guid,origin.ShipId,rooms,bow.Id,gear);
        var layoutSource=new SlotRow(other.Snapshot!.Stage(layoutData,other.Snapshot.History));
        var diff=ShipTransfer.Differences(dest,layoutSource.File!.ReadFleet()[0]).Where(p=>
            p.Kind==TransferKind.Figurehead || p.Kind==TransferKind.Gear && p.Position is 5 or 7 ||
            p.Kind==TransferKind.Cabin && p.Position==9).ToArray();
        Check(diff.Length==4 && diff.All(p=>p.Locked==null),"艙室、船首像、船帆與裝甲的可用差異");
        var unverified=layoutSource.File.ReadFleet()[0] with { KnownCabins=false };
        var restricted=ShipTransfer.Differences(dest,unverified).ToArray();
        Check(restricted.Any(p=>p.Kind==TransferKind.Cabin && p.Position==9 && p.Locked!=null) &&
            restricted.Any(p=>p.Kind==TransferKind.Gear && p.Position==5 && p.Locked==null),
            "來源艙室配置缺少核對時應鎖定艙位，保留其他可核對的船裝");
        Reject(()=>new ShipTransfer(target,dest.Guid,layoutSource,origin.Guid,[],[diff[0],diff[0]]),"同一格重複套用");
        var fixedRoom=diff.Single(p=>p.Kind==TransferKind.Cabin) with { Position=5 };
        Reject(()=>new ShipTransfer(target,dest.Guid,layoutSource,origin.Guid,[],[fixedRoom]),"冒用船長室位置");
        File.WriteAllBytes(path,layoutData);
        var layoutPlan=new ShipTransfer(target,dest.Guid,layoutSource,origin.Guid,[],diff);
        byte[] onlyLayout=layoutPlan.Build();
        layoutPlan.Verify(onlyLayout);
        Reject(()=>layoutPlan.Verify(baseline.Data),"未按選取套用配置");
        var destRooms=new Dictionary<long,int>{{dest.Cabins[8].Guid,118}};
        target.File.VerifyShipChanges(onlyLayout,dest.Guid,dest.ShipId,destRooms,bow.Id,gear);
        var combined=new ShipTransfer(target,dest.Guid,layoutSource,origin.Guid,[14],diff);
        var both=combined.Build();
        combined.Verify(both);
        Check(combined.Space.Total==dest.Space.Total+5 && new SaveFile(both,0).ReadFleet()[0].Space==combined.Space,
            "基礎載量與艙室合併預覽不符");
        File.WriteAllBytes(path,customized);
        other=Row(3);
        var plan=new ShipTransfer(target,dest.Guid,other,origin.Guid,[16,20]);
        var candidate=plan.Build();
        plan.Verify(candidate);
        Reject(()=>plan.Verify(baseline.Data),"冒充預覽的內容");
        var partial=new SaveFile(candidate,0).ReadFleet()[0];
        Check(partial.Stats[16].Base==456 && partial.Stats[20].Base==27 && partial.Stats[38].Base==27 &&
            partial.Stats[1]==dest.Stats[1] && partial.Stats[14]==dest.Stats[14],"只複製選中項與必要連動");
        var owner=new BridgeWindow(false,root)
        {
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,
            ShowInTaskbar=false,ShowActivated=false
        };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle,timeout.Token).Task;
        Button Command(Window window,string label)=>Find<Button>(window).Single(b=>b.IsVisible && Equals(b.Content,label));
        owner.Show();
        try
        {
            await owner.ScanAsync(root,0);
            owner.Navigate(6);
            await Idle();
            var peer=new ButtonAutomationPeer(Command(owner,"套用他槽數值"));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            var editor=owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
            async Task Click(string name)
            {
                var button=Command(editor,name);
                Check(button.IsEnabled,name+" 未啟用");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (editor.IsVisible && !editor.IsEnabled) await Task.Delay(20,timeout.Token);
                await Idle();
            }
            bool Shows(string text)=>Find<TextBlock>(editor).Any(t=>t.Text.Contains(text));
            var menu=Find<ComboBox>(editor).Single(b=>AutomationProperties.GetName(b)=="來源同型船");
            Check(menu.Items.Count==2 && menu.SelectedIndex==-1,"來源僅限本槽外的同型船，不可自動選船");
            menu.SelectedIndex=0;
            Check(Shows("基礎數值相同"),"第一槽同 GUID 同數值不可寫回");
            menu.SelectedIndex=1;
            await Idle();
            await Click("全部清除");
            await Click("修改");
            Check(Shows("請勾選至少一個"),"空選取保護");
            await Click("全選差異");
            Find<CheckBox>(editor).Single(b=>AutomationProperties.GetName(b)=="基礎縱帆").IsChecked=false;
            File.WriteAllBytes(old,customized);
            await Click("修改");
            Check(Shows("來源槽 3 已變更"),"預覽需重查來源整組檔案");
            File.WriteAllBytes(old,originalOld);
            await Click("修改");
            Check(Shows("接舷速度（連動）") && Shows("艦隊總載量") && Shows("1,456") &&
                Find<Button>(editor).All(b=>!b.IsVisible || !Equals(b.Content,"加入草稿")) &&
                SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint,"預覽內容或加入草稿防護");
            File.WriteAllBytes(old,customized);
            await Click("確認修改");
            Check(Shows("來源槽 3 已變更") && editor.Result==null && !Directory.Exists(backups) &&
                SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint,"預覽後來源變更仍寫回或備份");
            File.WriteAllBytes(old,originalOld);
            SlotSnapshot.TestHook=step=>{ if (step=="BeforeReplace") File.WriteAllBytes(old,customized); };
            try { await Click("確認修改"); }
            finally { SlotSnapshot.TestHook=null; }
            Check(Shows("來源槽 3 已變更") && editor.Result==null &&
                SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint,"替換前來源變更仍寫回");
            File.WriteAllBytes(old,originalOld);
            var oldShipList=owner.Ships;
            await Click("確認修改");
            var result=editor.Result ?? throw new InvalidOperationException("跨槽套用未成功。");
            while (editor.IsVisible || !owner.SlotChoice.IsEnabled || owner.Ships==oldShipList)
                await Task.Delay(20,timeout.Token);
            Check(owner.SelectedSlot==0 && owner.Ships?.SelectedIndex==0,"確認後應直接關閉並重掃目的船");
            values.Remove(17);
            target.File.VerifyShipStats(result.Data,dest.Guid,values);
            var ship=new SaveFile(result.Data,0).ReadFleet()[0];
            Check(ship.Guid==dest.Guid && ship.Captain==dest.Captain && ship.Name==dest.Name && ship.Crew==dest.Crew &&
                ship.Cabins.Select(c=>(c.Guid,c.Id,c.HeroId)).SequenceEqual(dest.Cabins.Select(c=>(c.Guid,c.Id,c.HeroId))) &&
                ship.Gear.Select(g=>g.Id).SequenceEqual(dest.Gear.Select(g=>g.Id)) &&
                ship.Stats[1].Current==1456 && ship.Stats[17]==dest.Stats[17] && ship.SailingDays==dest.SailingDays &&
                ship.Space.Total==dest.Space.Total+3 && ship.Stats[38].Base==27,"目的船識別、職務、艙室、裝備或數值不符");
            var restored=result.Restore(result.BackupPath!,backups,
                bytes=>Check(bytes.AsSpan().SequenceEqual(baseline.Data),"還原內容"));
            Check(restored.Fingerprint==baseline.Fingerprint && SlotSnapshot.Open(root,3).Fingerprint==other.Snapshot!.Fingerprint &&
                SlotSnapshot.Open(root,7).Fingerprint==neighbor.Fingerprint,"來源槽或對照槽不應變動");
            File.WriteAllBytes(path,layoutData);
            await owner.ScanAsync(root,0);
            owner.Navigate(6);
            await Idle();
            peer=new ButtonAutomationPeer(Command(owner,"套用他槽數值"));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            editor=owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
            Find<ComboBox>(editor).Single(b=>AutomationProperties.GetName(b)=="來源同型船").SelectedIndex=1;
            await Idle();
            await Click("全部清除");
            await Click("全選配置");
            foreach (var part in diff)
                Check(Find<CheckBox>(editor).Single(b=>AutomationProperties.GetName(b)==part.Text).IsChecked==true,"選取配置");
            await Click("清除配置");
            foreach (var part in diff)
                Find<CheckBox>(editor).Single(b=>AutomationProperties.GetName(b)==part.Text).IsChecked=true;
            await Click("修改");
            Check(diff.All(p=>Shows(p.Text)) && Shows("艦隊總載量") &&
                SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint,"配置預覽");
            oldShipList=owner.Ships;
            await Click("確認修改");
            var applied=editor.Result ?? throw new InvalidOperationException("跨槽配置未寫回。");
            while (editor.IsVisible || !owner.SlotChoice.IsEnabled || owner.Ships==oldShipList)
                await Task.Delay(20,timeout.Token);
            Check(owner.SelectedSlot==0 && owner.Ships?.SelectedIndex==0,"配置確認後應直接關閉並重掃目的船");
            target.File.VerifyShipChanges(applied.Data,dest.Guid,dest.ShipId,destRooms,bow.Id,gear);
            var undo=applied.Restore(applied.BackupPath!,backups,
                bytes=>Check(bytes.AsSpan().SequenceEqual(baseline.Data),"跨槽配置還原內容"));
            Check(undo.Fingerprint==baseline.Fingerprint && SlotSnapshot.Open(root,3).Fingerprint==layoutSource.Snapshot!.Fingerprint &&
                SlotSnapshot.Open(root,7).Fingerprint==neighbor.Fingerprint,"配置回復、來源與對照槽");
            Console.WriteLine("通過跨槽同型船數值、船首像、帆甲、艙室、超載與來源異動保護、介面勾選、寫回、還原與相鄰槽對照。");
        }
        finally { owner.Close(); }
    }
}
