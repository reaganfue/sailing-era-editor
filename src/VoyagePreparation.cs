using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

[Flags]
internal enum Preparation
{
    None = 0, Hull = 1, Rudder = 2, Sail = 4, Morale = 8, Supply = 16,
    All = Hull | Rudder | Sail | Morale | Supply
}

internal sealed partial record FleetShip
{
    internal ShipStat[] PlanPreparation(Preparation selected)
    {
        var targets = new Dictionary<int,int>();
        void Fill(Preparation option, int id)
        {
            if (!selected.HasFlag(option)) return;
            if (!Stats.TryGetValue(id, out var stat) || stat.Current is not int now ||
                now < 0 || id == 1 && now == 0 || stat.Base <= 0)
                throw new InvalidDataException($"{Name} 的{ShipStat.CurrentNames[id]}或上限無法核對。");
            if (now < stat.Base) targets.Add(id, stat.Base);
        }
        Fill(Preparation.Hull, 1);
        Fill(Preparation.Rudder, 3);
        Fill(Preparation.Sail, 4);
        Fill(Preparation.Morale, 18);
        return targets.Count == 0 ? [] : PlanStats(new Dictionary<int,int>(), targets).Changes;
    }
}

internal sealed partial class SaveFile
{
    private byte[] BuildPreparation(Preparation selected)
    {
        Require((selected & ~Preparation.All) == 0, "不支援的出航整備項目。");
        if (selected == Preparation.None) return raw;
        var rows = FleetRows(out _);
        var changes = rows.SelectMany(row => row.Ship.PlanPreparation(selected)
            .Select(stat => (row.Properties[stat.Id], stat))).ToArray();
        var next = WriteShipStats(changes);
        if (!selected.HasFlag(Preparation.Supply)) return next;

        // 只在記憶體中串接，補給驗證失敗時不交出前一階段的船艦變更。
        var prepared = ReferenceEquals(next, raw) ? this : new SaveFile(Packed.Deflate(next), Slot);
        var resources = prepared.ReadVoyageResources();
        if (resources.SupplyIssue != null) throw new InvalidDataException(resources.SupplyIssue);
        if (resources.Supply >= resources.Capacity) return next;
        return prepared.BuildVoyageResources(resources.Experience, resources.Capacity, resources.SupplySlots, out _);
    }

    internal byte[] WithPreparation(Preparation selected)
    {
        var next = BuildPreparation(selected);
        if (ReferenceEquals(next, raw)) return original;
        var result = Packed.Deflate(next);
        VerifyPreparation(result, selected);
        return result;
    }

    internal void VerifyPreparation(byte[] candidate, Preparation selected)
    {
        var read = new SaveFile(candidate, Slot);
        Require(read.raw.AsSpan().SequenceEqual(BuildPreparation(selected)) &&
            read.Coins == Coins && read.Earned == Earned && read.FleetExperience == FleetExperience,
            "整備結果與預覽不符，或其他資料有變動。");
        var before = ReadFleet();
        var after = read.ReadFleet();
        Require(before.Length == after.Length, "整備後船艦數量不符。");
        for (int i = 0; i < before.Length; i++)
        {
            var ship = before[i];
            var updated = after[i];
            var expected = ship.PlanPreparation(selected).ToDictionary(stat => stat.Id);
            Require(ship.Guid == updated.Guid && ship.ShipId == updated.ShipId && ship.SailingDays == updated.SailingDays &&
                ship.Stats.Count == updated.Stats.Count && ship.Stats.All(pair =>
                    updated.Stats.TryGetValue(pair.Key, out var actual) && actual == expected.GetValueOrDefault(pair.Key, pair.Value)),
                $"{ship.Name} 的耐久、士氣或其他屬性回讀不符。");
        }
        var resources = ReadVoyageResources();
        if (selected.HasFlag(Preparation.Supply) && resources.Supply < resources.Capacity)
            resources = resources.Plan(resources.Experience, resources.Capacity, resources.SupplySlots);
        Require(read.ReadVoyageResources() == resources, "整備後艦隊補給或艙位回讀不符。");
    }
}
