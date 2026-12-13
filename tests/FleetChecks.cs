using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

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
        int nameField=Field(ships[2],3), tail=expected.Length;
        int[] movedFields=[8,nameField,Field(ships[2],9),Field(ships[2],10)];
        var empty = new Dictionary<long,int>();
        var changed = file.WithShipChanges(fleet[2].Guid, 214, empty);
        var renamed = new SaveFile(changed, 0).ReadFleet();
        Require(renamed[2] is { Name: "蘇哈爾號", Type.Name: "蘇哈爾號" } &&
            renamed[3].Name==fleet[3].Name && renamed[3].Guid==fleet[3].Guid,"換型船名與同型船對照");
        byte[] actual=Packed.Inflate(changed,32 << 20);
        Require(movedFields.Skip(1).All(at=>at+BinaryPrimitives.ReadInt32LittleEndian(actual.AsSpan(at))>=tail),
            "船名、艙室與船裝應新增獨立資料");
        foreach (int offset in movedFields) actual.AsSpan(offset,4).CopyTo(expected.AsSpan(offset,4));
        Require(actual.AsSpan(0,tail).SequenceEqual(expected),"換型連動值或未選取的船艦有誤");
        var sameName=file.WithShipName(fleet[2].Guid,"蘇哈爾號");
        var sameModel=new SaveFile(sameName,0).WithShipChanges(fleet[2].Guid,214,empty);
        Require(Packed.Inflate(sameModel,32<<20).AsSpan(nameField,4)
            .SequenceEqual(Packed.Inflate(sameName,32<<20).AsSpan(nameField,4)),"同名換型應沿用名稱欄位");
        var longBytes=file.WithShipChanges(fleet[2].Guid,150,empty);
        var longModel=new SaveFile(longBytes,0);
        var longShip=longModel.ReadFleet()[2];
        Require(longShip.Name=="大型卡拉維爾帆船" && longShip.Name==longShip.Type.Name &&
            Encoding.UTF8.GetByteCount(longShip.Name)==24 && longShip.Cabins.Length==11,
            "船型原名超過手動輸入長度時不得截斷或阻止擴艙");
        var custom=new SaveFile(longModel.WithShipName(longShip.Guid,"晨星"),0);
        Require(custom.ReadFleet()[2].Name=="晨星" && custom.ReadFleet()[3].Name==fleet[3].Name,
            "一般船換型為長名後仍可自行改名");
        Reject(()=>custom.WithShipName(longShip.Guid,longShip.Type.Name),"手動輸入超長船名");
        var wrongName=Packed.Inflate(longBytes,32<<20);
        int at=nameField+BinaryPrimitives.ReadInt32LittleEndian(wrongName.AsSpan(nameField));
        Encoding.UTF8.GetBytes("地中海雙桅運輸船").CopyTo(wrongName,at+4);
        Reject(()=>new SaveFile(Packed.Deflate(wrongName),0).ReadFleet(),"冒用另一型號的 24 位元組名稱");
        Reject(() => file.VerifyShipChanges(changed, fleet[3].Guid, 214, empty), "把同型船視為目標");
        Reject(() => file.WithShipChanges(fleet[2].Guid,44,empty),"圖鑑外船直接換入");
        Reject(() => file.WithShipChanges(fleet[2].Guid,99996,empty),"不可收編首領船");
        Reject(() => file.WithShipChanges(fleet[2].Guid,360,empty),"未核對 DLC 船");
        var loaded = new SaveFile(File.ReadAllBytes(Path.Combine(root, "PlayerData", "1.old")), 1);
        var crowded = loaded.ReadFleet();
        Reject(() => loaded.WithShipChanges(crowded[2].Guid, 215, empty), "減載後貨品與補給無法容納");
        Reject(() => loaded.WithShipChanges(crowded[0].Guid,110,empty),"旗艦縮型後貨品與補給無法容納");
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
        CheckRefit(galleon,flag,180);
        Require(galleon.Space is { Base:24, Reserved:19, Used:9 },"縮小載量時保留貨品與補給");
        CheckRefit(new SaveFile(file.WithShipChanges(flag.Guid,181,empty),0).ReadFleet()[0],flag,181);
        var large=new SaveFile(file.WithShipChanges(flag.Guid,190,empty),0);
        var expanded=large.ReadFleet()[0];
        CheckRefit(expanded,flag,190);
        Require(expanded.Cabins.Length==18 && expanded.Cabins[4].Id==121 &&
            expanded.Cabins[4].LockReason!=null,"大型蓋倫帆船的新甲板固定艙");
        foreach (int id in new[] {260,300})
            CheckRefit(new SaveFile(file.WithShipChanges(flag.Guid,id,empty),0).ReadFleet()[0],flag,id);
        var battleship=new SaveFile(file.WithShipChanges(flag.Guid,262,empty),0);
        var royal=battleship.ReadFleet()[0];
        var (choices, modelIssue)=battleship.ReadShipModelChoices(royal.Guid);
        var listed=choices.Select(type=>type.Id).ToHashSet();
        Require(royal is {ShipId:262, Type.Draw:0} && modelIssue==null && listed.Count==choices.Length &&
            choices.All(type=>type.Draw==0 && type.RefitModelLockReason==null) &&
            listed.Contains(180) && !listed.Overlaps(new[] {262,320,110}),
            "皇家太陽號的換型清單應保留可換的蓋倫帆船，排除現用型號、安宅船和超出容量的船型");
        foreach (var candidate in FleetCatalog.Types.Values.Where(type=>type.Id!=royal.ShipId))
        {
            if (!listed.Contains(candidate.Id))
            {
                Reject(()=>battleship.WithShipChanges(royal.Guid,candidate.Id,empty),$"未列入皇家太陽號換型清單的 #{candidate.Id}");
                continue;
            }
            byte[] revised=battleship.WithShipChanges(royal.Guid,candidate.Id,empty);
            var after=new SaveFile(revised,0).ReadFleet();
            CheckRefit(after[0],royal,candidate.Id);
            Require(after.Skip(1).Select(ship=>(ship.Guid,ship.ShipId,ship.Name))
                .SequenceEqual(fleet.Skip(1).Select(ship=>(ship.Guid,ship.ShipId,ship.Name))),$"換成 #{candidate.Id} 影響其他艘船");
        }
        var priorRoles=file.ReadRoles().Select(role=>role.Id).Order().ToArray();
        var priorHires=file.ReadSeamen().Where(person=>person.Employed).OrderBy(person=>person.Id).ToArray();
        Require(battleship.ReadRoles().Select(role=>role.Id).Order().SequenceEqual(priorRoles) &&
            battleship.ReadSeamen().Where(person=>person.Employed).OrderBy(person=>person.Id).SequenceEqual(priorHires),
            "撤任只清理職務，名冊與雇用狀態不變");
        foreach (var cabin in flag.Cabins.Where(c=>c.Id!=103 && c.HeroId!=0))
        {
            if (priorHires.SingleOrDefault(person=>person.Id==cabin.HeroId) is { } employee)
            {
                var post=battleship.ReadCrewAssignment(employee);
                Require(post.Current==null && post.LockReason==null,"酒館雇員已撤任且可重新指派");
            }
            else
            {
                var post=battleship.ReadOfficerAssignment(cabin.HeroId);
                Require(post.Current==null && post.LockReason==null,"固定同伴已撤任且可重新指派");
            }
        }
        Reject(()=>battleship.WithShipChanges(flag.Guid,110,empty),"縮型使共用貨艙超載");
        var supplies=battleship.ReadVoyageResources();
        var unloaded=new SaveFile(battleship.WithVoyageResources(supplies.Experience,2400,supplies.SupplySlots),0);
        Require(unloaded.ReadShipModelChoices(royal.Guid).Types.Any(type=>type.Id==110),
            "卸下超出的補給後，小型船應重新列入換型選單");
        var fresh=new SaveFile(unloaded.WithShipChanges(flag.Guid,110,empty),0);
        Reject(()=>unloaded.WithShipChanges(flag.Guid,110,empty,unloaded.ReadFleet()[0].Figurehead!.Id),
            "縮型時保留舊船首像");
        CheckRefit(fresh.ReadFleet()[0],battleship.ReadFleet()[0],110);
        Require(fresh.ReadFleet()[0].Cabins.Length==7 && fresh.ReadFleet()[0].Crew==45 &&
            fresh.ReadFleet().Skip(1).Select(s=>s.Guid).SequenceEqual(fleet.Skip(1).Select(s=>s.Guid)),
            "皇家太陽號縮至單桅縱帆船，水手調整至新船上限且其他船仍按原順序");
        var reedited=new SaveFile(large.WithShipChanges(flag.Guid,190,
            new Dictionary<long,int> { [expanded.Cabins[9].Guid]=106 },gear:new Dictionary<int,int> { [6]=13108 }),0);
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
        var locked=pair.Single(ship=>ship.ShipId==190 && ship.TypeLockReason!=null);
        var (lockedChoices, lockedReason)=four.ReadShipModelChoices(locked.Guid);
        Require(lockedChoices.Length==0 && lockedReason==locked.TypeLockReason,
            "來源固定艙無法核對時不列換型候選，並保留禁止原因");
        Reject(() => four.WithShipChanges(pair[0].Guid, 260, new Dictionary<long,int> { [pair[0].Cabins[8].Guid] = 115 }),
            "改建已派任人員的艙位");
        Reject(()=>four.WithShipChanges(pair[2].Guid,261,
            new Dictionary<long,int> { [pair[2].Cabins[9].Guid]=108 },12101),"換型與舊配置同時提交");
        var both=four.WithShipChanges(pair[2].Guid,261,empty);
        var read = new SaveFile(both, 4).ReadFleet();
        Require(read[2].ShipId == 261 && read[2].Name==read[2].Type.Name &&
            read[2].Cabins[9].Id == read[2].Type.CabinIds[9] && read[2].Figurehead?.Id == read[2].Type.EquipmentIds[1] &&
            read[0].ShipId == 260 && read[0].Name==pair[0].Name && read[0].Figurehead == pair[0].Figurehead &&
            read[0].Cabins[8].HeroId == pair[0].Cabins[8].HeroId, "換型與艙室同時提交或對照船受影響");
        Console.WriteLine($"通過皇家太陽號的 {choices.Length} 款換型逐一寫入與讀回、排除其餘不相容型號、艦隊容量連動、艙室及船裝保護。");
    }

    private static void CheckRefit(FleetShip after,FleetShip before,int id)
    {
        Require(after.ShipId==id && after.Name==after.Type.Name && after.Captain==before.Captain &&
            after.Crew==Math.Min(before.Crew,after.Type.MaximumCrew) &&
            after.Cabins.Select(c=>c.Id).SequenceEqual(after.Type.CabinIds) &&
            after.Cabins.All(c=>c.HeroId==(c.Id==103 ? before.Captain : 0)) &&
            !after.Cabins.Select(c=>c.Guid).Intersect(before.Cabins.Select(c=>c.Guid)).Any() &&
            after.Gear.Select(g=>g.Id).SequenceEqual(after.Type.EquipmentIds),$"型號 #{id} 的全新配置");
    }
}
