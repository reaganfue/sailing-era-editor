using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

// Build 12609440 的 Ship、ShipCabin、ShipCabinType 和繁中名稱表。
// 船型表的固定艙與船裝槽按位置排列。船名另外存放，不能用船名辨認同型船。
internal sealed record ShipType(int Id, string Name, int ModelId, int DeckCount, int CabinCount,
    int[] FixedCabins, int[] EquipmentSlots, int MinimumCrew, int MaximumCrew, int Damage, int ContactSpeed,
    int Hull, int Square, int Triangle, int Guns, int Capacity, int Price, string Family, bool Hidden,
    int Dlc, int[] CabinIds, int[] Changeable, int[] EquipmentIds, string Category, bool IsIncorporate, int Draw,
    string Size, string Usage, int DescriptionOffset)
{
    public override string ToString() => $"{Name}  #{Id}　·　{Category}";

    internal bool HasFixedName => Category is "特殊船" or "獨特船";
    internal string RefitGroup => HasFixedName ? Category : Family;

    internal string? RefitModelLockReason => !IsIncorporate ? "遊戲資料標記為不可收編。" :
        Dlc != 0 ? "此船型需要另行核對 DLC。" :
        Hidden && Category != "獨特船" ? "只有圖鑑外資料，尚未核對玩家船型的實際取得與遊戲載入。" :
        !ShipImages.HasLayout(ModelId,DeckCount,CabinCount) || CabinIds.Length != CabinCount || Changeable.Length != CabinCount ||
        DeckCount > CabinCount || !CabinIds.Take(FixedCabins.Length).SequenceEqual(FixedCabins) ||
        CabinIds.Count(id=>id==103)!=1 || !CabinIds.All(FleetCatalog.Cabins.ContainsKey) ||
        !ShipGearCatalog.Fits(EquipmentSlots,EquipmentIds) ? "船型模型、預設艙位或出廠船裝尚未核對。" : null;

    internal string Description => ShipImages.Description(DescriptionOffset);
    public string Tip => $"{Name}  #{Id}　·　{Family}系　·　{Size}{Usage}\n" +
        (Description.Length == 0 ? "未取得本機說明，以下為船型規格。\n" : $"\n{Description}\n\n") +
        $"船型耐久 {Hull}　基礎橫帆 {Square}　基礎縱帆 {Triangle}\n" +
        $"水手 {MinimumCrew}–{MaximumCrew}　載量 {Capacity}　艙室 {CabinCount}　船裝 {EquipmentSlots.Length}";

    // 101 是空間本身無法改造的現況。若已被遊戲改建，仍按該格旗標與現有艙別判斷。
    internal bool Fixed(int index) => Changeable[index] == 0 || CabinIds[index] is 104 or 110;

    internal IEnumerable<(int Id, int Value)> Values()
    {
        yield return (1, Hull);
        yield return (8, MaximumCrew);
        yield return (10, Guns);
        yield return (14, Capacity);
        yield return (16, Square);
        yield return (17, Triangle);
        yield return (19, Damage);
        yield return (20, ContactSpeed);
        yield return (23, Price);
        yield return (38, ContactSpeed);
        yield return (45, MinimumCrew);
    }
}

internal sealed record CabinType(int Id, string Name, int Limit, bool CanReform)
{
    // ShipCabinType 允許部分測繪室與副官室。本工具另外保護這兩種職務艙。
    internal bool Editable => CanReform && Id is not (104 or 110);
    public override string ToString() => $"{Name}  #{Id}";
}

internal sealed record Figurehead(int Id, string Name, string Effect)
{
    public override string ToString() => $"{Name}  #{Id}";
}

internal sealed record ShipCabin(long Guid, int Position, int Id, string Name, int HeroId,
    string? LockReason, CabinType[] Options);
internal sealed partial record FleetShip(long Guid, int ShipId, string Name, bool Flagship, int Captain,
    ShipCabin[] Cabins, ShipType Type, string? TypeLockReason, int Crew,
    Figurehead? Figurehead, Figurehead[] FigureheadOptions, ShipGearSlot[] Gear);

internal static class FleetCatalog
{
    private static IEnumerable<string[]> Rows(string resource)
    {
        using var reader = new StreamReader(typeof(FleetCatalog).Assembly.GetManifestResourceStream(resource)!);
        while (reader.ReadLine() is string line) yield return line.Split('\t');
    }

    private static ShipType Parse(string[] row)
    {
        int N(int index) => int.Parse(row[index]);
        int[] Vector(int index) => row[index].Split(',', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
        return new(N(0), row[1].Replace("北回歸綫", "北回歸線"), N(2), N(3), N(4), Vector(5), Vector(6), N(7), N(8), N(9), N(10),
            N(11), N(12), N(13), N(14), N(15), N(16), row[17], N(18) != 0, N(19),
            Vector(20), Vector(21), Vector(22), row[23], N(24) != 0, N(25), row[26], row[27], N(28));
    }

    internal static readonly Dictionary<int,ShipType> Types = Rows("ShipTypes.tsv").Select(Parse).ToDictionary(x => x.Id);
    internal static readonly Dictionary<int,CabinType> Cabins = Rows("ShipCabins.tsv")
        .Select(r => new CabinType(int.Parse(r[0]), r[1], int.Parse(r[2]), r[3] == "1")).ToDictionary(x => x.Id);
    // ShipFigureheadConfig 的 22 款模型都有下列十款船首像的安裝位置。
    internal static readonly Dictionary<int,Figurehead> Figureheads = Rows("ShipFigureheads.tsv")
        .Select(r => new Figurehead(int.Parse(r[0]), r[1], r[2])).ToDictionary(x => x.Id);
}

internal sealed partial class SaveFile
{
    private sealed record ShipRow(FleetShip Ship, int TypeField, int FigureheadField, Dictionary<long,int> CabinFields,
        Dictionary<int,ShipStatRow> Properties, int RatioField, int CabinField, int GearField, int[] Rooms, int[] GearRows,
        int SailingDaysField, int NameField, int NameBoundary);

    internal FleetShip[] ReadFleet() => FleetRows(out _).Select(x => x.Ship).ToArray();

    private ShipRow[] FleetRows(out int capacityField, int? cargoUsed = null)
    {
        // 只走訪 PlayerShipHold → PlayerShipTeamData → BaseTeamData，排除世界與分艦隊。
        var root = Table(Pointer(12), 54);
        int start = Pointer(root[18]), end = Pointer(root[17]);
        int playerFleet = Pointer(Table(start, 11)[0]);
        int team = Pointer(Table(playerFleet, 1)[0]);
        var fleet = Table(team, 5, 6);
        Require(Scalar(team, fleet[1]) == Hero, "船隊擁有者與主角不符。");
        int[] rows = TableVector(fleet[2], 64).ToArray();
        Require(rows.Length > 0 && rows.Distinct().Count() == rows.Length, "船隊清單空白或重複。");
        var identities = new HashSet<long>();
        long Identity(int row, int field)
        {
            Require(field >= row + 4 && field <= row + Size(row) - 8 && field % 4 == 0, "船艦或艙室識別欄位異常。");
            long guid = Long(field);
            Require(guid > 0 && identities.Add(guid), "船艦或艙室識別碼無效或重複。");
            return guid;
        }

        // 艦隊共用貨艙的容量屬性也要與各船的載量合計一致。
        int cargoTable = Pointer(fleet[4]);
        var cargo = Table(cargoTable, 3);
        var bag = Table(Pointer(cargo[0]), 3);
        var capacity = Properties(bag[2], 1).SingleOrDefault(x => x.Id == 1);
        Require(capacity.Table > start && capacity.Table <= rows.Min() - 12 && Size(capacity.Table) == 12 &&
            capacity.Fields.Length == 2 && capacity.Fields[0] == capacity.Table + 4 &&
            capacity.Fields[1] == capacity.Table + 8, "艦隊貨艙容量結構不符。");
        capacityField = capacity.Fields[1];
        int total = Scalar(capacity.Table, capacityField);
        var result = new List<ShipRow>();
        int cargoBonus = 0;
        foreach (int row in rows)
        {
            int next = rows.Where(x => x > row).Append(end).Min();
            var ship = Table(row, 23);
            Require(row > start && row <= next - Size(row) && ship[0] == row + 8 && ship[2] == row + 12 &&
                ship[3] == row + 16 && ship[1] >= row + 20 && (ship[4] == 0 || ship[4] == row + 6) &&
                ship[20] == row + 7 && Flag(ship[20]) && ship[18] == 0 && ship[19] == 0 &&
                ship.Skip(5).All(p => p == 0 || p == row + 7 || p >= row + 20), "船隻歸屬或裝載結構不符。");
            // 位置與方向是內嵌向量，旋轉為四元數。不能只檢查欄位起點是否相同。
            int previousEnd=row+4;
            foreach (int field in Enumerable.Range(0,ship.Length).Where(i=>ship[i]!=0).OrderBy(i=>ship[i]))
            {
                int width=field switch { 1=>8, 4 or 20=>1, 5 or 15 or 16=>12, 6=>16, _=>4 };
                Require(field!=21 && ship[field]>=previousEnd && ship[field]<=row+Size(row)-width,
                    "船長、船況或裝載欄位重疊、越界或結構不明。");
                previousEnd=ship[field]+width;
            }
            long guid = Identity(row, ship[1]);
            int id = Scalar(row, ship[2]);
            int cabinList = Pointer(ship[9]), equipmentList = Pointer(ship[10]), owner = Pointer(ship[0]);
            var (name,nameAt)=ReadShipName(ship[3],guid,owner,id);
            // 換為較大船型時兩組向量一併附加，前方須有此船兩個向量欄位的位置。
            bool appended = equipmentList > end && equipmentList >= Pointer(root[1]) + 8 &&
                Int(equipmentList - 8) == ship[10] && Int(equipmentList - 4) == ship[9];
            int roomEnd = appended ? raw.Length : nameAt;
            Require(equipmentList >= row + Size(row) && equipmentList < cabinList && cabinList < roomEnd &&
                nameAt>=row+Size(row) && owner < next, "船裝、艙室與船名區段不符。");
            // ListShipEntry 21–25 的常駐載量加成依次為 2、4、6、8、10 格。
            if (ship[22] != 0)
            {
                int entries = Pointer(ship[22]), count = Int(entries);
                bool movedEntries = appended && entries >= Pointer(root[1]) + 4 && Int(entries - 4) == ship[22];
                Require(entries >= row + Size(row) && count is >= 0 and <= 128 &&
                    entries + 4 + 4 * count <= equipmentList && (entries + 4 + 4 * count <= nameAt || movedEntries),
                    "船隻詞條超出所選船的範圍。");
                for (int j = 0; j < count; j++)
                {
                    int entry = Int(entries + 4 + j * 4);
                    if (entry is >= 21 and <= 25) cargoBonus += 2 * (entry - 20);
                }
            }
            var type = FleetCatalog.Types.GetValueOrDefault(id);
            int[] cabins = TableVector(ship[9], 128).ToArray();
            int lower = cabinList + 4 + cabins.Length * 4;
            foreach (int t in cabins.Order())
            {
                Require(t >= lower && t <= roomEnd - Size(t), "船艙資料重疊或超出範圍。");
                lower = t + Size(t);
            }
            var ids = cabins.Select(t => Scalar(t, Table(t, 7)[0])).ToArray();
            var equipment = TableVector(ship[10], 64).ToArray();
            var slots = equipment.Select(t => Scalar(t, Table(t, 5)[4])).ToArray();
            bool layout = type != null && ids.Length == type.CabinCount &&
                type.Changeable.Length == ids.Length && type.CabinIds.Length == ids.Length &&
                type.CabinIds.All(FleetCatalog.Cabins.ContainsKey) &&
                ids.All(FleetCatalog.Cabins.ContainsKey);
            type ??= new(id, "未收錄船型", 0, 0, ids.Length, [], [], 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                "未收錄", true, 0, [], [], [], "", false, 0, "", "", 0);
            var gear = ReadShipGear(equipment, equipmentList, cabinList, type);
            bool fitted = slots.SequenceEqual(type.EquipmentSlots) &&
                gear.All(g => g.Kind == 1 || g.LockReason == null);
            int figureheadField = 0;
            Figurehead? figurehead = null;
            // OwnedEquipments 的槽型 1 是船首像。只允許更換唯一且已存在的第 0 格。
            if (fitted && slots.Count(x => x == 1) == 1 && type.ModelId is >= 110 and <= 340)
            {
                int item = equipment[Array.IndexOf(slots, 1)];
                var equip = Table(item, 5);
                if (item >= equipmentList + 4 + equipment.Length * 4 && item <= cabinList - Size(item) &&
                    equip[0] == item + 4 && equip[1] == 0 && equip[2] == 0 && equip[3] == 0 &&
                    equip[4] == item + 8 && FleetCatalog.Figureheads.TryGetValue(Scalar(item, equip[0]), out figurehead))
                    figureheadField = equip[0];
            }
            var cabinFields = new Dictionary<long,int>();
            ShipCabin Cabin(int t, int index)
            {
                var fields = Table(t, 7);
                Require(t >= cabinList + 4 + cabins.Length * 4 && t <= roomEnd - Size(t) && fields[0] == t + 8 &&
                    fields[1] == t + (fields[5] == 0 ? 12 : 16) && (fields[5] == 0 || fields[5] == t + 12) &&
                    fields[2..5].All(p => p == 0 || p < t + 8) && fields[6] == t + 7,
                    "艙室資料不在所選船內，或欄位位置不符。");
                long key = Identity(t, fields[1]);
                cabinFields.Add(key, fields[0]);
                int cabinId = ids[index], hero = OptionalInt(t, fields, 5) ?? 0;
                var current = FleetCatalog.Cabins.GetValueOrDefault(cabinId) ?? new(cabinId, $"艙室 #{cabinId}", 0, false);
                string? reason = !layout ? "船型或艙位配置尚未核對。" :
                    Flag(fields[2]) || Flag(fields[3]) ? "此艙已鎖定或施工中。" :
                    cabinId is 104 or 110 ? $"修改器保護{current.Name}，此艙不可更換。" :
                    type.Fixed(index) || !current.Editable ? "船型固定位置或無法改造的艙室。" :
                    hero is >= 6001 and <= 6314 ? "此艙已有船員。可到「酒館與船員 → 已雇用船員」查看撤任選項。" :
                    hero != 0 ? "此艙已派任。固定同伴可到「角色與技能 → 職務派任」查看撤任選項，其他職務請先在遊戲內處理。" : null;
                var options = reason != null ? [current] : FleetCatalog.Cabins.Values
                    .Where(x => x.Id == cabinId || x.Id != 102 && x.Editable && ids.Count(v => v == x.Id) < x.Limit).ToArray();
                return new(key, index + 1, cabinId, current.Name, hero, reason, options);
            }
            var rooms = cabins.Select(Cabin).ToArray();
            var stats = ReadShipStats(ship[0], next, Pointer(root[1]));
            int crew = stats[8].Stat.Current!.Value;
            bool knownCabins = layout && ids.Take(type.FixedCabins.Length).SequenceEqual(type.FixedCabins);
            string? reason = !knownCabins
                ? "原船固定艙與船型資料不符。" :
                !fitted ? "船裝槽與此船型不符。" :
                cabins.Any(t => { var fields = Table(t, 7); return Flag(fields[2]) || Flag(fields[3]); })
                    ? "有艙室鎖定或施工中。" : null;
            string? legacyReason = reason ?? (type.Values().Any(pair => stats[pair.Id].Fields.Skip(pair.Id == 8 ? 1 : 0)
                    .Any(p => p == 0 || Int(p) != pair.Value))
                    ? "換型前請先修復船況或將自訂數值還原至原船型基準。" : null);
            // FBBaseShipData.SailingDays 獨立於本航次天數與屬性 50。零日可省略。
            int days = ship[8];
            int startDays = row + (ship[7] == row + 48 ? 52 : 48);
            bool addedCaptain = ship[7] == row + Size(row) - 4 && ship[22] != 0 &&
                Vtable(row) > end && Int(Vtable(row) - 4) == row && Int(Pointer(ship[22]) - 4) == ship[22];
            Require(ship[7] == 0 || ship[7] == row + 48 || addedCaptain,"船長欄位位置不明。");
            bool knownDays = days == 0 ? ship[9] == startDays :
                days == startDays && ship[9] == days + 4 && Scalar(row,days) >= 0;
            var value = new FleetShip(guid, id, name, Flag(ship[4]), OptionalInt(row, ship, 7) ?? 0,
                rooms, type, reason, crew, figurehead, figurehead == null ? [] : FleetCatalog.Figureheads.Values.ToArray(), gear)
                { Stats = stats.ToDictionary(p => p.Key, p => p.Value.Stat), KnownCabins=knownCabins, LegacyTypeLockReason=legacyReason,
                    SailingDays = knownDays ? OptionalInt(row,ship,8) ?? 0 : null };
            result.Add(new(value, ship[2], figureheadField, cabinFields, stats, cargo[2], ship[9], ship[10], cabins, equipment, days,ship[3],nameAt));
        }
        Require(result.Count(x => x.Ship.Flagship) == 1 && result.Single(x => x.Ship.Flagship).Ship.Captain == Hero,
            "無法確定主角的旗艦。");
        Require(result.Sum(x => (long)x.Properties[14].Stat.Base) == total, "船隊總載量與各船合計不符。");
        int reserved = OptionalInt(cargoTable, cargo, 1) ?? 0;
        Require(reserved >= 0 && cargo[0] == cargoTable + 4 && cargo[2] == cargoTable + Size(cargoTable) - 4 &&
            (cargo[1] == 0 ? Size(cargoTable) == 12 : cargo[1] == cargoTable + 8 && Size(cargoTable) == 16),
            "貨艙分配結構不符。");
        int warehouses = result.Sum(row => row.Ship.Cabins.Count(c => c.Id == 118));
        Require((long)total + 2L * warehouses + cargoBonus <= int.MaxValue, "艦隊載量超出整數範圍。");
        var space = new FleetSpace(total, warehouses, cargoUsed ?? ReadCargoStructure().Entries.Length,
            reserved, BitConverter.Int32BitsToSingle(Int(cargo[2])), cargoBonus);
        return result.Select(r => r with { Ship = r.Ship with { Space = space } }).ToArray();
    }

    private bool Flag(int field)
    {
        if (field == 0) return false;
        Require(raw[field] <= 1, "船隻或艙室狀態無法辨識。");
        return raw[field] == 1;
    }
}
