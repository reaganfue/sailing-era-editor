using System;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record InventoryStock(int Quantity, int Minimum, int Maximum, string Reason, long[] Removable, int[] Prices)
{
    internal void Validate(int target)
    {
        if (Reason.Length!=0) throw new InvalidDataException(Reason);
        if (target<Minimum || target>Maximum) throw new InvalidDataException($"請輸入 {Minimum} 至 {Maximum} 件。");
    }
}

internal sealed partial class SaveFile
{
    // Build 12609440，Item 表 84。僅開放圖鑑內 pileNum=1、only=0、discardable=1 的一般物品。
    // 42001–42006 雖有同品多筆的樣本，但 only=1、discardable=0，未釐清前只顯示持有量。
    private InventoryStock BagQuantity(EquipmentStock stock,int itemId)
    {
        bool supported = itemId is >=36000 and <=36007 or >=36009 and <=36013 or >=40001 and <=40038;
        bool material = MaterialCategory(itemId)!="";
        Require(supported || material || itemId is >=42001 and <=42006,"僅支援已核對的一般物品、船材與交易貨品。");
        var matching = stock.Bag.Where(e=>e.Id==itemId).ToArray();
        long quantity = matching.Sum(e=>(long)e.Count);
        Require(quantity<=int.MaxValue, "背包件數超出支援範圍。");
        string reason = material ? MaterialLock(itemId) : supported ? "" : "此物品有唯一或不可丟棄的設定，僅供查閱。";
        if (reason.Length==0) reason =
            stock.Bag.Length==0 ? "無法核對物品識別碼。" :
            matching.Any(e=>e.Count!=1) || stock.Items.Any(e=>e.Item.Id==itemId) ? "此物品有未辨識的堆疊或裝備紀錄。" :
            matching.Length==0 && stock.Capacity==stock.Bag.Length ? "背包已滿。" : "";
        int n = (int)quantity;
        return reason.Length!=0 ? new(n,n,n,reason,Array.Empty<long>(),Array.Empty<int>()) :
            new(n,0,n+stock.Capacity-stock.Bag.Length,"",matching.Reverse().Select(e=>e.Guid).ToArray(),Array.Empty<int>());
    }

    internal InventoryStock ReadInventoryStock(int itemId) => CargoCatalog.Value.ContainsKey(itemId)
        ? CargoQuantity(ReadCargoHold(),itemId) : BagQuantity(EquipmentInventory(),itemId);

    private byte[] SetBagCount(EquipmentStock bag, int itemId, int target, out BagEntry[] expected)
    {
        var stock = BagQuantity(bag,itemId);
        stock.Validate(target);
        expected = bag.Bag;
        if (stock.Quantity==target) return raw;
        int add = Math.Max(0,target-stock.Quantity);
        long start = add==0 ? 0 : NextItemGuid(bag.Bag.Max(e=>e.Guid),add);
        var remove = stock.Removable.Take(Math.Max(0,stock.Quantity-target)).ToHashSet();
        expected = bag.Bag.Where(e=>!remove.Contains(e.Guid))
            .Concat(Enumerable.Range(0,add).Select(i=>new BagEntry(itemId,1,start+i))).ToArray();
        int[] tables = TableVector(bag.BagField,bag.Capacity).ToArray();
        using var writer = new InventoryWriter(raw);
        int pointer = writer.Vector(bag.BagField,expected.Length);
        for (int j=0;j<tables.Length;++j)
        {
            if (remove.Contains(bag.Bag[j].Guid)) continue;
            writer.Point(pointer,writer.CopyItem(raw,tables[j]));
            pointer += 4;
        }
        for (int j=0;j<add;++j,pointer+=4)
            writer.Point(pointer,writer.Item(itemId,1,start+j));
        if (add>0) MarkGainedItem(writer,itemId);
        return writer.Finish();
    }

    internal byte[] WithInventoryStock(int itemId,int target)
    {
        var expected = CargoCatalog.Value.ContainsKey(itemId) ?
            SetCargoCount(ReadCargoHold(),itemId,target,out _) : SetBagCount(EquipmentInventory(),itemId,target,out _);
        if (ReferenceEquals(expected,raw)) return original;
        var candidate = Packed.Deflate(expected);
        VerifyInventoryStock(candidate,itemId,target);
        return candidate;
    }

    internal void VerifyInventoryStock(byte[] candidate,int itemId,int target)
    {
        if (CargoCatalog.Value.ContainsKey(itemId))
        {
            var hold = ReadCargoHold();
            var expected = SetCargoCount(hold,itemId,target,out var retained);
            if (ReferenceEquals(expected,raw))
                Require(original.AsSpan().SequenceEqual(candidate),"貨品件數相同卻改寫了存檔。");
            else CheckCargo(candidate,expected,hold with { Entries = retained },itemId,
                target-retained.Count(e=>e.Id==itemId));
            return;
        }
        var stock = EquipmentInventory();
        var data = SetBagCount(stock,itemId,target,out var entries);
        var read = new SaveFile(candidate,Slot);
        Require(data.AsSpan().SequenceEqual(read.raw),"背包或其他存檔資料與預覽不符。");
        var after = read.EquipmentInventory();
        Require(stock.Capacity==after.Capacity && after.Bag.SequenceEqual(entries) && stock.Items.SequenceEqual(after.Items)
            && read.BagQuantity(after,itemId).Quantity==target, "背包庫存、裝備或容量回讀不符。");
        var gained=ReadGainedItems();
        Require(read.ReadGainedItems().SequenceEqual(target>0 && !gained.Contains(itemId) ? gained.Append(itemId) : gained),
            "背包物品取得紀錄回讀不符。");
    }
}
