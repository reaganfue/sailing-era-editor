using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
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

internal static class ShipNameChecks
{
    private const string LongName="南十字星遠航號";

    private static void Check(bool valid,string reason)
    {
        if (!valid) throw new InvalidOperationException("船名驗收失敗，"+reason);
    }

    private static void Reject(Action action,string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截船名異常，"+reason);
    }

    private static int Number(byte[] data,int at)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at));
    private static long GuidAt(byte[] data,int at)=>BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(at));
    private static void Put(byte[] data,int at,int value)=>BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at),value);

    // 獨立沿現役與寄放清單找出原表第 3 欄。不能依船型、名稱或檔尾的自述欄位選船。
    private static (int Field,int Boundary) Locate(byte[] data,long guid)
    {
        int Follow(int p)=>p+Number(data,p);
        int Field(int row,int i)=>row+BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(row-Number(data,row)+4+2*i));
        int Child(int row,int i)=>Follow(Field(row,i));
        IEnumerable<int> Rows(int row,int i)
        {
            int at=Child(row,i);
            return Enumerable.Range(0,Number(data,at)).Select(j=>Follow(at+4+4*j));
        }
        int root=Follow(12);
        var active=Rows(Child(Child(Child(root,18),0),0),2);
        var reserve=Rows(Child(root,29),1).SelectMany(port=>Rows(Child(port,4),1));
        int ship=active.Concat(reserve).Single(t=>GuidAt(data,Field(t,1))==guid);
        int name=Child(ship,3);
        return (Field(ship,3),name<Child(ship,0) ? name : Number(data,name-12));
    }

    private static byte[] Rename(byte[] source,int slot,long guid,string name)
    {
        var file=new SaveFile(source,slot);
        file.ValidateShipName(guid,name);
        byte[] bytes=file.WithShipName(guid,name);
        file.VerifyShipName(bytes,guid,name);
        var read=new SaveFile(bytes,slot);
        var expected=Packed.Inflate(source,32<<20);
        var actual=Packed.Inflate(bytes,32<<20);
        var (field,boundary)=Locate(expected,guid);
        int address=field+Number(actual,field);
        var text=Encoding.UTF8.GetBytes(name);
        Check(address==expected.Length+16 && Number(actual,address-16)==field && Number(actual,address-12)==boundary &&
            GuidAt(actual,address-8)==guid && Number(actual,address)==text.Length &&
            actual.AsSpan(address+4,text.Length).SequenceEqual(text) && actual[address+4+text.Length]==0,
            "新字串的來源欄位、原船名邊界、識別碼、UTF-8 內容或結尾");
        Put(expected,8,actual.Length-12);
        Put(expected,field,address-field);
        Check(actual.AsSpan(0,expected.Length).SequenceEqual(expected),"原檔長度與指定船名指標以外的資料改動");
        Check(read.ReadFleet().Select(s=>(s.Guid,s.ShipId,s.Name)).SequenceEqual(
            file.ReadFleet().Select(s=>(s.Guid,s.ShipId,s.Guid==guid ? name : s.Name))) &&
            read.ReadShipReserves().SequenceEqual(file.ReadShipReserves().Select(s=>s.Guid==guid ? s with { Name=name } : s)) &&
            ReferenceEquals(bytes,read.WithShipName(guid,name)),"船序、船型、港口、水手或重複改名");
        return bytes;
    }

    internal static void Run(string source)
    {
        byte[] Load(int slot,bool old=false)=>File.ReadAllBytes(Path.Combine(source,"PlayerData",slot+(old ? ".old" : "")));
        int active=0,stored=0,longest=0;
        for (int j=0;j<15;j++)
        {
            var sample=new SaveFile(Load(j/2,j%2==1),j/2);
            var ships=sample.ReadFleet();
            var reserves=sample.ReadShipReserves();
            active+=ships.Length;
            stored+=reserves.Length;
            foreach (string name in ships.Select(s=>s.Name).Concat(reserves.Select(s=>s.Name)))
                longest=Math.Max(longest,Encoding.UTF8.GetByteCount(name));
        }
        Check(active==57 && stored==12 && longest==SaveFile.ShipNameByteLimit &&
            Encoding.UTF8.GetByteCount(LongName)==longest,"15 檔現役、寄放船與原生名稱長度");
        var original=Load(0);
        var zero=new SaveFile(original,0);
        var fleet=zero.ReadFleet();
        long guid=fleet[2].Guid;
        Check(fleet[2].ShipId==fleet[3].ShipId && fleet[2].Name==fleet[3].Name && guid!=fleet[3].Guid &&
            ReferenceEquals(original,zero.WithShipName(guid,fleet[2].Name)),"同名同型及名稱未變時保留原檔");
        foreach (string name in new[]{"","　"," 帆","帆 ","海\0風","海\t風","海\n風","\u200B","\u0301","\uD800",
            "\uFFFD","海\u2028風",LongName+"A",new string('a',SaveFile.ShipNameByteLimit+1)})
            Reject(()=>zero.ValidateShipName(guid,name),"空白、控制字元、無效文字或超過長度");
        Reject(()=>zero.WithShipName(guid,LongName+"A"),"繞過輸入檢查");
        Reject(()=>zero.WithShipName(long.MaxValue,"帆"),"未知船隻");
        Reject(()=>zero.ValidateShipName(fleet[2].Cabins[0].Guid,"帆"),"艙室識別碼");
        var shortName=Rename(original,0,guid,"帆");
        var longName=Rename(shortName,0,guid,LongName);
        Reject(()=>zero.VerifyShipName(shortName,fleet[3].Guid,"帆"),"同型另一艘船");
        Reject(()=>zero.VerifyShipName(shortName,guid,"雲"),"非預覽名稱");
        // 重新取回同名後，再交換兩艘同型船的位置，識別碼須仍指向各自的實例。
        var duplicate=Rename(longName,0,guid,fleet[3].Name);
        var swapped=new SaveFile(duplicate,0).WithFleetOrder(guid,fleet[3].Guid);
        var ordered=new SaveFile(Rename(swapped,0,guid,"航海 01"),0).ReadFleet();
        Check(ordered[3].Guid==guid && ordered[3].Name=="航海 01" && ordered[2].Name==fleet[3].Name,
            "重名後交換船序再改名");
        Check(FleetCatalog.Types.Values.Count(t=>t.HasFixedName)==28 && fleet[0].Type.HasFixedName,
            "特殊船與獨特船的固定船名範圍");
        Reject(()=>zero.WithShipName(fleet[0].Guid,"海岬"),"獨特船旗艦自訂船名");
        Reject(()=>zero.WithShipModelName(guid),"普通船不能透過固定船名入口被覆蓋");
        var flag=Rename(original,0,guid,LongName);
        var refit=new SaveFile(flag,0).WithShipChanges(guid,190,new Dictionary<long,int>());
        var enlarged=new SaveFile(refit,0).ReadFleet()[2];
        Check(enlarged.Guid==guid && enlarged.Name==enlarged.Type.Name && enlarged.ShipId==190 &&
            enlarged.Cabins.Length>fleet[2].Cabins.Length &&
            enlarged.Cabins.Select(c=>c.Id).SequenceEqual(enlarged.Type.CabinIds) &&
            !fleet[2].Cabins.Select(c=>c.Guid).Intersect(enlarged.Cabins.Select(c=>c.Guid)).Any(),
            "擴艙換型後同步船名、保留船隻識別碼並重建艙室");
        Rename(refit,0,enlarged.Guid,"星");

        var fifth=Load(5);
        var parked=new SaveFile(fifth,5).ReadShipReserves();
        Check(parked.Length==2 && parked[0].ShipId==parked[1].ShipId && parked[0].Name==parked[1].Name &&
            parked[0].Guid!=parked[1].Guid,"寄放同型同名樣本");
        var reserve=Rename(fifth,5,parked[1].Guid,LongName);
        Rename(reserve,5,parked[1].Guid,"潮");
        var fourth=Load(4);
        var normal=new SaveFile(fourth,4).ReadFleet()[0];
        var custom=new SaveFile(Rename(fourth,4,normal.Guid,"南辰"),4);
        var repairedFleet=new SaveFile(custom.WithFleetRepair(),4);
        Check(normal.Flagship && repairedFleet.ReadFleet()[0].Name=="南辰" &&
            repairedFleet.ReadFleet().All(s=>s.PlanRepair().Length==0),"普通旗艦自訂名稱在全隊維修後保留");
        var hurt=new SaveFile(fourth,4).ReadShipReserves().Single();
        var renamed=new SaveFile(Rename(fourth,4,hurt.Guid,"海岬"),4);
        var repaired=renamed.WithShipReserve(hurt with { Name="海岬" },true,true);
        Check(new SaveFile(repaired,4).ReadShipReserves().Single()==(hurt.Plan(true,true) with { Name="海岬" }),
            "寄放船修復與航行日歸零");
        var seventh=Load(7);
        var sea=new SaveFile(seventh,7);
        var crew=sea.ReadShipReserves().Single(s=>s.Crew==175);
        foreach (var locked in sea.ReadFleet().Select(s=>s.Guid).Append(crew.Guid))
        {
            Reject(()=>sea.ValidateShipName(locked,"海風"),"特殊船手動改名驗證");
            Reject(()=>sea.WithShipName(locked,"海風"),"直接覆寫特殊船船名");
            var synced=sea.WithShipModelName(locked);
            sea.VerifyShipModelName(synced,locked);
            Check(ReferenceEquals(synced,new SaveFile(synced,7).WithShipModelName(locked)),"固定船名重複同步");
        }
        var dock=sea.WithShipModelName(crew.Guid);
        var underway=new SaveFile(dock,7).WithShipModelName(sea.ReadFleet()[0].Guid);
        var damaged=new SaveFile(underway,7);
        var fixedFleet=new SaveFile(damaged.WithFleetRepair(),7);
        Check(fixedFleet.ReadFleet()[0].Name==sea.ReadFleet()[0].Type.Name && fixedFleet.ReadFleet().All(s=>s.PlanRepair().Length==0) &&
            fixedFleet.ReadShipReserves().Single(s=>s.Guid==crew.Guid)==(crew with { Name=FleetCatalog.Types[crew.ShipId].Name }),
            "全艦隊修復保留現役名稱及寄放船的 175 名水手");

        foreach (var (bytes,slot,id) in new[]{(longName,0,guid),(reserve,5,parked[1].Guid)})
        {
            var data=Packed.Inflate(bytes,32<<20);
            int field=Locate(data,id).Field, at=field+Number(data,field);
            foreach (var (offset,value) in new[]{(at-16,field+4),(at-12,field),(at-8,0),(at+4+longest,1)})
            {
                var copy=(byte[])data.Clone();
                Put(copy,offset,value);
                var bad=new SaveFile(Packed.Deflate(copy),slot);
                Reject(()=>bad.ReadShipReserves(),"錯接船名指標、原始邊界、識別碼或缺少結尾");
                Reject(()=>bad.WithShipName(id,"海風"),"錯接船名後再次覆寫");
            }
        }
        Console.WriteLine("通過 15 檔 69 艘船名、同名對照、長短改名、船序、換型、修復與異常指標保護。");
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
        string root=Path.Combine(work,"ShipName","GameData");
        foreach (string name in new[]{"PlayerData/0","PlayerData/0.old","PlayerData/5","PlayerData/5.old",
            "PlayerData/4","PlayerData/4.old","PlayerData/7",
            "PlayerDataHistory/0","PlayerDataHistory/0.old"})
        {
            string path=Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(Path.Combine(source,name),path);
        }
        var owner=new BridgeWindow(false,root)
        {
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,
            Width=960,Height=620,ShowActivated=false,ShowInTaskbar=false
        };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle,timeout.Token).Task;
        Button Command(Window w,string title)=>Find<Button>(w).Single(b=>b.IsVisible && Equals(b.Content,title));
        bool Shows(Window w,string value)=>Find<TextBlock>(w).Any(t=>t.IsVisible && t.Text.Contains(value));
        TextBox Input(Window w)=>Find<TextBox>(w).Single(c=>c.IsVisible && AutomationProperties.GetName(c)=="船名");
        async Task<BridgeWindow.SaveEditor> Open(Window parent,string title)
        {
            await Idle();
            var button=Command(parent,title);
            Check(button.IsEnabled,title+" 停用");
            var peer=new ButtonAutomationPeer(button);
            ((IInvokeProvider)peer.GetPattern(PatternInterface.Invoke)).Invoke();
            BridgeWindow.SaveEditor? Editor()=>owner.OwnedWindows.OfType<BridgeWindow.SaveEditor>()
                .SingleOrDefault(w=>w.IsVisible && w.Title==title);
            while (Editor()==null) await Task.Delay(20,timeout.Token);
            await Idle();
            return Editor()!;
        }
        async Task<BridgeWindow.SaveEditor> RenameDialog(bool reserve,long guid)
        {
            if (!reserve) return await Open(owner,"修改船名");
            var yard=await Open(owner,"港口船務");
            var list=Find<ComboBox>(yard).Single(c=>c.IsVisible && AutomationProperties.GetName(c)=="港口存船");
            list.SelectedItem=list.Items.Cast<string>().Single(s=>s.Contains(guid.ToString()));
            await Idle();
            var dialog=await Open(yard,"修改船名");
            Check(!yard.IsVisible,"開啟寄放船改名後仍保留原港口船務視窗");
            return dialog;
        }
        async Task Click(BridgeWindow.SaveEditor dialog,string label)
        {
            var button=Command(dialog,label);
            Check(button.IsEnabled,label+" 停用");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            while (dialog.IsVisible && !dialog.IsEnabled) await Task.Delay(20,timeout.Token);
            await Idle();
            while (!dialog.IsVisible && !owner.SlotChoice.IsEnabled) await Task.Delay(20,timeout.Token);
        }
        owner.Show();
        try
        {
            foreach (int slot in new[]{0,5})
            {
                var before=SlotSnapshot.Open(root,slot);
                var other=SlotSnapshot.Open(root,5-slot);
                var file=new SaveFile(before.Data,slot);
                bool reserve=slot==5;
                await owner.ScanAsync(root,slot);
                owner.Navigate(6);
                if (!reserve) owner.Ships!.SelectedIndex=2;
                var (guid,original)=reserve ? file.ReadShipReserves().Select(s=>(s.Guid,s.Name)).ElementAt(1) :
                    file.ReadFleet().Select(s=>(s.Guid,s.Name)).ElementAt(2);
                string next=reserve ? "潮" : LongName;
                var editor=await RenameDialog(reserve,guid);
                Check(Input(editor).Text==original && Shows(editor,guid.ToString()) &&
                    Shows(editor,reserve ? "寄放在" : "現役僚艦"),"改名入口所選船名、位置和識別碼");
                await Click(editor,"預覽變更");
                Check(Shows(editor,"不需寫入或備份"),"原名重試");
                Input(editor).Text=LongName+"A";
                await Click(editor,"預覽變更");
                Check(Shows(editor,"22 / 21") && Shows(editor,"限 21") && editor.Result==null,"超長名稱應顯示位元組數並停止");
                Input(editor).Text=next;
                await Click(editor,"預覽變更");
                Check(Shows(editor,original+" → "+next) && Shows(editor,guid.ToString()) &&
                    SlotSnapshot.Open(root,slot).Fingerprint==before.Fingerprint,"改名預覽或磁碟變動");
                await Click(editor,"返回編輯");
                await Click(editor,"取消");
                Check(!before.BackupRecords().Any() && SlotSnapshot.Open(root,slot).Fingerprint==before.Fingerprint,
                    "預覽或取消時不應寫入或備份");
                editor=await RenameDialog(reserve,guid);
                Input(editor).Text=next;
                await Click(editor,"預覽變更");
                await Click(editor,"確認寫回");
                string backup=editor.Result?.BackupPath ?? throw new InvalidDataException("改名未備份");
                await Click(editor,"完成");
                var disk=SlotSnapshot.Open(root,slot);
                file.VerifyShipName(disk.Data,guid,next);
                Check(owner.SelectedSlot==slot && (reserve || owner.Ships!.SelectedIndex==2) &&
                    SlotSnapshot.Open(root,5-slot).Fingerprint==other.Fingerprint,"寫回後選取、共用索引及相鄰槽");
                var restore=await RenameDialog(reserve,guid);
                Check(Input(restore).Text==next,"重新開啟仍是舊船名");
                await restore.PreviewAsync(backup);
                await Click(restore,"確認還原整槽");
                await Click(restore,"完成");
                Check(SlotSnapshot.Open(root,slot).Fingerprint==before.Fingerprint &&
                    SlotSnapshot.Open(root,5-slot).Fingerprint==other.Fingerprint,"船名整槽還原或其他槽變動");
            }
            Console.WriteLine("通過現役及寄放同名船的選取、長度限制、預覽、取消、寫回與備份還原。");
            foreach (int slot in new[]{4,0,7})
            {
                var before=SlotSnapshot.Open(root,slot);
                var neighbor=SlotSnapshot.Open(root,5);
                var file=new SaveFile(before.Data,slot);
                var flag=file.ReadFleet()[0];
                await owner.ScanAsync(root,slot);
                owner.Navigate(6);
                owner.Ships!.SelectedIndex=0;
                await Idle();
                bool fixedName=slot!=4;
                string action=fixedName ? "同步船型名稱" : "修改旗艦名稱";
                string expected=fixedName ? flag.Type.Name : "海岬";
                Check(flag.Type.HasFixedName==fixedName && flag.Flagship,"旗艦船名測例類別不符");
                var editor=await Open(owner,action);
                if (fixedName)
                    Check(!Find<TextBox>(editor).Any(b=>b.IsVisible && !b.IsReadOnly) && Shows(editor,flag.Type.Category),
                        "特殊船或獨特船不應出現手動輸入欄");
                else Input(editor).Text=expected;
                await Click(editor,"預覽變更");
                Check(Shows(editor,$"船名　{flag.Name} → {expected}") && before.Fingerprint==SlotSnapshot.Open(root,slot).Fingerprint,
                    "旗艦修改預覽與原始檔案");
                await Click(editor,"確認寫回");
                var written=editor.Result ?? throw new InvalidDataException("旗艦改名未寫回");
                var previous=owner.Ships;
                await Click(editor,"完成");
                while (!owner.SlotChoice.IsEnabled || owner.Ships==previous) await Task.Delay(20,timeout.Token);
                await Idle();
                owner.UpdateLayout();
                if (fixedName) file.VerifyShipModelName(written.Data,flag.Guid);
                else file.VerifyShipName(written.Data,flag.Guid,expected);
                Check(new SaveFile(written.Data,slot).ReadFleet()[0].Name==expected &&
                    Command(owner,action).IsEnabled!=fixedName,"船名重讀與固定名稱停用");
                if (slot==7)
                {
                    var yard=await Open(owner,"港口船務");
                    var list=Find<ComboBox>(yard).Single(c=>AutomationProperties.GetName(c)=="港口存船");
                    foreach (var stored in file.ReadShipReserves())
                    {
                        list.SelectedItem=list.Items.Cast<string>().Single(s=>s.Contains(stored.Guid.ToString()));
                        await Idle();
                        Check(Command(yard,stored.ShipId==193 ? "同步船型名稱" : "修改船名").IsEnabled,
                            "港口寄放船切換時未重查改名條件");
                    }
                    await Click(yard,"取消");
                }
                var restored=written.Restore(written.BackupPath!,written.BackupRoot,
                    bytes=>Check(bytes.AsSpan().SequenceEqual(before.Data),"原旗艦名稱未還原"));
                Check(restored.Fingerprint==before.Fingerprint && SlotSnapshot.Open(root,5).Fingerprint==neighbor.Fingerprint,
                    "旗艦改名還原或相鄰槽不符");
            }
            Console.WriteLine("通過一般旗艦自訂名稱、獨特船與特殊船固定名稱同步、寄放切換、預覽寫回及整組還原。");
        }
        finally { owner.Close(); }
    }
}
