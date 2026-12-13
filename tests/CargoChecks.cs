using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class CargoChecks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("貨艙驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("未攔截貨艙異常，" + reason);
    }

    internal static void Run(string root)
    {
        using var catalog = new StreamReader(typeof(CargoChecks).Assembly.GetManifestResourceStream("ItemCatalog.tsv")!);
        var ids = catalog.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.Split('\t')).Where(r => r[0] == "貨物").Select(r => int.Parse(r[1])).ToArray();
        Require(ids.Length == 155 && ids.All(id => SaveFile.CargoCategory(id) != "") &&
            ids.Select(SaveFile.CargoCategory).Distinct().Count() == 10 &&
            SaveFile.CargoCategory(21117) == "食品" && SaveFile.CargoCategory(22340) == "冰島特產", "貨品分類");

        string folder = Path.Combine(root, "PlayerData");
        byte[] original = File.ReadAllBytes(Path.Combine(folder, "0"));
        var file = new SaveFile(original, 0);
        const int cotton = 22101, wheat = 21102, dagger = 31000;
        Require(file.ReadCargo(cotton) == (9, 4, "") && file.ReadCargo(wheat) == (0, 4, ""), "棉花、空位或未持有小麥");
        byte[] candidate = file.WithCargo(wheat, 3);
        file.VerifyCargo(candidate, wheat, 3);
        var added = new SaveFile(candidate, 0);
        Require(added.ReadCargo(wheat) == (3, 1, "") && added.ReadCargo(cotton) == (9, 1, "") &&
            added.ReadGainedItems().SequenceEqual(file.ReadGainedItems().Append(wheat)), "新增小麥與取得紀錄");
        var full = new SaveFile(added.WithCargo(cotton, 1), 0);
        Require(full.ReadCargo(cotton) is { Quantity: 10, Room: 0, Reason.Length: > 0 } &&
            full.ReadGainedItems().SequenceEqual(added.ReadGainedItems()), "已有貨品增量、填滿及去重");
        Reject(() => full.WithCargo(wheat, 1), "貨艙已滿");
        Reject(() => file.WithCargo(wheat, 5), "超出剩餘容量");
        Reject(() => file.WithCargo(wheat, 0), "零件數");
        Reject(() => file.WithCargo(dagger, 1), "非貨品");
        Reject(() => file.WithCargo(22340, 1), "未核對 DLC");
        var empty = new SaveFile(File.ReadAllBytes(Path.Combine(folder, "3")), 3);
        Require(new SaveFile(empty.WithCargo(wheat, 1), 3).ReadCargo(wheat) == (1, 6, ""), "空船隊貨艙首次入庫");
        var crowded = new SaveFile(File.ReadAllBytes(Path.Combine(folder, "7")), 7);
        Require(crowded.ReadCargo(21202) is { Quantity: 9, Room: 0 }, "保留超出基礎艙位的既有貨品");

        // 交易貨品與裝備共用取得清單，依兩種順序入庫均要保留上一筆紀錄及對應容器。
        var gear = new SaveFile(file.WithEquipment(dagger, 1), 0);
        var mixed = new SaveFile(gear.WithCargo(wheat, 3), 0);
        var reversed = new SaveFile(added.WithEquipment(dagger, 1), 0);
        foreach (var both in new[] { mixed, reversed })
            Require(both.ReadEquipment(dagger).Quantity == 1 && both.ReadCargo(wheat) == (3, 1, "") &&
                both.ReadGainedItems().ToHashSet().SetEquals(file.ReadGainedItems().Append(wheat).Append(dagger)),
                "先加裝備或先加貨品時遺失其他物品");

        // 從原檔獨立走訪指標，核對舊區段只有總長度、貨艙向量及取得清單指標可變。
        byte[] source = Packed.Inflate(original, 32 << 20);
        int Read(int p) => BinaryPrimitives.ReadInt32LittleEndian(source.AsSpan(p));
        int Follow(int p) => p + Read(p);
        int Field(int row, int index) =>
            row + BinaryPrimitives.ReadUInt16LittleEndian(source.AsSpan(row - Read(row) + 4 + index * 2));
        int Child(int row, int index) => Follow(Field(row, index));
        int player = Follow(12);
        int team = Child(Child(Child(player, 18), 0), 0);
        int bag = Child(Child(team, 4), 0);
        int field = Field(bag, 1);
        var changed = Packed.Inflate(candidate, 32 << 20);
        changed[file.CoinOffset] ^= 1;
        Reject(() => file.VerifyCargo(Packed.Deflate(changed), wheat, 3), "其他資料遭更改");
        changed[file.CoinOffset] ^= 1;
        foreach (int p in new[] { 8, field, Field(Child(player, 6), 1) })
            source.AsSpan(p, 4).CopyTo(changed.AsSpan(p));
        Require(source.AsSpan().SequenceEqual(changed.AsSpan(0, source.Length)), "原始區段差異");
        void RejectChangedField(int offset, int value, string reason)
        {
            byte[] altered = (byte[])source.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(altered.AsSpan(offset), value);
            Reject(() => new SaveFile(Packed.Deflate(altered), 0).WithCargo(wheat, 1), reason);
        }
        RejectChangedField(Field(team, 1), 131, "船隊擁有者不是主角");
        int points = Child(Child(bag, 2), 2);
        RejectChangedField(Field(Follow(points + 4), 1), 27, "艦隊與各船基礎容量不符");
        RejectChangedField(Field(Child(team, 4), 2), BitConverter.SingleToInt32Bits(float.NaN), "無效艙位比例");
        int vector = Follow(field);
        int last = vector + 4 * Read(vector);
        var units = file.ReadCargoUnits();
        Require(units.Length==9 && units[^1] is { Id:cotton, Quality:800, InitialQuality:800, LockReason:null } &&
            new SaveFile(file.WithInventoryStock(cotton,8),0).ReadCargoUnits().SequenceEqual(units[..^1]),
            "初始品質的普通棉花應從最後一件扣除");
        void CheckProtectedLast(byte[] data,string reason)
        {
            var mixedStock=new SaveFile(Packed.Deflate(data),0);
            var before=mixedStock.ReadCargoUnits();
            var stock=mixedStock.ReadInventoryStock(cotton);
            Require(before[^1].LockReason==reason && stock.Minimum==1 &&
                stock.Removable.SequenceEqual(before[..^1].Reverse().Select(u=>u.Guid)) &&
                stock.Prices.SequenceEqual(before[..^1].Reverse().Select(u=>u.BuyPrice)),
                reason+"不得列入可移除件數、識別碼與成本");
            var reduced=new SaveFile(mixedStock.WithInventoryStock(cotton,8),0);
            Require(reduced.ReadCargoUnits().SequenceEqual(before[..^2].Append(before[^1])) &&
                new SaveFile(mixedStock.WithInventoryStock(cotton,1),0).ReadCargoUnits().Single()==before[^1],
                reason+"應跳過受保護件並保留原始欄位");
            Reject(()=>mixedStock.WithInventoryStock(cotton,0),reason+"不可清空");
        }
        var high=(byte[])source.Clone();
        BinaryPrimitives.WriteInt32LittleEndian(high.AsSpan(Field(Follow(last),5)),801);
        CheckProtectedLast(high,"買價或品質未核對");
        // 將通常省略的 Supply 顯式存為 0，驗證值相同但排列未核對的貨品也受保護。
        using (var writer=new InventoryWriter(source))
        {
            int row=writer.BeginRow(32,20,4,8,20,12,28,16);
            writer.Point(last,row);
            writer.Write(cotton);
            writer.Write(1);
            writer.Write(units[^1].BuyPrice);
            writer.Write(units[^1].Quality);
            writer.Write(units[^1].Guid);
            writer.Write(0);
            CheckProtectedLast(writer.Finish(),"尚未核對的欄位排列");
        }
        int guid = Field(Follow(vector + 4), 2);
        source.AsSpan(guid, 8).CopyTo(source.AsSpan(Field(Follow(vector + 8), 2)));
        Reject(() => new SaveFile(Packed.Deflate(source), 0).WithCargo(wheat, 1), "重複貨品識別碼");
        CheckInventoryStock(file,original,folder);
        Console.WriteLine("通過貨品分類、首次及重複入艙、容量、原檔差異與裝備交錯加入測試。");
    }

    private static void CheckInventoryStock(SaveFile file,byte[] original,string folder)
    {
        const int cotton=22101, dagger=31000, gift=40001, tool=36005, lime=42003;
        var stock=file.ReadInventoryStock(cotton);
        Require(stock is { Quantity:9, Minimum:0, Maximum:13 } && stock.Prices.All(p=>p==871),"棉花持有量及入手成本");
        Require(ReferenceEquals(file.WithInventoryStock(cotton,9),original),"件數相同不改檔");
        var full=new SaveFile(file.WithInventoryStock(cotton,13),0);
        Require(full.ReadInventoryStock(cotton) is { Quantity:13, Minimum:0, Maximum:13 },"填滿基本貨艙");
        var reduced=new SaveFile(full.WithInventoryStock(cotton,8),0);
        var remain=reduced.ReadInventoryStock(cotton);
        Require(remain.Quantity==8 && remain.Prices.SequenceEqual(stock.Prices.Skip(1)) &&
            remain.Removable.SequenceEqual(stock.Removable.Skip(1)) && reduced.Coins==file.Coins,"滿艙減量順序、買價及識別碼");
        var clear=new SaveFile(reduced.WithInventoryStock(cotton,0),0);
        Require(clear.ReadCargo(cotton) is { Quantity:0, Room:13 } && clear.ReadGainedItems().Contains(cotton),
            "清空普通貨品保留取得紀錄");
        var special=new SaveFile(File.ReadAllBytes(Path.Combine(folder,"7")),7);
        Reject(()=>special.WithInventoryStock(21202,8),"移除特級貨品");
        Reject(()=>file.WithInventoryStock(cotton,14),"超出基本貨艙");
        Reject(()=>file.WithInventoryStock(22340,1),"未核對貨品 DLC");
        var start=new SaveFile(File.ReadAllBytes(Path.Combine(folder,"3")),3);
        Require(start.ReadInventoryStock(lime) is {Quantity:2,Minimum:2,Maximum:2},"只讀消耗品顯示既有數量");
        Reject(()=>start.WithInventoryStock(lime,5),"唯一或無法丟棄的物品");
        Reject(()=>start.WithInventoryStock(32016,1),"指定唯一裝備");
        Reject(()=>start.WithInventoryStock(36008,1),"未核對的一般物品");
        Reject(()=>start.WithInventoryStock(99999,1),"任意物品");
        Require(start.ReadInventoryStock(tool).Quantity==2,"多筆獨立一般物品");
        int room=start.ReadInventoryStock(tool).Maximum;
        Reject(()=>start.WithInventoryStock(tool,-1),"負數件數");
        Reject(()=>start.WithInventoryStock(tool,room+1),"超出背包空位");
        byte[] added=start.WithInventoryStock(tool,5);
        var increased=new SaveFile(added,3);
        Require(increased.ReadInventoryStock(tool).Quantity==5 && increased.ReadInventoryStock(lime).Quantity==2 &&
            ReferenceEquals(increased.WithInventoryStock(tool,5),added),"一般物品 2 → 5 及重試");
        var removed=new SaveFile(increased.WithInventoryStock(tool,0),3);
        Require(removed.ReadInventoryStock(tool).Quantity==0 && removed.ReadGainedItems().Contains(tool) &&
            removed.ReadEquipment(dagger).Quantity==start.ReadEquipment(dagger).Quantity,"清除單種一般物品不影響裝備");
        var equipped=new SaveFile(file.WithEquipment(dagger,1),0);
        var first=new SaveFile(equipped.WithInventoryStock(gift,3),0);
        Require(first.ReadGainedItems().Contains(gift) && first.ReadInventoryStock(gift).Quantity==3 &&
            first.ReadEquipment(dagger)==equipped.ReadEquipment(dagger) with { Room=equipped.ReadEquipment(dagger).Room-3 } &&
            first.ReadInventoryStock(cotton).Removable.SequenceEqual(stock.Removable),"一般物品初次取得、裝備及貨艙對照");
        byte[] damaged=Packed.Inflate(added,32<<20);
        damaged[start.CoinOffset]^=1;
        Reject(()=>start.VerifyInventoryStock(Packed.Deflate(damaged),tool,5),"一般物品編輯越界修改金幣");
        Console.WriteLine("通過貨艙滿載減量、特殊貨品保護、一般物品存檔數量增減及裝備對照。");
    }
}
