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

internal static class ShipModelTransferChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("跨槽換型驗收失敗，"+reason);
    }

    private static void Reject<T>(Action run,string reason) where T:Exception
    {
        try { run(); }
        catch (T) { return; }
        throw new InvalidOperationException("跨槽換型應拒絕"+reason);
    }

    private static IEnumerable<T> Find<T>(DependencyObject root) where T:FrameworkElement
    {
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
        {
            var child=VisualTreeHelper.GetChild(root,i);
            if (child is T item) yield return item;
            foreach (var nested in Find<T>(child)) yield return nested;
        }
    }

    internal static async Task RunUiAsync(string source,string work)
    {
        string root=Path.Combine(work,"ShipModelTransfer","GameData");
        foreach (string folder in new[]{"PlayerData","PlayerDataHistory"})
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,folder)).FullName;
            foreach (string name in folder=="PlayerData" ? new[]{"1","1.old","2","2.old","7"} : new[]{"0","0.old"})
                File.Copy(Path.Combine(source,folder,name),Path.Combine(dir,name));
        }
        var target=new SlotRow(root,2);
        var voyage=target.File!.ReadVoyageResources();
        var space=voyage.Space ?? throw new InvalidDataException("驗收資料缺少艦隊貨艙配置。");
        int supplySlots=space.Total-space.Used;
        File.WriteAllBytes(Path.Combine(root,"PlayerData","2"),target.File.WithVoyageResources(voyage.Experience,
            (long)supplySlots*VoyageResources.PerSlot,supplySlots));
        target=new SlotRow(root,2);
        var sourceRow=new SlotRow(root,7);
        var baseline=target.Snapshot!;
        var neighbor=SlotSnapshot.Open(root,1);
        var dest=target.File!.ReadFleet()[0];
        var fleet=sourceRow.File!.ReadFleet();
        var origin=fleet.Single(s=>s.ShipId==264);
        Check(dest.ShipId==1005 && dest.Flagship && !origin.Flagship && dest.Crew==105 &&
            dest.Captain!=origin.Captain && dest.Cabins.Count(c=>c.HeroId!=0)==5,"樣本船型、船長及職務");
        Reject<InvalidDataException>(()=>new ShipTransfer(target,dest.Guid,sourceRow,origin.Guid,[],[]),"未選換型");
        var smallOrigin=fleet.Single(s=>s.ShipId==252);
        var cappedModel=new ShipTransfer(target,dest.Guid,sourceRow,smallOrigin.Guid,[],[],true);
        byte[] cappedBytes=cappedModel.Build();
        cappedModel.Verify(cappedBytes);
        var capped=new SaveFile(cappedBytes,2).ReadFleet().Single(s=>s.Guid==dest.Guid);
        Check(capped.Crew==88 && capped.Crew==smallOrigin.Type.MaximumCrew &&
            capped.Cabins.Select(c=>c.Id).SequenceEqual(smallOrigin.Type.CabinIds) &&
            capped.Gear.Select(g=>g.Id).SequenceEqual(smallOrigin.Type.EquipmentIds),
            "改用較低水手上限的船型應縮保留人數並使用出廠配置");
        var same=new SlotRow(root,1);
        var smallerSource=same.File!.ReadFleet().First(s=>s.ShipId==210);
        Reject<InvalidDataException>(()=>new ShipTransfer(target,dest.Guid,same,smallerSource.Guid,
            [],[],true),"未能保留貨品與補給的其他船型");
        Reject<InvalidDataException>(()=>new ShipTransfer(target,dest.Guid,same,same.File!.ReadFleet()[0].Guid,
            [],[],true),"同型船誤用換型");

        var model=new ShipTransfer(target,dest.Guid,sourceRow,origin.Guid,[],[],true);
        byte[] converted=model.Build();
        model.Verify(converted);
        Reject<InvalidDataException>(()=>model.Verify(baseline.Data),"漏換船型");
        target.File.VerifyShipChanges(converted,dest.Guid,264,new Dictionary<long,int>());
        var convertedFile=new SaveFile(converted,2);
        var refit=convertedFile.ReadFleet()[0];
        Check(model.Changes.Length==0 && model.Space==refit.Space &&
            refit.Space.Base==dest.Space.Base+origin.Type.Capacity-dest.Stats[14].Base &&
            refit.Space.Warehouses==origin.Type.CabinIds.Count(id=>id==118)+dest.Space.Warehouses-dest.Cabins.Count(c=>c.Id==118) &&
            refit.Name==origin.Type.Name && refit.Name=="至聖三位一體號" &&
            refit.Cabins.Length==24 && refit.Gear.Length==10 && refit.Stats[1].Current==2100 &&
            refit.Cabins.Select(c=>c.Id).SequenceEqual(origin.Type.CabinIds) &&
            refit.Gear.Select(g=>g.Id).SequenceEqual(origin.Type.EquipmentIds) &&
            refit.Figurehead!.Id==origin.Type.EquipmentIds[Array.IndexOf(origin.Type.EquipmentSlots,1)],
            "純換型與出廠配置基準");
        var released=dest.Cabins.Where(c=>c.HeroId!=0 && c.Id!=103).Select(c=>c.HeroId).ToArray();
        var hires=target.File.ReadSeamen().Where(seaman=>seaman.Employed).ToDictionary(seaman=>seaman.Id);
        foreach (int id in released)
        {
            if (hires.TryGetValue(id,out var seaman))
                Check(convertedFile.ReadCrewAssignment(seaman) is { Current:null,LockReason:null },
                    $"雇用船員 #{id} 撤任後須能從名冊重新派任");
            else
                Check(convertedFile.ReadOfficerAssignment(id) is { Current:null,LockReason:null },
                    $"固定同伴 #{id} 撤任後須能從名冊重新派任");
        }
        var originalFleet=target.File.ReadFleet();
        var convertedFleet=convertedFile.ReadFleet();
        Check(originalFleet.Select(s=>s.Guid).SequenceEqual(convertedFleet.Select(s=>s.Guid)) &&
            originalFleet.Where(s=>s.Guid!=dest.Guid).All(s=>
            {
                var other=convertedFleet.Single(v=>v.Guid==s.Guid);
                return other.ShipId==s.ShipId && other.Name==s.Name && other.Crew==s.Crew && other.Captain==s.Captain &&
                    other.Cabins.Select(c=>(c.Guid,c.Id,c.HeroId)).SequenceEqual(s.Cabins.Select(c=>(c.Guid,c.Id,c.HeroId))) &&
                    other.Gear.Select(g=>g.Id).SequenceEqual(s.Gear.Select(g=>g.Id));
            }),"換型不得改變艦隊順序或其他船隻的型號、船員與配置");
        var smaller=ShipTransfer.ChangeModel(convertedFile,dest.Guid,smallOrigin.ShipId,out var downsized);
        Check(downsized.Cabins.Length<refit.Cabins.Length && downsized.Gear.Length<refit.Gear.Length &&
            downsized.Cabins.Length-downsized.Type.DeckCount<refit.Cabins.Length-refit.Type.DeckCount &&
            downsized.Crew==88 && downsized.Name==smallOrigin.Type.Name &&
            downsized.Cabins.Select(c=>c.Id).SequenceEqual(smallOrigin.Type.CabinIds) &&
            downsized.Gear.Select(g=>g.Id).SequenceEqual(smallOrigin.Type.EquipmentIds) &&
            smaller.Coins==target.File.Coins && smaller.Supplies==target.File.Supplies,
            "至聖三位一體號縮至卡蒂薩克號時，應套用較少的出廠艙與船裝並保留金幣與補給");

        // 在來源副本製造可辨別的基礎值和新艙位。原船只有 13 艙，無法在換型前選第 24 艙。
        string path=Path.Combine(root,"PlayerData","7");
        byte[] original=sourceRow.Snapshot!.Data;
        var values=new Dictionary<int,int>{{17,321}};
        var adjusted=new SaveFile(sourceRow.File.WithShipStats(origin.Guid,values),7);
        const int figurehead=12102;
        var shipGear=new Dictionary<int,int>{{6,13105},{9,16109}};
        byte[] custom=adjusted.WithShipChanges(origin.Guid,264,new Dictionary<long,int>{{origin.Cabins[23].Guid,108}},
            figurehead,shipGear);
        File.WriteAllBytes(path,custom);
        Reject<IOException>(()=>model.Build(),"僅換型時來源變更");
        Reject<IOException>(()=>model.Verify(converted),"核對時來源變更");
        var incoming=new SlotRow(root,7);
        var modified=incoming.File!.ReadFleet().Single(s=>s.Guid==origin.Guid);
        var diff=ShipTransfer.Differences(refit,modified).ToArray();
        var chosen=diff.Where(p=>p.Kind==TransferKind.Figurehead ||
            p.Kind==TransferKind.Gear && p.Position is 6 or 9 ||
            p.Kind==TransferKind.Cabin && p.Position==24).ToArray();
        Check(chosen.Length==4 && chosen.All(p=>p.Locked==null),"換型後船首像、船帆、裝甲和艙室差異");
        var room=chosen.Single(p=>p.Kind==TransferKind.Cabin);
        Reject<InvalidDataException>(()=>new ShipTransfer(target,dest.Guid,incoming,origin.Guid,
            [],[room with { Position=6 }],true),"冒用換型後的固定船長室");
        Reject<InvalidDataException>(()=>new ShipTransfer(target,dest.Guid,incoming,origin.Guid,
            [],[room,room],true),"重複套用新艙位");
        var plan=new ShipTransfer(target,dest.Guid,incoming,origin.Guid,[17],chosen,true);
        var combined=plan.Build();
        plan.Verify(combined);
        Reject<InvalidDataException>(()=>plan.Verify(converted),"只做換型卻未套用勾選項");
        var edited=new SaveFile(convertedFile.WithShipStats(dest.Guid,values),2);
        edited.VerifyShipChanges(combined,dest.Guid,264,new Dictionary<long,int>{{refit.Cabins[23].Guid,108}},
            figurehead,shipGear);

        var owner=new BridgeWindow(false,root)
        {
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,
            ShowInTaskbar=false,ShowActivated=false
        };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle,timeout.Token).Task;
        Button Command(Window w,string name)=>Find<Button>(w).Single(b=>b.IsVisible && Equals(b.Content,name));
        owner.Show();
        try
        {
            await owner.ScanAsync(root,2);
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
            T Named<T>(string name) where T:FrameworkElement =>
                Find<T>(editor).Single(b=>AutomationProperties.GetName(b)==name);
            bool Shows(string text)=>Find<TextBlock>(editor).Any(t=>t.IsVisible && t.Text.Contains(text));
            var scope=Named<ComboBox>("來源船型範圍");
            Check(scope.SelectedIndex==0 && Named<ComboBox>("來源同型船").SelectedIndex==-1,"預設同型且未選來源");
            scope.SelectedIndex=1;
            await Idle();
            var menu=Named<ComboBox>("來源其他船型");
            Check(menu.SelectedIndex==-1 && menu.Items.Cast<object>().All(x=>!x.ToString()!.Contains("#1005") &&
                !x.ToString()!.Contains("#210") && !x.ToString()!.Contains("#5 哲瑪尼")),
                "換型清單須排除同型船及無法容納目的艦隊現有物資的型號");
            menu.SelectedItem=menu.Items.Cast<object>().Single(x=>x.ToString()!.Contains("#252"));
            await Idle();
            Check(Shows("水手　105 → 88 人") && Shows("套用出廠配置") && !Shows("換型條件不符"),
                "超過新船上限的水手應列出換型後人數");
            menu.SelectedItem=menu.Items.Cast<object>().Single(x=>x.ToString()!.Contains("#264"));
            await Idle();
            Check(diff.All(p=>Named<CheckBox>(p.Text).IsChecked==false) &&
                Named<CheckBox>("基礎縱帆").IsChecked==false,"換型後數值及配置須逐項選擇");
            await Click("修改");
            Check(Shows($"船名　{dest.Name} → {origin.Type.Name}") &&
                Shows("第 24 艙") && Shows("套用出廠配置") && Shows("撤任並保留名冊") && Shows("艦隊總載量") &&
                !Shows("換型後再套用以下差異") && SlotSnapshot.Open(root,2).Fingerprint==baseline.Fingerprint,
                "純換型應預覽出廠艙位、撤任及載量變化，保留目的槽內容");
            await Click("返回編輯");
            Named<CheckBox>("基礎縱帆").IsChecked=true;
            foreach (var part in chosen) Named<CheckBox>(part.Text).IsChecked=true;
            await Click("修改");
            Check(Shows("#1005") && Shows("#264") && Shows("321") && chosen.All(p=>Shows(p.Text)) &&
                SlotSnapshot.Open(root,2).Fingerprint==baseline.Fingerprint && !baseline.BackupRecords().Any(),
                "換型預覽、基礎值、勾選配置或磁碟未變動");
            File.WriteAllBytes(path,original);
            await Click("確認修改");
            Check(Shows("來源槽 7 已變更") && editor.Result==null && !baseline.BackupRecords().Any() &&
                SlotSnapshot.Open(root,2).Fingerprint==baseline.Fingerprint,"預覽後來源變更仍寫回或備份");
            File.WriteAllBytes(path,custom);
            var oldShipList=owner.Ships;
            await Click("確認修改");
            var applied=editor.Result ?? throw new InvalidOperationException("跨槽換型未寫回。");
            while (editor.IsVisible || !owner.SlotChoice.IsEnabled || owner.Ships==oldShipList)
                await Task.Delay(20,timeout.Token);
            Check(owner.SelectedSlot==2 && owner.Ships?.SelectedIndex==0,"確認後應直接關閉並重掃目的船");
            plan.Verify(applied.Data);
            var file=new SaveFile(applied.Data,2);
            var updated=file.ReadFleet()[0];
            Check(updated.Guid==dest.Guid && updated.Name==origin.Type.Name &&
                updated.Flagship && updated.Captain==dest.Captain &&
                updated.Crew==dest.Crew && updated.SailingDays==dest.SailingDays && updated.Stats[18]==dest.Stats[18] &&
                updated.ShipId==264 && updated.Space==plan.Space && updated.Space.Total==refit.Space.Total-2 &&
                updated.Cabins[5].Id==103 && updated.Cabins[5].HeroId==dest.Captain &&
                updated.Cabins.All(c=>c.HeroId==(c.Id==103 ? dest.Captain : 0)) &&
                updated.Cabins.All(c=>dest.Cabins.All(old=>old.Guid!=c.Guid)) &&
                updated.Cabins.All(c=>origin.Cabins.All(s=>s.Guid!=c.Guid)) &&
                file.ReadRoles().Select(r=>r.Id).SequenceEqual(target.File.ReadRoles().Select(r=>r.Id)) &&
                file.ReadSeamen().SequenceEqual(target.File.ReadSeamen()) &&
                file.ReadShipEntries(dest.Guid).Current.Length==0 && incoming.File.ReadShipEntries(origin.Guid).Current.Length==5,
                "目的船身分、船長、名冊、撤任、船齡、詞條、水手或載量不符");
            var restored=applied.Restore(applied.BackupPath!,baseline.BackupRoot,
                bytes=>Check(bytes.AsSpan().SequenceEqual(baseline.Data),"目的槽還原內容"));
            Check(restored.Fingerprint==baseline.Fingerprint &&
                SlotSnapshot.Open(root,7).Fingerprint==incoming.Snapshot!.Fingerprint &&
                SlotSnapshot.Open(root,1).Fingerprint==neighbor.Fingerprint,"還原或來源、相鄰槽異動");
            Console.WriteLine("通過跨槽換型清單、縮小艙位、出廠配置、水手上限、選配船裝、撤任保留名冊、確認後直接關閉、來源保護及還原。");
        }
        finally { owner.Close(); }
    }
}
