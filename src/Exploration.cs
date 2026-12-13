using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal enum PortVisit { Unseen, Discovered, Stayed }
internal sealed record ExplorationPort(int Id, int Area, PortVisit Visit, bool IsNew, int Reference, string? Lock);
internal sealed record PortHistory(ExplorationPort[] Ports, int[] Discovered, int[] Stayed, int DiscoverField, int StayField);
internal sealed record SeaRoutes(int[] Owned, int[] Active, int[] New, int ActiveField, int NewField);
internal abstract record ExplorationChange
{
    internal sealed record Ports((int Id, PortVisit Visit)[] Targets) : ExplorationChange
    {
        internal Ports(int[] ids, PortVisit visit) : this(ids.Select(id=>(id,visit)).ToArray()) { }
    }
    internal sealed record Routes(int[] Ids, bool MarkRead) : ExplorationChange;
    internal sealed record GiveChart(int RouteId) : ExplorationChange;
    internal sealed record Chart(bool First, bool Second) : ExplorationChange;
    internal sealed record LocalChart(ChartArea Area) : ExplorationChange;
}

internal sealed partial class SaveFile
{
    // 原表位於所屬根欄位的區段內。編輯過的向量可以移至原本尾端的字串之後。
    private int ExplorationTail(int[] root)
    {
        int name = Pointer(root[1]), length = Int(name);
        Require(length >= 0 && length < raw.Length - name - 4 && raw[name+4+length] == 0, "存檔名稱邊界異常。");
        return name + 5 + length;
    }

    private void ExplorationBounds(int[] root, int section, int lower, int start, int end)
    {
        Require(start >= lower && end > start && end <= raw.Length &&
            (end <= Pointer(root[section-1]) || start >= ExplorationTail(root)), "探索資料與其他存檔區段重疊。");
    }

    private int[] ExplorationIds(int field)
    {
        Require(field > 0, "探索清單欄位缺失。");
        int vector = Pointer(field), count = Int(vector);
        Require(count is >= 0 and <= 4096 && count <= (raw.Length-vector-4)/4, "探索清單超出存檔範圍。");
        var ids = new int[count];
        var seen = new HashSet<int>();
        for (int j = 0; j < count; ++j)
        {
            int id = Int(vector + 4 + 4*j);
            Require(id > 0 && seen.Add(id), "探索清單含無效或重複的編號。");
            ids[j] = id;
        }
        return ids;
    }

    private (int[] Fields, int End) KnowledgeFields(int[] root)
    {
        int book = Pointer(root[40]);
        int[] fields = Table(book,8,10);
        Require(Size(book) == 4+fields.Length*4 && fields.Select((v,j)=>v==book+4+j*4).All(x=>x),
            "圖鑑欄位配置不符。");
        int end = Pointer(root[39]), lower = book+Size(book);
        foreach (int field in fields)
        {
            int start = Pointer(field,end);
            Require(start >= lower && Int(start) >= 0 && Int(start) <= (end-start-4)/4, "圖鑑清單重疊。");
            end = start;
        }
        return (fields,Pointer(root[39]));
    }

    internal PortHistory ReadExploration()
    {
        var root = Table(Pointer(12),54);
        int table = Pointer(root[3]);
        var fields = Table(table,15);
        // FBPlayerPort 的旗標靠前，其餘欄位依序為四位元組。拒絕重疊、錯置或指到非清單的欄位。
        int afterFlags = table+4;
        foreach (int flag in new[] {6,11,12})
            if (fields[flag] != 0)
            {
                Require(fields[flag] >= afterFlags && fields[flag] < table+8 && raw[fields[flag]] == 1, "港口旗標不符。");
                afterFlags = fields[flag]+1;
            }
        int next = afterFlags == table+4 ? afterFlags : table+8;
        for (int j = 0; j < fields.Length; ++j)
        {
            if (j is 6 or 11 or 12 || fields[j] == 0) continue;
            Require(fields[j] == next, "港口欄位順序或長度不符。");
            next += 4;
        }
        Require(next == table+Size(table), "港口資料表長度不符。");
        var discovered = ExplorationIds(fields[2]);
        var stayed = ExplorationIds(fields[3]);
        var found = discovered.ToHashSet();
        var visited = stayed.ToHashSet();
        Require(visited.IsSubsetOf(found), "有停靠紀錄的港口不在發現清單內。");
        var spans = new List<(int Start,int End)>();
        foreach (int index in new[] {2,3,4,13,14})
        {
            int start = Pointer(fields[index]);
            int count = Int(start);
            Require(count is >= 0 and <= 4096 && count <= (raw.Length-start-4)/4, "港口清單長度不符。");
            int end = start+4+4*count;
            ExplorationBounds(root,3,next,start,end);
            Require(spans.All(x=>end<=x.Start || start>=x.End), "港口清單互相重疊。");
            spans.Add((start,end));
        }
        int auto = Pointer(fields[13]);
        var targets = Enumerable.Range(0,Int(auto)).Select(n=>Int(auto+4+n*4)).ToHashSet();
        int last = OptionalInt(table,fields,1) ?? 0;
        var world = ReadPortValues().Select(p=>p.Id).ToHashSet();
        var (book,limit) = KnowledgeFields(root);
        int list = Pointer(book[0]);
        Require(Int(list) == world.Count && world.Count > 0, "世界港口與圖鑑筆數不一致。");
        int lower = list+4+4*world.Count;
        var ports = new ExplorationPort[world.Count];
        spans.Clear();
        for (int j = 0; j < ports.Length; ++j)
        {
            int reference = list+4+j*4;
            int row = Pointer(reference);
            int columns = Short(Vtable(row));
            Require(columns is 8 or 10 or 12, "港口圖鑑含未知欄位。");
            var data = Table(row,(columns-4)/2);
            int end = row+Size(row);
            Require((end <= limit || row >= ExplorationTail(root)) && row >= lower &&
                spans.All(s=>end<=s.Start || row>=s.End), "港口圖鑑項目重疊或越界。");
            spans.Add((row,end));
            // FBPortData 的 IsFound 與港口停靠紀錄相符。僅發現並不會寫入圖鑑。
            bool recorded = data.Length >= 3, hasFlag = data.Length == 4;
            Require(!recorded ? Size(row)==12 && data[0]==row+4 && data[1]==row+8 :
                Size(row) is 16 or 18 && data[0]==row+8 && data[1]==row+12 &&
                data[2]==row+(hasFlag?6:7) && raw[data[2]]==1 && (!hasFlag || data[3]==row+7 && raw[data[3]]<=1),
                "港口圖鑑的欄位或旗標不符。");
            int id = Scalar(row,data[0]), area = Scalar(row,data[1]);
            Require(world.Remove(id) && area > 0 && recorded == visited.Contains(id), "圖鑑和停靠紀錄不一致。");
            PortVisit state = recorded ? PortVisit.Stayed : found.Contains(id) ? PortVisit.Discovered : PortVisit.Unseen;
            string? reason = id==Port ? "目前所在港" : id==last ? "上一停靠港" : targets.Contains(id) ? "自動航行目的地" :
                WorldPorts.Kind(id) is not (1 or 2) ? "未核對的地點" : null;
            ports[j] = new(id,area,state,hasFlag && raw[data[3]]==1,reference,reason);
        }
        return new(ports,discovered,stayed,fields[2],fields[3]);
    }

    internal SeaRoutes ReadSeaRoutes()
    {
        var root = Table(Pointer(12),54);
        int table = Pointer(root[43]);
        var fields = Table(table,2);
        Require(Size(table)==12 && fields[0]==table+4 && fields[1]==table+8, "航線欄位不符。");
        var active = ExplorationIds(fields[0]);
        var fresh = ExplorationIds(fields[1]);
        int a = Pointer(fields[0]), b = Pointer(fields[1]);
        int ae = a+4+active.Length*4, be = b+4+fresh.Length*4;
        ExplorationBounds(root,43,table+12,a,ae);
        ExplorationBounds(root,43,table+12,b,be);
        Require((ae<=b || be<=a) && !fresh.Except(active).Any(), "航線及新航線提示清單不符。");
        var (book,_) = KnowledgeFields(root);
        int end = Pointer(book[6]);
        var owned = new HashSet<int>();
        foreach (int row in TableVector(book[7],4096))
        {
            var data = Table(row,1,2);
            Require(row+Size(row)<=end && (data.Length==1 ? data[0]==row+4 && Size(row)==8 :
                data[0]==row+8 && data[1]==row+7 && raw[data[1]]<=1 && Size(row)==12), "航路圖欄位不符。");
            int id = Scalar(row,data[0]);
            Require(id>0 && owned.Add(id), "航路圖編號異常。");
        }
        return new(owned.Order().ToArray(),active,fresh,fields[0],fields[1]);
    }

    private static void WriteExplorationIds(InventoryWriter writer, int field, int[] ids)
    {
        Require(ids.Length<=4096, "探索清單超出修改器可驗證的長度。");
        int first = writer.Vector(field,ids.Length);
        writer.BaseStream.Position = first;
        foreach (int id in ids) writer.Write(id);
    }

    private byte[] BuildExploration(ExplorationChange change)
    {
        using var writer = new InventoryWriter(raw);
        switch (change)
        {
            case ExplorationChange.Ports(var targets):
            {
                var source = ReadExploration();
                Require(targets.Length>0 && targets.Select(t=>t.Id).Distinct().Count()==targets.Length &&
                    targets.All(t=>Enum.IsDefined(t.Visit)), "請選擇有效且不重複的世界港口與探索狀態。");
                var visits = targets.ToDictionary(t=>t.Id,t=>t.Visit);
                var rows = source.Ports.Where(x=>visits.ContainsKey(x.Id)).ToArray();
                Require(rows.Length==targets.Length, "找不到所選的世界港口。");
                Require(rows.All(x=>x.Lock==null || x.Visit==visits[x.Id]), "不可修改目前所在港、上一停靠港或自動航行目的地。");
                int[] Update(int[] before, Func<PortVisit,bool> included) =>
                    before.Except(targets.Where(t=>!included(t.Visit)).Select(t=>t.Id))
                        .Union(targets.Where(t=>included(t.Visit)).Select(t=>t.Id)).ToArray();
                int[] seen = Update(source.Discovered,visit=>visit!=PortVisit.Unseen);
                int[] stayed = Update(source.Stayed,visit=>visit==PortVisit.Stayed);
                if (!seen.SequenceEqual(source.Discovered)) WriteExplorationIds(writer,source.DiscoverField,seen);
                if (!stayed.SequenceEqual(source.Stayed)) WriteExplorationIds(writer,source.StayField,stayed);
                foreach (var port in rows)
                {
                    // 已讀的停靠紀錄只設 IsFound，不偽造新提示。保留每筆原有的海域。
                    bool record = visits[port.Id]==PortVisit.Stayed;
                    if ((port.Visit==PortVisit.Stayed)==record) continue;
                    int table = record ? writer.BeginTable(16,8,12,7) : writer.BeginTable(12,4,8);
                    writer.Point(port.Reference,table);
                    if (record) writer.Write(1 << 24);
                    writer.Write(port.Id);
                    writer.Write(port.Area);
                }
                break;
            }
            case ExplorationChange.Routes(var ids, var markRead):
            {
                var source = ReadSeaRoutes();
                Require(ids.Length>0 && ids.Distinct().Count()==ids.Length &&
                    ids.All(id=>id is >=1 and <=61 && source.Owned.Contains(id)), "僅支援已取得且已核對的航路圖。");
                if (markRead)
                {
                    var remaining = source.New.Except(ids).ToArray();
                    if (remaining.Length!=source.New.Length) WriteExplorationIds(writer,source.NewField,remaining);
                }
                else
                {
                    var active = source.Active.Union(ids).ToArray();
                    if (active.Length!=source.Active.Length) WriteExplorationIds(writer,source.ActiveField,active);
                }
                break;
            }
            case ExplorationChange.Chart(var first, var second):
                WriteSeaChart(writer,first,second);
                break;
            case ExplorationChange.LocalChart(var area):
                WriteSeaChart(writer,area);
                break;
            case ExplorationChange.GiveChart(var routeId):
                WriteChartItem(writer,routeId);
                break;
            default: throw new InvalidDataException("無法辨識探索變更。");
        }
        return writer.Position == raw.Length ? raw : writer.Finish();
    }

    internal byte[] WithExploration(ExplorationChange change)
    {
        byte[] data = BuildExploration(change);
        if (ReferenceEquals(data,raw)) return original;
        byte[] bytes = Packed.Deflate(data);
        VerifyExploration(bytes,change);
        return bytes;
    }

    internal void VerifyExploration(byte[] candidate, ExplorationChange change)
    {
        var read = new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(BuildExploration(change)), "探索變更與預覽不符或其他資料遭改動。");
        switch (change)
        {
            case ExplorationChange.Ports(var targets):
                var after = read.ReadExploration();
                var visits = after.Ports.ToDictionary(p=>p.Id,p=>p.Visit);
                Require(targets.All(t=>visits.ContainsKey(t.Id) && visits[t.Id]==t.Visit), "港口狀態回讀不符。");
                break;
            case ExplorationChange.Routes(var ids, var markRead):
                var routes = read.ReadSeaRoutes();
                Require(markRead ? !ids.Intersect(routes.New).Any() : !ids.Except(routes.Active).Any(), "航線回讀不符。");
                break;
            case ExplorationChange.Chart(var first, var second):
                var chart = read.ReadSeaChart();
                Require((!first || chart.First.Full) && (!second || chart.Second.Full), "海圖遮罩回讀不符。");
                break;
            case ExplorationChange.LocalChart(var area):
                var before=ReadSeaChart();
                var updated=read.ReadSeaChart();
                Require(area.Matches(before.First,updated.First,0) && area.Matches(before.Second,updated.Second,ChartMask.Side),
                    "局部海圖像素回讀不符。");
                break;
            case ExplorationChange.GiveChart(var routeId):
                VerifyChartItem(read,routeId);
                break;
        }
    }
}
