using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record CargoUnit(int Id, long Guid, int BuyPrice, int Quality, int InitialQuality, string? LockReason);
internal sealed record CargoStore(int PortId, int Capacity, int? CostDate, CargoUnit[] Units);
internal sealed record CargoBatch(CargoUnit[] Units, int? Quality, int? BuyPrice, int? PortId=null);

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
            HiddenCargo(entry.Id) ? "原版圖鑑隱藏，保留既有貨品" :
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

    internal CargoUnit[] ReadCargoUnits() => ReadCargoStructure().Entries.Select(ReadCargoUnit).ToArray();

    private sealed record StoreRow(CargoStore Store, int Field, CargoEntry[] Entries);

    // 查閱可獨立於艦隊容量。寫入前一律另核對艦隊與全部商港的識別碼。
    private StoreRow[] StoreRows(CargoHold? hold)
    {
        var root = Table(Pointer(12),54);
        var world = Table(Pointer(root[29]),2);
        var seen = new HashSet<int>();
        var guids = hold?.Entries.Select(e=>e.Guid).ToHashSet() ?? new HashSet<long>();
        var result = new List<StoreRow>();
        int boundary=Pointer(root[28]);
        foreach (int row in TableVector(world[1],4096))
        {
            var port = Table(row,18);
            int id = Scalar(row,port[1]);
            int upper=boundary;
            boundary=row;
            Require(row+Size(row)<=upper && id > 0 && seen.Add(id),"世界港口區段或編號不符。");
            if (WorldPorts.Kind(id) != 1) continue;
            int store = Pointer(port[3]), end = Pointer(port[2]);
            var fields = Table(store,4);
            int capacity = Scalar(store,fields[1]);
            int? date = OptionalInt(store,fields,2);
            Require(store >= row + Size(row) && store <= end - Size(store) && end<upper &&
                Scalar(store,fields[0]) == id && capacity is > 0 and <= 4096 &&
                fields[0] == store+4 && fields[1] == store+8 &&
                (date == null ? Size(store)==16 : Size(store)==20 && fields[2]==store+12) &&
                fields[3] == store + Size(store) - 4,
                $"無法核對港口 #{id} 的倉庫。");
            int vector=Pointer(fields[3]);
            var entries = TableVector(fields[3],capacity).Select(ReadCargoEntry).ToArray();
            Require(entries.All(e=>guids.Add(e.Guid)),$"港口 #{id} 的貨品識別碼重複。");
            if (vector==store+Size(store))
                Require(entries.All(e=>e.Table <= end-Size(e.Table)) &&
                    (entries.Length==0 ? vector+4 : entries[0].Table+Size(entries[0].Table))==end,
                    $"港口 #{id} 倉庫的貨品超出區段。");
            else
            {
                // 只接受本工具附加在原檔尾端、帶有本倉欄位位址的向量。
                Require(vector-4>=ExplorationTail(root) && Int(vector-4)==fields[3],
                    $"港口 #{id} 的倉庫清單來源不符。");
                int next=vector+4+entries.Length*4;
                foreach (var entry in entries)
                {
                    Require(entry.Table>=next && entry.Table-next<=23,$"港口 #{id} 的倉庫貨品位置不符。");
                    next=entry.Table+Size(entry.Table);
                }
            }
            result.Add(new(new(id,capacity,date,entries.Select(ReadCargoUnit).ToArray()),fields[3],entries));
        }
        return result.ToArray();
    }

    internal CargoStore[] ReadCargoStores(bool checkFleet=true) =>
        StoreRows(checkFleet ? ReadCargoStructure() : null).Select(r=>r.Store).ToArray();

    private static StoreRow FindStore(StoreRow[] stores,int portId) =>
        stores.SingleOrDefault(s=>s.Store.PortId==portId)
            ?? throw new System.IO.InvalidDataException("找不到所選商港倉庫。");

    internal static (int Quantity,int Room,string Reason) WarehouseStatus(CargoStore store,int itemId)
    {
        int count=store.Units.Count(u=>u.Id==itemId);
        int room=store.Capacity-store.Units.Length;
        string issue=CargoIssue(itemId);
        if (issue.Length==0 && room<=0) issue="此港口倉庫已滿。";
        return (count,issue.Length==0 ? room : 0,issue);
    }

    // 直接增加所選商港的普通貨，不執行寄放、提領或結清。空倉也可能已有 StartCostDate。
    private byte[] BuildWarehouseCargo(int portId,int itemId,int amount,out CargoStore before)
    {
        var hold=ReadCargoStructure();
        var stores=StoreRows(hold);
        var row=FindStore(stores,portId);
        before=row.Store;
        return AppendWarehouseCargo(hold,stores,row,itemId,amount);
    }

    private byte[] AppendWarehouseCargo(CargoHold hold,StoreRow[] stores,StoreRow row,int itemId,int amount)
    {
        var status=WarehouseStatus(row.Store,itemId);
        Require(status.Reason.Length==0,status.Reason);
        Require(amount>0 && amount<=status.Room,$"請輸入 1 至 {status.Room} 件，不能超過倉庫空位。");
        long highest=stores.SelectMany(s=>s.Entries).Select(e=>e.Guid).Append(hold.HighestGuid).Max();
        return AppendCargo(row.Field,row.Entries,highest,itemId,amount,warehouse:true);
    }

    internal byte[] WithWarehouseCargo(int portId,int itemId,int amount)
    {
        var data=BuildWarehouseCargo(portId,itemId,amount,out var before);
        var result=Packed.Deflate(data);
        CheckWarehouseCargo(result,data,before,itemId,amount);
        return result;
    }

    internal void VerifyWarehouseCargo(byte[] candidate,int portId,int itemId,int amount)
    {
        var data=BuildWarehouseCargo(portId,itemId,amount,out var before);
        CheckWarehouseCargo(candidate,data,before,itemId,amount);
    }

    private void CheckWarehouseCargo(byte[] candidate,byte[] data,CargoStore before,int itemId,int amount)
    {
        var read=new SaveFile(candidate,Slot);
        var after=read.ReadCargoStores().SingleOrDefault(s=>s.PortId==before.PortId);
        int quality=CargoCatalog.Value[itemId].Quality;
        var gained=ReadGainedItems();
        Require(data.AsSpan().SequenceEqual(read.raw) && after!=null &&
            after.Capacity==before.Capacity && after.CostDate==before.CostDate &&
            after.Units.Length==before.Units.Length+amount &&
            after.Units.Take(before.Units.Length).SequenceEqual(before.Units) &&
            after.Units.Skip(before.Units.Length).All(u=>u.Id==itemId && u.BuyPrice==0 && u.Quality==quality) &&
            read.ReadGainedItems().SequenceEqual(gained.Contains(itemId) ? gained : gained.Append(itemId)) &&
            read.ReadCargoUnits().SequenceEqual(ReadCargoUnits()) && read.Coins==Coins && read.Earned==Earned,
            "港口倉庫、取得紀錄或其他存檔資料與預覽不符。");
    }

    internal static InventoryStock WarehouseStock(CargoStore store,int itemId)
    {
        var status=WarehouseStatus(store,itemId);
        var removable=store.Units.Reverse().Where(u=>u.Id==itemId && u.LockReason==null).ToArray();
        string reason=HiddenCargo(itemId) ? "原版圖鑑隱藏，僅可新增一般貨品。" :
            removable.Length==0 ? status.Reason : "";
        return new(status.Quantity,status.Quantity-removable.Length,status.Quantity+status.Room,reason,
            removable.Select(u=>u.Guid).ToArray(),removable.Select(u=>u.BuyPrice).ToArray());
    }

    private byte[] BuildWarehouseStock(int portId,int itemId,int target,out CargoStore before,out CargoUnit[] retained)
    {
        var hold=ReadCargoStructure();
        var stores=StoreRows(hold);
        var row=FindStore(stores,portId);
        before=row.Store;
        var stock=WarehouseStock(before,itemId);
        stock.Validate(target);
        retained=before.Units;
        if (target==stock.Quantity) return raw;
        if (target>stock.Quantity) return AppendWarehouseCargo(hold,stores,row,itemId,target-stock.Quantity);
        var remove=stock.Removable.Take(stock.Quantity-target).ToHashSet();
        retained=before.Units.Where(u=>!remove.Contains(u.Guid)).ToArray();
        using var writer=new InventoryWriter(raw);
        writer.Write(row.Field);
        int pointer=writer.Vector(row.Field,retained.Length);
        foreach (var entry in row.Entries)
        {
            if (remove.Contains(entry.Guid)) continue;
            writer.Point(pointer,writer.CopyItem(raw,entry.Table));
            pointer+=4;
        }
        return writer.Finish();
    }

    internal byte[] WithWarehouseStock(int portId,int itemId,int target)
    {
        var data=BuildWarehouseStock(portId,itemId,target,out var before,out var retained);
        if (ReferenceEquals(data,raw)) return original;
        var result=Packed.Deflate(data);
        CheckWarehouseStock(result,data,before,retained,itemId,target);
        return result;
    }

    internal void VerifyWarehouseStock(byte[] candidate,int portId,int itemId,int target)
    {
        var data=BuildWarehouseStock(portId,itemId,target,out var before,out var retained);
        if (ReferenceEquals(data,raw))
            Require(original.AsSpan().SequenceEqual(candidate),"倉庫件數相同卻改寫了存檔。");
        else CheckWarehouseStock(candidate,data,before,retained,itemId,target);
    }

    private void CheckWarehouseStock(byte[] candidate,byte[] data,CargoStore before,CargoUnit[] retained,int itemId,int target)
    {
        int delta=target-before.Units.Count(u=>u.Id==itemId);
        if (delta>0) CheckWarehouseCargo(candidate,data,before,itemId,delta);
        else CheckCargoBatch(candidate,data,retained,before.PortId);
    }

    private byte[] BuildCargoBatch(CargoBatch batch, out CargoUnit[] expected)
    {
        var hold = ReadCargoStructure();
        var store = batch.PortId is int portId ? FindStore(StoreRows(hold),portId) : null;
        var entries = store?.Entries ?? hold.Entries;
        expected = entries.Select(ReadCargoUnit).ToArray();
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
        if (store!=null) writer.Write(store.Field);
        int pointer = writer.Vector(store?.Field ?? hold.Field,expected.Length);
        for (int i=0; i<expected.Length; ++i, pointer+=4)
        {
            var unit = expected[i];
            int row;
            if (!changes.Contains(i)) row = writer.CopyItem(raw,entries[i].Table);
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
        CheckCargoBatch(result,data,expected,batch.PortId);
        return result;
    }

    internal void VerifyCargoBatch(byte[] candidate, CargoBatch batch)
    {
        byte[] data = BuildCargoBatch(batch,out var expected);
        if (ReferenceEquals(data,raw))
            Require(original.AsSpan().SequenceEqual(candidate),"貨品品質與成本相同卻改寫了存檔。");
        else CheckCargoBatch(candidate,data,expected,batch.PortId);
    }

    private void CheckCargoBatch(byte[] candidate, byte[] data, CargoUnit[] expected,int? portId)
    {
        var read = new SaveFile(candidate,Slot);
        Require(data.AsSpan().SequenceEqual(read.raw) &&
            read.ReadCargoUnits().SequenceEqual(portId==null ? expected : ReadCargoUnits()) &&
            read.ReadGainedItems().SequenceEqual(ReadGainedItems()) && read.Coins == Coins && read.Earned == Earned,
            "貨品順序、品質、買價或其他存檔資料與預覽不符。");
        if (portId!=null)
        {
            var before=ReadCargoStores();
            var after=read.ReadCargoStores();
            Require(before.Length==after.Length && before.Zip(after).All(pair=>
                pair.First.PortId==pair.Second.PortId && pair.First.Capacity==pair.Second.Capacity &&
                pair.First.CostDate==pair.Second.CostDate &&
                pair.Second.Units.SequenceEqual(pair.First.PortId==portId ? expected : pair.First.Units)),
                "港口倉庫、貨品或計費紀錄與預覽不符。");
        }
    }
}
