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

internal static class HullLimitChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("船體 HP 上限驗收失敗，"+reason);
    }

    private static void Reject(Action run,string reason)
    {
        try { run(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("恢復船體 HP 上限應拒絕"+reason);
    }

    // 由艦隊與屬性編號獨立定位 HP 的現值、上限、原始值，檢查其餘位元組均未改寫。
    private static int HullAt(byte[] data,int index)
    {
        int Int(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Short(int p)=>BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p));
        int Follow(int p)=>p+Int(p);
        int Field(int row,int n)
        {
            int v=row-Int(row);
            Check(4+2*n<Short(v) && Short(v+4+2*n)>=4,"測試欄位缺失");
            return row+Short(v+4+2*n);
        }
        int Child(int row,int n)=>Follow(Field(row,n));
        int[] Rows(int row,int n)
        {
            int v=Child(row,n);
            return Enumerable.Range(1,Int(v)).Select(i=>Follow(v+4*i)).ToArray();
        }
        int team=Child(Child(Child(Follow(12),18),0),0);
        int owner=Child(Rows(team,2)[index],0);
        int hull=Rows(owner,1).Single(r=>Int(Field(Child(r,0),0))==1);
        int at=Field(hull,1);
        Check(Field(hull,2)==at+4 && Field(hull,3)==at+8,"HP 欄位排列");
        return at;
    }

    internal static void Run(string source)
    {
        byte[] Read(string name)=>File.ReadAllBytes(Path.Combine(source,"PlayerData",name));
        int count=0,eligible=0;
        foreach (int slot in Enumerable.Range(0,8))
        foreach (string suffix in slot==7 ? new[]{""} : new[]{"",".old"})
        {
            string name=slot+suffix;
            byte[] data=Read(name);
            var file=new SaveFile(data,slot);
            var fleet=file.ReadFleet();
            var selected=fleet.Where(s=>s.HullLimitLockReason==null).Select(s=>s.Guid).ToArray();
            int expected=name switch { "3" or "3.old"=>2, "5.old" or "6.old"=>5, _=>0 };
            Check(selected.Length==expected,name+" 可恢復船數");
            count+=fleet.Length;
            eligible+=selected.Length;
            var only=file.WithFleetRepair(false,null,selected);
            if (selected.Length==0)
            {
                Check(ReferenceEquals(data,only),name+" 未選擇不應重寫");
                continue;
            }
            var bytes=Packed.Inflate(data,32<<20);
            foreach (int i in Enumerable.Range(0,fleet.Length).Where(i=>selected.Contains(fleet[i].Guid)))
            {
                var stat=fleet[i].Stats[1];
                Check(stat.Current==stat.Base && stat.Base<stat.Origin && stat.Origin==fleet[i].Type.Hull,
                    name+" 樣本上限及原始值");
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(HullAt(bytes,i)+4),stat.Origin);
            }
            Check(bytes.AsSpan().SequenceEqual(Packed.Inflate(only,32<<20)),name+" 只恢復上限時改動其他欄位");
            var together=new SaveFile(file.WithFleetRepair(true,null,selected),slot).ReadFleet();
            Check(together.All(s=>s.Stats[1].Current==s.Stats[1].Base && s.Stats[1].Base==s.Type.Hull),
                name+" 同時修復至新上限");
            if (slot is 5 or 6)
            {
                var later=new SaveFile(Read(slot.ToString()),slot).ReadFleet();
                Check(together.All(s=>later.Single(t=>t.Guid==s.Guid).Stats[1]==s.Stats[1]),
                    name+" 舊檔聯合修復與主檔同船 HP 對照");
            }
        }
        Check(count==57 && eligible==14,"樣本規模");
        byte[] original=Read("3");
        var sample=new SaveFile(original,3);
        var ships=sample.ReadFleet();
        long first=ships[0].Guid,second=ships[1].Guid;
        Check(ReferenceEquals(original,sample.WithFleetRepair()),"普通修復不可直接回升上限");
        var one=sample.WithFleetRepair(false,null,[first]);
        var read=new SaveFile(one,3);
        var after=read.ReadFleet();
        Check(after[0].Stats[1]==new ShipStat(1,1190,1200,1200) && after[1].Stats[1]==ships[1].Stats[1],
            "單船恢復上限時保留現值與另一艘船");
        Reject(()=>read.WithFleetRepair(true,null,[first]),"上限已達原始值");
        Reject(()=>sample.WithFleetRepair(false,null,[first,first]),"重複船隻");
        Reject(()=>sample.WithFleetRepair(false,null,[first,0]),"其他艦隊的船隻");
        Reject(()=>sample.VerifyFleetRepair(one,true,null,[first]),"漏修船體現值");
        Reject(()=>sample.VerifyFleetRepair(one,false,null,[second]),"套用到其他船");
        Reject(()=>sample.VerifyFleetRepair(read.WithCoins(read.Coins==1 ? 2 : 1),false,null,[first]),"夾帶金幣變更");
        var combined=new SaveFile(sample.WithFleetRepair(true,[second],[first]),3).ReadFleet();
        Check(combined[0].Stats[1]==new ShipStat(1,1200,1200,1200) && combined[0].SailingDays==10 &&
            combined[1].Stats[1]==ships[1].Stats[1] && combined[1].SailingDays==0,"重設船齡與恢復上限分開核對");
        var damage=new SaveFile(sample.WithShipStats(first,new Dictionary<int,int>(),
            new Dictionary<int,int>{{1,1},{3,0},{4,99}}),3);
        var keep=new SaveFile(damage.WithFleetRepair(false,null,[first]),3).ReadFleet()[0];
        var fix=new SaveFile(damage.WithFleetRepair(true,null,[first]),3).ReadFleet()[0];
        Check(keep.Stats[1].Current==1 && keep.Stats[3].Current==0 && keep.Stats[4].Current==99 &&
            fix.Stats[1].Current==1200 && fix.Stats[3].Current==200 && fix.Stats[4].Current==200,
            "受損、低 HP 及舵帆連動");
        foreach (var (index,value) in new[]{(0,0),(0,-1),(0,1191),(1,1201),(1,0),(2,1400),(2,0)})
        {
            var bytes=Packed.Inflate(original,32<<20);
            BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(HullAt(bytes,0)+4*index),value);
            var malformed=new SaveFile(Packed.Deflate(bytes),3);
            Check(malformed.ReadFleet()[0].HullLimitLockReason!=null,"不合法的 HP 或非原廠上限應鎖定");
            Reject(()=>malformed.WithFleetRepair(false,null,[second,first]),"含異常船的整批操作");
            var other=new SaveFile(malformed.WithFleetRepair(false,null,[second]),3).ReadFleet();
            Check(other[0].Stats[1]==malformed.ReadFleet()[0].Stats[1] && other[1].Stats[1].Base==300,
                "保留未選船的異常值或自訂高值");
        }
        var unknown=ships[0] with { ShipId=-1 };
        Reject(()=>unknown.PlanRepair(false,true),"未收錄船型");
        Console.WriteLine($"通過 {count} 筆現役船中的 {eligible} 筆船體上限恢復、同船對照、單獨與合併修復、異常和高值保護。");
    }

    internal static async Task RunUiAsync(string source,string work)
    {
        string root=Path.Combine(work,"HullLimit","GameData");
        foreach (string folder in new[]{"PlayerData","PlayerDataHistory"})
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,folder)).FullName;
            foreach (string name in folder=="PlayerData" ? new[]{"2","2.old","3","3.old"} : new[]{"0","0.old"})
                File.Copy(Path.Combine(source,folder,name),Path.Combine(dir,name));
        }
        var before=SlotSnapshot.Open(root,3);
        var other=SlotSnapshot.Open(root,2);
        var file=new SaveFile(before.Data,3);
        var ships=file.ReadFleet();
        var owner=new BridgeWindow(false,root)
        {
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,
            ShowInTaskbar=false,ShowActivated=false
        };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        IEnumerable<T> Find<T>(DependencyObject parent) where T:FrameworkElement
        {
            for (int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
            {
                var child=VisualTreeHelper.GetChild(parent,i);
                if (child is T item) yield return item;
                foreach (var nested in Find<T>(child)) yield return nested;
            }
        }
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle,timeout.Token).Task;
        Button Command(Window w,string name)=>Find<Button>(w).Single(b=>b.IsVisible && Equals(b.Content,name));
        async Task<BridgeWindow.SaveEditor> Open()
        {
            await Idle();
            var peer=new ButtonAutomationPeer(Command(owner,"修復全艦隊"));
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            while (!owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Any(w=>w.IsVisible))
                await Task.Delay(20,timeout.Token);
            await Idle();
            return owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>().Single(w=>w.IsVisible);
        }
        owner.Show();
        try
        {
            await owner.ScanAsync(root,3);
            owner.Navigate(6);
            owner.Ships!.SelectedIndex=1;
            var dialog=await Open();
            async Task Click(string label)
            {
                var button=Command(dialog,label);
                Check(button.IsEnabled,label+" 未啟用");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                while (dialog.IsVisible && !dialog.IsEnabled) await Task.Delay(20,timeout.Token);
                await Idle();
                while (!dialog.IsVisible && !owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            }
            CheckBox Box(string label)=>Find<CheckBox>(dialog).Single(c=>AutomationProperties.GetName(c)==label);
            CheckBox Limit(int index)=>Box($"恢復船體 HP 上限 {ships[index].Guid}");
            bool Shows(string text)=>Find<TextBlock>(dialog).Any(t=>t.IsVisible && t.Text.Contains(text));
            Check(Box("修復全隊耐久").IsChecked==true && Limit(0).IsEnabled && Limit(1).IsEnabled &&
                Limit(0).IsChecked==false && Limit(1).IsChecked==false,"應預設只修復耐久");
            var days=Box($"重設航行日 {ships[1].Guid}");
            days.IsChecked=true;
            await Click("全選可恢復上限");
            Check(Limit(0).IsChecked==true && Limit(1).IsChecked==true && days.IsChecked==true &&
                Shows("恢復上限 2 艘") && Shows("船體 HP 上限 290 → 300"),"未全選上限或錯改航行日");
            await Click("取消上限全選");
            Check(Limit(0).IsChecked==false && Limit(1).IsChecked==false && days.IsChecked==true &&
                Box("修復全隊耐久").IsChecked==true,"取消上限全選應保留耐久與航行日設定");
            days.IsChecked=false;
            Limit(0).IsChecked=true;
            await Click("全選可恢復上限");
            Check(Limit(0).IsChecked==true && Limit(1).IsChecked==true,"已選一艘時應補選另一艘");
            Limit(1).IsChecked=false;
            await Click("核對明細");
            Check(Shows("船體 HP 上限 1,190 → 1,200") && Shows("船體 HP 1,190 → 1,200") &&
                Shows("修復 1 / 2 艘") && Shows("恢復上限 1 艘"),"合併補滿的上限與現值");
            await Click("返回編輯");
            Box("修復全隊耐久").IsChecked=false;
            await Click("核對明細");
            Check(Shows("船體 HP 上限 1,190 → 1,200") && Shows("現值 1,190 不變") &&
                Shows("修復 0 / 2 艘") && Shows("航行日歸零 0 艘") && Shows("保持原值") &&
                SlotSnapshot.Open(root,3).Fingerprint==before.Fingerprint && !before.BackupRecords().Any(),
                "單獨恢復上限的預覽及原始檔案");
            await Click("修改");
            var backup=dialog.Result?.BackupPath ?? throw new IOException("未產生恢復上限備份。");
            file.VerifyFleetRepair(SlotSnapshot.Open(root,3).Data,false,null,[ships[0].Guid]);
            Check(owner.SelectedSlot==3 && owner.Ships?.SelectedIndex==1,"寫回後換船或換槽");
            dialog=await Open();
            Check(!Limit(0).IsEnabled && Limit(1).IsEnabled && Limit(1).IsChecked==false,"恢復後應只鎖定所選船上限");
            await Click("全選可恢復上限");
            Check(Limit(0).IsChecked==false && Limit(1).IsChecked==true,"全選時應排除已恢復的船");
            await Click("取消上限全選");
            await dialog.PreviewAsync(backup);
            await Click("確認還原整槽");
            await Click("完成");
            Check(SlotSnapshot.Open(root,3).Fingerprint==before.Fingerprint &&
                SlotSnapshot.Open(root,2).Fingerprint==other.Fingerprint,"目標槽、相鄰槽或共用索引還原不符");
            await owner.ScanAsync(root,2);
            owner.Navigate(6);
            dialog=await Open();
            Check(!Command(dialog,"全選可恢復上限").IsEnabled,"沒有老化船時不應允許全選");
            await Click("取消");
            Check(SlotSnapshot.Open(root,2).Fingerprint==other.Fingerprint,"取消後變更了對照槽");
            Console.WriteLine("通過船體 HP 上限逐船選取、全選與取消、保護已滿船、合併和獨立預覽、寫回、保留選船及整組還原。");
        }
        finally { owner.Close(); }
    }
}
