using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed partial class SaveFile
{
    private byte[] BuildShipChanges(long shipGuid, int shipId, IReadOnlyDictionary<long,int> cabins,
        int? figureheadId, IReadOnlyDictionary<int,int>? gear)
    {
        var rows = FleetRows(out int capacityField);
        var row = rows.SingleOrDefault(x => x.Ship.Guid == shipGuid)
            ?? throw new InvalidDataException("所選船隻不在主角艦隊。");
        var ship = row.Ship;
        var writes = new SortedDictionary<int,int>();
        void Set(int field, int value)
        {
            Require(field > 0 && field % 4 == 0 && writes.TryAdd(field, value), "船隻欄位缺失或重疊。");
        }

        var target = shipId == ship.ShipId ? ship.Type : FleetCatalog.Types.GetValueOrDefault(shipId)
            ?? throw new InvalidDataException("未收錄指定的船型。");
        var plan = ship.Plan(target, cabins);
        if (plan.Rearranges && (cabins.Count != 0 || gear?.Count > 0 || figureheadId != ship.Figurehead?.Id && figureheadId != null))
            throw new InvalidDataException("新船的艙位或裝備位置不同，請先單獨更換船型，再編輯新配置。");
        if (shipId != ship.ShipId)
        {
            Set(row.TypeField, shipId);
            foreach (var (id, value) in target.Values())
            {
                // 保留實際水手人數。完整耐久、基礎值與原值同步更新。
                foreach (int field in row.Properties[id].Fields.Skip(id == 8 ? 1 : 0))
                    if (Int(field) != value) Set(field, value);
            }
            if (plan.Space.Base != ship.Space.Base) Set(capacityField, plan.Space.Base);
        }
        if (plan.Space.Ratio != ship.Space.Ratio)
            Set(row.RatioField, BitConverter.SingleToInt32Bits(plan.Space.Ratio));
        PlanShipGear(row, gear, Set);

        if (figureheadId is int figure && figure != ship.Figurehead?.Id)
        {
            Require(ship.FigureheadOptions.Any(f => f.Id == figure), "此船沒有可用的船首像槽，或船首像不相容。");
            Set(row.FigureheadField, figure);
        }

        foreach (var (guid, id) in cabins)
        {
            var cabin = ship.Cabins.SingleOrDefault(x => x.Guid == guid)
                ?? throw new InvalidDataException("所選艙室不在這艘船上。");
            if (id == cabin.Id) continue;
            Require(cabin.Options.Any(c => c.Id == id), cabin.LockReason ?? $"第 {cabin.Position} 艙無法改成指定類型。");
            Set(row.CabinFields[guid], id);
        }
        if (writes.Count == 0) return raw;
        byte[] copy = (byte[])raw.Clone();
        foreach (var (offset, value) in writes)
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(offset, 4), value);
        if (!plan.Rearranges) return copy;

        // FlatBuffers 只能向前引用。舊艙與裝備整列複製，保留原 GUID、任職、狀態與槽序。
        using var writer = new InventoryWriter(copy);
        writer.Write(row.GearField);
        writer.Write(row.CabinField);
        int first = writer.Vector(row.GearField, plan.Gear.Length);
        for (int i = 0; i < plan.Gear.Length; i++)
        {
            int source = plan.Gear[i], item;
            if (source >= 0) item = writer.CopyItem(raw, row.GearRows[source]);
            else
            {
                int kind = target.EquipmentSlots[i];
                int index = target.EquipmentSlots.Take(i).Count(x => x == kind);
                item = index == 0 ? writer.BeginTable(12, 4, 0, 0, 0, 8) : writer.BeginTable(16, 4, 0, 0, 8, 12);
                writer.Write(plan.GearIds[i]);
                if (index > 0) writer.Write(index);
                writer.Write(kind);
            }
            writer.Point(first + i * 4, item);
        }
        first = writer.Vector(row.CabinField, plan.Rooms.Length);
        int count = plan.Rooms.Count(x => x < 0);
        long nextGuid = count == 0 ? 0 : NextItemGuid(ship.Guid, count);
        for (int i = 0; i < plan.Rooms.Length; i++)
        {
            int source = plan.Rooms[i], room;
            if (source >= 0) room = writer.CopyItem(raw, row.Rooms[source]);
            else
            {
                room = writer.BeginRow(20, 12, 8, 12, 0, 0, 0, 0, 7);
                writer.Write(1 << 24); // +7 IsFixedCabin，來源為船型的預設艙位表
                writer.Write(plan.CabinIds[i]);
                writer.Write(nextGuid++);
            }
            writer.Point(first + i * 4, room);
        }
        return writer.Finish();
    }

    internal byte[] WithShipChanges(long shipGuid, int shipId, IReadOnlyDictionary<long,int> cabins,
        int? figureheadId = null, IReadOnlyDictionary<int,int>? gear = null)
    {
        byte[] copy = BuildShipChanges(shipGuid, shipId, cabins, figureheadId, gear);
        if (ReferenceEquals(copy, raw)) return original;
        var candidate = Packed.Deflate(copy);
        VerifyShipChanges(candidate, shipGuid, shipId, cabins, figureheadId, gear);
        return candidate;
    }

    internal void VerifyShipChanges(byte[] candidate, long shipGuid, int shipId, IReadOnlyDictionary<long,int> cabins,
        int? figureheadId = null, IReadOnlyDictionary<int,int>? gear = null)
    {
        byte[] expected = BuildShipChanges(shipGuid, shipId, cabins, figureheadId, gear);
        var read = new SaveFile(candidate, Slot);
        Require(read.raw.AsSpan().SequenceEqual(expected), "船艦數值不符或其他資料遭到修改。");
        var actual = read.ReadFleet().SingleOrDefault(s => s.Guid == shipGuid);
        Require(actual != null && actual.ShipId == shipId && (figureheadId == null || actual.Figurehead?.Id == figureheadId) &&
            (gear == null || gear.All(pair => actual.Gear.Any(g => g.Position == pair.Key && g.Id == pair.Value))) &&
            cabins.All(change => actual.Cabins.Any(c => c.Guid == change.Key && c.Id == change.Value)),
            "船型、船裝或艙室回讀與預覽不符。");
    }
}
