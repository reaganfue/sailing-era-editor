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

internal static class ShipMaterialChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("船材驗收失敗，"+reason);
    }

    private static void Reject(Action run,string reason)
    {
        try { run(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截"+reason);
    }

    private static void CheckLocks(byte[] original)
    {
        var data=Packed.Inflate(original,32*1024*1024);
        int Int(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Pointer(int p)=>p+Int(p);
        int Field(int t,int i)
        {
            int offset=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(t-Int(t)+4+i*2));
            return offset==0 ? 0 : t+offset;
        }
        int Section(int i)=>Pointer(Field(Pointer(12),i));
        int First(int t,int i)=>Pointer(Pointer(Field(t,i))+4);
        void Block(int address,int value,string reason)
        {
            var altered=(byte[])data.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(altered.AsSpan(address),value);
            var blocked=new SaveFile(Packed.Deflate(altered),5);
            Check(blocked.ReadInventoryStock(100000).Reason.Length!=0,reason);
            Reject(()=>blocked.WithInventoryStock(100000,0),reason+"時歸零");
            Reject(()=>blocked.WithInventoryStock(100000,5),reason+"時增加");
        }
        var ports=Pointer(Field(Section(29),1));
        var yards=Enumerable.Range(1,Int(ports)).Select(i=>Field(Pointer(ports+4*i),5)).Where(p=>p!=0).Select(Pointer).ToArray();
        int yard=yards.First(t=>Field(t,2)!=0);
        Block(Field(yard,2),1001,"存在造船訂單");
        foreach (int index in new[]{9,10,14})
            Block(Pointer(Field(yard,index)),1,"造船材料清單非空");
        Block(Pointer(Field(Section(11),6)),1,"任務物品清單不符");
        Block(Field(First(Section(11),4),7),100000,"動態目標引用船材");
        int guild=First(Section(37),3);
        Block(Pointer(Field(guild,8))+4,100000,"行會委託引用船材");
    }

    private static void CheckFiles(string source)
    {
        var verified=new HashSet<int>();
        int pieces=0, count=0;
        for (int slot=0;slot<=7;slot++)
        foreach (string suffix in slot==7 ? new[]{""} : new[]{"",".old"})
        {
            var bytes=File.ReadAllBytes(Path.Combine(source,"PlayerData",slot+suffix));
            var file=new SaveFile(bytes,slot);
            foreach (int id in Enumerable.Range(100000,42))
            {
                var stock=file.ReadInventoryStock(id);
                if (stock.Quantity==0) continue;
                Check(stock.Reason=="" && stock.Minimum==0 && stock.Removable.Distinct().Count()==stock.Quantity,
                    $"{slot}{suffix} 船材 #{id} 不符合獨立背包件數");
                verified.Add(id);
                pieces+=stock.Quantity;
            }
            count++;
        }
        Check(count==15 && verified.Count==31 && pieces==241,"原生船材樣本數");
        var baseline=File.ReadAllBytes(Path.Combine(source,"PlayerData","5"));
        var file5=new SaveFile(baseline,5);
        foreach (int id in Enumerable.Range(100000,42))
        {
            var stock=file5.ReadInventoryStock(id);
            Check((stock.Reason=="")==verified.Contains(id),$"僅開放已核對的船材 #{id}");
            if (!verified.Contains(id)) Reject(()=>file5.WithInventoryStock(id,1),$"未核對或特殊船材 #{id}");
        }
        var current=file5.ReadInventoryStock(100000);
        Check(current.Quantity==4 && ReferenceEquals(file5.WithInventoryStock(100000,4),baseline),"相同數量不改寫");
        Reject(()=>file5.WithInventoryStock(100000,-1),"負件數");
        Reject(()=>file5.WithInventoryStock(100000,current.Maximum+1),"超出背包空位");
        var more=new SaveFile(file5.WithInventoryStock(100000,6),5);
        var less=new SaveFile(more.WithInventoryStock(100000,1),5);
        var empty=new SaveFile(less.WithInventoryStock(100000,0),5);
        Check(less.ReadInventoryStock(100000).Removable.Single()==current.Removable.Last() &&
            empty.ReadInventoryStock(100000).Quantity==0 && empty.ReadGainedItems().SequenceEqual(file5.ReadGainedItems()) &&
            empty.ReadInventoryStock(100005).Removable.SequenceEqual(file5.ReadInventoryStock(100005).Removable) &&
            empty.ReadShipProduction().SequenceEqual(file5.ReadShipProduction()),"減量、保留其他船材、造船線與歷史");
        Reject(()=>file5.VerifyInventoryStock(baseline,100000,6),"未增量的候選檔");
        var unowned=new SaveFile(File.ReadAllBytes(Path.Combine(source,"PlayerData","3")),3);
        var first=new SaveFile(unowned.WithInventoryStock(100000,1),3);
        var again=new SaveFile(new SaveFile(first.WithInventoryStock(100000,0),3).WithInventoryStock(100000,1),3);
        Check(again.ReadGainedItems().SequenceEqual(unowned.ReadGainedItems().Append(100000)) &&
            again.ReadInventoryStock(100000).Quantity==1,"首次取得、歸零、重新加入僅留一筆取得紀錄");
        CheckLocks(baseline);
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
        await Task.Run(()=>CheckFiles(source));
        string root=Path.Combine(work,"ShipMaterial","GameData");
        string backups=Path.Combine(work,"ShipMaterial","Backups");
        foreach (var sub in new[]{"PlayerData","PlayerDataHistory"})
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            foreach (string file in sub=="PlayerData" ? new[]{"5","5.old","6","6.old"} : new[]{"0","0.old"})
                File.Copy(Path.Combine(source,sub,file),Path.Combine(dir,file));
        }
        var baseline=SlotSnapshot.Open(root,5);
        var neighbor=SlotSnapshot.Open(root,6);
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
            await owner.ScanAsync(root,5);
            owner.Navigate(2);
            owner.Category!.SelectedItem="船材";
            await Idle();
            Check(owner.Rows!.Items.Count==42,"船材清單");
            owner.Subcategory!.SelectedItem="龍骨";
            Check(owner.Rows.Items.Count==5,"船材細類");
            owner.Subcategory.SelectedIndex=0;
            owner.Filter!.Text="100039";
            Check(!Command(owner,"存檔數量").IsEnabled && owner.BagInfo!.Text.Contains("不可交易"),"特殊船材唯讀提示");
            owner.Filter.Text="100000";
            Check(Command(owner,"存檔數量").IsEnabled && owner.BagInfo!.Text.Contains("4 件") &&
                !owner.BagButton!.IsVisible,"顯示所選存檔的船材持有量");
            var peer=new ButtonAutomationPeer(Command(owner,"存檔數量"));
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
            Find<TextBox>(editor).Single(t=>AutomationProperties.GetName(t)=="目標件數").Text="2";
            Check(Find<TextBlock>(editor).Any(t=>t.Text.Contains("4 → 2 件") && t.Text.Contains("背包空位")) &&
                Find<TextBlock>(editor).Any(t=>t.Text.Contains("造船")) &&
                SlotSnapshot.Open(root,5).Fingerprint==baseline.Fingerprint,"預覽數量、造船說明與原檔保護");
            await Click("修改");
            var result=editor.Result ?? throw new InvalidOperationException("船材寫回未完成。");
            Check(!editor.IsVisible,"修改後未自動關閉");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            new SaveFile(baseline.Data,5).VerifyInventoryStock(result.Data,100000,2);
            var restored=result.Restore(result.BackupPath!,backups,
                bytes=>Check(bytes.AsSpan().SequenceEqual(baseline.Data),"還原內容"));
            Check(restored.Fingerprint==baseline.Fingerprint && SlotSnapshot.Open(root,6).Fingerprint==neighbor.Fingerprint,
                "備份還原與對照槽");
            Console.WriteLine("通過 15 檔 31 種船材數量、造船與任務保護、圖鑑寫回及備份還原。");
        }
        finally { owner.Close(); }
    }
}
