using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

// 只列 Build 12609440 已對照到單船屬性的數值。38 與 20 同源，不提供第二個輸入框。
internal sealed record ShipStat(int Id, int? Current, int Base, int Origin)
{
    internal static readonly IReadOnlyDictionary<int,string> Names = new Dictionary<int,string>
    {
        [1]="船體 HP", [2]="基礎護甲值", [3]="船舵耐久", [4]="船帆耐久", [5]="穩定性", [6]="操控性",
        [7]="吃水", [8]="水手上限", [9]="船首炮數", [10]="側舷炮數", [11]="船尾炮數", [12]="視野",
        [13]="划船加速", [14]="基礎載量", [15]="轉向係數", [16]="基礎橫帆", [17]="基礎縱帆",
        [18]="士氣上限", [19]="接舷射擊傷害", [20]="接舷速度", [23]="船價", [25]="裝填速度",
        [26]="命中率", [27]="穿透率", [28]="射程", [29]="近戰傷害", [30]="士氣恢復速度",
        [35]="航速係數", [36]="自動航行係數", [37]="耐久恢復係數", [38]="接舷速度",
        [45]="最低水手數", [46]="衝撞傷害係數", [50]="老化速度係數"
    };

    internal string Name => Names[Id];
    internal static bool HasCurrent(int id) => id is 1 or 2 or 3 or 4 or 8 or 18;
    internal static readonly IReadOnlyDictionary<int,string> CurrentNames = new Dictionary<int,string>
    {
        [1]="船體 HP 現值", [3]="船舵耐久現值", [4]="船帆耐久現值", [8]="水手人數", [18]="當前士氣"
    };

    internal ShipStat WithBase(int value)
    {
        if (value == Base) return this;
        if (value < 0 || value == 0 && Id is 1 or 3 or 4 or 8 or 14 or 18 or 45)
            throw new InvalidDataException($"{Name}請輸入{(value < 0 ? "非負" : "正")}整數。");
        int? current = Current;
        if (current is int now)
        {
            if (Id is 8 or 18)
            {
                if (value < now) throw new InvalidDataException($"{Name}不能低於現值 {now}。");
            }
            else current = now == Base ? value : Math.Min(now, value);
        }
        return this with { Current = current, Base = value, Origin = value };
    }
}

internal sealed partial record FleetShip
{
    internal int? SailingDays { get; init; }
    internal IReadOnlyDictionary<int,ShipStat> Stats { get; init; } = new Dictionary<int,ShipStat>();

    // 船體 HP 的現值、上限與原始值分開保存。航行日無法推算目前上限。
    internal string? HullLimitLockReason
    {
        get
        {
            if (!FleetCatalog.Types.TryGetValue(ShipId,out var type)) return "船型尚未核對";
            if (!Stats.TryGetValue(1,out var hull) || hull.Current is not int now || now<=0 || now>hull.Base)
                return "船體 HP 現值超出範圍";
            if (hull.Origin!=type.Hull) return "原始值與船型規格不同";
            if (hull.Base>hull.Origin) return "保留高於原始值的上限";
            return hull.Base==hull.Origin ? "上限已達原始值" : null;
        }
    }

    internal ShipStat[] PlanRepair(bool repair=true, bool restoreHullLimit=false)
    {
        if (!repair && !restoreHullLimit) return [];
        if (restoreHullLimit && HullLimitLockReason is string reason)
            throw new InvalidDataException($"{Name} 無法恢復船體 HP 上限。{reason}。");
        var repairs = new List<ShipStat>();
        foreach (int id in new[] { 1, 3, 4 })
        {
            if (!repair && id!=1) continue;
            if (!Stats.TryGetValue(id, out var stat) || stat.Current is not int now ||
                stat.Base <= 0 || now < 0 || id == 1 && now == 0)
                throw new InvalidDataException($"{Name} 的{ShipStat.Names[id]}無法核對，已停止全隊修復。");
            var next=restoreHullLimit && id==1 ? stat with { Base=stat.Origin } : stat;
            if (repair && now<next.Base) next=next with { Current=next.Base };
            if (next!=stat) repairs.Add(next);
        }
        if (repairs.Count > 0 && !FleetCatalog.Types.ContainsKey(ShipId))
            throw new InvalidDataException($"{Name} 的船型尚未核對，已停止全隊修復。");
        return repairs.ToArray();
    }

    internal (ShipStat[] Changes, FleetSpace Space) PlanStats(IReadOnlyDictionary<int,int> edits,
        IReadOnlyDictionary<int,int>? currents = null)
    {
        if (!FleetCatalog.Types.ContainsKey(ShipId))
            throw new InvalidDataException("此船型尚未核對，無法修改基礎數值。");
        var changes = new List<ShipStat>();
        var space = Space;
        foreach (int id in edits.Keys.Concat(currents?.Keys ?? Enumerable.Empty<int>()).Distinct().Order())
        {
            if (id == 38 || !Stats.TryGetValue(id, out var stat))
                throw new InvalidDataException($"未支援獨立設定船艦屬性 #{id}。");
            int value = edits.GetValueOrDefault(id, stat.Base);
            ShipStat next;
            if (currents != null && currents.TryGetValue(id, out int now))
            {
                if (!ShipStat.CurrentNames.TryGetValue(id, out string? name) || stat.Current == null)
                    throw new InvalidDataException($"未支援設定船艦屬性 #{id} 的現值。");
                if (stat.Base == value && stat.Current == now) continue;
                int minimum = id == 1 ? 1 : id == 8 ? Math.Max(1, edits.GetValueOrDefault(45, Stats[45].Base)) : 0;
                if (now < minimum || now > value)
                    throw new InvalidDataException($"{name}請輸入 {minimum} 至 {value}，並核對本次設定的上限。");
                // 同時調整人數／士氣和上限時，核對兩者的最終值。只改上限仍沿用原有保護。
                var source = id is 8 or 18 ? stat with { Current = now } : stat;
                next = source.WithBase(value) with { Current = now };
            }
            else next = stat.WithBase(value);
            if (next == stat) continue;
            changes.Add(next);
            if (id == 20)
            {
                if (Stats[38].Base != stat.Base || Stats[38].Origin != stat.Origin)
                    throw new InvalidDataException("兩個接舷速度欄位不同，無法同步。");
                changes.Add(Stats[38].WithBase(value));
            }
            if (id == 14)
            {
                long total = (long)Space.Total - stat.Base + value;
                if (total <= 0 || total > int.MaxValue)
                    throw new InvalidDataException("艦隊載量超出整數範圍。");
                space = Space.Resize(value - stat.Base, 0);
                // 與 ReadCargoHold 的貨品向量限制一致。
                if (Math.Round(space.Base * space.Ratio, MidpointRounding.ToEven) > 4096)
                    throw new InvalidDataException("改後的基礎貨艙超出修改器可讀取的 4,096 格。");
            }
        }
        if (changes.Any(x => x.Id is 8 or 45) &&
            edits.GetValueOrDefault(45, Stats[45].Base) > edits.GetValueOrDefault(8, Stats[8].Base))
            throw new InvalidDataException("最低水手數不能高於水手上限。");
        return (changes.ToArray(), space);
    }
}

internal sealed partial class SaveFile
{
    private sealed record ShipStatRow(int PointerField, int[] Fields, ShipStat Stat);

    private Dictionary<int,ShipStatRow> ReadShipStats(int parentField, int next, int tail)
    {
        int owner = Pointer(parentField);
        var lists = Table(owner,6);
        var result = new Dictionary<int,ShipStatRow>();
        foreach (int group in new[] { 1, 2 })
        {
            bool bar = group == 2;
            int vector = Pointer(lists[bar ? 1 : 2]);
            Require(vector >= owner + Size(owner) && vector <= next - 4 &&
                Int(vector) <= (next - vector - 4) / 4, "船隻屬性清單超出所選船的範圍。");
            int field = vector;
            foreach (var (id, table, columns) in Properties(parentField, group))
            {
                field += 4;
                if (!ShipStat.Names.ContainsKey(id)) continue;
                Require(ShipStat.HasCurrent(id) == bar && Pointer(field) == table, "船隻屬性類別不符。");
                // 補齊省略的零值時，附加列前記錄該船的向量元素位置，禁止引用其他船的列。
                bool appended = table > tail && Vtable(table) >= tail + 4 && Int(Vtable(table) - 4) == field;
                int end = appended ? raw.Length : next;
                int key = Pointer(columns[0]);
                var keyFields = Table(key,2);
                bool formula = !bar && columns.Length == 4 && columns[3] != 0;
                Require(table >= owner + Size(owner) && table <= end - Size(table) &&
                    columns[0] == table + (formula ? 8 : 4) && (!formula || columns[3] == table + 7) &&
                    key >= table + Size(table) && key <= end - Size(key) &&
                    keyFields[0] == key + 4 && keyFields[1] == key + 8, "船隻屬性或識別欄位位置不符。");
                int[] offsets = new int[bar ? 3 : 2];
                int expected = columns[0] + 4;
                for (int i = 0; i < offsets.Length && i+1 < columns.Length; i++)
                {
                    int at = columns[i+1];
                    if (at == 0) continue;
                    Require(at == expected, "船隻屬性欄位排列不符。");
                    _ = Scalar(table, at);
                    offsets[i] = at;
                    expected += 4;
                }
                int Value(int at) => at == 0 ? 0 : Int(at);
                var stat = new ShipStat(id, bar ? Value(offsets[0]) : null, Value(offsets[^2]), Value(offsets[^1]));
                result.Add(id, new(field, offsets, stat));
            }
        }
        Require(new[] {1,8,10,14,16,17,19,20,23,38,45}.All(result.ContainsKey) &&
            result[14].Fields[0] > 0, "船隻缺少必要的屬性欄位。");
        return result;
    }

    private byte[] BuildShipStats(long guid, IReadOnlyDictionary<int,int> edits, IReadOnlyDictionary<int,int>? currents)
    {
        var rows = FleetRows(out int capacityField);
        var row = rows.SingleOrDefault(x => x.Ship.Guid == guid)
            ?? throw new InvalidDataException("所選船隻不在主角艦隊。");
        var (changes, space) = row.Ship.PlanStats(edits, currents);
        var capacity = new Dictionary<int,int>();
        if (space.Base != row.Ship.Space.Base) capacity.Add(capacityField, space.Base);
        if (space.Ratio != row.Ship.Space.Ratio) capacity.Add(row.RatioField, BitConverter.SingleToInt32Bits(space.Ratio));
        return WriteShipStats(changes.Select(c => (row.Properties[c.Id], c)).ToArray(), capacity);
    }

    private (Dictionary<int,int> Writes, List<(int Field, ShipStat Change)> Missing) PlanShipStatWrites(
        (ShipStatRow Property, ShipStat Change)[] updates,
        IReadOnlyDictionary<int,int>? otherFields = null)
    {
        var writes = new Dictionary<int,int>();
        var written = new HashSet<int>();
        void Set(int field, int value)
        {
            Require(field > 0 && field <= raw.Length-4 && field % 4 == 0 && written.Add(field), "基礎數值欄位缺失或重疊。");
            writes.Add(field,value);
        }
        if (otherFields != null)
            foreach (var pair in otherFields) Set(pair.Key, pair.Value);

        var missing = new List<(int Field, ShipStat Change)>();
        foreach (var (property, change) in updates)
        {
            var fields = property.Fields;
            if (change.Current != property.Stat.Current && fields[0] == 0 && fields[^2] != 0)
            {
                // FBModifyProperty 的零現值可省略，原有 BaseData、OriginData 仍須完整且屬於這艘船。
                int table = Pointer(property.PointerField);
                Require(change.Id is 3 or 8 or 18 && Size(table) == 16 && Short(Vtable(table)) == 12 &&
                    fields[1] == table + 8 && fields[2] == table + 12 && Pointer(table + 4) == table + 16,
                    $"{change.Name}的省略現值欄位尚未核對。");
                Require(written.Add(property.PointerField), "省略現值欄位重疊。");
                missing.Add((property.PointerField,change));
                continue;
            }
            if (fields[^2] == 0 || fields[^1] == 0)
            {
                // 只重建確定存在、原本整列為零且沒有公式欄的屬性。
                int table = Pointer(property.PointerField);
                Require(fields.All(f => f == 0) && Size(table) == 8 && Short(Vtable(table)) == 6,
                    $"{change.Name}的省略欄位尚未核對。");
                Require(written.Add(property.PointerField), "省略屬性欄位重疊。");
                missing.Add((property.PointerField,change));
                continue;
            }
            if (change.Base != property.Stat.Base) Set(fields[^2], change.Base);
            if (change.Origin != property.Stat.Origin) Set(fields[^1], change.Origin);
            if (change.Current is int now && now != property.Stat.Current) Set(fields[0], now);
        }
        return (writes,missing);
    }

    // 全隊共用一次欄位檢查與一次補建，避免每修一艘就壓縮、重讀或落盤。
    private byte[] WriteShipStats((ShipStatRow Property, ShipStat Change)[] updates,
        IReadOnlyDictionary<int,int>? otherFields = null)
    {
        if (updates.Length == 0 && otherFields is not { Count: > 0 }) return raw;
        var (writes,missing) = PlanShipStatWrites(updates,otherFields);
        var copy = (byte[])raw.Clone();
        foreach (var (field,value) in writes)
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(field,4),value);
        if (missing.Count == 0) return copy;
        using var writer = new InventoryWriter(copy);
        foreach (var (field, change) in missing)
        {
            bool bar = change.Current.HasValue;
            writer.Write(field);
            int table = bar ? writer.BeginTable(20,4,8,12,16) : writer.BeginTable(16,4,8,12);
            writer.Point(field, table);
            writer.Write(0);
            if (change.Current is int now) writer.Write(now);
            writer.Write(change.Base);
            writer.Write(change.Origin);
            int key = writer.BeginTable(12,4,8);
            writer.Point(table + 4, key);
            writer.Write(change.Id);
            writer.Write(bar ? 2 : 1);
        }
        return writer.Finish();
    }

    private byte[] BuildFleetRepair(bool repair, long[]? resetDays, long[]? restoreHullLimits)
    {
        var fleet = FleetRows(out _);
        var days = new Dictionary<int,int>();
        var selected = new HashSet<long>();
        foreach (long id in resetDays ?? [])
        {
            var row = fleet.SingleOrDefault(r => r.Ship.Guid == id)
                ?? throw new InvalidDataException("要重設航行日的船隻已不在本艦隊。");
            Require(selected.Add(id) && row.Ship.SailingDays.HasValue && FleetCatalog.Types.ContainsKey(row.Ship.ShipId),
                "船隻重複、船型或累計航行日尚未核對。");
            if (row.Ship.SailingDays > 0)
                Require(days.TryAdd(row.SailingDaysField, 0), "船隻的累計航行日欄位重疊。");
        }
        var limits=(restoreHullLimits ?? []).ToHashSet();
        Require(limits.Count==(restoreHullLimits?.Length ?? 0) && limits.IsSubsetOf(fleet.Select(row=>row.Ship.Guid)),
            "要恢復船體 HP 上限的船隻重複或不在本艦隊。");
        var updates = fleet.SelectMany(row => row.Ship.PlanRepair(repair,limits.Contains(row.Ship.Guid))
            .Select(change => (row.Properties[change.Id], change))).ToArray();
        return WriteShipStats(updates, days);
    }

    internal byte[] WithFleetRepair(bool repair = true, long[]? resetDays = null, long[]? restoreHullLimits = null)
    {
        byte[] next = BuildFleetRepair(repair, resetDays, restoreHullLimits);
        if (ReferenceEquals(next, raw)) return original;
        var candidate = Packed.Deflate(next);
        VerifyFleetRepair(candidate, repair, resetDays, restoreHullLimits);
        return candidate;
    }

    internal void VerifyFleetRepair(byte[] candidate, bool repair = true, long[]? resetDays = null,
        long[]? restoreHullLimits = null)
    {
        var read = new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(BuildFleetRepair(repair, resetDays, restoreHullLimits)),
            "修復結果不符或變更到其他資料。");
        var before = ReadFleet();
        var after = read.ReadFleet();
        Require(before.Length == after.Length, "修復後船艦數量不符。");
        for (int i = 0; i < before.Length; i++)
        {
            var ship = before[i];
            var fixedShip = after[i];
            var changes = ship.PlanRepair(repair,restoreHullLimits?.Contains(ship.Guid)==true).ToDictionary(s => s.Id);
            Require(ship.Guid == fixedShip.Guid && ship.ShipId == fixedShip.ShipId && ship.Space == fixedShip.Space &&
                fixedShip.SailingDays == (resetDays?.Contains(ship.Guid) == true ? 0 : ship.SailingDays) &&
                ship.Stats.Count == fixedShip.Stats.Count && ship.Stats.All(p =>
                    fixedShip.Stats.TryGetValue(p.Key,out var result) && result == changes.GetValueOrDefault(p.Key,p.Value)),
                $"{ship.Name} 的耐久或其他數值回讀不符。");
        }
    }

    internal byte[] WithShipStats(long guid, IReadOnlyDictionary<int,int> edits,
        IReadOnlyDictionary<int,int>? currents = null)
    {
        byte[] copy = BuildShipStats(guid, edits, currents);
        if (ReferenceEquals(raw, copy)) return original;
        var candidate = Packed.Deflate(copy);
        VerifyShipStats(candidate, guid, edits, currents);
        return candidate;
    }

    internal void VerifyShipStats(byte[] candidate, long guid, IReadOnlyDictionary<int,int> edits,
        IReadOnlyDictionary<int,int>? currents = null)
    {
        var expected = BuildShipStats(guid, edits, currents);
        var read = new SaveFile(candidate, Slot);
        Require(read.raw.AsSpan().SequenceEqual(expected), "單船基礎數值不符或其他資料遭到修改。");
        var before = ReadFleet().Single(s => s.Guid == guid);
        var plan = before.PlanStats(edits, currents);
        var after = read.ReadFleet().Single(s => s.Guid == guid);
        Require(after.ShipId == before.ShipId && after.Space == plan.Space &&
            plan.Changes.All(x => after.Stats[x.Id] == x) && after.Crew == after.Stats[8].Current,
            "船隻現值、基礎值或連動載量回讀不符。");
    }
}
