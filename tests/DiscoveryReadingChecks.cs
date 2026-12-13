using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SailingEra;

internal static class DiscoveryReadingChecks
{
    private static void Check(bool valid,string reason)
    {
        if (!valid) throw new InvalidOperationException("閱讀找線索驗收失敗，"+reason);
    }

    internal static void Run(string source)
    {
        if (Game.Build()!=Game.Supported)
        {
            Console.WriteLine("未執行閱讀找線索驗收，無法核對安裝版本。");
            return;
        }
        var catalog=DiscoveryCatalog.Current;
        Check(catalog.Books.Length==77 && catalog.Books.Count(b=>b.ClueId>0)==74 &&
            catalog.Books.Count(b=>b.DiscoveryId>0)==66 &&
            catalog.Books.Select(b=>b.DiscoveryId).Where(i=>i>0).Distinct().Count()==65 &&
            catalog.Books.All(b=>b.Terms.Length>0 && b.Terms.All(t=>t.Requirements.Length>0)),
            "書、獎勵、線索與發現物應依識別碼連結");
        Check(catalog.DiscoveryMonths(64097).SequenceEqual(new[]{6}) &&
            catalog.DiscoveryMonths(64101).SequenceEqual(new[]{4}) && catalog.DiscoveryMonths(64095).Length==0 &&
            catalog.ActivationHint(64097,[64097],6).Contains("符合本月") &&
            catalog.ActivationHint(64097,[],5).Contains("目前月份不符") &&
            catalog.ActivationHint(64074,[64074],6).Contains("#10034（未見紀錄）"),
            "月份、缺少設定與發現物異號線索");
        byte[] Load(string name)=>File.ReadAllBytes(Path.Combine(source,"PlayerData",name));
        var all=new List<DiscoveryEntry>();
        for (int i=0;i<15;i++)
        {
            var file=new SaveFile(Load(i/2+(i%2==1 ? ".old" : "")),i/2);
            var entries=file.ReadBookEntries();
            Check(entries.Length==77 && entries.All(e=>e.Category=="閱讀找線索" && e.Edit==JournalEdit.None &&
                e.Contact==null && e.Id>0),"只列閱讀狀態，不能改寫線索或好感");
            all.AddRange(entries);
        }
        Check(all.Count==1155 && all.Count(e=>e.State.StartsWith("已讀"))==148 &&
            all.Count(e=>e.ReadingGaps.HasFlag(ReadingGap.Clue))==956 &&
            all.Count(e=>e.ReadingGaps.HasFlag(ReadingGap.Language))==837 &&
            all.Count(e=>e.ReadingGaps.HasFlag(ReadingGap.Skill))==384,"15 檔閱讀狀態與同行固定隊員差距");
        var raw=Load("0");
        var start=new SaveFile(raw,0);
        DiscoveryEntry Book(SaveFile file,int id)=>file.ReadBookEntries().Single(e=>e.Id==id);
        foreach (var book in catalog.Books)
        {
            var readers=BookReader.ForBook(start,book);
            var requirements=book.Terms.SelectMany(t=>t.Requirements).GroupBy(t=>(t.Type,t.Id)).ToArray();
            Check(readers.Length==2 && readers.All(r=>r.Targets.Length==requirements.Length+1 &&
                r.Targets.First() is { Type:0 } language && language.Id==book.Languages.Single() &&
                requirements.All(g=>r.Targets.Single(t=>t.Type==g.Key.Type && t.Id==g.Key.Id).Value==g.Max(t=>t.Value))),
                $"準備閱讀 #{book.Id} 漏列或重複計算門檻");
        }
        // 在記憶體降低兩人的學識，保留原檔。只要一人達到門檻，團隊的差距就應消失。
        var novice=start;
        foreach (var id in new[]{153,131}) novice=new(novice.WithRoleChanges(id,[new(RoleValue.Stat,5,9)]),0);
        var travel=catalog.Books.Single(b=>b.Id==70059);
        Check(Book(novice,travel.Id).ReadingGaps.HasFlag(ReadingGap.Property) &&
            BookReader.ForBook(novice,travel).All(r=>r.Targets.Any(t=>t is { Type:1, Id:5, Value:10, Selectable:true })),
            "學識 9 的隊員應可補至琉球紀行的 10");
        var qualified=new SaveFile(novice.WithRoleChanges(131,[new(RoleValue.Stat,5,10)]),0);
        Check(!Book(qualified,travel.Id).ReadingGaps.HasFlag(ReadingGap.Property) &&
            BookReader.ForBook(qualified,travel).Single(r=>r.Role.Id==153).Targets.Single(t=>t.Type==1 && t.Id==5).Selectable,
            "團隊達標仍可單獨補足另一人");
        var missing=Book(start,70001);
        Check(missing.State=="未讀 · 缺少線索" && missing.ReadingGaps==(ReadingGap.Language|ReadingGap.Clue) &&
            missing.Detail.Contains("里斯本學院") && missing.Detail.Contains("拉丁語") &&
            missing.Detail.Contains("地理 99/2") && missing.Detail.Contains("#61002"),"館藏與技能對照及高值不裁切");
        var learned=new SaveFile(start.WithRoleLanguages([new(start.Hero,[11])]),0);
        Check(Book(learned,70001).ReadingGaps==ReadingGap.Clue && Book(learned,70001).State==missing.State,
            "更改語言不增加線索、不自動讀完書籍");
        var seventh=new SaveFile(Load("7"),7);
        Check(Book(seventh,70023).State=="已讀 · 已有線索" && Book(seventh,70024).State=="未讀 · 已有線索" &&
            Book(seventh,70024).Detail.Contains("身體") && Book(seventh,70059).Detail.Contains("學識") &&
            Book(seventh,70074).Detail.Contains("DLC #2"),"共用線索的兩本書、屬性條件、DLC 提示");
        var fourth=Book(new SaveFile(Load("4"),4),70001);
        Check(fourth.State=="已讀 · 已有線索" && fourth.Detail.Contains("未登錄"),"已讀與登錄分開");
        var fifth=new SaveFile(Load("5"),5);
        var discovery=fifth.ReadDiscoveryJournal().Single(e=>e.Category=="待調查" && e.Id==64097);
        Check(discovery.Detail.Contains("6月") && discovery.Edit==JournalEdit.None,"待調查月份條件");
        // 在記憶體中改造樣本，破壞閱讀旗標、圖鑑對照或鍵值配對。僅閱讀分類應拒絕。
        var data=Packed.Inflate(raw,32<<20);
        int Pointer(int p)=>p+BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Field(int t,int i)=>t+BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(t-
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(t))+4+2*i));
        int college=Pointer(Field(Pointer(12),7));
        int flags=Pointer(Field(college,2)), keys=Pointer(Field(college,1));
        foreach (var (offset,value) in new[]{(flags+4,2),(flags+4,1),(keys+8,70001),(keys,76)})
        {
            var altered=(byte[])data.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(altered.AsSpan(offset),value);
            var broken=new SaveFile(Packed.Deflate(altered),0);
            Check(BridgeWindow.ReadingEntries(broken) is [{ Id:0, Edit:JournalEdit.None, State:"無法查閱" }] &&
                broken.ReadDiscoveryJournal().Any(e=>e.Category=="待調查"),"閱讀旗標、圖鑑或索引異常時保留其他清單");
        }
        // 同一位隊員的技能與語言分開保護。技能等級缺欄和存有 0 會讀出相同數值。
        int Number(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        IEnumerable<int> Rows(int field)
        {
            int vector=Pointer(field);
            return Enumerable.Range(0,Number(vector)).Select(i=>Pointer(vector+4+4*i));
        }
        int role=Rows(Field(Pointer(Field(Pointer(12),19)),1)).Single(t=>Number(Field(t,2))==131);
        int skill=Rows(Field(role,15)).Single(t=>Number(Field(t,0))==116);
        int level=Rows(Field(Pointer(Field(skill,2)),2)).Single(t=>Number(Field(Pointer(Field(t,0)),0))==23);
        var theory=catalog.Books.Single(b=>b.Id==70001);
        BookReader Reader(byte[] bytes)=>BookReader.ForBook(new SaveFile(Packed.Deflate(bytes),0),theory)
            .Single(r=>r.Role.Id==131);
        ReadingTarget Geography(byte[] bytes)=>Reader(bytes).Targets.Single(t=>t is { Type:2,Id:116 });
        static void Put(byte[] bytes,int p,int value)=>BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(p),value);
        var changed=(byte[])data.Clone();
        Put(changed,Field(level,1),0);
        Check(Geography(changed) is { Selectable:true,Value:2 },"明確儲存的技能零值可補至需求");
        Put(changed,Field(level,1),-1);
        Check(!Geography(changed).Selectable && Reader(changed).Targets.Single(t=>t.Type==0).Selectable,
            "負值技能不可選，語言應仍可選");
        // 複製此屬性自己的 vtable，避免同時影響共用者。
        var omitted=data.Concat(new byte[8]).ToArray();
        int originalTable=level-Number(level);
        Check(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(originalTable))==8,"技能等級欄位版型");
        data.AsSpan(originalTable,8).CopyTo(omitted.AsSpan(data.Length));
        Put(omitted,8,omitted.Length-12);
        Put(omitted,level,level-data.Length);
        BinaryPrimitives.WriteUInt16LittleEndian(omitted.AsSpan(data.Length+6),0);
        Check(!Geography(omitted).Selectable,"省略技能值時不應送進預覽");
        var unknown=(byte[])data.Clone();
        Put(unknown,Pointer(Field(role,16))+4,99);
        var limited=Reader(unknown);
        var blocked=limited.Targets.Single(t=>t.Type==0);
        Check(!blocked.Selectable && blocked.Text.Contains("未核對") && !blocked.Text.Contains("沒有可用空位") &&
            !limited.ToString().Contains("語言空位 0") && limited.Targets.Single(t=>t.Type==2 && t.Id==116).Selectable,
            "未知語言不可誤報已滿，應保留其他可用項目");
        Console.WriteLine("通過 15 檔共 1,155 筆書籍閱讀紀錄、語言與技能差距、共用線索、啟用月份與異常保護。");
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
        if (Game.Build()!=Game.Supported)
        {
            Console.WriteLine("未執行閱讀找線索介面驗收，無法核對安裝版本。");
            return;
        }
        string root=Path.Combine(work,"DiscoveryReading","GameData");
        foreach (string name in new[]{"PlayerData/0","PlayerData/0.old","PlayerData/7","PlayerDataHistory/0","PlayerDataHistory/0.old"})
        {
            string target=Path.Combine(root,name);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(source,name),target);
        }
        var baseline=SlotSnapshot.Open(root,0);
        var neighbor=SlotSnapshot.Open(root,7);
        var owner=new BridgeWindow(false,root)
        {
            WindowStartupLocation=WindowStartupLocation.Manual,Left=-12000,Top=-12000,
            Width=960,Height=620,ShowInTaskbar=false,ShowActivated=false
        };
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(40));
        Task Idle()=>owner.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle,timeout.Token).Task;
        owner.Show();
        try
        {
            await owner.ScanAsync(root,0);
            owner.Navigate(9);
            await Idle();
            Find<Button>(owner).Single(b=>b.IsVisible && Equals(b.Content,"發現與任務")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            var menu=Find<ComboBox>(owner).Single(c=>AutomationProperties.GetName(c)=="發現與任務類別");
            foreach (var (filter,expected) in new[]{("缺少線索",74),("缺語言",72),("技能不足",64),("屬性不足",0),("閱讀找線索",77)})
            {
                menu.SelectedItem=filter;
                await Idle();
                Check(owner.Rows!.Items.Count==expected && owner.Rows.Items.Cast<DiscoveryEntry>().All(e=>e.Category=="閱讀找線索"),
                    filter+" 篩選不符");
            }
            owner.Filter!.Text="70001";
            await Idle();
            Check(owner.Rows!.Items.Count==1 && Find<TextBlock>(owner).Any(t=>t.Text.Contains("北非偉大巨岩") &&
                t.Text.Contains("海克力斯之柱") && t.Text.Contains("拉丁語")) &&
                Find<Button>(owner).All(b=>!b.IsVisible || b.Content is not ("標為已讀" or "編輯好感度" or "切換追蹤")),
                "書名、關鍵詞與線索應唯讀且無編輯按鈕");
            Check(SlotSnapshot.Open(root,0).Fingerprint==baseline.Fingerprint &&
                SlotSnapshot.Open(root,7).Fingerprint==neighbor.Fingerprint,"篩選時不得改檔");
            Console.WriteLine("通過閱讀找線索介面分類、四種缺口篩選、搜尋與唯讀保護。");
        }
        finally { owner.Close(); }
    }
}
