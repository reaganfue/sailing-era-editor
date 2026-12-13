using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SailingEra;

internal static class ShipModelReturnChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("回復原船型驗收失敗，"+reason);
    }

    private static void Reject(Action action,string reason)
    {
        try { action(); }
        catch (Exception ex) when (ex is InvalidDataException or IOException) { return; }
        throw new InvalidOperationException("未攔截回復船型異常，"+reason);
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

    // 只覆寫指定槽的 19 個時間字元，保留其餘 JSON、資料長度及第二段共用內容。
    private static byte[] ChangeTime(byte[] history,int slot,string field,string value)
    {
        var raw=Packed.Inflate(history,4<<20);
        var entries=raw.AsSpan(4,BinaryPrimitives.ReadInt32LittleEndian(raw));
        int start=entries.IndexOf(Encoding.ASCII.GetBytes($"\"storageIndex\":{slot},"));
        Check(start>=0,"找不到測試槽號");
        var entry=entries[start..];
        entry=entry[..entry.IndexOf((byte)'}')];
        byte[] key=Encoding.ASCII.GetBytes($"\"{field}\":\"");
        int at=entry.IndexOf(key);
        Check(at>=0 && value.Length==19 && entry[at+key.Length+19]=='"',"索引測試時間長度不符");
        Encoding.ASCII.GetBytes(value,entry[(at+key.Length)..]);
        return Packed.Deflate(raw);
    }

    private static SlotSnapshot LegacyConversion(SlotSnapshot start,long guid,bool keepName=true)
    {
        var file=new SaveFile(start.Data,0);
        var build=typeof(SaveFile).GetMethod("BuildShipChanges",BindingFlags.NonPublic|BindingFlags.Instance)!;
        var raw=(byte[])build.Invoke(file,[guid,262,new Dictionary<long,int>(),null,null,true,keepName])!;
        var bytes=Packed.Deflate(raw);
        Reject(()=>file.VerifyShipChanges(bytes,guid,262,new Dictionary<long,int>()),"新版換型誤接受舊版保留船名");
        return start.Commit(bytes,start.BackupRoot,b=>file.VerifyLegacyShipModel(b,guid,262,keepName));
    }

    internal static async Task RunUiAsync(string source,string work)
    {
        SlotSnapshot Copy(string label)
        {
            string path=Path.Combine(work,"ShipModelReturn",label,"GameData");
            foreach (string name in new[]{"PlayerData/0","PlayerData/0.old","PlayerData/1","PlayerData/1.old",
                "PlayerDataHistory/0","PlayerDataHistory/0.old"})
            {
                string target=Path.Combine(path,name);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(Path.Combine(source,name),target);
            }
            return SlotSnapshot.Open(path,0);
        }
        var start=Copy("Equipment");
        string root=start.GameDataPath;
        var neighbor=SlotSnapshot.Open(root,1);
        var original=new SaveFile(start.Data,0);
        var ships=original.ReadFleet();
        var flag=ships[0];
        long guid=flag.Guid;
        Check(flag is { ShipId:1005,Flagship:true,Figurehead.Id:12102 } &&
            flag.Gear[7] is { Kind:4,SlotIndex:1,Id:16109 },"第 0 槽旗艦與裝甲 2 樣本");
        SlotSnapshot Change(SlotSnapshot snapshot,int? bow=null,Dictionary<int,int>? gear=null,
            Dictionary<long,int>? rooms=null)
        {
            var file=new SaveFile(snapshot.Data,0);
            rooms??=new();
            var bytes=file.WithShipChanges(guid,262,rooms,bow,gear);
            return snapshot.Commit(bytes,snapshot.BackupRoot,b=>file.VerifyShipChanges(b,guid,262,rooms,bow,gear));
        }
        Reject(()=>ShipModelReturn.Latest(start,guid),"未換型");
        var freshStart=Copy("Fresh");
        var fresh=Change(freshStart);
        var freshFile=new SaveFile(fresh.Data,0);
        var freshShip=freshFile.ReadFleet()[0];
        Check(freshShip.Cabins.All(c=>c.HeroId==(c.Id==103 ? flag.Captain : 0)) &&
            freshShip.Gear.Select(g=>g.Id).SequenceEqual(freshShip.Type.EquipmentIds),"新版出廠配置和保留船長");
        var freshReturn=ShipModelReturn.Latest(fresh,guid);
        Check(freshReturn.FreshLayout && freshReturn.To.Name==flag.Name &&
            freshReturn.Build().AsSpan().SequenceEqual(freshStart.Data),"新版換型按原備份完整回復");
        var personalizedLarge=Change(fresh,bow:12110);
        var largeFile=new SaveFile(personalizedLarge.Data,0);
        var largeShip=largeFile.ReadFleet()[0];
        var freshNeighbor=SlotSnapshot.Open(freshStart.GameDataPath,1);
        var noRooms=new Dictionary<long,int>();
        var smallBytes=largeFile.WithShipChanges(guid,1005,noRooms);
        var small=personalizedLarge.Commit(smallBytes,personalizedLarge.BackupRoot,
            bytes=>largeFile.VerifyShipChanges(bytes,guid,1005,noRooms));
        var smallShip=new SaveFile(small.Data,0).ReadFleet()[0];
        Check(smallShip is { ShipId:1005,Figurehead.Id:12102 } && largeShip is { ShipId:262,Figurehead.Id:12110 } &&
            smallShip.Cabins.Length<largeShip.Cabins.Length && smallShip.Gear.Length<largeShip.Gear.Length &&
            !smallShip.Cabins.Select(c=>c.Guid).Intersect(largeShip.Cabins.Select(c=>c.Guid)).Any(),
            "新版縮艙換型未重建艙位或未清除舊船首像");
        var smallReturn=ShipModelReturn.Latest(small,guid);
        var toLarge=smallReturn.Build();
        smallReturn.Verify(toLarge);
        Check(smallReturn.FreshLayout && smallReturn.To is { ShipId:262,Figurehead.Id:12110 } &&
            toLarge.AsSpan().SequenceEqual(personalizedLarge.Data),"回復縮艙換型未帶回大船原配置");
        var restoredLarge=small.Commit(toLarge,small.BackupRoot,smallReturn.Verify);
        var undoLarge=restoredLarge.Restore(restoredLarge.BackupPath!,restoredLarge.BackupRoot,
            bytes=>Check(bytes.AsSpan().SequenceEqual(small.Data),"縮艙換型的回復備份主檔"));
        Check(undoLarge.Fingerprint==small.Fingerprint &&
            SlotSnapshot.Open(freshStart.GameDataPath,1).Fingerprint==freshNeighbor.Fingerprint,
            "縮艙換型回復與撤回後的原槽或相鄰槽不同");
        var expanded=LegacyConversion(start,guid,keepName:false);
        var large=new SaveFile(expanded.Data,0).ReadFleet()[0];
        Check(large is { ShipId:262,Name:"皇家太陽號",Figurehead.Id:12102 } && large.Gear[9] is { Kind:4,SlotIndex:1,Id:16109 } &&
            large.Cabins.Length>flag.Cabins.Length,"擴艙換型後裝甲 2 未移至第 10 格");
        Reject(()=>ShipModelReturn.Latest(expanded,ships[1].Guid),"另一艘船的換型紀錄");
        var simple=ShipModelReturn.Latest(expanded,guid);
        Check(simple.To.Name==flag.Name && simple.Build().AsSpan().SequenceEqual(start.Data),"剛換型時應能原樣回復");
        Reject(()=>original.VerifyLegacyShipModel(fresh.Data,guid,262),"新版自動換名檔不可當作舊版換型");
        var rooms=new Dictionary<long,int>();
        var gear=new Dictionary<int,int>{{8,16114}};

        // 舊版換型保留「北回归线」。可只回復換型，也可在換裝、同步固定名稱後保留新船裝。
        var legacy=LegacyConversion(Copy("Legacy"),guid);
        var prior=ShipModelReturn.Latest(legacy,guid);
        Check(prior.From.Name==flag.Name && prior.To.Name==flag.Name &&
            prior.Build().AsSpan().SequenceEqual(start.Data),"舊版保留原名的換型");
        var fitted=Change(Change(legacy,bow:12110),gear:new(){[10]=16114});
        var oldName=new SaveFile(fitted.Data,0);
        original.VerifyShipChanges(ShipModelReturn.Latest(fitted,guid).Build(),guid,1005,rooms,12110,gear);
        var synced=fitted.Commit(oldName.WithShipModelName(guid),fitted.BackupRoot,b=>oldName.VerifyShipModelName(b,guid));
        var compatible=ShipModelReturn.Latest(synced,guid);
        var carried=compatible.Build();
        compatible.Verify(carried);
        Check(compatible.From.Name==large.Name && compatible.To.Name==flag.Name,"同步固定船名後未還原舊名");
        original.VerifyShipChanges(carried,guid,1005,rooms,12110,gear);

        // 舊版換型後先在遊戲讀檔，再由修改器同步船名。登入紀錄在備份鏈中間。
        var oldLogin=Change(LegacyConversion(Copy("LegacyLogin"),guid),bow:12110);
        var indexPath=Path.Combine(oldLogin.GameDataPath,"PlayerDataHistory","0");
        File.WriteAllBytes(indexPath+".old",oldLogin.History!);
        File.WriteAllBytes(indexPath,ChangeTime(oldLogin.History!,0,"timeOfLogin","12/13/2026 11:32:15"));
        var seen=SlotSnapshot.Open(oldLogin.GameDataPath,0);
        var seenFile=new SaveFile(seen.Data,0);
        var named=seen.Commit(seenFile.WithShipModelName(guid),seen.BackupRoot,b=>seenFile.VerifyShipModelName(b,guid));
        var afterSync=ShipModelReturn.Latest(named,guid);
        var priorName=afterSync.Build();
        afterSync.Verify(priorName);
        original.VerifyShipChanges(priorName,guid,1005,rooms,12110);
        var loginReturn=named.Commit(priorName,named.BackupRoot,afterSync.Verify);
        Check(loginReturn.History!.AsSpan().SequenceEqual(seen.History) &&
            new SaveFile(loginReturn.Data,0).ReadFleet()[0].Name==flag.Name,
            "中途登入再同步後回復，未保留原船名或目前索引");

        // 模擬不經固定名稱檢查的舊工具。即使備份連續，也不可將任意名稱當成同步。
        var altered=Packed.Inflate(synced.Data,32<<20);
        int at=altered.AsSpan().LastIndexOf(Encoding.UTF8.GetBytes(large.Name));
        const string invalid="海風測試號";
        Check(at>=0 && Encoding.UTF8.GetByteCount(large.Name)==Encoding.UTF8.GetByteCount(invalid),"固定船名負例長度");
        Encoding.UTF8.GetBytes(invalid,altered.AsSpan(at));
        var alteredName=synced.Commit(Packed.Deflate(altered),synced.BackupRoot,
            b=>Check(new SaveFile(b,0).ReadFleet()[0].Name==invalid,"固定船名負例"));
        Reject(()=>ShipModelReturn.Latest(alteredName,guid),"固定船型另改船名");

        // 換型前曾手動改名的一般船，回復時要保留當時的自訂名稱及同型船。
        var ordinary=Copy("CustomName");
        long second=ships[2].Guid;
        const string custom="迎風號";
        var renamed=ordinary.Commit(original.WithShipName(second,custom),ordinary.BackupRoot,
            b=>original.VerifyShipName(b,second,custom));
        var personalized=new SaveFile(renamed.Data,0);
        var special=renamed.Commit(personalized.WithShipChanges(second,214,rooms),renamed.BackupRoot,
            b=>personalized.VerifyShipChanges(b,second,214,rooms));
        var renamePlan=ShipModelReturn.Latest(special,second);
        var back=renamePlan.Build();
        renamePlan.Verify(back);
        Check(renamePlan.From is { ShipId:214,Name:"蘇哈爾號" } && renamePlan.To is { ShipId:210,Name:custom } &&
            back.AsSpan().SequenceEqual(renamed.Data),"回復應保留換型前自訂船名和同型船");
        var regular=Copy("ManualRename");
        var larger=regular.Commit(original.WithShipChanges(second,150,rooms),regular.BackupRoot,
            b=>original.VerifyShipChanges(b,second,150,rooms));
        var normal=new SaveFile(larger.Data,0);
        var manuallyNamed=larger.Commit(normal.WithShipName(second,"海風"),larger.BackupRoot,
            b=>normal.VerifyShipName(b,second,"海風"));
        Reject(()=>ShipModelReturn.Latest(manuallyNamed,second),"一般船換型後另改船名");

        var bow=Change(expanded,bow:12110);
        var equipped=Change(bow,gear:new(){[10]=16114});
        Check(equipped.BackupRecords().Count()==3,"應有換型、船首像與裝甲三份不同備份");
        var plan=ShipModelReturn.Latest(equipped,guid);
        plan.CheckSource();
        var candidate=plan.Build();
        plan.Verify(candidate);
        // 直接以 #1005 上的第 8 格重建預期值，逐位元組核對艙室、船員、載量和其他船。
        original.VerifyShipChanges(candidate,guid,1005,rooms,12110,gear);
        Reject(()=>plan.Verify(start.Data),"漏掉後續換裝");
        Reject(()=>plan.Verify(equipped.Data),"未回復原船型");
        string middle=Path.Combine(bow.BackupPath!,"PlayerData","0");
        byte[] preserved=File.ReadAllBytes(middle);
        try
        {
            File.WriteAllBytes(middle,start.Data);
            Reject(plan.CheckSource,"中間備份已變更");
            Reject(()=>ShipModelReturn.Latest(equipped,guid),"試圖跳過損壞的中間備份");
        }
        finally { File.WriteAllBytes(middle,preserved); }
        plan.CheckSource();

        // 新艙或新裝備格無對應位置，不能默默捨棄。原有艙室按識別碼回到舊位置。
        var extraGear=Change(Change(Copy("ExtraGear")),gear:new(){[5]=14101});
        Reject(()=>ShipModelReturn.Latest(extraGear,guid),"第 3 個船首裝備槽不存在於原船");
        var extra=Change(Copy("ExtraCabin"));
        var added=new SaveFile(extra.Data,0).ReadFleet()[0].Cabins[9];
        Check(flag.Cabins.All(c=>c.Guid!=added.Guid),"新艙測試誤選原有艙位");
        var addedRoom=Change(extra,rooms:new(){[added.Guid]=108});
        Reject(()=>ShipModelReturn.Latest(addedRoom,guid),"已改裝新增的艙室");
        var cabin=LegacyConversion(Copy("Cabin"),guid,keepName:false);
        long roomGuid=flag.Cabins[8].Guid;
        Check(new SaveFile(cabin.Data,0).ReadFleet()[0].Cabins[13].Guid==roomGuid,"原第 9 艙未移至第 14 艙");
        var retained=new Dictionary<long,int>{{roomGuid,108}};
        var remodel=Change(cabin,rooms:retained);
        var changed=new SaveFile(remodel.Data,0);
        long coins=changed.Coins+1;
        var paid=remodel.Commit(changed.WithCoins(coins),remodel.BackupRoot,b=>changed.Verify(b,coins));
        var kept=ShipModelReturn.Latest(paid,guid);
        var restored=kept.Build();
        kept.Verify(restored);
        new SaveFile(original.WithCoins(coins),0).VerifyShipChanges(restored,guid,1005,retained);
        var current=new SaveFile(paid.Data,0);
        RoleChange[] skills=[new(RoleValue.Skill,116,2)];
        var trained=paid.Commit(current.WithRoleChanges(131,skills),paid.BackupRoot,b=>current.VerifyRoleChanges(b,131,skills));
        Reject(()=>ShipModelReturn.Latest(trained,guid),"換型後另改角色技能");
        Check(SlotSnapshot.Open(trained.GameDataPath,0).Fingerprint==trained.Fingerprint,"拒絕回復時不可變更磁碟");

        // 模擬遊戲載入，只有本槽的 timeOfLogin 變動。舊索引必須精確接上換型後的索引。
        var saved=Change(LegacyConversion(Copy("Login"),guid,keepName:false),bow:12110);
        string history=Path.Combine(saved.GameDataPath,"PlayerDataHistory","0");
        string main=Path.Combine(saved.GameDataPath,"PlayerData","0");
        byte[] previous=saved.History!, oldMain=File.ReadAllBytes(main+".old");
        const string later="12/13/2026 11:32:15";
        byte[] login=ChangeTime(previous,0,"timeOfLogin",later);
        SlotSnapshot Reopen()=>SlotSnapshot.Open(saved.GameDataPath,0);
        void RefuseLogin(string reason)=>Reject(()=>ShipModelReturn.Latest(Reopen(),guid),reason);
        File.WriteAllBytes(history,login);
        RefuseLogin("舊索引無法銜接換型備份");
        using (var stream=new MemoryStream())
        {
            using (var compressor=new DeflateStream(stream,CompressionLevel.NoCompression,true))
                compressor.Write(Packed.Inflate(previous,4<<20));
            File.WriteAllBytes(history+".old",stream.ToArray());
        }
        RefuseLogin("舊索引僅解壓後相同");
        File.WriteAllBytes(history+".old",previous);
        File.WriteAllBytes(history,ChangeTime(previous,1,"timeOfLogin",later));
        RefuseLogin("只變更另一槽登入時間");
        File.WriteAllBytes(history,ChangeTime(previous,0,"timeOfStorage",later));
        RefuseLogin("只變更儲存時間");
        File.WriteAllBytes(history,ChangeTime(login,0,"timeOfStorage",later));
        RefuseLogin("同時變更儲存時間");
        File.WriteAllBytes(history,ChangeTime(previous,0,"timeOfLogin","13/35/2026 29:78:00"));
        RefuseLogin("登入時間無效");
        File.WriteAllBytes(history,login);
        File.WriteAllBytes(main+".old",saved.Data);
        RefuseLogin("主檔舊檔也有變更");
        File.WriteAllBytes(main+".old",oldMain);
        File.WriteAllBytes(main,new SaveFile(saved.Data,0).WithCoins(coins));
        RefuseLogin("無備份卻有主檔變更");
        File.WriteAllBytes(main,saved.Data);
        var loggedIn=Reopen();
        var eligible=ShipModelReturn.Latest(loggedIn,guid);
        var reverted=eligible.Build();
        eligible.Verify(reverted);
        original.VerifyShipChanges(reverted,guid,1005,rooms,12110);
        var returned=loggedIn.Commit(reverted,loggedIn.BackupRoot,eligible.Verify);
        Check(Reopen().Fingerprint==returned.Fingerprint && File.ReadAllBytes(history).AsSpan().SequenceEqual(login) &&
            File.ReadAllBytes(history+".old").AsSpan().SequenceEqual(previous) &&
            File.ReadAllBytes(main+".old").AsSpan().SequenceEqual(oldMain),"回復船型改到現行索引、舊索引或舊主檔");
        var rolledBack=returned.Restore(returned.BackupPath!,returned.BackupRoot,
            b=>Check(b.AsSpan().SequenceEqual(saved.Data),"登入後備份主檔"));
        Check(rolledBack.Fingerprint==loggedIn.Fingerprint,"登入後回復船型的備份還原不完整");
        // 另一個來源也能回到相同的磁碟結果，不能靠目錄名稱的排序任選其一。
        var branch=Change(Copy("Conflict"));
        var pending=ShipModelReturn.Latest(branch,guid);
        var firstResult=new SaveFile(branch.Data,0);
        var spent=branch.Commit(firstResult.WithCoins(coins),branch.BackupRoot,b=>firstResult.Verify(b,coins));
        var paidBack=spent.Restore(spent.BackupPath!,spent.BackupRoot,b=>Check(b.AsSpan().SequenceEqual(branch.Data),
            "第二條備份路徑未回到同一換型結果"));
        Reject(()=>ShipModelReturn.Latest(paidBack,guid),"相同換型結果有兩個來源");
        Reject(pending.CheckSource,"原預覽期間出現不同的換型來源");

        var owner=new BridgeWindow(false,root)
        {
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,
            Width=960,Height=620,ShowInTaskbar=false,ShowActivated=false
        };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle,timeout.Token).Task;
        Button Command(Window w,string label)=>Find<Button>(w).Single(b=>b.IsVisible && Equals(b.Content,label));
        async Task<BridgeWindow.SaveEditor> Open(string label)
        {
            await Idle();
            var button=Command(owner,label);
            Check(button.IsEnabled,label+" 按鈕停用");
            ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            var dialog=owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
            await Idle();
            while (!dialog.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            return dialog;
        }
        async Task Click(BridgeWindow.SaveEditor dialog,string label)
        {
            var button=Command(dialog,label);
            Check(button.IsEnabled,label+" 按鈕停用");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (dialog.IsVisible && !dialog.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            while (!dialog.IsVisible && !owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
        }
        owner.Show();
        try
        {
            await owner.ScanAsync(root,0);
            owner.Navigate(6);
            owner.Ships!.SelectedIndex=0;
            var editor=await Open("回復原船型");
            await Click(editor,"預覽變更");
            bool Shows(string text)=>Find<TextBlock>(editor).Any(t=>t.IsVisible && t.Text.Contains(text));
            Check(Shows("#262") && Shows("#1005") && Shows("#12110") && Shows("#16114") &&
                Shows($"船名　{large.Name} → {flag.Name}") &&
                Shows("第 10 格 → 第 8 格") && Shows("移除新增槽") &&
                !Find<Button>(editor).Any(b=>b.IsVisible && Equals(b.Content,"加入草稿")) &&
                SlotSnapshot.Open(root,0).Fingerprint==equipped.Fingerprint,"換型預覽、保留裝備及寫入前保護");
            string first=Path.Combine(expanded.BackupPath!,"PlayerData","0");
            try
            {
                File.WriteAllBytes(first,equipped.Data);
                await Click(editor,"確認寫回");
                Check(editor.Result==null && SlotSnapshot.Open(root,0).Fingerprint==equipped.Fingerprint &&
                    equipped.BackupRecords().Count()==3,"預覽後最初備份已變更，應停止寫回");
            }
            finally { File.WriteAllBytes(first,start.Data); }
            bool intercepted=false;
            SlotSnapshot.TestHook=step=>
            {
                if (step!="BeforeReplace") return;
                intercepted=true;
                File.WriteAllBytes(middle,start.Data);
            };
            try
            {
                await Click(editor,"確認寫回");
                Check(intercepted && editor.Result==null && SlotSnapshot.Open(root,0).Fingerprint==equipped.Fingerprint,
                    "替換前中段備份被更動應保留原船型和已改裝備");
            }
            finally
            {
                SlotSnapshot.TestHook=null;
                File.WriteAllBytes(middle,preserved);
            }
            await Click(editor,"確認寫回");
            var result=editor.Result ?? throw new InvalidDataException("回復原船型未寫回");
            await Click(editor,"完成");
            var disk=SlotSnapshot.Open(root,0);
            original.VerifyShipChanges(disk.Data,guid,1005,rooms,12110,gear);
            Check(result.Fingerprint==disk.Fingerprint && result.BackupPath!=null &&
                owner.SelectedSlot==0 && owner.Ships?.SelectedIndex==0 &&
                SlotSnapshot.Open(root,1).Fingerprint==neighbor.Fingerprint,"回復後選船或相鄰槽變動");
            var undo=await Open("基礎數值");
            await undo.PreviewAsync(result.BackupPath!);
            await Click(undo,"確認還原整槽");
            await Click(undo,"完成");
            Check(SlotSnapshot.Open(root,0).Fingerprint==equipped.Fingerprint &&
                SlotSnapshot.Open(root,1).Fingerprint==neighbor.Fingerprint,"整組還原後船型、換裝或相鄰槽不符");
            Console.WriteLine("通過新舊版換型回復、縮艙後還原舊船裝、同步固定名稱、自訂船名、船裝移位、艙位與金幣保留、登入索引銜接、備份衝突攔截、介面寫回及還原。");
        }
        finally { owner.Close(); }
    }
}
