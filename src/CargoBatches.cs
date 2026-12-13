using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record CargoUnit(int Id, long Guid, int BuyPrice, int Quality, int InitialQuality, string? LockReason);
internal sealed record CargoStore(int PortId, int Capacity, int? CostDate, CargoUnit[] Units);
internal sealed record CargoBatch(CargoUnit[] Units, int? Quality, int? BuyPrice);

internal sealed partial class SaveFile
{
    // FBPlayerItemDataT。品質與特級分欄，買價為每一件的成本，省略時為零。
    private CargoUnit ReadCargoUnit(CargoEntry entry)
    {
        int row = entry.Table;
        var fields = Table(row, (Short(Vtable(row))-4)/2);
        int price = OptionalInt(row,fields,3) ?? 0;
        int quality = OptionalInt(row,fields,5) ?? 0;
        var template = CargoCatalog.Value.GetValueOrDefault(entry.Id);
        string? reason = template == null ? "未核對的貨品" :
            template.Dlc != 0 ? "未核對 DLC" :
            fields.Length > 8 && fields[8] != 0 && raw[fields[8]] != 0 ? "商會貨品" :
            fields.Length > 6 && fields[6] != 0 && raw[fields[6]] != 0 ? "特級貨品" :
            (OptionalInt(row,fields,4) ?? 0) != 0 ? "補給品" :
            (OptionalInt(row,fields,7) ?? 0) != 0 ? "特殊狀態" :
            price < 0 || quality <= 0 || quality > template.Quality ? "買價或品質未核對" :
            !KnownLayout() ? "尚未核對的欄位排列" : null;
        return new(entry.Id,entry.Guid,price,quality,template?.Quality ?? 0,reason);

        bool KnownLayout() => fields.Length == 6 && fields[0] == row+4 && fields[1] == row+8 && fields[4] == 0 &&
            (fields[3] == 0
                ? Size(row) == 24 && fields[2] == row+16 && fields[5] == row+12
                : Size(row) is 28 or 32 && fields[2] == row+20 && fields[3] == row+12 && fields[5] == row+16);
    }

    internal CargoUnit[] ReadCargoUnits() => ReadCargoHold().Entries.Select(ReadCargoUnit).ToArray();

    // 世界商港的 Store.CargoSlots 另存每件商品。空倉也可能有 StartCostDate，
    // 只讀取庫存，不推算費用或移動貨物。
    internal CargoStore[] ReadCargoStores()
    {
        var world = Table(Pointer(Table(Pointer(12),54)[29]),2);
        var seen = new HashSet<int>();
        var guids = ReadCargoHold().Entries.Select(e=>e.Guid).ToHashSet();
        var result = new List<CargoStore>();
        foreach (int row in TableVector(world[1],4096))
        {
            var port = Table(row,18);
            int id = Scalar(row,port[1]);
            Require(id > 0 && seen.Add(id),"世界港口編號無效或重複。");
            if (WorldPorts.Kind(id) != 1) continue;
            int store = Pointer(port[3]), end = Pointer(port[2]);
            var fields = Table(store,4);
            int capacity = Scalar(store,fields[1]);
            int? date = OptionalInt(store,fields,2);
            Require(store >= row + Size(row) && store <= end - Size(store) &&
                Scalar(store,fields[0]) == id && capacity is > 0 and <= 4096 &&
                fields[0] == store+4 && fields[1] == store+8 &&
                (date == null ? Size(store)==16 : Size(store)==20 && fields[2]==store+12) &&
                fields[3] == store + Size(store) - 4 && Pointer(fields[3]) == store + Size(store),
                $"無法核對港口 #{id} 的倉庫。");
            var entries = TableVector(fields[3],capacity).Select(ReadCargoEntry).ToArray();
            Require(entries.All(e=>e.Table <= end-Size(e.Table) && guids.Add(e.Guid)) &&
                (entries.Length == 0 ? Pointer(fields[3])+4 : entries[0].Table + Size(entries[0].Table)) == end,
                $"港口 #{id} 倉庫的貨品超出區段或識別碼重複。");
            result.Add(new(id,capacity,date,entries.Select(ReadCargoUnit).ToArray()));
        }
        return result.ToArray();
    }

    private byte[] BuildCargoBatch(CargoBatch batch, out CargoUnit[] expected)
    {
        var hold = ReadCargoHold();
        expected = hold.Entries.Select(ReadCargoUnit).ToArray();
        Require(batch.Units.Length > 0 && (batch.Quality != null || batch.BuyPrice != null),
            "請選擇普通貨品並填寫品質或買入成本。");
        var item = batch.Units[0];
        Require(batch.Quality == null || batch.Quality > 0 && batch.Quality <= item.InitialQuality,
            $"品質請輸入 1 至初始值 {item.InitialQuality}。");
        Require(batch.BuyPrice is null or >= 0,"買入成本不可為負數。");
        var indices = expected.Select((unit,i)=>(unit.Guid,i)).ToDictionary(p=>p.Guid,p=>p.i);
        var changes = new HashSet<int>();
        foreach (var unit in batch.Units)
        {
            Require(indices.Remove(unit.Guid,out int index) && expected[index] == unit && unit.Id == item.Id,
                "貨品識別碼重複、混入不同品項或原值已改變。");
            Require(unit.LockReason == null,$"{unit.LockReason}僅供查閱。");
            expected[index] = unit with { Quality=batch.Quality ?? unit.Quality, BuyPrice=batch.BuyPrice ?? unit.BuyPrice };
            if (expected[index] != unit) changes.Add(index);
        }
        if (changes.Count == 0) return raw;

        // 比照原生的零成本和有買價兩種排列，避免改動共用 vtable 或覆蓋省略的欄位。
        using var writer = new InventoryWriter(raw);
        int pointer = writer.Vector(hold.Field,expected.Length);
        for (int i=0; i<expected.Length; ++i, pointer+=4)
        {
            var unit = expected[i];
            int row;
            if (!changes.Contains(i)) row = writer.CopyItem(raw,hold.Entries[i].Table);
            else if (unit.BuyPrice == 0) row = writer.Item(unit.Id,1,unit.Guid,unit.Quality);
            else
            {
                row = writer.BeginRow(28,20,4,8,20,12,0,16);
                writer.Write(unit.Id);
                writer.Write(1);
                writer.Write(unit.BuyPrice);
                writer.Write(unit.Quality);
                writer.Write(unit.Guid);
            }
            writer.Point(pointer,row);
        }
        return writer.Finish();
    }

    internal byte[] WithCargoBatch(CargoBatch batch)
    {
        var data = BuildCargoBatch(batch,out var expected);
        if (ReferenceEquals(data,raw)) return original;
        byte[] result = Packed.Deflate(data);
        CheckCargoBatch(result,data,expected);
        return result;
    }

    internal void VerifyCargoBatch(byte[] candidate, CargoBatch batch)
    {
        byte[] data = BuildCargoBatch(batch,out var expected);
        if (ReferenceEquals(data,raw))
            Require(original.AsSpan().SequenceEqual(candidate),"貨品品質與成本相同卻改寫了存檔。");
        else CheckCargoBatch(candidate,data,expected);
    }

    private void CheckCargoBatch(byte[] candidate, byte[] data, CargoUnit[] expected)
    {
        var read = new SaveFile(candidate,Slot);
        Require(data.AsSpan().SequenceEqual(read.raw) && read.ReadCargoUnits().SequenceEqual(expected) &&
            read.ReadGainedItems().SequenceEqual(ReadGainedItems()) && read.Coins == Coins && read.Earned == Earned,
            "貨品順序、品質、買價或其他存檔資料與預覽不符。");
    }
}
