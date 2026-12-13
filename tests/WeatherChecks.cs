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

internal static class WeatherChecks
{
    internal static void Run(string source)
    {
        void Check(bool valid,string message)
        {
            if (!valid) throw new InvalidOperationException("天氣驗收失敗，"+message);
        }
        void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("天氣異常未拒絕。");
        }
        var directions=new Dictionary<int,(uint X,uint Z)>();
        int Heading(int slot,string suffix)=>(slot,suffix) switch
        {
            (1,".old")=>0, (0,"") or (4,".old")=>135, (5 or 6,".old")=>225,
            (0,".old") or (1,"") or (2,_)=>315, (7,"")=>75, _=>45
        };
        // 借用東西、南北明確相隔的海上出口，核對地圖 X 向東、Z 向北。
        var places=WorldPorts.Locations;
        Check(places[217].X>places[213].X && places[212].Z>places[208].Z,"江戶、澳門、杭州、馬尼拉地圖軸向");
        int count=0;
        for (int slot=0;slot<8;slot++)
        foreach (string suffix in slot==7 ? new[]{""} : new[]{"",".old"})
        {
            byte[] data=File.ReadAllBytes(Path.Combine(source,"PlayerData",slot+suffix));
            var file=new SaveFile(data,slot);
            var current=file.ReadWeather();
            int angle=Heading(slot,suffix);
            int measured=((int)Math.Round(Math.Atan2(current.X,current.Z)*180/Math.PI)+360)%360;
            Check(current.Direction?.Degrees==angle && angle==measured && current.Wind==1 &&
                Math.Abs(current.X*current.X+current.Z*current.Z-1)<1e-6,"地圖風向或風速與原生樣本不符");
            var bits=(BitConverter.SingleToUInt32Bits(current.X),BitConverter.SingleToUInt32Bits(current.Z));
            Check(!directions.TryGetValue(angle,out var previous) || previous==bits,"相同方向的原生位元不符");
            directions[angle]=bits;
            Check(ReferenceEquals(file.WithWindDirection(angle),data),"風向不變應保留原壓縮資料");
            int expected=slot is 5 or 6 ? (suffix=="" ? 2 : 4) : 1;
            Check(current.Id==expected && current.Health==100 && current.AbnormalDays==0 &&
                current.Days==(slot==7 ? 3 : 0),"資料與原生樣本不符");
            Check(ReferenceEquals(file.WithWeather(expected),data),"同一天氣不應重寫");
            var raw=Packed.Inflate(data,32<<20);
            int Field(int row,int key)
            {
                int p=row-BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(row));
                return row+BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(p+4+2*key));
            }
            int Follow(int p)=>p+BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(p));
            int sea=Follow(Field(Follow(12),21)), at=Field(sea,4);
            int x=Field(sea,6), z=Field(sea,7);
            int target=angle==315 ? 0 : 315;
            var turn=file.WithWindDirection(target);
            var turned=new SaveFile(turn,slot);
            var changed=Packed.Inflate(turn,32<<20);
            var wind=turned.ReadWeather();
            Check(wind.Direction?.Degrees==target && wind==(current with { X=wind.X,Z=wind.Z }) &&
                changed.AsSpan(0,x).SequenceEqual(raw.AsSpan(0,x)) && z==x+4 &&
                changed.AsSpan(z+4).SequenceEqual(raw.AsSpan(z+4)) &&
                Packed.Inflate(turned.WithWindDirection(angle),32<<20).SequenceEqual(raw),
                "風向變更應保留天氣與其他位元，改回後須逐位元組一致");
            foreach (int id in new[] {1,2,4})
            {
                byte[] next=file.WithWeather(id);
                var read=new SaveFile(next,slot);
                var copy=(byte[])raw.Clone();
                BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(at,4),id);
                Check(Packed.Inflate(next,32<<20).SequenceEqual(copy) && read.ReadWeather()==(current with { Id=id }) &&
                    Packed.Inflate(read.WithWeather(expected),32<<20).SequenceEqual(raw),"其他資料變動或改回失敗");
            }
            if (slot==7)
            {
                Reject(()=>file.WithWindDirection(90));
                Reject(()=>file.WithWindDirection(-45));
                Reject(()=>file.WithWindDirection(360));
                Reject(()=>file.VerifyWindDirection(turned.WithWeather(2),target));
                Reject(()=>file.VerifyWeather(turned.WithWeather(2),2));
                void BadWind(int field,uint value)
                {
                    var invalid=(byte[])raw.Clone();
                    BinaryPrimitives.WriteUInt32LittleEndian(invalid.AsSpan(field),value);
                    Reject(()=>new SaveFile(Packed.Deflate(invalid),slot).WithWindDirection(45));
                }
                BadWind(x,0);
                BadWind(z,0x7fc00000);
                BadWind(x,BitConverter.SingleToUInt32Bits(-current.X));
                BadWind(Field(sea,5),0x40000000);
                BadWind(at,7);
                var alias=(byte[])raw.Clone();
                int table=sea-BinaryPrimitives.ReadInt32LittleEndian(alias.AsSpan(sea));
                BinaryPrimitives.WriteUInt16LittleEndian(alias.AsSpan(table+4+7*2),checked((ushort)(x-sea)));
                Reject(()=>new SaveFile(Packed.Deflate(alias),slot).WithWindDirection(45));
                // 只在記憶體構造未消退的異常，不能當成實機樣本。
                using var writer=new InventoryWriter(raw);
                int first=Follow(Field(Follow(Field(Follow(12),18)),7))+4;
                int entry=writer.BeginTable(12,4,8);
                writer.Write(1);
                writer.Write(2);
                writer.Point(first,entry);
                var active=new SaveFile(Packed.Deflate(writer.Finish()),slot);
                Check(active.ReadWeather().AbnormalDays==1,"模擬未結束異常");
                Reject(()=>active.WithWindDirection(45));
                Reject(()=>active.WithWeather(2));
                Reject(()=>file.WithWeather(7));
                Reject(()=>file.VerifyWeather(file.WithCoins(file.Coins==1 ? 2 : 1),1));
                BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(at,4),12);
                Reject(()=>new SaveFile(Packed.Deflate(raw),slot).WithWeather(1));
            }
            count++;
        }
        Check(directions.Count==6 && VoyageWeather.Directions.Count==6 && VoyageWeather.Directions.All(d=>
            directions[d.Degrees]==(BitConverter.SingleToUInt32Bits(d.X),BitConverter.SingleToUInt32Bits(d.Z))),
            "六種原生方向必須逐位元相符");
        Console.WriteLine($"通過 {count} 檔晴天、多雲、小雨切換，保留風力、位置、健康、異常與本航次日數。");
        Console.WriteLine("通過六種原生風向、天氣獨立修改、異常與欄位重疊保護。");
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
        static void Check(bool ok,string reason)
        {
            if (!ok) throw new InvalidOperationException("風向介面驗收失敗，"+reason);
        }
        string root=Path.Combine(work,"Wind","GameData");
        string backups=Path.Combine(work,"Wind","Backups");
        foreach (var sub in new[]{"PlayerData","PlayerDataHistory"})
        {
            string dir=Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            foreach (string file in sub=="PlayerData" ? new[]{"6","6.old","7"} : new[]{"0","0.old"})
                File.Copy(Path.Combine(source,sub,file),Path.Combine(dir,file));
        }
        var baseline=SlotSnapshot.Open(root,7);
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
            await owner.ScanAsync(root,7);
            owner.Navigate(0);
            await Idle();
            Check(Command(owner,"調整天氣").IsEnabled && Command(owner,"調整風向").IsEnabled,"天氣與風向獨立入口");
            var peer=new ButtonAutomationPeer(Command(owner,"調整風向"));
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
            var menu=Find<ComboBox>(editor).Single(c=>AutomationProperties.GetName(c)=="目標風向");
            Check(menu.Items.Count==6 && menu.SelectedItem.ToString()!.Contains("75°"),"六個選項與本槽原值");
            menu.SelectedItem=menu.Items.Cast<object>().Single(i=>i.ToString()!.Contains("西北"));
            await Click("預覽變更");
            Check(Find<TextBlock>(editor).Any(t=>t.Text.Contains("75°") && t.Text.Contains("315°") && t.Text.Contains("天氣")) &&
                SlotSnapshot.Open(root,7).Fingerprint==baseline.Fingerprint,"原值、目標、範圍及預覽不改檔");
            await Click("確認寫回");
            var result=editor.Result ?? throw new InvalidOperationException("風向寫回未完成。");
            await Click("完成");
            while (!owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
            new SaveFile(baseline.Data,7).VerifyWindDirection(result.Data,315);
            var restored=result.Restore(result.BackupPath!,backups,
                bytes=>Check(bytes.AsSpan().SequenceEqual(baseline.Data),"還原內容"));
            Check(restored.Fingerprint==baseline.Fingerprint && SlotSnapshot.Open(root,6).Fingerprint==neighbor.Fingerprint,
                "備份還原與相鄰槽對照");
            Console.WriteLine("通過風向介面選擇、預覽、寫回與整槽還原。");
        }
        finally { owner.Close(); }
    }
}
