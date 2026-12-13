using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class ShipGearChecks
{
    private static void Require(bool ok, string reason)
    {
        if (!ok) throw new InvalidOperationException("船裝驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("應拒絕" + reason);
    }

    internal static void Run(string root)
    {
        int[] incompatible = FleetCatalog.Types.Values
            .Where(t => !ShipGearCatalog.Fits(t.EquipmentSlots, t.EquipmentIds)).Select(t => t.Id).Order().ToArray();
        Require(FleetCatalog.Types.Count == 206 && incompatible.SequenceEqual(
            new[] { 99996, 99997, 99998, 999961, 999962, 999971, 999972, 999991, 999992, 999993 }),
            "全船型的原廠裝備、特殊船型未收錄或錯位的裝備");
        Require(!ShipGearCatalog.Fits([], []) && !ShipGearCatalog.Fits([3, 4], [13102]) &&
            !ShipGearCatalog.Fits([3], [16109]) && !ShipGearCatalog.Fits([2, 2], [20101, 20102]) &&
            ShipGearCatalog.Fits([4, 4], [16109, 16109]), "空配置、長度、槽型及限裝規則");

        var source = File.ReadAllBytes(Path.Combine(root, "PlayerData", "0"));
        var file = new SaveFile(source, 0);
        var fleet = file.ReadFleet();
        var flag = fleet[0];
        var slots = flag.Gear;
        Require(flag.Flagship && flag.ShipId == 1005 && slots.Select(s => s.Id)
            .SequenceEqual(new[] { 11103, 12102, 17107, 14105, 13102, 19102, 16109, 16109 }),
            "北回歸線的現有船帆與裝甲應依存檔讀取");
        Require(slots.Select(s => s.Position).SequenceEqual(Enumerable.Range(1, 8)) &&
            slots.Select(s => s.SlotIndex).SequenceEqual(new[] { 0, 0, 0, 1, 0, 0, 0, 1 }) &&
            slots[4].Name == "船帆" && slots[6].Name == "裝甲 1" && slots[7].Name == "裝甲 2", "槽序與同類位置");
        Require(ShipGearCatalog.Items.Count == 78 && slots[4].Options.Length == 10 &&
            slots[6].Options.Length == 13 && slots[2].Options.Any(x => x.Id == 14109) &&
            slots[5].Options.Any(x => x.Id == 15109) && slots[1].LockReason != null &&
            slots.All(s => s.Options.All(x => x.Kind == s.Kind) && s.Options.Contains(s.Current)), "分類、可選清單與船首像分流");

        var rooms = new Dictionary<long,int>();
        var edits = new Dictionary<int,int> { [5] = 13108, [7] = 16114 };
        byte[] Change(Dictionary<int,int> values) => file.WithShipChanges(flag.Guid, flag.ShipId, rooms, gear: values);
        var changed = Change(edits);
        var result = new SaveFile(changed, 0).ReadFleet();
        Require(result[0].Gear[4].Current.Name == "罕見翼帆" && result[0].Gear[6].Current.Name == "重型改良裝甲" &&
            result[0].Gear[7].Id == 16109 && result[0].Figurehead == flag.Figurehead &&
            result[1].Gear.Select(s => s.Id).SequenceEqual(fleet[1].Gear.Select(s => s.Id)), "換裝回讀、第二格裝甲與對照船");

        // 不依賴編輯器計算的寫入位址，從原始向量獨立定位並比較完整解壓資料。
        var raw = Packed.Inflate(source, 32 << 20);
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(p));
        int Follow(int p) => p + Int(p);
        int Field(int row, int n) => row + BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(row - Int(row) + 4 + n * 2));
        int Child(int row, int n) => Follow(Field(row, n));
        int team = Child(Child(Child(Follow(12), 18), 0), 0);
        int vector = Child(Follow(Child(team, 2) + 4), 10);
        int Item(int position) => Follow(vector + position * 4);
        void Set(int p, int value) => BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(p), value);
        Set(Field(Item(5), 0), 13108);
        Set(Field(Item(7), 0), 16114);
        Require(Packed.Inflate(changed, 32 << 20).SequenceEqual(raw), "除了所選兩格裝備編號外的資料遭到變動");
        Set(Field(Item(8), 0), 16114);
        Reject(() => file.VerifyShipChanges(Packed.Deflate(raw), flag.Guid, flag.ShipId, rooms, gear: edits),
            "意外更改另一格裝甲的候選檔");

        Require(ReferenceEquals(source, Change(new() { [5] = 13102 })), "原值不應觸發改寫");
        Reject(() => Change(new() { [2] = 12101 }), "繞過船首像限制");
        Reject(() => Change(new() { [5] = 16114 }), "在船帆位置安裝裝甲");
        Reject(() => Change(new() { [5] = int.MaxValue }), "未收錄的裝備");
        Reject(() => Change(new() { [0] = 13108 }), "第零格");
        Reject(() => Change(new() { [9] = 13108 }), "不存在的第九格");
        Reject(() => Change(new() { [3] = 20101, [4] = 20102 }), "不同編號但限裝一件的同類裝備");

        raw = Packed.Inflate(source, 32 << 20);
        Set(Field(Item(8), 3), 0);
        var duplicates=new SaveFile(Packed.Deflate(raw),0).ReadFleet()[0];
        var mismatch=ShipTransfer.Differences(flag,duplicates).ToArray();
        Require(mismatch.Length==2 && mismatch.All(p=>p.Kind==TransferKind.Gear &&
            p.Position is 7 or 8 && p.Locked!=null),"來源裝甲同類序號重複時應保護兩個槽位");
        Set(Field(Item(8), 3), 2);
        var wrong = new SaveFile(Packed.Deflate(raw), 0);
        Reject(() => wrong.WithShipChanges(flag.Guid, flag.ShipId, rooms, gear: edits), "同類裝甲編序跳號");
        Set(vector + 8 * 4, Item(7) - (vector + 8 * 4));
        Reject(() => new SaveFile(Packed.Deflate(raw), 0).ReadFleet(), "兩個船裝槽指向同一筆資料");
        raw = Packed.Inflate(source, 32 << 20);
        Set(Field(Item(5), 0), int.MaxValue);
        var unknown = new SaveFile(Packed.Deflate(raw), 0);
        var locked = unknown.ReadFleet()[0].Gear[4];
        Require(locked.Id == int.MaxValue && locked.LockReason != null && locked.Options.Length == 1,
            "未收錄的現有裝備保留原值並鎖定");
        Reject(() => unknown.WithShipChanges(flag.Guid, flag.ShipId, rooms, gear: edits), "覆蓋未收錄的裝備");

        // 水手數為零時存檔省略現值，仍須能獨立更換三格船帆中間的一格。
        var seven = new SaveFile(File.ReadAllBytes(Path.Combine(root, "PlayerData", "7")), 7);
        var triple = seven.ReadFleet().Single(s => s.ShipId == 252);
        Require(triple.Crew == 0 && triple.Gear[5].Name == "船帆 2", "零水手與多個帆位");
        var middle = seven.WithShipChanges(triple.Guid, 252, rooms, gear: new Dictionary<int,int> { [6] = 13107 });
        var check = new SaveFile(middle, 7).ReadFleet().Single(s => s.Guid == triple.Guid);
        Require(check.Crew == 0 && check.Gear.Where(g => g.Kind == 3).Select(g => g.Id)
            .SequenceEqual(new[] { 13101, 13107, 13101 }), "第二格船帆更動不應影響其他帆或水手");
        Console.WriteLine("通過船帆與裝甲分槽更換、裝配限制、異常欄位及整檔比對。");
    }
}
