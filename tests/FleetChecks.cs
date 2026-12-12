using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class FleetChecks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("艦隊驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("應拒絕" + reason);
    }

    internal static void Run(string root)
    {
        byte[] MainFile(int slot) => File.ReadAllBytes(Path.Combine(root, "PlayerData", slot.ToString()));
        var source = MainFile(0);
        var file = new SaveFile(source, 0);
        var fleet = file.ReadFleet();
        Require(fleet.Length == 4 && fleet[0].Flagship && fleet[0].Captain == file.Hero &&
            fleet[2].ShipId == 210 && fleet[3].ShipId == 210 && fleet[2].Guid != fleet[3].Guid, "主角旗艦及同型船識別");

        // 獨立由 FlatBuffers 欄序建立預期內容，未修改的同型船、詞條與其他區段都必須相同。
        var expected = Packed.Inflate(source, 32 << 20);
        int Int(int at) => BinaryPrimitives.ReadInt32LittleEndian(expected.AsSpan(at));
        int Follow(int at) => at + Int(at);
        int Field(int row, int n) => row + BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(row - Int(row) + 4 + n * 2));
        int Child(int row, int n) => Follow(Field(row, n));
        int[] Rows(int parent, int n)
        {
            int vector = Child(parent, n);
            return Enumerable.Range(0, Int(vector)).Select(i => Follow(vector + 4 + i * 4)).ToArray();
        }
        int Property(int parent, int group, int id) =>
            Rows(parent, group).Single(t => Int(Field(Child(t, 0), 0)) == id);
        void Set(int row, int n, int old, int value)
        {
            int offset = Field(row, n);
            Require(Int(offset) == old, $"欄位 {n} 原值不是 {old}");
            BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(offset), value);
        }
        int team = Child(Child(Child(Follow(12), 18), 0), 0);
        int[] ships = Rows(team, 2);
        Set(ships[2], 2, 210, 214);
        int owner = Child(ships[2], 0);
        int hull = Property(owner, 1, 1);
        for (int i = 1; i <= 3; i++) Set(hull, i, 600, 690);
        foreach (var (id, old, value) in new[] { (14, 4, 6), (16, 120, 117), (17, 399, 390), (23, 35000, 65000) })
            for (int i = 1; i <= 2; i++) Set(Property(owner, 2, id), i, old, value);
        Set(Property(Child(Child(Child(team, 4), 0), 2), 2, 1), 1, 26, 28);
        var empty = new Dictionary<long,int>();
        var changed = file.WithShipChanges(fleet[2].Guid, 214, empty);
        Require(Packed.Inflate(changed, 32 << 20).SequenceEqual(expected), "換型連動值或未選取的船艦有誤");
        Require(new SaveFile(changed, 0).ReadFleet()[2].Type.Name == "蘇哈爾號", "換型回讀");
        Reject(() => file.VerifyShipChanges(changed, fleet[3].Guid, 214, empty), "把同型船視為目標");
        Reject(() => file.WithShipChanges(fleet[2].Guid, 260, empty), "不相容艙位");
        var loaded = new SaveFile(File.ReadAllBytes(Path.Combine(root, "PlayerData", "1.old")), 1);
        var crowded = loaded.ReadFleet();
        Reject(() => loaded.WithShipChanges(crowded[2].Guid, 215, empty), "減載後貨品與補給無法容納");
        Reject(() => loaded.WithShipChanges(crowded[0].Guid, 180, empty), "旗艦換型後貨品與補給無法容納");
        Require(fleet[2].Figurehead is { Id: 12103, Name: "鷹像" } && fleet[2].FigureheadOptions.Length == 10,
            "船首像裝配表");
        var bow = file.WithShipChanges(fleet[2].Guid, 210, empty, 12102);
        expected = Packed.Inflate(source, 32 << 20);
        Set(Rows(ships[2], 10).Single(t => Int(Field(t, 4)) == 1), 0, 12103, 12102);
        Require(Packed.Inflate(bow, 32 << 20).SequenceEqual(expected), "船首像以外的資料有變動");
        Reject(() => file.WithShipChanges(fleet[2].Guid, 210, empty, 12111), "未核對裝配位置的船首像");
        Set(Rows(ships[3], 10).Single(t => Int(Field(t, 4)) == 1), 0, 12103, 12102);
        Reject(() => file.VerifyShipChanges(Packed.Deflate(expected), fleet[2].Guid, 210, empty, 12102),
            "另一艘同型船也被修改的候選檔");
        expected = Packed.Inflate(source, 32 << 20);
        BinaryPrimitives.WriteInt64LittleEndian(expected.AsSpan(Field(ships[3], 1)), fleet[2].Guid);
        Reject(() => new SaveFile(Packed.Deflate(expected), 0).ReadFleet(), "重複船隻識別碼");
        expected = Packed.Inflate(source, 32 << 20);
        Set(team, 1, file.Hero, 131);
        Reject(() => new SaveFile(Packed.Deflate(expected), 0).ReadFleet(), "非主角艦隊");
        var three = new SaveFile(MainFile(3), 3);
        var small = three.ReadFleet().Single(s => s.ShipId == 400);
        Require(small.Figurehead == null && small.FigureheadOptions.Length == 0, "無船首像的型號");
        Reject(() => three.WithShipChanges(small.Guid, 400, empty, 12102), "不存在的船首像槽");

        var flag = fleet[0];
        var rooms = flag.Cabins;
        Require(FleetCatalog.Types.Count == 206 && FleetCatalog.Types.Values.Select(t => t.Family).Distinct().Count() == 23 &&
            flag.Type is { Id: 1005, Name: "北回歸線", Family: "蓋倫帆船", Category: "獨特船" }, "船型與船系");
        Require(FleetCatalog.Cabins.Values.Where(c => !c.Editable).Select(c => c.Id).Order()
            .SequenceEqual(new[] {101,103,104,105,109,110,119,121,122}), "全部保護艙類別");
        Require(FleetCatalog.Types.Values.All(t => t.CabinIds.Length == t.CabinCount && t.Changeable.Length == t.CabinCount &&
            t.EquipmentIds.Length == t.EquipmentSlots.Length && t.CabinIds.All(FleetCatalog.Cabins.ContainsKey) &&
            t.Changeable.All(x => x is 0 or 1) && t.CabinIds.Take(t.FixedCabins.Length).SequenceEqual(t.FixedCabins)),
            "逐船艙位、可改旗標及船裝長度");
        for (int i = 0; i < 8; i++)
        {
            Require(rooms[i].LockReason != null && rooms[i].Options.Length == 1, $"第 {i+1} 艙應鎖定");
            Reject(() => file.WithShipChanges(flag.Guid, flag.ShipId, new Dictionary<long,int> { [rooms[i].Guid] = 106 }),
                $"繞過介面修改第 {i+1} 艙");
        }
        foreach (int id in new[] { 102, 104, 110, 121 })
            Reject(() => file.WithShipChanges(flag.Guid, flag.ShipId, new Dictionary<long,int> { [rooms[8].Guid] = id }),
                "把一般艙變成空白或保護艙");
        var galleon = new SaveFile(file.WithShipChanges(flag.Guid, 180, empty), 0).ReadFleet()[0];
        Require(galleon.Type.Hull == 1050 && galleon.Name == flag.Name && galleon.Crew == flag.Crew &&
            galleon.Cabins[12].LockReason == null && galleon.Space is { Base: 24, Total: 36, Goods: 17, Reserved: 19, Used: 9 } &&
            galleon.Cabins.Select(c => (c.Id,c.Guid,c.HeroId)).SequenceEqual(rooms.Select(c => (c.Id,c.Guid,c.HeroId))) &&
            galleon.Gear.Select(g => g.Id).SequenceEqual(flag.Gear.Select(g => g.Id)), "旗艦縮小載量且完整保留配置");
        Reject(() => file.WithShipChanges(flag.Guid, 181, empty), "水手超員");
        var large = new SaveFile(file.WithShipChanges(flag.Guid, 190, empty), 0);
        var expanded = large.ReadFleet()[0];
        Require(expanded is { ShipId: 190, Crew: 105, TypeLockReason: null } && expanded.Cabins.Length == 18 &&
            expanded.Gear.Length == 9 && expanded.Cabins[4].Id == 121 && expanded.Cabins[4].LockReason != null &&
            rooms.All(c => expanded.Cabins.Any(x => c.Guid == x.Guid && c.Id == x.Id && c.HeroId == x.HeroId)) &&
            flag.Gear.All(g => expanded.Gear.Any(x => g.Kind == x.Kind && g.SlotIndex == x.SlotIndex && g.Id == x.Id)),
            "大型蓋倫帆船新增甲板及裝備，保留舊艙識別碼、派任與船裝");
        foreach (int id in new[] { 260, 300 })
        {
            var larger = new SaveFile(file.WithShipChanges(flag.Guid, id, empty), 0).ReadFleet()[0];
            Require(larger.ShipId == id && larger.Cabins.Select(c => c.Id).SequenceEqual(larger.Type.CabinIds) &&
                larger.TypeLockReason == null && rooms.All(c => larger.Cabins.Any(x =>
                    c.Guid == x.Guid && c.Id == x.Id && c.HeroId == x.HeroId)) &&
                flag.Gear.All(g => larger.Gear.Any(x => g.Kind == x.Kind && g.SlotIndex == x.SlotIndex && g.Id == x.Id)),
                $"轉換較大船型 #{id} 的艙室與船裝");
        }
        var reedited = new SaveFile(large.WithShipChanges(flag.Guid, 190,
            new Dictionary<long,int> { [rooms[8].Guid] = 106 }, gear: new Dictionary<int,int> { [6] = 13108 }), 0);
        Require(reedited.ReadFleet()[0].Cabins[9].Id == 106 && reedited.ReadFleet()[0].Gear[5].Id == 13108,
            "新增艙位及船裝槽後可重開再改");
        var change = new Dictionary<long,int> { [rooms[8].Guid] = 106 };
        var remodel = file.WithShipChanges(flag.Guid, flag.ShipId, change);
        expected = Packed.Inflate(source, 32 << 20);
        Set(Rows(ships[0], 9)[8], 0, 117, 106);
        Require(Packed.Inflate(remodel, 32 << 20).SequenceEqual(expected), "只改第九艙為廚房");
        Require(ReferenceEquals(source, file.WithShipChanges(flag.Guid, flag.ShipId, empty)), "未改動應保留壓縮資料");
        Reject(() => file.WithShipChanges(fleet[1].Guid, fleet[1].ShipId, change), "跨船艙室");
        change[rooms[9].Guid] = 106;
        Reject(() => file.WithShipChanges(flag.Guid, flag.ShipId, change), "兩間廚房超過數量上限");
        var warehouse = new Dictionary<long,int> { [rooms[10].Guid] = 108 };
        var less = new SaveFile(file.WithShipChanges(flag.Guid, flag.ShipId, warehouse), 0).ReadFleet()[0];
        Require(less.Cabins[10].Id == 108 && less.Space is { Goods: 17, Total: 36, Reserved: 19 }, "可安全調整倉庫");
        Reject(() => loaded.WithShipChanges(crowded[0].Guid, 1005,
            new Dictionary<long,int> { [crowded[0].Cabins[10].Guid] = 108 }), "拆倉導致貨品超載");

        var seventh = new SaveFile(MainFile(7), 7).ReadFleet();
        Require(seventh[0] is { ShipId: 252, Crew: 0 } && seventh[1].Crew == 147 && seventh[0].Space is { EntryBonus: 8, Total: 112 }, "零水手省略欄位與相鄰船");
        var four = new SaveFile(MainFile(4), 4);
        var pair = four.ReadFleet();
        Reject(() => four.WithShipChanges(pair[0].Guid, 260, new Dictionary<long,int> { [pair[0].Cabins[8].Guid] = 115 }),
            "改建已派任人員的艙位");
        var both = four.WithShipChanges(pair[2].Guid, 261, new Dictionary<long,int> { [pair[2].Cabins[9].Guid] = 108 }, 12101);
        var read = new SaveFile(both, 4).ReadFleet();
        Require(read[2].ShipId == 261 && read[2].Cabins[9].Name == "會計室" && read[2].Figurehead?.Name == "龍像" &&
            read[0].ShipId == 260 && read[0].Figurehead == pair[0].Figurehead &&
            read[0].Cabins[8].HeroId == pair[0].Cabins[8].HeroId, "換型與艙室同時提交或對照船受影響");
        Console.WriteLine("通過主角船隊換型、基礎屬性及艦隊容量連動、艙室改造、船首像更換、同型船對照與不相容攔截。");
    }
}
