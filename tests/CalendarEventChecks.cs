using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace SailingEra;

internal static class CalendarEventChecks
{
    internal static void Run(string root)
    {
        void Check(bool ok,string reason)
        {
            if (!ok) throw new InvalidOperationException("日曆事件驗收失敗，"+reason);
        }
        byte[] Bytes(string name)=>File.ReadAllBytes(Path.Combine(root,"PlayerData",name));
        var zero=new SaveFile(Bytes("0"),0);
        var titles=zero.ReadCalendarEventTitles();
        var months=CalendarEventCatalog.Seasons;
        if (Game.Build()!=Game.Supported)
        {
            Check(titles.Count==0 && months.Length==0 && zero.ReadCalendar().Events==212,
                "無相符資源時仍需保留日期與原始事件統計");
            Console.WriteLine("未執行本機事件動作、條件及月份驗收，需相符遊戲版本。");
            return;
        }
        int rows=0,groups=0,flags=0;
        var ids=new HashSet<int>();
        foreach (var name in Enumerable.Range(0,8).SelectMany(i=>i==7 ? new[] { "7" } : new[] { $"{i}",$"{i}.old" }))
        {
            var file=new SaveFile(Bytes(name),name[0]-'0');
            var clock=file.ReadCalendar(out var activities);
            var catalog=file.ReadCalendarEventTitles();
            Check(catalog.Count==clock.Events && activities.Where(a=>!a.IsTask).All(a=>catalog.ContainsKey(a.Id)),
                "事件標題未對應當局清單");
            foreach (var activity in activities.Where(a=>!a.IsTask))
            {
                ids.Add(activity.Id);
                var label=catalog[activity.Id];
                var counts=Regex.Match(activity.State,@"(\d+) 組條件 · 標記 (\d+)/(\d+)");
                int n=Regex.Matches(label.Detail,@"第 \d+ 組").Count;
                int bits=Regex.Matches(label.Detail,@"\[[01]\]").Count;
                int on=Regex.Matches(label.Detail,@"\[1\]").Count;
                Check(counts.Success && counts.Groups[1].Value==n.ToString() && counts.Groups[2].Value==on.ToString() &&
                    counts.Groups[3].Value==bits.ToString() && !label.Detail.Contains("條件類型 #") &&
                    !label.Detail.Contains("[color=") && label.Detail.Contains("不能據此判定") &&
                    (activity.Id==1 || label.Name.StartsWith("對話 #") && label.Detail.StartsWith("對話開場")),
                    $"事件 #{activity.Id} 條件、標記或動作不符");
                rows++;
                groups+=n;
                flags+=bits;
            }
        }
        Check((rows,groups,flags,ids.Count)==(3118,3891,12687,215),"原生事件與條件覆蓋率");
        Check(titles[1].Name=="移除議會任務 #131" && titles[52007].Name.Contains("威廉") &&
            titles[52007].Detail.Contains("主角身分 安德魯") && titles[54011].Name.Contains("#5400901") &&
            titles[55915].Detail.Contains("漢堡（111 / 99 / 1）") && titles[55917].Detail.Contains("但澤（120 / 99 / 1）"),
            "錯把事件尾碼當作對話 ID 或混用主角、港口");
        Check(months.Length==16 && months.Select(s=>s.Id).Distinct().Count()==15 &&
            months.All(s=>!ids.Contains(s.Id) && s.Category=="資料表備查" && s.First>=1 && s.Last<=12 && s.First<=s.Last),
            "月份備查與本局事件混用");
        var auction=months.Single(s=>s.Id==55028);
        var aurora=months.Where(s=>s.Id==109801).OrderBy(s=>s.First).ToArray();
        Check(auction.Name.Contains("阿姆斯特丹") && auction.Name.Contains("商業行會") && auction is {First:11,Last:11} &&
            months.Single(s=>s.Id==45609) is {First:3,Last:3} && months.Single(s=>s.Id==35101).Name.Contains("造船廠") &&
            months.Single(s=>s.Id==35201).Name.Contains("茶館") && months.Single(s=>s.Id==107803).Name.Contains("堺港") &&
            aurora is [{First:1,Last:3},{First:6,Last:9}] && aurora.All(s=>s.Name.Contains("極光")) &&
            aurora[0].Eve(new DateOnly(1453,4,1))==new DateOnly(1453,12,31) &&
            aurora[1].Eve(new DateOnly(1453,4,1))==new DateOnly(1453,5,31),"月份去重、兩段期間、跨年與設施");

        // 以實際存檔標記對照，改動僅發生於記憶體。未知、重複或條件數不符時不可套上其他事件說明。
        var data=Packed.Inflate(Bytes("0"),32<<20);
        int Read(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Follow(int p)=>p+Read(p);
        int Field(int t,int i)=>t+BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(t-Read(t)+4+2*i));
        int Child(int t,int i)=>Follow(Field(t,i));
        void Set(int p,int value)=>BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(p),value);
        SaveFile ReadChanged()=>new(Packed.Deflate(data),0);
        int list=Child(Child(Follow(12),23),1);
        int row=Enumerable.Range(1,Read(list)).Select(i=>Follow(list+4*i)).Single(t=>Read(Field(t,0))==52007);
        int flag=Child(Follow(Child(row,1)+4),0);
        data[flag+4]=1;
        Check(ReadChanged().ReadCalendarEventTitles()[52007].Detail.Contains("[1] 主角身分"),"忽略本槽標記");
        Set(flag,2);
        var shortGroup=ReadChanged().ReadCalendarEventTitles();
        Check(shortGroup.Count==211 && !shortGroup.ContainsKey(52007) && shortGroup[54011]==titles[54011],
            "條件長度不符時影響其他事件");
        Set(flag,3);
        Set(Field(row,0),int.MaxValue);
        var unknown=ReadChanged();
        Check(unknown.ReadCalendarEventTitles().Count==211 && unknown.ReadCalendar().Events==212,"未核對 ID 妨礙日期查閱");
        Set(Field(row,0),1);
        Check(!ReadChanged().ReadCalendarEventTitles().ContainsKey(1),"重複事件 ID 誤用標題");

        // 使用通過驗證的本機資源在記憶體製造表鍵失配及越界，不影響共用快取及玩家存檔。
        Check(CalendarEventCatalog.TryRead([])==null,"空資源未保護");
        data=ShipImages.ReadTextAssets();
        int table=Child(Follow(1650624),0);
        int first=Follow(table+4);
        int key=Follow(Child(first,1)+4);
        data[key+4]^=1;
        Check(CalendarEventCatalog.TryRead(data)==null,"缺少事件條件鍵仍套用名稱");
        data[key+4]^=1;
        Set(table+4,int.MaxValue);
        Check(CalendarEventCatalog.TryRead(data)==null && zero.ReadCalendarEventTitles()[52007]==titles[52007] &&
            zero.ReadCalendar().Events==212,"資料表指標越界拖垮日曆或污染快取");
        Console.WriteLine($"通過 {ids.Count} 項事件用途、{rows} 筆存檔事件、{groups} 組條件及 {flags} 個標記，另驗證 15 項事件的 16 段月份備查。");
    }
}
