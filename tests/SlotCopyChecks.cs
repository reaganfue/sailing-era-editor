using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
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

internal static class SlotCopyChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("複製存檔驗收失敗，"+reason);
    }

    private static void Reject(Action action,string reason)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截複製存檔異常，"+reason);
    }

    private static string Isolate(string source,string work,string name)
    {
        string root=Path.Combine(work,"SlotCopy",name,"GameData");
        foreach (string sub in new[] { "PlayerData","PlayerDataHistory" })
        {
            var dir=Directory.CreateDirectory(Path.Combine(root,sub));
            foreach (string file in new[] { "0","0.old","2","2.old" })
            {
                string from=Path.Combine(source,sub,file);
                if (File.Exists(from)) File.Copy(from,Path.Combine(dir.FullName,file));
            }
        }
        return root;
    }

    private static void CheckCopy(SlotSnapshot source,SlotSnapshot copy)
    {
        byte[] a=Packed.Inflate(source.Data,32<<20), b=Packed.Inflate(copy.Data,32<<20);
        Check(BinaryPrimitives.ReadInt32LittleEndian(b)==copy.Slot && a.AsSpan(4).SequenceEqual(b.AsSpan(4)),
            "主檔除槽號以外必須完全相同");
        Check(!SlotIndex.Read(copy.History,new SaveFile(copy.Data,copy.Slot)).Automatic,"副本仍是自動存檔");
        static (string[] Slots,byte[] Common) Index(SlotSnapshot file)
        {
            byte[] raw=Packed.Inflate(file.History!,4<<20);
            int size=BinaryPrimitives.ReadInt32LittleEndian(raw);
            using var doc=JsonDocument.Parse(raw.AsMemory(4,size));
            return (doc.RootElement.EnumerateArray().Select(e=>e.GetRawText()).ToArray(),raw[(size+4)..]);
        }
        var old=Index(source);
        var next=Index(copy);
        Check(old.Common.SequenceEqual(next.Common) && old.Slots.Length==next.Slots.Length &&
            old.Slots.Zip(next.Slots).Count(p=>p.First!=p.Second)==1,"其餘索引物件及共用段");
        using var original=JsonDocument.Parse(old.Slots[source.Slot]);
        using var created=JsonDocument.Parse(next.Slots[copy.Slot]);
        foreach (var property in original.RootElement.EnumerateObject())
            if (property.Name is not ("storageIndex" or "isAutoSave"))
                Check(property.Value.GetRawText()==created.RootElement.GetProperty(property.Name).GetRawText(),
                    "複製索引欄位 "+property.Name);
    }

    internal static void Run(string source,string work)
    {
        string root=Isolate(source,work,"Normal");
        string Main(int slot)=>Path.Combine(root,"PlayerData",slot.ToString());
        var original=SlotSnapshot.Open(root,0);
        var neighbor=SlotSnapshot.Open(root,2);
        var choices=original.SlotCopyOptions();
        Check(choices.Select(p=>p.Destination).SequenceEqual(new[] {8,9}),"只列索引明示的空槽");
        foreach (int slot in new[] {-1,0,1,2,3,7,10})
            Reject(()=>original.PreviewSlotCopy(new(0,slot)),"自動、非空或越界目的槽");
        var plan=choices.First();
        var preview=original.PreviewSlotCopy(plan);
        CheckCopy(original,preview);
        Check(!File.Exists(Main(8)) && !Directory.Exists(original.CopyBackups),"預覽寫入磁碟");
        var result=original.ApplySlotCopy(plan);
        Check(result.Fingerprint==preview.Fingerprint && !File.Exists(Main(8)+".old") &&
            SlotSnapshot.ReadBackup(result.BackupPath!).Fingerprint==original.Fingerprint &&
            File.ReadAllBytes(Main(0)).SequenceEqual(original.Data) && File.ReadAllBytes(Main(2)).SequenceEqual(neighbor.Data),
            "來源及相鄰主檔、備份與目的槽核對");
        CheckCopy(original,result);
        Reject(()=>original.ApplySlotCopy(plan),"重複複製");
        var undo=result.SlotCopyOptions().Single(p=>p.Undo);
        Check(result.PreviewSlotCopy(undo).Fingerprint==original.Fingerprint && File.Exists(Main(8)),"預覽撤回");
        var restored=result.ApplySlotCopy(undo);
        Check(!File.Exists(Main(8)) && restored.Fingerprint==original.Fingerprint &&
            SlotSnapshot.Open(root,2).Fingerprint==neighbor.Fingerprint &&
            SlotSnapshot.ReadBackup(restored.BackupPath!).Fingerprint==result.Fingerprint,"撤回、副本歸檔及相鄰槽");
        Reject(()=>restored.ApplySlotCopy(undo),"已撤回的備份重播");
        var manual=neighbor.ApplySlotCopy(new(2,9));
        CheckCopy(neighbor,manual);
        var prior=manual.SlotCopyOptions().Single(p=>p.Undo);
        var edited=new SaveFile(manual.Data,9).WithCoins(4321);
        File.WriteAllBytes(Main(9),edited);
        Reject(()=>manual.ApplySlotCopy(prior),"副本已變更");
        var changed=SlotSnapshot.Open(root,9);
        Check(!changed.SlotCopyOptions().Any(p=>p.Undo) && changed.Data.SequenceEqual(edited),"保護已遊玩的副本");
        Reject(()=>changed.ApplySlotCopy(prior),"重掃後用舊紀錄撤回已編輯的副本");
        File.WriteAllBytes(Main(8)+".old",[1,2]);
        Check(changed.SlotCopyOptions().Length==0,"舊檔占用空槽");
        Reject(()=>changed.PreviewSlotCopy(new(9,8)),"目的槽有舊檔");
        root=Isolate(source,work,"Interference");
        var interrupted=SlotSnapshot.Open(root,0);
        try
        {
            SlotSnapshot.TestHook=step=>{ if (step=="BeforeReplace") File.WriteAllBytes(Main(8),[8,9]); };
            Reject(()=>interrupted.ApplySlotCopy(plan),"備份後目的檔出現");
            Check(File.ReadAllBytes(Main(8)).SequenceEqual(new byte[] {8,9}) &&
                SlotSnapshot.Open(root,0).Fingerprint==interrupted.Fingerprint,"不可覆蓋外部主檔");
            root=Isolate(source,work,"ChangedStage");
            interrupted=SlotSnapshot.Open(root,0);
            string stage="";
            SlotSnapshot.TestHook=step=>
            {
                if (step!="BeforeReplace") return;
                stage=Directory.EnumerateFiles(Path.Combine(root,"PlayerData"),"8.*.tmp").Single();
                File.WriteAllBytes(stage,[11]);
            };
            Reject(()=>interrupted.ApplySlotCopy(plan),"暫存主檔變更");
            Check(File.ReadAllBytes(stage).SequenceEqual(new byte[] {11}) && !File.Exists(Main(8)),
                "不可清除外部變更的暫存主檔");
            root=Isolate(source,work,"ReservedName");
            interrupted=SlotSnapshot.Open(root,0);
            string external="";
            SlotSnapshot.TestHook=step=>
            {
                if (step!="BetweenReplacements") return;
                external=Path.Combine(Directory.EnumerateDirectories(interrupted.CopyBackups).Single(),"replaced.index");
                using var file=new FileStream(external,FileMode.CreateNew,FileAccess.Write);
                file.WriteByte(42);
            };
            var safe=interrupted.ApplySlotCopy(plan);
            CheckCopy(interrupted,safe);
            Check(File.ReadAllBytes(external).SequenceEqual(new byte[] {42}),"不可覆蓋備份中的外部索引檔");
            root=Isolate(source,work,"Rollback");
            interrupted=SlotSnapshot.Open(root,0);
            SlotSnapshot.TestHook=step=>{ if (step=="BetweenReplacements") throw new IOException("模擬索引失敗"); };
            Reject(()=>interrupted.ApplySlotCopy(plan),"索引替換失敗");
            Check(!File.Exists(Main(8)) && SlotSnapshot.Open(root,0).Fingerprint==interrupted.Fingerprint,
                "中斷時自動撤回未登記主檔");
            SlotSnapshot.TestHook=step=>{ if (step=="AfterReplace") throw new IOException("模擬回覆遺失"); };
            Reject(()=>interrupted.ApplySlotCopy(plan),"完成後回覆遺失");
            var placed=SlotSnapshot.Open(root,8);
            CheckCopy(interrupted,placed);
            var withdraw=placed.SlotCopyOptions().Single(p=>p.Undo);
            SlotSnapshot.TestHook=step=>{ if (step=="BetweenReplacements") throw new IOException("模擬撤回中斷"); };
            Reject(()=>placed.ApplySlotCopy(withdraw),"撤回在索引與移出主檔之間中斷");
            SlotSnapshot.TestHook=null;
            var partial=SlotSnapshot.Open(root,8);
            var resume=partial.SlotCopyOptions().Single(p=>p.Undo && p.Interrupted);
            Check(partial.ApplySlotCopy(resume).Fingerprint==interrupted.Fingerprint && !File.Exists(Main(8)),
                "已還原索引但主檔仍在時可安全復原");
            root=Isolate(source,work,"ChangedIndex");
            var stale=SlotSnapshot.Open(root,0);
            string historyOld=Path.Combine(root,"PlayerDataHistory","0.old");
            File.WriteAllBytes(historyOld,[1]);
            Reject(()=>stale.ApplySlotCopy(plan),"共用舊索引在預覽後變更");
            root=Isolate(source,work,Path.Combine("userdata","Test"));
            Reject(()=>SlotSnapshot.Open(root,0).ApplySlotCopy(plan),"Steam 雲端快取");
        }
        finally { SlotSnapshot.TestHook=null; }
        Console.WriteLine("通過自動與手動槽複製、完整索引與備份比對、撤回、外部變動及中斷復原。");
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
        string root=Isolate(source,work,"UI");
        var original=SlotSnapshot.Open(root,0);
        var adjacent=SlotSnapshot.Open(root,2);
        var owner=new BridgeWindow(false,root) { Width=960,Height=620,Left=-16000,Top=-16000,
            WindowStartupLocation=WindowStartupLocation.Manual,ShowInTaskbar=false,ShowActivated=false };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle).Task;
        Button ButtonNamed(Window w,string name)=>Find<Button>(w).Single(b=>b.IsVisible && Equals(b.Content,name));
        ComboBox Menu(Window w)=>Find<ComboBox>(w).Single(c=>AutomationProperties.GetName(c)=="複製存檔操作");
        async Task<BridgeWindow.SlotCopyDialog> Open()
        {
            await Idle();
            var b=ButtonNamed(owner,"複製存檔");
            var peer=new ButtonAutomationPeer(b);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SlotCopyDialog>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            var window=owner.OwnedWindows.OfType<BridgeWindow.SlotCopyDialog>().Single(w=>w.IsVisible);
            while (!Menu(window).IsEnabled) await Task.Delay(20,timeout.Token);
            return window;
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
            await owner.ScanAsync(root,0);
            owner.Navigate(0);
            var cancel=await Open();
            Check(Menu(cancel).Items.Count==2,"列出手動空槽");
            await Click(cancel,"預覽變更");
            Check(Find<TextBlock>(cancel).Any(t=>t.Text.Contains("存檔 0 → 手動存檔 8")),"來源與目的槽預覽");
            await Click(cancel,"返回編輯");
            await Click(cancel,"取消");
            Check(!Directory.Exists(original.CopyBackups),"預覽取消未建立備份");
            var create=await Open();
            Menu(create).SelectedIndex=1;
            await Click(create,"預覽變更");
            await Click(create,"確認複製");
            await Click(create,"完成");
            Check(owner.SelectedSlot==9,"複製後自動選取");
            CheckCopy(original,SlotSnapshot.Open(root,9));
            var withdraw=await Open();
            Check(Menu(withdraw).SelectedItem is SlotCopyPlan { Undo:true, Destination:9 },"副本提供撤回入口");
            await Click(withdraw,"預覽變更");
            await Click(withdraw,"確認撤回");
            await Click(withdraw,"完成");
            Check(owner.SelectedSlot==0 && SlotSnapshot.Open(root,0).Fingerprint==original.Fingerprint &&
                SlotSnapshot.Open(root,2).Fingerprint==adjacent.Fingerprint,"撤回後回選來源及還原整組索引");
            Console.WriteLine("通過複製存檔介面預覽取消、寫回、自動選取副本及撤回。");
        }
        finally
        {
            foreach (var dialog in owner.OwnedWindows.Cast<Window>().ToArray()) dialog.Close();
            owner.Close();
        }
    }
}
