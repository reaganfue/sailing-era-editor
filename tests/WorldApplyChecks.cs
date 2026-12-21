using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;

namespace SailingEra;

internal static partial class ResearchChecks
{
    private static readonly WorldChange FavorChange=new(Game.Supported,151,303,237,new("好感度",303),200,650);
    private static readonly WorldChange GeoChange=new(Game.Supported,153,131,70001,new("技能",116),1,2);
    private static readonly WorldChange LatinChange=new(Game.Supported,153,131,70001,new("語言",11),0,1);

    internal static async Task WorldApply(string source,string work)
    {
        string root=Path.Combine(work,"WorldApply","GameData");
        foreach (string name in new[]{"PlayerData/0","PlayerData/0.old","PlayerData/7","PlayerDataHistory/0","PlayerDataHistory/0.old"})
        {
            string path=Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(source,name),path);
        }
        foreach(var key in new[]{FavorChange,GeoChange,LatinChange})
        {
            int slot=key==FavorChange?7:0;
            var before=SlotSnapshot.Open(root,slot);
            var live=await WriteOne(root,key,work);
            var file=new SaveFile(before.Data,slot);
            if(key==FavorChange) file.VerifyFavor(live.Data,file.ReadContacts().Single(c=>c.Id==303),650);
            else if(key==GeoChange) file.VerifyRoleChanges(live.Data,131,[new(RoleValue.Skill,116,2)]);
            else file.VerifyRoleLanguages(live.Data,[new(131,[11])]);
            var disk=SlotSnapshot.Open(root,slot);
            Expect(disk.Fingerprint==live.Fingerprint && live.BackupPath!=null &&
                SlotSnapshot.ReadBackup(live.BackupPath).Fingerprint==before.Fingerprint,"備份或單項回讀不符");
            var restored=await RestoreSingle(disk,live.BackupPath!);
            Expect(restored.Data.AsSpan().SequenceEqual(before.Data),"還原未回到原始檔");
            Expect(restored.Fingerprint==before.Fingerprint,"整組還原不符");
            Console.WriteLine($"R22 {key.Field} 世界試算到正式確認、備份與整槽還原通過。");
        }
        int count=0;
        SlotSnapshot.TestHook=point=>{if(point=="AfterReplace"){count++;throw new IOException("寫回中斷測試");}};
        try
        {
            var recovered=await WriteOne(root,FavorChange,work);
            Expect(count==1 && new SaveFile(recovered.Data,7).ReadContacts().Single(p=>p.Id==303).Favor==650,
                "中斷後未確認本次結果");
            Expect(!Directory.EnumerateFiles(recovered.BackupRoot,"*.pending").Any(),"已查明寫回卻殘留未決紀錄");
        }
        finally {SlotSnapshot.TestHook=null;}
        Console.WriteLine("R22 替換後中斷查證與停送通過。");
    }

    private static async Task<SlotSnapshot> RestoreSingle(SlotSnapshot disk,string backup)
    {
        string root=disk.GameDataPath;
        int other=7-disk.Slot;
        var adjacent=SlotSnapshot.Open(root,other);
        var w=new Screen(root);
        try
        {
            w.Window.Show();
            await w.Window.ScanAsync(root,disk.Slot);
            await w.Idle();
            w.Window.Navigate(0);
            w.Click("存檔管理");
            var records=w.Field<ComboBox>("本槽備份紀錄");
            records.SelectedItem=records.Items.Cast<SlotSnapshot.BackupRecord>().Single(b=>Game.Same(b.Path,backup));
            var open=WorldChecks.Find<Button>(w.Window.PageBody).Single(b=>Equals(b.Content,"核對並預覽還原"));
            Expect(open.IsEnabled,"未提供已驗備份的還原入口");
            ((IInvokeProvider)new ButtonAutomationPeer(open).GetPattern(PatternInterface.Invoke)).Invoke();
            using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20));
            while(!w.Window.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(e=>e.IsVisible && e.IsEnabled))
                await Task.Delay(20,timeout.Token);
            var dialog=w.Window.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(e=>e.IsVisible);
            Expect(SlotSnapshot.Open(root,disk.Slot).Fingerprint==disk.Fingerprint,"還原預覽已改檔");
            await ImpactChecks.Submit(dialog,"確認還原整槽");
            Expect(dialog.Result?.BackupPath is string prior && SlotSnapshot.ReadBackup(prior).Fingerprint==disk.Fingerprint,
                "還原前未備份本次寫回");
            await ImpactChecks.Submit(dialog,"完成");
            while(!w.Window.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            Expect(SlotSnapshot.Open(root,other).Fingerprint==adjacent.Fingerprint,"整槽還原影響鄰槽");
            return SlotSnapshot.Open(root,disk.Slot);
        }
        finally { w.Window.Close(); }
    }

    private static async Task<SlotSnapshot> WriteOne(string root,WorldChange key,string work,bool unknown=false)
    {
        int slot=key==FavorChange?7:0;
        var before=SlotSnapshot.Open(root,slot);
        var adjacent=SlotSnapshot.Open(root,7-slot);
        var w=new Screen(root);
        try
        {
            await w.Start();
            if(slot!=0)
            {
                await w.Window.ScanAsync(root,slot);
                await w.Idle();
                w.Click("世界狀態與攻略");
            }
            w.Click("變數與條件");
            w.Click("修改與影響試算");
            w.Mode.SelectedIndex=2;
            w.Search.Text=key==FavorChange?"#303":"#70001";
            const string action="前往單項編輯器";
            Button? Entry()=>WorldChecks.Find<Button>(w.Window.PageBody).SingleOrDefault(b=>Equals(b.Content,action));
            if(slot==7)
            {
                var input=w.Field<TextBox>("試算好感度");
                input.Text="649";
                w.Click("預覽修改");
                Expect(Entry()==null,"其他終值提供單項入口");
                input.Text="650";
                w.Click("預覽修改");
                Expect(Entry()!=null,"好感 200 → 650 缺單項編輯器");
                input.Text="645";
                Expect(Entry()==null,"改值未撤下單項入口");
                input.Text="650";
                w.Click("預覽修改");
            }
            else
            {
                w.Field<ComboBox>("試算隊員").SelectedIndex=1;
                var geo=w.Field<CheckBox>("試算技能 116");
                var latin=w.Field<CheckBox>("試算新增語言 11");
                geo.IsChecked=latin.IsChecked=true;
                w.Click("查看準備差異");
                Expect(Entry()==null,"複選提供單項入口");
                (key==GeoChange?latin:geo).IsChecked=false;
                w.Click("查看準備差異");
            }
            var entry=Entry()??throw new InvalidOperationException("缺少單項核對 "+key.Field);
            string evidence=w.Text();
            Expect(evidence.Contains("另存重讀") && evidence.Contains("編輯器") &&
                (slot==7 ? evidence.Contains("交談後") && !evidence.Contains("遊戲內效果尚未驗證") :
                    evidence.Contains("里斯本學院") && evidence.Contains("尚未驗證閱讀")),
                "未區分遊戲數值驗證及交談、學院閱讀結果");
            entry.BringIntoView();
            await w.Idle();
            Program.Capture(w.Window,Path.Combine(work,$"preview-{key.Person}-{key.Field.Id}.png"));
            ((IInvokeProvider)new ButtonAutomationPeer(entry).GetPattern(PatternInterface.Invoke)).Invoke();
            using var timeout=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(20));
            while(!w.Window.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(e=>e.IsVisible))
                await Task.Delay(20,timeout.Token);
            var dialog=w.Window.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(e=>e.IsVisible);
            await ImpactChecks.Submit(dialog,"修改");
            Expect(dialog.Result==null && SlotSnapshot.Open(root,slot).Fingerprint==before.Fingerprint &&
                WorldChecks.Find<Button>(dialog).Any(b=>Equals(b.Content,"確認修改") && b.IsVisible) &&
                !WorldChecks.Find<Button>(dialog).Any(b=>Equals(b.Content,"加入草稿") && b.IsVisible) &&
                WorldChecks.Find<TextBlock>(dialog).Any(t=>t.Text.Contains($"#{key.Person}") && t.Text.Contains("→")),
                "未逐案確認或尚未確認就寫入");
            Program.Capture(dialog,Path.Combine(work,$"confirm-{key.Person}-{key.Field.Id}.png"));
            if (!unknown && SlotSnapshot.TestHook!=null)
            {
                string index=Path.Combine(root,"PlayerDataHistory","0.old");
                var bytes=File.ReadAllBytes(index);
                try
                {
                    File.AppendAllText(index,"!");
                    await ImpactChecks.Submit(dialog,"確認修改");
                    Expect(dialog.Result==null && dialog.IsVisible &&
                        File.ReadAllBytes(Path.Combine(root,"PlayerData","7")).AsSpan().SequenceEqual(before.Data),
                        "索引已變仍寫回");
                }
                finally {File.WriteAllBytes(index,bytes);}
                await ImpactChecks.Submit(dialog,"返回編輯");
                await ImpactChecks.Submit(dialog,"修改");
            }
            await ImpactChecks.Submit(dialog,"確認修改");
            if (unknown)
            {
                Expect(dialog.Result==null && WorldChecks.Find<TextBlock>(dialog).Any(t=>t.Text.Contains("未查明")),
                    "未查明誤報成功");
                await ImpactChecks.Submit(dialog,"關閉");
                while(!w.Window.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
                return before;
            }
            if (SlotSnapshot.TestHook!=null)
            {
                Expect(dialog.Result!=null && WorldChecks.Find<TextBlock>(dialog).Any(t=>t.Text.Contains("禁止重送")) &&
                    !WorldChecks.Find<Button>(dialog).Any(b=>b.IsVisible && Equals(b.Content,"確認修改")),
                    "中斷後仍可重送或未核對交易");
                await ImpactChecks.Submit(dialog,"關閉");
            }
            while (!w.Window.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            await w.Idle();
            Expect(!w.Window.DraftBar.IsVisible && SlotSnapshot.Open(root,7-slot).Fingerprint==adjacent.Fingerprint,
                "夾帶草稿或改到鄰槽");
            return dialog.Result??throw new InvalidOperationException("單項未寫入");
        }
        finally
        {
            foreach(var owned in w.Window.OwnedWindows.OfType<Window>().ToArray()) owned.Close();
            w.Window.Close();
        }
    }

    internal static async Task WorldInterrupted(string source,string work)
    {
        string root=Path.Combine(work,"Unresolved","GameData");
        foreach(string name in new[]{"PlayerData/0","PlayerData/0.old","PlayerData/7","PlayerDataHistory/0","PlayerDataHistory/0.old"})
        {
            string path=Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(source,name),path);
        }
        var before=SlotSnapshot.Open(root,7);
        string receipt="";
        SlotSnapshot.TestHook=step=>
        {
            if (step!="AfterReplace") return;
            receipt=Directory.GetFiles(before.BackupRoot,"manifest.json",SearchOption.AllDirectories).Single();
            File.Move(receipt,receipt+".held");
            string main=Path.Combine(root,"PlayerData","7");
            File.WriteAllBytes(main+".original",before.Data);
            File.Replace(main+".original",main,main+".after");
            throw new IOException("模擬替換未明且收據占用");
        };
        try { await WriteOne(root,FavorChange,work,true); }
        finally {SlotSnapshot.TestHook=null;}
        string sibling=Path.Combine(work,"Unresolved","OtherData");
        Directory.CreateDirectory(Path.Combine(sibling,"PlayerData"));
        File.WriteAllBytes(Path.Combine(sibling,"PlayerData","7"),before.Data);
        var separate=SlotSnapshot.Open(sibling,7);
        Expect(separate.BackupRoot==before.BackupRoot,"缺同父資料夾的對照");
        separate.CheckSingle();
        var file=new SaveFile(before.Data,7);
        var bytes=file.WithFavor(file.ReadContacts().Single(p=>p.Id==303),650);
        bool blocked=false;
        try { before.Commit(bytes,before.BackupRoot,_=>{}); }
        catch (IOException ex) when(ex.Message.Contains("禁止重送")) { blocked=true; }
        Expect(blocked && SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint,"舊入口仍可重送未決單項");
        var moved=new SaveFile(bytes,7).WithAnchorage(237);
        var index=before.UpdatedIndex(moved);
        Expect(!index.AsSpan().SequenceEqual(before.History),"缺跨海域與好感合併的草稿");
        blocked=false;
        try { before.CommitIndexed(moved,index,before.BackupRoot,_=>{}); }
        catch (IOException ex) when(ex.Message.Contains("禁止重送")) { blocked=true; }
        Expect(blocked && SlotSnapshot.Open(root,7).Fingerprint==before.Fingerprint,"索引草稿仍可重送未決單項");
        using var w=new Screen(root);
        await w.Start();
        await w.Window.ScanAsync(root,7);
        await w.Idle();
        w.Click("世界狀態與攻略");
        w.Click("變數與條件");
        w.Click("修改與影響試算");
        w.Mode.SelectedIndex=2;
        w.Search.Text="#303";
        w.Field<TextBox>("試算好感度").Text="650";
        w.Click("預覽修改");
        bool CanRepeat()=>WorldChecks.Find<Button>(w.Window.PageBody).Any(b=>Equals(b.Content,"前往單項編輯器") && b.IsEnabled);
        Expect(!CanRepeat() && w.Text().Contains("禁止重送"),"關閉後可重送未查明的交易");
        File.Move(receipt+".held",receipt);
        w.Click("預覽修改");
        Expect(CanRepeat() && before.Fingerprint==SlotSnapshot.Open(root,7).Fingerprint,"查明原狀後無法重新核對");
        Console.WriteLine("R22 未明收據跨視窗停送，確認原狀後才重新開放。");
    }

    internal static async Task WorldCollision(string source,string work)
    {
        string root=Path.Combine(work,"Collision","GameData");
        foreach(string name in new[]{"PlayerData/0","PlayerData/0.old","PlayerData/7","PlayerDataHistory/0","PlayerDataHistory/0.old"})
        {
            string path=Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(source,name),path);
        }
        string main=Path.Combine(root,"PlayerData","7");
        var file=new SaveFile(File.ReadAllBytes(main),7);
        var external=file.WithFavor(file.ReadContacts().Single(c=>c.Id==303),210);
        SlotSnapshot.TestHook=step=>
        {
            if(step!="SingleReplace") return;
            File.WriteAllBytes(main+".outside",external);
            File.Replace(main+".outside",main,main+".before");
        };
        try { await WriteOne(root,FavorChange,work,true); }
        finally {SlotSnapshot.TestHook=null;}
        string previous=Directory.GetFiles(Path.GetDirectoryName(main)!,"*.previous").Single();
        Expect(File.ReadAllBytes(previous).AsSpan().SequenceEqual(external),"遺失外部版本");
        Console.WriteLine("R22 替換瞬間外部版本保留，未誤報成功。");
    }

    internal static void WorldConditions(string source,string work)
    {
        var file=new SaveFile(SlotSnapshot.Open(source,0).Data,0);
        var book=DiscoveryCatalog.Current.Books.Single(b=>b.Id==70001);
        var entry=file.ReadBookEntries().Single(b=>b.Id==70001);
        Expect(entry.UnreadWithoutClue && !(entry with {BookRead=true}).UnreadWithoutClue &&
            !(entry with {BookRead=null}).UnreadWithoutClue && !(entry with {ReadingGaps=ReadingGap.None}).UnreadWithoutClue,
            "閱讀資格受顯示文字或未知旗標影響");
        var geo=BridgeWindow.PrepareReadingTrial(file,70001,131,[GeoChange.Field]);
        var edited=new SaveFile(geo.Build(),0);
        var reader=BookReader.ForBook(edited,book).Single(r=>r.Role.Id==131);
        var latin=reader.Targets.Single(t=>t.Type==0 && t.Id==11);
        Expect(WorldGate.Reading(Game.Supported,153,70001,reader,[latin])==null,
            "地理已 2 仍沿用原本地理 1 的拉丁語案例");
    }
}
