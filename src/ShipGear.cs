using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record ShipGearType(int Id, int Kind, int Type, bool Unique, string Name, string Effect, string Icon)
{
    internal string Category => Type switch
    {
        1 => "側舷炮", 2 => "船首像", 3 => "輔助帆", 4 => "船首帆", 5 => "船尾帆",
        6 => "裝甲", 7 => "船首炮", 8 => "船尾炮", 9 => "船尾樓", 10 => "撞角",
        11 => "水雷", 13 => "信號彈", _ => "未收錄船裝"
    };

    public override string ToString() => $"{Category} · {Name}  #{Id}";
}

internal sealed record ShipGearSlot(int Position, string Name, int Kind, int SlotIndex,
    ShipGearType Current, string? LockReason, ShipGearType[] Options)
{
    internal int Id => Current.Id;
}

internal static class ShipGearCatalog
{
    // Build 12609440。以 ShipEquipmentOutput 可取得的裝備對照 ShipEquipment 及
    // ShipEquipmentType。Kind 是船型槽位，Type 是裝備類別，唯一性按類別計算。
    internal static readonly IReadOnlyDictionary<int,ShipGearType> Items = Load().ToDictionary(x => x.Id);

    private static IEnumerable<ShipGearType> Load()
    {
        using var reader = new StreamReader(typeof(ShipGearCatalog).Assembly.GetManifestResourceStream("ShipGear.tsv")!);
        while (reader.ReadLine() is string line)
        {
            var r = line.Split('\t');
            yield return new(int.Parse(r[0]), int.Parse(r[1]), int.Parse(r[2]), r[3] == "1", r[4], r[5], r[6]);
        }
    }

    internal static bool Fits(IReadOnlyList<int> kinds, IReadOnlyList<int> ids)
    {
        if (kinds.Count == 0 || kinds.Count != ids.Count) return false;
        var unique = new HashSet<int>();
        for (int i = 0; i < ids.Count; i++)
            if (!Items.TryGetValue(ids[i], out var item) || item.Kind != kinds[i] ||
                item.Unique && !unique.Add(item.Type)) return false;
        return true;
    }

    internal static string SlotName(int kind) => kind switch
    {
        1 => "船首像", 2 => "船首", 3 => "船帆", 4 => "裝甲", 5 => "船尾", 6 => "側舷",
        _ => $"未知船裝槽 #{kind}"
    };
}

internal sealed partial class SaveFile
{
    private ShipGearSlot[] ReadShipGear(int[] equipment, int equipmentList, int cabinList, ShipType type)
    {
        // 核對向量與每筆 FBPlayerShipEquipment 的實體範圍，拒絕跨船、別名及重疊指標。
        int lower = equipmentList + 4 + equipment.Length * 4;
        foreach (int row in equipment.Order())
        {
            Require(row >= lower && row <= cabinList - Size(row), "船裝資料超出所選船的裝備區段或有重疊。");
            lower = row + Size(row);
        }
        int[] ids = new int[equipment.Length], kinds = new int[equipment.Length], indexes = new int[equipment.Length];
        bool indexed = true;
        for (int i = 0; i < equipment.Length; i++)
        {
            int row = equipment[i];
            var f = Table(row, 5);
            int size = f[3] == 0 ? 12 : 16;
            Require(f[0] == row + 4 && f[1] == 0 && f[2] == 0 && (f[3] == 0 || f[3] == row + 8) &&
                f[4] == row + size - 4 && (Size(row) == size || Size(row) == size + 2), "船裝欄位位置或長度不符。");
            ids[i] = Scalar(row, f[0]);
            kinds[i] = Scalar(row, f[4]);
            indexes[i] = OptionalInt(row, f, 3) ?? 0;
            Require(indexes[i] >= 0 && indexes[i] < equipment.Length, "船裝同類位置超出範圍。");
            indexed &= indexes[i] == kinds.Take(i).Count(k => k == kinds[i]);
        }

        string? reason = !indexed || !kinds.SequenceEqual(type.EquipmentSlots) ? "裝備位置與船型槽位不符。" :
            !ShipGearCatalog.Fits(kinds, ids) ? "現有裝備或裝配限制尚未核對。" : null;
        var items = ids.Select((id, i) => ShipGearCatalog.Items.GetValueOrDefault(id) ??
            new ShipGearType(id, kinds[i], 0, false, $"船裝 #{id}", "", "")).ToArray();
        var slots = new ShipGearSlot[equipment.Length];
        for (int i = 0; i < slots.Length; i++)
        {
            int kind = kinds[i];
            string name = ShipGearCatalog.SlotName(kind);
            if (kinds.Count(k => k == kind) > 1) name += $" {indexes[i] + 1}";
            string? locked = reason ?? (kind == 1 ? "請使用船首像選單更換。" : null);
            var options = locked != null ? [items[i]] : ShipGearCatalog.Items.Values.Where(x => x.Kind == kind &&
                (!x.Unique || x.Type == items[i].Type || !items.Any(y => y.Type == x.Type))).ToArray();
            slots[i] = new(i + 1, name, kind, indexes[i], items[i], locked, options);
        }
        return slots;
    }

    private void PlanShipGear(ShipRow row, IReadOnlyDictionary<int,int>? gear, Action<int,int> set)
    {
        if (gear == null || gear.Count == 0) return;
        var slots = row.Ship.Gear;
        var ids = slots.Select(s => s.Id).ToArray();
        foreach (var (position, id) in gear)
        {
            Require(position > 0 && position <= slots.Length, "指定的船裝位置不存在。");
            var slot = slots[position - 1];
            Require(slot.LockReason == null && slot.Options.Any(x => x.Id == id),
                slot.LockReason ?? $"{slot.Name}無法安裝指定裝備。");
            ids[position - 1] = id;
        }
        // 兩個槽各自可選同一種限裝類別，提交前仍須核對整艘船的最終配置。
        Require(ShipGearCatalog.Fits(slots.Select(s => s.Kind).ToArray(), ids), "同一艘船重複安裝了限定一件的船裝。");
        foreach (var slot in slots)
        {
            int i = slot.Position - 1;
            if (slot.Id == ids[i]) continue;
            int item = row.GearRows[i];
            int field = Table(item, 5)[0];
            Require(field == item + 4 && Scalar(item, field) == slot.Id, "船裝編號或欄位位置不符。");
            set(field, ids[i]);
        }
    }
}
