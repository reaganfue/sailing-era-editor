using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SailingEra;

internal sealed record PortInvestment(int Id, int Contribution, string? Commerce, int Trade, int Population,
    int Technology, int Limit, int Buildings, int Fleets, string? InvestmentIssue)
{
    // 15 檔商港的已知範圍。99,999 的樣本只出現在補給港。
    internal const int SampleMaximum = 1000;

    internal void Validate(PortInvestment next)
    {
        if (next != (this with { Contribution = next.Contribution, Trade = next.Trade,
            Population = next.Population, Technology = next.Technology }))
            throw new InvalidDataException("只能調整同一商港的貢獻值與投資餘額。");
        if (Contribution != next.Contribution && next.Contribution is < 0 or > SampleMaximum)
            throw new InvalidDataException("商港貢獻值請輸入 0 至 1,000。");
        foreach (var (original, value) in new[] { (Trade, next.Trade), (Population, next.Population), (Technology, next.Technology) })
        {
            if (original == value) continue;
            if (InvestmentIssue != null) throw new InvalidDataException(InvestmentIssue);
            if (Commerce == null || value < 0 || value > Limit)
                throw new InvalidDataException($"每項投資餘額請輸入 0 至 {Limit:N0}。");
        }
    }
}

internal sealed partial class SaveFile
{
    private sealed record InvestmentRow(PortInvestment Value, int PointField, int Contribution, int EntryField, int CommerceRow);

    // FBCommerce.DicCommerce 的索引與 FBWorldPort.PortDatas 的順序不同，依 PortId 配對。
    private Dictionary<int,(int Reference, int Row)> CommerceRows(int[] root)
    {
        int parent = Pointer(root[36]), end = Pointer(root[35]), tail = ExplorationTail(root);
        int[] fields = Table(parent,1,4);
        int list = Pointer(fields[0], end);
        int[] rows = TableVector(fields[0],512).ToArray();
        int lower = list + 4 + rows.Length * 4;
        Require(fields[0] == parent+4 && list == parent+Size(parent) && lower <= end,
            "商會清單與相鄰資料重疊。");
        var result = new Dictionary<int,(int,int)>();
        for (int j = 0; j < rows.Length; j++)
        {
            int row = rows[j], reference = list + 4 + j * 4;
            var f = Table(row,28,29);
            int id = Scalar(row,f[0]);
            bool appended = row > tail;
            int name = Pointer(f[1]), bytes = Int(name);
            Require((appended ? Vtable(row) >= tail + 4 && Int(Vtable(row)-4) == reference :
                row >= lower && row <= end - Size(row)) && bytes is > 0 and <= 1024 &&
                name+bytes+5 <= (appended ? raw.Length : end) && f[0] == row+4 && WorldPorts.Kind(id) == 1 &&
                result.TryAdd(id,(reference,row)), "商會所屬商港、實例或清單位置不符。");
            if (!appended) end = row;
        }
        return result;
    }

    // 1.3.0 Build 12609440。GameConst.Commerce_Invest_Limit 及 GovHouseLicence 5、6 的 Param。
    private int InvestmentLimit(int portRow)
    {
        int[] f = Table(portRow,18);
        int parent = Pointer(f[0]), list = Pointer(f[7],parent);
        int records = Pointer(f[16],list);
        var licences = TableVector(f[16],128).ToArray();
        Require(records >= portRow+Size(portRow) && records+4+4*licences.Length <= list &&
            Int(list) == licences.Length && list+4+4*licences.Length <= parent, "許可清單長度或位置不符。");
        var ids = new HashSet<int>();
        for (int i = 0; i < licences.Length; i++)
        {
            int entry = licences[i];
            var fields = Table(entry,3);
            int id = Scalar(entry,fields[0]);
            Require(entry >= records+4+4*licences.Length && entry+Size(entry) <= list && id > 0 &&
                ids.Add(id) && id == Int(list+4+i*4), "許可紀錄與已開放清單不符。");
            if (id is 2 or 5 or 6)
                Require(OptionalInt(entry,fields,1) is null or 0, "商會許可含未核對的期限。");
        }
        Require(ids.Contains(2) && (!ids.Contains(6) || ids.Contains(5)), "商會資格或投資許可尚未核對。");
        return 50_000 + (ids.Contains(5) ? 100_000 : 0) + (ids.Contains(6) ? 350_000 : 0);
    }

    private PortInvestment CommerceValues(PortInvestment value, int portRow, int row)
    {
        int[] f = Table(row,28,29);
        // 第 2–17、19、20、22 欄為舊版空位。不能直接按現有屬性順序推算欄位。
        int next = row + 4;
        for (int i = 0; i < f.Length; i++)
        {
            if (f[i] == 0) continue;
            Require(i is 0 or 1 or 18 or 21 or >= 23 and <= 28 && f[i] == next,
                "商會欄位順序與已核對樣本不同。");
            next += 4;
        }
        int name = Pointer(f[1]), buildings = Pointer(f[18],name), fresh = Pointer(f[26],buildings), fleets = Pointer(f[27],fresh);
        int length = Int(name);
        Require(next == row+Size(row) && next == fleets && Int(fleets) is >= 0 and <= 64 &&
            fleets+4+4*Int(fleets) <= fresh && Int(fresh) is >= 0 and <= 512 && Int(buildings) is >= 0 and <= 512 &&
            fresh+4+4*Int(fresh) == buildings && buildings+4+4*Int(buildings) == name &&
            length is > 0 and <= 1024 && name+4+length < raw.Length && raw[name+4+length] == 0, "商會名稱、建築或商隊資料未核對。");
        string label = Encoding.UTF8.GetString(At(name+4,length));
        Require(!label.Any(char.IsControl) && !label.Contains('\uFFFD'), "商會名稱格式不符。");
        int trade = OptionalInt(row,f,23) ?? 0, population = OptionalInt(row,f,24) ?? 0, tech = OptionalInt(row,f,25) ?? 0;
        Require(trade >= 0 && population >= 0 && tech >= 0, "商會資金池含負數。");
        return value with { Commerce = label, Trade = trade, Population = population, Technology = tech,
            Limit = InvestmentLimit(portRow), Buildings = Int(buildings), Fleets = Int(fleets), InvestmentIssue = null };
    }

    // 同版 EPortPropertyType.Influence = 20，繁中鍵 Port_Fixed_Influence 為「貢獻值」。
    // #20 是 PointPropertys 第一筆，結束處為 ModifyPropertys 向量，與人口、技術、貿易分開。
    private InvestmentRow[] InvestmentRows()
    {
        int[] root = Table(Pointer(12),54);
        Dictionary<int,(int Reference, int Row)> commerce;
        string? commerceIssue = null;
        try { commerce = CommerceRows(root); }
        catch (InvalidDataException ex) { commerce = new(); commerceIssue = ex.Message; }
        int[] world = Table(Pointer(root[29]),2);
        int[] rows = TableVector(world[1],4096).ToArray();
        int lower = Pointer(world[1]) + 4 + 4*rows.Length, end = Pointer(root[28]), tail = ExplorationTail(root);
        var ports = new HashSet<int>();
        var result = new List<InvestmentRow>();
        foreach (int row in rows)
        {
            var p = Table(row,18);
            int id = Scalar(row,p[1]), limit = end;
            Require(row >= lower && row+Size(row) <= limit && p[0] == row+4 && p[1] == row+8 && ports.Add(id),
                "世界港口編號重複或位置不符。");
            end = row;
            if (WorldPorts.Kind(id) != 1) continue;
            int owner = Pointer(p[0],limit);
            int[] props = Table(owner,6);
            int stats = Pointer(props[1],limit), list = Pointer(props[2],stats), pointer = list+4;
            Require(owner >= row+Size(row) && list >= owner+Size(owner) && Int(list) == 32 && list+132 <= stats &&
                Int(stats) == 3 && stats+112 <= limit, "商港發展與貢獻值界線不符。");
            int point = Pointer(pointer);
            int[] data = Table(point,1,2);
            int key = Pointer(data[0]);
            int[] property = Table(key,2);
            int amount = data.Length == 1 ? 0 : data[1];
            bool moved = point >= tail + 12 && Vtable(point) == point-8 && Int(point-12) == pointer;
            Require(data[0] == point+4 && (data.Length == 1 ? Size(point) == 8 : Size(point) == 12 && amount == point+8) &&
                (moved ? amount != 0 && key == point+20 && Vtable(key) == key-8 :
                    point >= list+132 && point+Size(point) == key && key+12 == stats) &&
                Size(key) == 12 && property[0] == key+4 && property[1] == key+8 && Int(key+4) == 20 && Int(key+8) == 1 &&
                (amount == 0 || Int(amount) >= 0), "港口貢獻值欄位或歸屬未核對。");
            var entry = commerce.GetValueOrDefault(id);
            var value = new PortInvestment(id, amount == 0 ? 0 : Int(amount), null,0,0,0,0,0,0,
                commerceIssue ?? "此港尚未建立商會，只能調整貢獻值。");
            if (entry.Row != 0)
            {
                try { value = CommerceValues(value,row,entry.Row); }
                catch (InvalidDataException ex) { value = value with { InvestmentIssue = ex.Message }; }
            }
            result.Add(new(value,pointer,amount,entry.Reference,entry.Row));
        }
        return result.ToArray();
    }

    internal PortInvestment[] ReadPortInvestments() => InvestmentRows().Select(r => r.Value).ToArray();

    // 補建省略的投資欄時只替換所選商會的向量元素。名稱、建築、商隊、航線及交易紀錄
    // 保持原相對位置。子表的 vtable 可與區段外資料共用，複製後仍指向原 vtable。
    private void AppendCommerce(InventoryWriter writer, InvestmentRow source, PortInvestment next, byte[]? renamed = null)
    {
        int old = source.CommerceRow;
        var fields = Table(old,28,29);
        int first = old + Size(old), name = Pointer(fields[1]);
        var tables = new SortedSet<int>();
        CommerceFleets(old,next.Id,tables);
        writer.Write(source.EntryField);
        var offsets = new ushort[fields.Length];
        int size = 4;
        for (int j = 0; j < offsets.Length; j++)
            if (fields[j] != 0 || renamed == null && j is >= 23 and <= 25)
            {
                offsets[j] = checked((ushort)size);
                size += 4;
            }
        int row = writer.BeginTable(size,offsets);
        writer.Point(source.EntryField,row);
        int delta = row+size-first;
        for (int j=0; j<offsets.Length; j++)
            if (offsets[j] != 0)
                writer.Write(j switch
                {
                    1 or 18 or 26 or 27 => Pointer(fields[j])+delta-(row+offsets[j]),
                    23 => next.Trade, 24 => next.Population, 25 => next.Technology,
                    _ => Int(fields[j])
                });
        int cursor = first, last = first+4+4*next.Fleets;
        foreach (int table in tables)
        {
            Require(table >= last, "商隊表格相互重疊。");
            writer.Write(At(cursor,table-cursor));
            writer.Write(table+delta-Vtable(table));
            cursor = table+4;
            last = table+Size(table);
        }
        // 商會名稱後的對齊處可能已是鄰表的 vtable。只複製到原字串終止位元組。
        writer.Write(At(cursor,name-cursor));
        if (renamed == null) writer.Write(At(name,Int(name)+5));
        else
        {
            writer.Write(renamed.Length);
            writer.Write(renamed);
            writer.Write((byte)0);
        }
    }

    private byte[] BuildInvestment(PortInvestment before, PortInvestment next)
    {
        var selected = InvestmentRows().SingleOrDefault(r => r.Value == before)
            ?? throw new InvalidDataException("商港、貢獻值或商會資料已變動。");
        before.Validate(next);
        if (before == next) return raw;
        var copy = (byte[])raw.Clone();
        bool addPoint = before.Contribution != next.Contribution && selected.Contribution == 0;
        if (!addPoint && before.Contribution != next.Contribution)
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(selected.Contribution),next.Contribution);
        bool addFunds = false;
        if (before.Trade != next.Trade || before.Population != next.Population || before.Technology != next.Technology)
        {
            int[] f = Table(selected.CommerceRow,28,29);
            int[] money = [next.Trade,next.Population,next.Technology];
            addFunds = money.Where((n,j) => n != 0 && f[23+j] == 0).Any();
            if (!addFunds)
                for (int j = 0; j < 3; j++)
                    if (f[23+j] != 0) BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(f[23+j]), money[j]);
        }
        if (!addPoint && !addFunds) return copy;
        using var writer = new InventoryWriter(copy);
        if (addPoint)
        {
            writer.Write(selected.PointField);
            int point = writer.BeginTable(12,4,8);
            writer.Point(selected.PointField,point);
            writer.Write(0);
            writer.Write(next.Contribution);
            int key = writer.BeginTable(12,4,8);
            writer.Point(point+4,key);
            writer.Write(20);
            writer.Write(1);
        }
        if (addFunds) AppendCommerce(writer, selected, next);
        return writer.Finish();
    }

    internal byte[] WithPortInvestment(PortInvestment before, PortInvestment next)
    {
        var data = BuildInvestment(before,next);
        if (ReferenceEquals(data,raw)) return original;
        var candidate = Packed.Deflate(data);
        VerifyPortInvestment(candidate,before,next);
        return candidate;
    }

    internal void VerifyPortInvestment(byte[] candidate, PortInvestment before, PortInvestment next)
    {
        var read = new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(BuildInvestment(before,next)) &&
            read.ReadPortInvestments().SequenceEqual(ReadPortInvestments().Select(v => v == before ? next : v)) &&
            read.ReadPortValues().SequenceEqual(ReadPortValues()) && read.Coins == Coins && read.FleetExperience == FleetExperience,
            "貢獻值、商會投資或其他港口與預覽不符。");
    }
}
