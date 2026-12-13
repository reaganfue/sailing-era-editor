using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record CalendarPort(PortValues Values, int Status, int Culture, int? Remaining,
    int? PopularWeight, bool Disabled, string? Issue)
{
    // Cultural 表 26。GameEffectManager.InitWordPortStatusEffect 略過 18、19、23，
    // Cargo 表 9 中也沒有以文化 24 為原產文化的貨品。
    internal static readonly IReadOnlyDictionary<int,string> TradeCultures = new Dictionary<int,string>
    {
        [1]="北歐", [2]="德意志", [3]="尼德蘭", [4]="不列顛", [5]="法蘭西北部",
        [6]="伊比利亞", [7]="義大利", [8]="巴爾幹", [9]="土耳其", [10]="北非",
        [11]="西非", [12]="東非", [13]="阿拉伯", [14]="波斯", [15]="印度",
        [16]="中南半島", [17]="東南亞", [20]="加勒比", [21]="中南美洲", [22]="南美西岸",
        [25]="大明", [26]="日本", [27]="朝鮮"
    };
    internal int ExcludedCulture { get; init; }
    internal int DisabledStateMask { get; init; }
    internal int DefinedStateMask { get; init; }
    internal bool HasOtherEffects { get; init; }
    internal bool CanClearCultureEffects { get; init; }
    internal string CultureName => TradeCultures.GetValueOrDefault(Culture) ?? $"文化 #{Culture}";
    internal int Id => Values.Id;
    internal static string StateLabel(int status) => status switch
    {
        1 => "一般", 2 => "通貨膨脹", 3 => "通貨緊縮", 4 => "瘟疫", 5 => "大流行",
        0 => "未核對", _ => $"特殊狀態 #{status}"
    };
    internal string StateName => StateLabel(Status);
    internal static string StateEffect(int status, string? culture = null) => status switch
    {
        1 => "港口物價按平時行情波動。",
        2 => "多數貨品的買賣價格偏高，適合在此出售。",
        3 => "多數貨品的買賣價格偏低，適合在此採買。",
        4 => "港口提高藥品收購價，例如人參可賣得更高。",
        5 => culture == null ? "港口會高價收購符合流行文化標籤的貨品。\n選取港口可查看本地流行的文化。" :
            $"港口會高價收購帶有「{culture}」文化標籤的貨品。",
        _ => "此狀態的遊戲效果尚未核對。"
    };
    internal string CurrentEffect => StateEffect(Status, Status==5 ? CultureName : null);
    internal bool CanDevelop => WorldPorts.Kind(Id) == 1;
    internal bool CanExtend => CanDevelop && Status is >= 2 and <= 5 && Remaining > 0 && Issue == null;
    internal bool CanAdjustWeight => CanDevelop && PopularWeight > 0 && !Disabled && Issue == null;
    internal string? StateEditIssue(int target) =>
        !CanDevelop ? "僅商港可變更地方狀態。" :
        Issue ?? (Status is <1 or >5 ? "原有地方狀態尚未核對。" :
        target is <1 or >5 ? "只能設定已核對的五種地方狀態。" :
        (DisabledStateMask & (1 << target)) != 0 ? "遊戲在此港停用了這個狀態。" :
        target!=1 && target!=Status && (DefinedStateMask & (1 << target)) == 0 ?
            "此港的狀態表沒有這個項目，直接設定的效果尚未核對。" :
        HasOtherEffects && !CanClearCultureEffects && target != Status ?
            "本港有額外貨品或價格效果，無法核對切換結果。" : null);
    internal string? TrendLock => !CanAdjustWeight ? "此港的大流行權重暫停或未核對。" :
        Status is not (1 or 5) ? "須等其他狀態結束後才能指定大流行。" :
        HasOtherEffects ? "已有貨品效果或價格狀態，請先等效果結束。" :
        Remaining == null || (Status == 1 && Remaining > 0) ? "無法確認原有狀態期限。" : null;
}

internal sealed partial class SaveFile
{
    private sealed record PortFields(CalendarPort Port, int Row, int End, int Duration, int Weight, int OriginalWeight,
        long OtherWeights, int Status = 0, int CultureTable = 0, int CulturePointer = 0, int DurationPointer = 0,
        int CultureEffects = 0);

    // 世界港口的狀態保存在 StateWeightPropertys #9，文化為 #10。
    // PortStatusData 的舊狀態欄在現有樣本均省略，物價漲跌則另有 PortPriceStatusData。
    private PortFields ReadLocalStatus(int row, int end, PortValues values)
    {
        var port = Table(row, 18);
        int limit = Pointer(port[7]);
        int status = Pointer(port[10]);
        var duration = Table(status, 0, 2);
        int tail = Pointer(Table(Pointer(12),54)[1]);
        bool appendedDuration = status > tail && Vtable(status) >= tail + 4 &&
            Int(Vtable(status)-4) == port[10];
        bool withDuration = duration.Length == 2 && Size(status) == 8 && duration[0] == 0 && duration[1] == status + 4;
        Require(limit <= end && (appendedDuration ? withDuration :
            status >= row + Size(row) && status + Size(status) == limit &&
            (withDuration || duration.Length == 0 && Size(status) == 4)),
            "狀態期限的欄位與已核對樣本不同。");
        int? remaining = OptionalInt(status, duration, 1);

        int owner = Pointer(port[0]);
        var lists = Table(owner, 6);
        int weights = Pointer(lists[5]);
        var pair = TableVector(lists[5], 2).ToArray();
        Require(owner >= limit && owner < end && weights == owner + Size(owner) &&
            pair.Length == 2 && pair[0] > weights + 12 && pair[0] < end,
            "港口狀態或文化清單位置異常。");
        bool appended = pair[1] > tail;
        Require(appended ? Vtable(pair[1]) >= tail + 4 &&
            Int(Vtable(pair[1])-4) == weights + 8 && pair[1] <= raw.Length - 884 :
            pair[1] == weights + 12, "文化欄未指向本港的權重記錄。");
        int[] State(int table, int id, int boundary)
        {
            var fields = Table(table, 5, 4);
            int key = Pointer(fields[0]);
            var kind = Table(key, 2);
            Require(fields.Select((p, j) => p == table + 4 * (j + 1)).All(x => x) &&
                Size(table) == (fields.Length + 1) * 4 && key >= table + Size(table) &&
                key + Size(key) == boundary && boundary <= (appended && id == 10 ? raw.Length : end) &&
                Size(key) == 12 && kind[0] == key+4 && kind[1] == key+8 &&
                Scalar(key, kind[0]) == id && Scalar(key, kind[1]) == 4,
                "港口狀態屬性與文化屬性不符。");
            return fields;
        }
        var states = State(pair[0], 9, Pointer(lists[4]));
        var cultures = State(pair[1], 10, appended ? pair[1]+884 : pair[0]);
        Require(states.Length == 5, "港口沒有可核對的目前狀態。");
        int current = Scalar(pair[0], states[4]);
        int culture = OptionalInt(pair[1], cultures, 4) ?? 0;
        Require(current > 0 && (current != 5 || culture > 0), "大流行狀態缺少對應文化或狀態未核對。");

        int blocked = Pointer(states[3]);
        int count = Int(blocked);
        Require(blocked == pair[0] + Size(pair[0]) && count is >= 0 and <= 12 &&
            blocked + 4 + count * 4 == Pointer(states[2]), "狀態停用清單不符。");
        int disabledMask = 0;
        for (int i = 0; i < count; i++)
        {
            int id = Int(blocked + 4 + 4 * i);
            if (id is >= 1 and <= 5) disabledMask |= 1 << id;
        }
        bool disabled = (disabledMask & (1 << 5)) != 0;
        // 目前權重與原始權重均為 PropType、Value 對，省略的權重不另補欄。
        Dictionary<int,int> Entries(int field, int upper)
        {
            int[] entries = TableVector(field, 26).ToArray();
            var result = new Dictionary<int,int>();
            int cursor = Pointer(field) + 4 + 4 * entries.Length;
            foreach (int item in entries.Reverse())
            {
                var data = Table(item, 1, 2);
                Require(item == cursor && data[0] == item + 4 &&
                    (data.Length == 1 ? Size(item) == 8 : data[1] == item + 8 && Size(item) == 12) &&
                    result.TryAdd(Scalar(item, data[0]), data.Length == 2 ? data[1] : 0),
                    "港口狀態權重位置或編號不符。");
                cursor += Size(item);
            }
            Require(cursor == upper, "港口狀態權重區段超出範圍。");
            return result;
        }
        var currentWeights = Entries(states[1], Pointer(states[0]));
        var originalWeights = Entries(states[2], Pointer(states[1]));
        int definedMask = 0;
        for (int id = 2; id <= 5; id++)
            if (currentWeights.GetValueOrDefault(id) is >0 && originalWeights.GetValueOrDefault(id) is >0)
                definedMask |= 1 << id;
        var usable = Entries(cultures[1],Pointer(cultures[0]));
        var originalCultures = Entries(cultures[2],Pointer(cultures[1]));
        int exclude = Pointer(cultures[3]);
        Require(exclude == pair[1]+Size(pair[1]) && Int(exclude) == 1 && exclude+8 == Pointer(cultures[2]),
            "本港文化排除清單未通過核對。");
        int localCulture = Int(exclude+4);
        Require(localCulture is >= 1 and <= 27 && usable.Count == 26 && originalCultures.Count == 26 &&
            usable.All(p => p.Key is >= 1 and <= 27 && p.Key != localCulture && p.Value > 0 &&
                Int(p.Value) > 0 && originalCultures.GetValueOrDefault(p.Key) is > 0 &&
                Int(originalCultures[p.Key]) == Int(p.Value)) && (culture == 0 || usable.ContainsKey(culture)),
            "本港允許的外來文化或權重未通過核對。");
        int weight = currentWeights.GetValueOrDefault(5);
        int origin = originalWeights.GetValueOrDefault(5);
        Require((weight == 0) == (origin == 0) && (weight == 0 || Int(weight) == Int(origin)),
            "大流行權重已有額外修正，無法安全同步。");
        long other = currentWeights.Where(p => p.Key != 5 && p.Value != 0).Sum(p => (long)Int(p.Value));
        int cultureEffects = port[15] == 0 ? 0 : Pointer(port[15],end);
        int effectCount = cultureEffects == 0 ? 0 : Int(cultureEffects);
        // #13 為個別商品價格事件，#15 為讀檔時可重建的文化效果識別碼清單。
        bool removable = current == 5 && port[13] == 0 && cultureEffects >= row + Size(row) &&
            effectCount > 0 && effectCount <= (end-cultureEffects-4)/8;
        var entry = new CalendarPort(values, current, culture, remaining,
            weight == 0 ? null : Int(weight), disabled, null)
        {
            ExcludedCulture = localCulture,
            DisabledStateMask = disabledMask,
            DefinedStateMask = definedMask,
            HasOtherEffects = port[13] != 0 || cultureEffects == 0 || effectCount != 0,
            CanClearCultureEffects = removable
        };
        return new(entry, row, end, duration.Length == 2 ? duration[1] : 0, weight, origin, other,
            states[4],pair[1],weights+8,port[10],cultureEffects);
    }

    private PortFields[] PortRows()
    {
        var root = Table(Pointer(12), 54);
        var world = Table(Pointer(root[29]), 2);
        var rows = TableVector(world[1], 4096).ToArray();
        int end = Pointer(root[28]);
        var values = ReadPortValues().ToArray();
        var result = new PortFields[rows.Length];
        for (int index = 0; index < rows.Length; index++)
        {
            int row = rows[index];
            Require(row >= Pointer(world[1]) + 4 + 4 * rows.Length && row <= end - Size(row),
                "世界港口區段順序不符。");
            try { result[index] = ReadLocalStatus(row, end, values[index]); }
            catch (InvalidDataException ex)
            {
                result[index] = new(new(values[index], 0, 0, null, null, false, ex.Message), row, end, 0, 0, 0, 0);
            }
            end = row;
        }
        return result;
    }

    internal CalendarPort[] ReadCalendarPorts() => PortRows().Select(p => p.Port).ToArray();

    private byte[] BuildCalendarPort(PortValues values, int? remaining, int? popular, int? trend,
        int? targetStatus, out CalendarPort[] expected)
    {
        var rows = PortRows();
        int index = Array.FindIndex(rows, x => x.Port.Id == values.Id);
        Require(index >= 0, "找不到選定的港口。");
        var fields = rows[index];
        var before = fields.Port;
        expected = rows.Select(x => x.Port).ToArray();
        expected[index] = before with { Values = values, Remaining = remaining, PopularWeight = popular };
        int nextStatus = targetStatus ?? (trend.HasValue ? 5 : before.Status);
        int? selectedCulture = trend;
        if (targetStatus.HasValue)
        {
            string? issue = before.StateEditIssue(nextStatus);
            Require(issue == null, issue ?? "無法設定地方狀態。");
            Require(nextStatus == 1 ? remaining is null or -1 : remaining > 0,
                "一般狀態使用無期限，其他狀態須指定正數期數。");
            Require(nextStatus == 5 || trend == null, "只有大流行可指定文化。");
            if (nextStatus == 5) selectedCulture ??= before.Status == 5 ? before.Culture : 0;
            if (before.HasOtherEffects && !before.CanClearCultureEffects &&
                selectedCulture.HasValue && selectedCulture != before.Culture)
                throw new InvalidDataException("本港仍有附加貨品或價格效果，請等原有效果結束後再換流行文化。");
            expected[index] = expected[index] with { Status = nextStatus };
        }
        if (selectedCulture is int culture)
        {
            Require((targetStatus.HasValue || before.TrendLock == null) && CalendarPort.TradeCultures.ContainsKey(culture) &&
                culture != before.ExcludedCulture && remaining > 0, "港口狀態、流行文化或期數不符合條件。");
            expected[index] = expected[index] with { Status = 5, Culture = culture };
        }
        bool clearCultureEffects = targetStatus.HasValue && before.CanClearCultureEffects &&
            (nextStatus != before.Status || selectedCulture != before.Culture);
        if (clearCultureEffects)
            expected[index] = expected[index] with { HasOtherEffects=false, CanClearCultureEffects=false };
        if (expected[index] == before) return raw;
        Require(before.CanDevelop, "僅開放已辨識商港的發展與狀態編輯。");

        byte[] copy = (byte[])raw.Clone();
        var written = new HashSet<int>();
        void Set(int offset, int value)
        {
            Require(value > 0 && offset >= fields.Row + Size(fields.Row) && offset <= fields.End - 4 &&
                offset % 4 == 0 && written.Add(offset), "港口欄位超出範圍、重疊或輸入非正數。");
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(offset), value);
        }
        if (before.Values != values)
        {
            int owner = Pointer(Table(fields.Row, 18)[0]);
            var lists = Table(owner, 6);
            int start = Pointer(lists[1]);
            var stats = Properties(Table(fields.Row, 18)[0], 2).ToArray();
            Require(owner > fields.Row && start > owner && stats.Length == 3,
                "港口人口、技術或貿易欄位數目不符。");
            int[] targets = { values.Population, values.Technology, values.Trade };
            for (int j = 0; j < stats.Length; j++)
            {
                var (id, table, columns) = stats[j];
                Require(id == j + 1 && table == start + 16 + 32 * (2 - j) && table + 32 <= fields.End &&
                    Size(table) == 20 && columns.SequenceEqual(new[] { table+4, table+8, table+12, table+16 }) &&
                    Pointer(columns[0]) == table + 20 && Size(table + 20) == 12,
                    "港口發展資料的欄位排列不符。");
                if (Int(columns[1]) != targets[j]) Set(columns[1], targets[j]);
            }
        }
        if (remaining != before.Remaining)
        {
            Require(remaining.HasValue && (targetStatus.HasValue || (before.CanExtend || trend != null) && remaining > 0),
                "狀態期數與所選地方狀態不相符。");
            if (fields.Duration != 0)
            {
                Require(written.Add(fields.Duration), "狀態期限欄位重疊。");
                BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(fields.Duration),remaining.GetValueOrDefault());
            }
            else
            {
                using var durationWriter = new InventoryWriter(copy);
                durationWriter.Write(fields.DurationPointer);
                int added = durationWriter.BeginTable(8,0,4);
                durationWriter.Point(fields.DurationPointer,added);
                durationWriter.Write(remaining.GetValueOrDefault());
                copy = durationWriter.Finish();
            }
        }
        if (popular != before.PopularWeight)
        {
            Require(before.CanAdjustWeight && popular > 0 && fields.OtherWeights >= 0 &&
                fields.OtherWeights + popular <= int.MaxValue, "大流行權重缺失、停用或權重合計超出整數範圍。");
            Set(fields.Weight, popular.GetValueOrDefault());
            Set(fields.OriginalWeight, popular.GetValueOrDefault());
        }
        if (clearCultureEffects)
        {
            var bytes = raw.AsSpan();
            int effects = fields.CultureEffects;
            int count = Int(effects);
            for (int i = 0; i < count; i++)
            {
                int offset = effects + 4 + i * 8;
                var guid = bytes.Slice(offset,8);
                Require(BinaryPrimitives.ReadInt64LittleEndian(guid) != 0 &&
                    bytes.IndexOf(guid) == offset && bytes[(offset+1)..].IndexOf(guid) == -1,
                    "文化效果識別碼在存檔中有其他引用，已停止切換。");
            }
            Require(written.Add(effects),"文化效果清單位置重疊。");
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(effects),0);
        }
        // 狀態 #9 及文化 #10 分開儲存。一般、通膨、通縮和瘟疫保留上一任文化記錄。
        if (nextStatus != before.Status) Set(fields.Status,nextStatus);
        if (selectedCulture is not int selected) return copy;
        if (selected == before.Culture) return copy;
        int old = fields.CultureTable;
        if (Size(old) == 24)
        {
            // 已確認本港原區段或本工具附加的獨立文化表。
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(old+20),selected);
            return copy;
        }
        // 首次指定文化時，原表未保存 CurrentState。複製兩份權重與排除清單，
        // 修正 52 筆數值列及 1 筆屬性鍵到原有 vtable 的距離，不搬動任何既有資料。
        Require(Size(old) == 20 && old == fields.CulturePointer+4 && old+880 == fields.Status-20,
            "省略文化值的資料結構不符。");
        using var writer = new InventoryWriter(copy);
        writer.Write(fields.CulturePointer);
        int appendedTable = writer.BeginTable(24,4,8,12,16,20);
        writer.Point(fields.CulturePointer,appendedTable);
        for (int j = 4; j <= 16; j += 4) writer.Write(Int(old+j)+4);
        writer.Write(selected);
        int cursor = old+20;
        foreach (int item in TableVector(old+12,26).Concat(TableVector(old+8,26)).Append(Pointer(old+4)).Order())
        {
            Require(item >= cursor && item <= old+868 && Size(item) == 12, "文化權重資料重疊或超出範圍。");
            writer.Write(raw,cursor,item-cursor);
            writer.Write(writer.Position-Vtable(item));
            cursor = item+4;
        }
        writer.Write(raw,cursor,old+880-cursor);
        return writer.Finish();
    }

    internal byte[] WithCalendarPort(PortValues values, int? remaining, int? popular, int? trend = null, int? targetStatus = null)
    {
        byte[] copy = BuildCalendarPort(values, remaining, popular, trend, targetStatus, out _);
        if (ReferenceEquals(copy, raw)) return original;
        byte[] candidate = Packed.Deflate(copy);
        VerifyCalendarPort(candidate, values, remaining, popular, trend, targetStatus);
        return candidate;
    }

    internal void VerifyCalendarPort(byte[] candidate, PortValues values, int? remaining, int? popular, int? trend = null,
        int? targetStatus = null)
    {
        var read = new SaveFile(candidate, Slot);
        byte[] expected = BuildCalendarPort(values, remaining, popular, trend, targetStatus, out var ports);
        Require(read.raw.AsSpan().SequenceEqual(expected) && read.ReadCalendarPorts().SequenceEqual(ports),
            "港口回讀不符，或其他港口與存檔資料有變動。");
    }
}
