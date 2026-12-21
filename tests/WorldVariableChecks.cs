using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class WorldVariableChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("世界變數驗收失敗，"+reason);
    }

    // 直接按隔離樣本的原始表位置取對照，所有異常都在記憶體內建立。
    internal sealed class Sample(string root,int slot)
    {
        internal readonly byte[] Bytes=Packed.Inflate(File.ReadAllBytes(Path.Combine(root,"PlayerData",slot.ToString())),32<<20);
        internal int Read(int p)=>BinaryPrimitives.ReadInt32LittleEndian(Bytes.AsSpan(p));
        internal void Set(int p,int value)=>BinaryPrimitives.WriteInt32LittleEndian(Bytes.AsSpan(p),value);
        internal int Follow(int p)=>p+Read(p);
        internal int Field(int row,int i)=>row+BinaryPrimitives.ReadUInt16LittleEndian(Bytes.AsSpan(row-Read(row)+4+2*i));
        internal int Child(int row,int i)=>Follow(Field(row,i));
        internal int Table(int i)=>Child(Follow(12),i);
        internal int Row(int parent,int col,int id)
        {
            int list=Child(parent,col);
            return Enumerable.Range(1,Read(list)).Select(i=>Follow(list+i*4)).Single(t=>Read(Field(t,0))==id);
        }
        internal SaveFile FileCopy()=>new(Packed.Deflate(Bytes),slot);
    }

    internal static void Roster(string root)
    {
        var source=new Sample(root,0);
        var c=new WorldCatalog(source.FileCopy(),RoleNames.Hero);
        bool Has(string code,string label,int value)=>c.Variables.Any(v=>v.Code==code && v.Id==131 &&
            v.Name.Contains(label) && v.Original==value && v.Owner.Contains("納賽爾") && v.Source.Contains("根欄 19"));
        Check(Has("V06","阿拉伯語",15),"R05.a 第 0 槽納賽爾缺語言原值");
        Check(Has("V07","地理",1) && Has("V07","觀察",99) &&
            c.Variables.Any(v=>v.Id==153 && v.Code=="V07" && v.Name.Contains("地理") && v.Original==99),
            "R05.a 技能未按角色和屬性 23 分列");
        Console.WriteLine("R05.a 通過個人語言、地理、觀察與另一隊員對照。");
    }

    internal static void Readers(string root)
    {
        var books=new Sample(root,0).FileCopy().ReadBookEntries();
        string description=books.Single(b=>b.Id==70001).Detail;
        string? line=description.Split('\n').SingleOrDefault(l=>l.StartsWith("納賽爾 #131"));
        Check(line!=null && line.Contains("缺拉丁語") && line.Contains("地理 1/2") &&
            line.Contains("觀察 99/1") && line.Split("地理").Length==2,
            "R05.b 應列同一位閱讀者的語言與關鍵詞，不以團隊最高值代替");
        Check(books.Single(b=>b.Id==70059).Detail.Contains("逐人核對"),"R05.b 另一館藏未列單人條件");
        var book=new ReadingBook(0,"對照","", [11],[new("門檻",[new(2,116,2)])],0,0,0);
        WorldMember Member(int id,bool team,int level,int language)=>new(
            new(id,"同名",1,[],[],[new(116,"地理",level,null)]),new(id,team,[language]));
        Check(Member(1,true,1,11).Reading(book).Contains("尚缺條件") &&
            Member(2,true,2,15).Reading(book).Contains("尚缺條件") &&
            Member(3,false,2,11).Reading(book).Contains("未同行") &&
            Member(4,true,2,11).Reading(book).Contains("門檻符合"),"不同人、離隊與單人門檻誤判");
        Console.WriteLine("R05.b 通過書籍單人門檻、同項取高與另一館藏對照。");
    }

    internal static void Places(string root)
    {
        var sample=new Sample(root,4);
        var c=new WorldCatalog(sample.FileCopy(),RoleNames.Hero);
        int total=sample.Read(sample.Field(sample.Table(25),3));
        Check(c.Variables.Any(v=>v.Code=="V09" && v.Name=="累計遊戲日" && v.Original==total),
            "R05.c 遺漏世界日期或累計日原值");
        Check(c.Variables.Any(v=>v.Code=="V10" && v.Name=="目前所在港" && v.Original==sample.FileCopy().Port),
            "R05.c 目前港未按本槽讀取");
        var visits=c.Variables.Where(v=>v.Code=="V10" && v.Name=="地點紀錄").ToDictionary(v=>v.Id);
        Check(visits[267].Purpose.Contains("酒館") && !visits[2671].Purpose.Contains("酒館") &&
            visits[2671].Purpose.Contains("未核對") && visits[129].Purpose.Contains("港區 #3") &&
            visits[129].Purpose.Contains("出港海域 #5"),"R05.c 同名港、缺圖鑑與出港海域");
        Check(visits[266].Purpose.Contains("#52302") && !visits[266].Purpose.Contains("交易所"),
            "R05.c 補給港必須保留港口事件，不可借商港服務");
        Check(visits.Values.Count(v=>v.Purpose.Contains("#108001"))==5,"R05.c 多港共用事件被覆蓋");
        Console.WriteLine("R05.c 通過日期、同名港、補給港與五港同事件。");
    }

    internal static void Persons(string root)
    {
        var c=new WorldCatalog(new Sample(root,0).FileCopy(),RoleNames.Hero);
        Check(c.Scanned.GetValueOrDefault("角色設定")==2598,"R05.query.person 未收錄同版角色表");
        Check(c.Scanned.GetValueOrDefault("固定夥伴")==32 && c.Scanned.GetValueOrDefault("主角路線")==5,
            "不能只列已入隊者，也不能把所有船員都歸為固定夥伴");
        var people=DiscoveryCatalog.Current.Locations.People;
        Check(c.PeopleForDisplay(new Dictionary<int,WorldPerson>()).Any(p=>p.Id==131 && p.Name=="納賽爾"),
            "缺角色設定時未保留持有名冊");
        Check(people[120] is {Name:"安德莉亞",Companion:true,Ports:[107]} && !c.Members.ContainsKey(120) &&
            people[316] is {Name:"安德莉亞",Companion:false,Ports:[227]} && people[155].Dlc==2 &&
            people.Values.Count(p=>p.Name=="")==27,"R05.e 角色 #120 應由港口 NPC #1200101 指向 #107，不能連到 #227");
        Check(c.Places[129].Purpose.Contains("出港海域 #5（西地中海）"),
            "出港海域尚無中文名");
        Check(DiscoveryCatalog.Current.Locations.Encounters[120].Any(s=>s.Contains("加萊 #107") &&
            s.Contains("#1200101") && s.Contains("角色獎勵 12001021") && s.Contains("12001061")),
            "相遇及五線對話來源未保留");
        Console.WriteLine("R05.query.person 通過人物分母、固定夥伴與主角路線。");
    }

    internal static void Incomplete(string root)
    {
        var s=new Sample(root,0);
        IEnumerable<int> Rows(int row,int col)
        {
            int list=s.Child(row,col);
            return Enumerable.Range(1,s.Read(list)).Select(i=>s.Follow(list+4*i));
        }
        int owner=Rows(s.Table(19),1).Single(r=>s.Read(s.Field(r,2))==131);
        int skill=s.Row(owner,15,116);
        int level=Rows(s.Child(skill,2),2).Single(t=>s.Read(s.Field(s.Child(t,0),0))==23);
        s.Set(s.Field(level,1),0);
        var zero=new WorldCatalog(s.FileCopy(),RoleNames.Hero);
        var bytes=s.Bytes.Concat(new byte[8]).ToArray();
        s.Bytes.AsSpan(level-s.Read(level),8).CopyTo(bytes.AsSpan(s.Bytes.Length));
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8),bytes.Length-12);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(level),level-s.Bytes.Length);
        bytes.AsSpan(s.Bytes.Length+6,2).Clear();
        var absent=new WorldCatalog(new SaveFile(Packed.Deflate(bytes),0),RoleNames.Hero);
        long? Value(WorldCatalog c)=>c.Variables.Single(v=>v.Code=="V07" && v.Id==131 && v.Field==116).Original;
        var partial=new ReadingBook(0,"缺項","",[15],[new("已知",[new(2,113,1)]),new("缺鍵",[])],0,0,0);
        bool incomplete=zero.Members[131].Reading(partial).Contains("未核對");
        Check(Value(zero)==0 && Value(absent)==null && incomplete,
            $"R05.f 明零 {Value(zero)}、省略 {Value(absent)}、部分缺鍵已警示 {incomplete}");
    }

    internal static void CalendarIsolation(string root)
    {
        var sample=new Sample(root,0);
        int row=sample.Row(sample.Table(23),1,52007);
        sample.Bytes[sample.Child(sample.Follow(sample.Child(row,1)+4),0)+4]=2;
        var c=new WorldCatalog(sample.FileCopy(),RoleNames.Hero);
        var sea=new Sample(root,7);
        Check(sea.Field(sea.Table(3),0)==sea.Table(3),"海上當港欄對照不符");
        var v=new WorldCatalog(sea.FileCopy(),RoleNames.Hero).Variables.Single(v=>v.Name=="目前所在港");
        Check(c.Scanned["一般事件"]==null && c.Scanned["任務期限"]!=null && v.Original==null,
            $"R05.g 事件拒讀連帶影響期限 {c.Scanned["任務期限"]} 或當港省略混為 {v.Original}");
    }

    internal static void Position(string root)
    {
        var file=new Sample(root,7).FileCopy();
        var sea=new WorldCatalog(file,RoleNames.Hero);
        var ship=file.ReadAnchorage();
        var harbor=new WorldCatalog(new Sample(root,0).FileCopy(),RoleNames.Hero);
        Check(sea.Variables.Any(v=>v.Name=="存檔海域" && v.Purpose.Contains("E129,N32")) &&
            !harbor.Variables.Any(v=>v.Name=="存檔海域" && v.Purpose.Contains("航行座標")),
            "R29.b 海上槽 7 缺旗艦航行顯示，或港內沿用船位");
        Check(sea.Variables.Any(v=>v.Name=="存檔海域" && v.Purpose.Contains($"旗艦 X {ship.X}，Z {ship.Z}")) &&
            !harbor.Variables.Any(v=>v.Purpose.Contains("旗艦 X")),"R05.i 旗艦實際位置與出港點未分離");
        Check(sea.Places.Values.Where(v=>v.Purpose.Contains("同海域")).Select(v=>v.Id).Order()
            .SequenceEqual(WorldPorts.Locations.Values.Where(p=>p.Sea==ship.Sea).Select(p=>p.Id).Order()) &&
            sea.Places.Values.All(v=>v.Purpose.Contains("非目前所在")),"海上同區不等於入港");
    }

    internal static void Atlas(string root)
    {
        var sample=new Sample(root,4);
        var four=sample.FileCopy();
        var seven=new Sample(root,7).FileCopy();
        var c=new WorldCatalog(seven,id=>id.ToString());
        Check(c.Variables.Any(v=>v is {Code:"V08",Id:60101,Original:1} && v.Purpose.Contains("曾取得")) &&
            c.Variables.Any(v=>v is {Code:"V08",Id:36005,Original:6}),"V08 背包、取得歷史或件數失聯");
        string[] Diff(SaveFile other)=>WorldDiff.Compare(four,other,id=>id.ToString()).Changes;
        var changes=Diff(seven);
        Check(c.Variables.Any(v=>v is {Code:"V08",Id:40014,Original:0} && v.Purpose.Contains("空位") && v.Purpose.Contains("偏好")),
            "未持有的人物偏好物品未列入 V08");
        Check(changes.Any(s=>s.Contains("寶物 #90403") && s.Contains("有發現紀錄")) &&
            changes.Any(s=>s.Contains("沉船 #5300701")) && changes.Any(s=>s.Contains("藏寶圖 #10171") && s.Contains("-138.")) &&
            changes.Any(s=>s.Contains("物品 #36005") && s.Contains("背包 6")),"跨槽探索、圖面標記與物品差異漏列");
        int row=sample.Table(31);
        sample.Set(sample.Child(row,8),0);
        Check(Diff(sample.FileCopy()).Any(s=>s.Contains("寶物 #90403") && s.Contains("有發現紀錄") &&
            s.Split('→').Last().Contains("發現未列入") && s.Split('→').Last().Contains("有線索")),
            "只有線索與已發現被合併");
        int dug=sample.Field(row,0);
        sample.Set(dug,sample.Child(row,3)-dug);
        Check(Diff(sample.FileCopy()).Any(s=>s.Contains("寶物 #90403") && s.Contains("已挖掘")),"挖掘名單未獨立列出");
        sample.Set(sample.Child(row,4),1);
        var invalid=WorldDiff.Compare(four,sample.FileCopy(),id=>id.ToString());
        Check(invalid.Unavailable.Any(s=>s.Contains("寶物")) && !invalid.Changes.Any(s=>s.Contains("寶物 #90403")),
            "拒讀旗標被當成沒有變化或全數遺失");
        var extra=new Sample(root,7);
        int mark=extra.Row(extra.Table(13),0,10171);
        extra.Set(extra.Field(mark,0),90403);
        var marks=WorldDiff.Compare(four,extra.FileCopy(),id=>id.ToString());
        Check(marks.Changes.Any(s=>s.Contains("圖面標記 · 線索 #90403")) &&
            marks.Unavailable.Any(s=>s.Contains("圖面標記 #64102")) &&
            !marks.Changes.Any(s=>s.Contains("圖面標記 · 藏寶圖 #64102")),"圖面標記無法區分線索與跨類同號");
        int x=extra.Field(mark,1),original=extra.Read(x);
        extra.Set(x,BitConverter.SingleToInt32Bits(float.NaN));
        var invalidMark=WorldDiff.Compare(four,extra.FileCopy(),id=>id.ToString());
        Check(invalidMark.Unavailable.Any(s=>s.Contains("圖面標記")) &&
            !invalidMark.Changes.Any(s=>s.Contains("圖面標記")) && invalidMark.Changes.Any(s=>s.Contains("物品 #36005")),
            "標記拒讀影響可比較物品");
        extra.Set(x,original);
        extra.Set(extra.Field(mark,0),987654321);
        var unknown=WorldDiff.Compare(four,extra.FileCopy(),id=>id.ToString());
        Check(unknown.Unavailable.Any(s=>s.Contains("987654321")) &&
            !unknown.Changes.Any(s=>s.Contains("987654321")),"跨主角錯配未知圖面標記");
        var large=new Sample(root,7);
        int vec=large.Child(large.Child(large.Table(5),0),1);
        int first=Enumerable.Range(1,large.Read(vec)).Select(i=>large.Follow(vec+4*i))
            .First(r=>large.Read(large.Field(r,0))==36005);
        large.Set(large.Field(first,1),int.MaxValue);
        var high=new WorldCatalog(large.FileCopy(),id=>id.ToString());
        Check(high.Variables.Any(v=>v.Code=="V08" && v.Id==36005 && (long?)v.Original==2147483652L),
            "超過 Int32 的合計使背包拒讀");
        int team=large.Child(large.Child(large.Table(18),0),0);
        large.Set(large.Field(large.Child(team,4),2),0);
        var damaged=new WorldCatalog(large.FileCopy(),id=>id.ToString());
        Check(damaged.Variables.Any(v=>v.Code=="V08" && v.Id==36005 && v.Purpose.Contains("船艙未核對")),
            "船艙異常隱藏背包");
        var brokenBag=new Sample(root,7);
        brokenBag.Set(brokenBag.Field(first,1),0);
        var partial=brokenBag.FileCopy().ReadAtlasProgress();
        string item=partial.Describe(new(AtlasKind.Item,36005));
        Check(item.Contains("背包未核對") && item.Contains("曾取得") && item.Contains("船艙 0") &&
            partial.Stock.Values.Any(x=>x.Cargo>0),"背包異常隱藏船艙與曾取得");
        var overlap=new Sample(root,4);
        int field=overlap.Field(overlap.Table(31),0);
        overlap.Set(field,overlap.Child(overlap.Table(6),1)-field);
        Check(overlap.FileCopy().ReadAtlasProgress().Errors.ContainsKey(AtlasKind.Treasure),"跨區段清單被當作挖掘結果");
        Console.WriteLine("R04.d 通過 V08、圖面標記、寶物、沉船及模擬挖掘／拒讀對照。");
    }

    internal static void Journal(string root)
    {
        var s=new Sample(root,4);
        int tasks=s.Table(11),row=s.Row(tasks,2,45301),clue=s.Row(s.Table(8),0,10003);
        int group=s.Read(s.Field(row,1)),flag=s.Field(clue,2);
        Check(s.Read(s.Field(tasks,0))==45301 && s.Field(row,2)==row && s.Bytes[flag]==1,"第 4 槽樣本不符");
        var entries=s.FileCopy().ReadDiscoveryJournal();
        int treasure=s.Table(31);
        bool Contains(int field)
        {
            if (s.Field(treasure,field)==treasure) return false;
            int list=s.Child(treasure,field);
            return Enumerable.Range(1,s.Read(list)).Any(i=>s.Read(list+i*4)==90403);
        }
        Check(Contains(3) && Contains(6) && Contains(8) && !Contains(0) &&
            entries.Single(e=>e.Id==90403 && e.Category=="藏寶線索").State=="有發現紀錄","第 4 槽藏寶紀錄與挖掘名單不符");
        Check(entries.Single(e=>e.Id==45301).TaskData is {Tracking:45301, DaysLeft:null} task && task.Group==group &&
            entries.Single(e=>e.Id==998201).TaskData?.Tracking==45301,"V03 未保留追蹤、組序或期限缺欄");
        var other=new Sample(root,7);
        int clues=other.Child(other.Table(8),0);
        var omitted=Enumerable.Range(1,other.Read(clues)).Select(i=>other.Follow(clues+i*4))
            .Where(t=>BinaryPrimitives.ReadUInt16LittleEndian(other.Bytes.AsSpan(t-other.Read(t)))==6)
            .Select(t=>other.Read(other.Field(t,0))).Order().ToArray();
        int done=s.Child(s.Table(8),1);
        Check(entries.Single(e=>e.Id==10003).ClueFlag==1 && omitted.Length==59 && s.Read(done)==4 &&
            other.FileCopy().ReadDiscoveryJournal().Where(e=>e.Category=="現有線索" && e.ClueFlag==null)
                .Select(e=>e.Id).Order().SequenceEqual(omitted) &&
            entries.Where(e=>e.Category=="完成線索" && e.ClueFlag==null).Select(e=>e.Id).Order()
                .SequenceEqual(Enumerable.Range(1,4).Select(i=>s.Read(done+4*i)).Order()),"V04 未分開未讀、缺欄與完成清單");
        int past=other.Child(other.Table(11),1);
        var timed=Enumerable.Range(1,other.Read(past)).Select(i=>other.Follow(past+i*4))
            .First(t=>other.Field(t,2)!=t);
        int timedId=other.Read(other.Field(timed,0));
        other.Set(other.Field(timed,2),0);
        Check(other.FileCopy().ReadDiscoveryJournal().Single(e=>e.Id==timedId).TaskData?.DaysLeft==0,
            "明寫剩餘 0 日被當成省略");
        int dynamicRow=other.Row(other.Table(11),3,2526571);
        Check(other.FileCopy().ReadDiscoveryJournal().Any(e=>e.Id==2526571 && e.TaskData is {HasTitle:true}),
            "第 7 槽動態任務樣本不符");
        other.Bytes[other.Child(dynamicRow,2)+4]^=1;
        Check(other.FileCopy().ReadDiscoveryJournal().Any(e=>e.Id==2526571 && e.TaskData is {HasTitle:false}),
            "動態任務缺少譯名仍被視為已辨識");
        s.Bytes[flag]=0;
        s.Set(s.Field(tasks,0),0);
        entries=s.FileCopy().ReadDiscoveryJournal();
        Check(entries.Single(e=>e.Id==10003).ClueFlag==0 && entries.Single(e=>e.Id==45301).TaskData?.Tracking==0,
            "明寫 0 被視為缺欄");
        s.Bytes[flag]=2;
        entries=s.FileCopy().ReadDiscoveryJournal();
        Check(entries.Any(e=>e.Category=="未核對" && e.Name=="線索") && entries.Any(e=>e.TaskData!=null),
            "無效線索污染其他類別");
        Console.WriteLine("R03.a 通過 V03、V04 原值、欄位省略、明零與局部拒讀。");
    }

    internal static void Events(string root)
    {
        var s=new Sample(root,0);
        int row=s.Row(s.Table(23),1,52007),id=s.Field(row,0);
        int vector=s.Child(s.Follow(s.Child(row,1)+4),0);
        Check(s.Read(vector)==3,"第 0 槽事件樣本不符");
        Dictionary<int,WorldEvent> Scan()=>s.FileCopy().ReadWorldEvents(CalendarEventCatalog.Current).ToDictionary(e=>e.Id);
        var events=Scan();
        Check(events.Count==212 && events[52007].Flags is [var group] &&
            group.SequenceEqual(s.Bytes.Skip(vector+4).Take(3)) &&
            events[52007].Definition!.Groups.Single()[1].Contains("5200601"),"V05 本槽原始組、標記與對話條件失配");
        Check(events[54011].UnlinkedFacility && events[54011].Definition!.Name.Contains("#5400901") &&
            !events[54011].Definition!.Name.Contains("#5401101") && events[1].Definition!.Name=="移除議會任務 #131",
            "同號未掛接設施混入一般事件或動作誤配");
        // 直接查兩張表的原始事件鍵與設施掛接清單，不以目錄查詢結果作期望值。
        var data=ShipImages.ReadTextAssets();
        int Read(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Follow(int p)=>p+Read(p);
        int Field(int t,int i)=>t+BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(t-Read(t)+4+2*i));
        IEnumerable<int> Vector(int p)=>Enumerable.Range(1,Read(p)).Select(i=>p+4*i);
        IEnumerable<int> Rows(int offset)=>Vector(Follow(Field(Follow(offset),0))).Select(Follow);
        Check(new[]{1650624,1700784}.All(t=>Rows(t).Count(r=>Read(Field(r,0))==54011)==1) &&
            !Rows(4260252).Where(r=>Field(r,10)!=r).SelectMany(r=>Vector(Follow(Field(r,10)))).Any(p=>Read(p)==54011),
            "同號設施對照樣本不符");
        int many=s.Child(s.Row(s.Table(23),1,12502),1);
        Check(s.Read(many)==3,"多組樣本不符");
        for (int i=0;i<3;i++)
        {
            int start=s.Child(s.Follow(many+4+i*4),0);
            Check(s.Read(start)==3,"事件組長不符");
            for (int j=0;j<3;j++) s.Bytes[start+4+j]=(byte)(i==j ? 1 : 0);
        }
        Check(Scan()[12502].Flags.SelectMany(g=>g).SequenceEqual(new byte[]{1,0,0,0,1,0,0,0,1}),"多組順序錯置");
        s.Set(many,2);
        Check(Scan()[12502] is {Definition:null,Flags.Length:2,Issue:"條件組數不符"},"組數不符仍誤配");
        s.Set(many,3);
        Check(s.FileCopy().ReadWorldEvents(null).Single(e=>e.Id==52007).Issue?.Contains("資源")==true,"資源拒讀被當成單一缺鍵");
        s.Set(id,1);
        var repeated=s.FileCopy().ReadWorldEvents(CalendarEventCatalog.Current).Where(e=>e.Id==1).ToArray();
        Check(repeated.Length==2 && repeated.All(e=>e is {Definition:null,Issue:not null}) &&
            repeated.Select(e=>e.Position).Distinct().Count()==2,"重號未保留兩筆來源");
        s.Set(id,52007);
        s.Bytes[vector+4]=1;
        Check(Scan()[52007].Flags[0][0]==1,"本槽標記被靜態資料覆蓋");
        s.Set(vector,2);
        events=Scan();
        Check(events[52007] is {Definition:null,Issue:not null} && events[54011].Issue==null,"錯長誤用原說明或影響鄰項");
        Check(events[52007].Flags is [var shortGroup] && shortGroup.SequenceEqual(s.Bytes.Skip(vector+4).Take(2)),
            "組內數量不符時遺失仍可讀的標記");
        s.Set(vector,3);
        s.Set(id,int.MaxValue);
        Check(Scan()[int.MaxValue] is {Definition:null,Issue:not null},"忽略未收錄鍵");
        Check(Scan()[int.MaxValue].Flags is [var unknown] && unknown.SequenceEqual(s.Bytes.Skip(vector+4).Take(3)),
            "未知事件未保留可核對的原始組");
        s.Bytes[vector+4]=2;
        Check(s.FileCopy().ReadCalendarEventTitles().Count==211,"未配對異常標記影響舊日曆其他標題");
        s.Set(id,52007);
        try { Scan(); throw new InvalidOperationException("接受未知事件標記"); }
        catch (InvalidDataException ex) when (ex.Message.Contains("標記")) { }
        Console.WriteLine("R03.b 通過事件組序、標記、未掛接同號設施、錯長、缺鍵、重號與異常。");
    }

    internal static void Catalog(string root)
    {
        WorldCatalog Read(Sample sample)=>new(sample.FileCopy(),id=>id==303 ? "瓦倫蒂娜" : $"人物 #{id}");
        var a=Read(new(root,7));
        var b=Read(new(root,5));
        var c=Read(new(root,4));
        Check(a.Variables.Any(v=>v is {Code:"V01",Id:303,Original:200} && v.Owner.Contains("瓦倫蒂娜")) &&
            a.Variables.Any(v=>v is {Code:"V02",Id:303,Original:1} && v.Source.Contains("17")) &&
            b.Variables.Any(v=>v is {Code:"V02",Id:303,Original:null}),"V01、V02 目錄未區分同人異槽原始欄位");
        Check(c.Variables.Single(v=>v.Code=="V03").Original==45301 &&
            c.Variables.Single(v=>v.Code=="V04" && v.Id==10003) is {Owner:"風雅登山士",Original:1} &&
            c.Variables.All(v=>v.Name!="" && v.Owner!="" && v.Source!="" && v.Purpose!=""),"追蹤或線索目錄不完整");
        var empty=new Sample(root,4);
        int tasks=empty.Table(11);
        empty.Set(empty.Child(tasks,1),0);
        empty.Set(empty.Child(tasks,2),0);
        var broken=Read(empty);
        Check(broken.Variables.All(v=>v.Code!="V03") && broken.Issues.Any(i=>i.Source=="任務"),"拒讀任務仍列追蹤");
        empty.Set(empty.Field(tasks,0),0);
        Check(Read(empty).Variables.Any(v=>v is {Code:"V03",Original:0}),"空任務簿漏掉明寫 0 的追蹤欄");
        empty.Bytes.AsSpan(tasks-empty.Read(tasks)+4,2).Clear();
        Check(Read(empty).Variables.Any(v=>v is {Code:"V03",Original:null}),"空任務簿漏掉省略追蹤欄");
        Check(Read(empty).Scanned.GetValueOrDefault("任務")==0 && broken.Scanned.ContainsKey("任務") &&
            broken.Scanned["任務"]==null && c.Scanned.GetValueOrDefault("任務")>0,"任務覆蓋未區分無列、有列及拒讀");
        var d=new Sample(root,0);
        var catalog=Read(d);
        Check(catalog.Variables.Count(v=>v.Code=="V05")==212 &&
            catalog.Variables.Single(v=>v.Code=="V05" && v.Id==52007).Event?.Flags.Single().Length==3 &&
            catalog.Issues.Any(i=>i.Id==54011 && i.Source.Contains("設施")),"漏掉本槽事件或同號設施候選");
        int row=d.Row(d.Table(23),1,52007);
        d.Set(d.Field(row,0),int.MaxValue);
        var missing=Read(d);
        Check(missing.Issues.Any(i=>i.Id==int.MaxValue && i.Event?.Flags.Length==1) &&
            missing.Variables.All(v=>v.Id!=int.MaxValue) && missing.Variables.Count(v=>v.Code=="V05")==211,
            "缺鍵誤入正式目錄或未附原始組");
        d.Bytes[d.Child(d.Follow(d.Child(row,1)+4),0)+4]=2;
        var invalid=Read(d);
        Check(invalid.Issues.Any(i=>i.Source.Contains("23") && i.Reason.Contains("標記")) &&
            invalid.Variables.All(v=>v.Code!="V05") && invalid.Journal.Length>0,"應分開事件拒讀與其他資料");
        Console.WriteLine("R03.c 通過同人異槽、V01–05 中文目錄及候選分離。");
    }
}
