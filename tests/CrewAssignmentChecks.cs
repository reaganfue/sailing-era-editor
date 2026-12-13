using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class CrewAssignmentChecks
{
    private static void Check(bool ok, string reason)
    {
        if (!ok) throw new InvalidDataException("旗艦派任驗收失敗，" + reason);
    }

    private static void Reject(Action action, string reason)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("派任未攔截" + reason);
    }

    private static CrewAssignment Post(SaveFile file, int id) =>
        file.ReadCrewAssignment(file.ReadSeamen().Single(p => p.Id == id));

    private static byte[] Raw(byte[] bytes) => Packed.Inflate(bytes, 32 << 20);

    internal static void Run(string root)
    {
        string path = Path.Combine(root, "PlayerData", "2");
        var original = File.ReadAllBytes(path);
        var file = new SaveFile(original, 2);
        int hired = 0, assigned = 0;
        foreach (string sample in Directory.EnumerateFiles(Path.GetDirectoryName(path)!))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(sample), out int slot) ||
                Path.GetExtension(sample) is not ("" or ".old")) continue;
            var inspect = new SaveFile(File.ReadAllBytes(sample), slot);
            var people = inspect.ReadSeamen().Where(p => p.Employed).ToArray();
            foreach (var person in people)
            {
                var plan = inspect.ReadCrewAssignment(person);
                Check(plan.LockReason == null && plan.CanRemove == (plan.Current != null) &&
                    plan.Targets.All(t => t.PersonId == 0 || people.Any(p => p.Id == t.PersonId && p.Id != person.Id)),
                    "合法派任或固定隊員保護");
                hired++;
                if (plan.Current != null) assigned++;
            }
        }
        Check(hired == 36 && assigned == 34, "雇用、派任與待命人數");
        var source = Post(file, 6149);
        var other = Post(file, 6258);
        var target = source.Targets.Single(t => t.PersonId == 6258);
        Check(source.Current is { Position: 3, JobId: 17 } && target is { Position: 6, JobId: 3 } &&
            target == other.Current && source.Targets.All(t => t.CabinId is not (103 or 119)), "桅桿及操舵室職務");
        var swapped = file.WithCrewAssignment(source, target);
        var read = new SaveFile(swapped, 2);
        var back = Post(read, 6149);
        Check(back.Current == (target with { PersonId = 6149 }) &&
            Post(read, 6258).Current == (source.Current! with { PersonId = 6258 }) &&
            Post(read, 6008).Current == Post(file, 6008).Current, "雙方互調或第三名船員變動");
        var restored = read.WithCrewAssignment(back, back.Targets.Single(t => t.PersonId == 6258));
        Check(Raw(restored).SequenceEqual(Raw(original)), "互換兩次後仍有差異");
        Reject(() => read.WithCrewAssignment(source, target), "過期預覽");
        Reject(() => file.WithCrewAssignment(source, target with { PersonId = file.Hero }), "主角");
        Reject(() => file.WithCrewAssignment(source with { ShipGuid = file.ReadFleet()[1].Guid }, target), "僚艦");
        Reject(() => file.WithCrewAssignment(source, target with { Guid = source.Current!.Guid }), "錯誤艙室");
        Reject(() => file.WithCrewAssignment(source, source.Current), "原任職位置");
        Reject(() => file.WithCrewAssignment(source with { Member = file.ReadSeamen().First(s => !s.Employed) }, target),
            "未雇用船員");
        Reject(() => file.VerifyCrewAssignment(read.WithCoins(1), source, target), "混入其他修改");

        var removed = new SaveFile(file.WithCrewAssignment(source, null), 2);
        var standby = Post(removed, 6149);
        Check(standby.Current == null && standby.Member.Employed && !standby.CanRemove &&
            standby.Targets.All(t => t.PersonId == 0), "撤任不得解僱或讓待命者頂替他人");
        Reject(() => removed.WithCrewAssignment(standby, null), "重複撤任");
        var again = removed.WithCrewAssignment(standby, standby.Targets.Single(t => t.Guid == source.Current!.Guid));
        Check(Raw(again).SequenceEqual(Raw(original)), "原艙派回後仍有差異");

        // 同一艘旗艦的舊檔省略兩名雇員的職務及兩艙的任職者。按 GUID 對照主檔，不套用其他變更。
        var old = new SaveFile(File.ReadAllBytes(path + ".old"), 2);
        if (Game.Build() == Game.Supported && RoleEquipmentDefinition.Find(31005) != null)
        {
            var stock = old.ReadRoleEquipment();
            var item = stock.First(g => g.Owner == 0 && g.Id == 31005);
            SaveFile Equip(SaveFile save) => new(save.WithRoleEquipment(old.Hero, 3, item.Guid), 2);
            SaveFile Assign(SaveFile save)
            {
                var person = Post(save, 6149);
                var vacancy = person.Targets.Single(p => p.Guid == source.Current!.Guid);
                return new(save.WithCrewAssignment(person, vacancy), 2);
            }
            foreach (var both in new[] { Equip(Assign(old)), Assign(Equip(old)) })
            {
                Check(both.ReadRoleEquipment().SequenceEqual(stock.Select(g =>
                        g.Guid == item.Guid ? g with { Owner = old.Hero, Slot = 3 } : g)) &&
                    Post(both, 6149).Current == source.Current && Post(both, 6008).Current == Post(old, 6008).Current &&
                    both.FleetExperience == old.FleetExperience && both.ReadSeamen().SequenceEqual(old.ReadSeamen()),
                    "換裝與補建職務、空艙派任互相影響");
            }
            Console.WriteLine("通過先換裝再派任及先派任再換裝，保留艦隊歷練、對照船員與全部裝備。");
        }
        else Console.WriteLine("未執行角色換裝與派任交叉測試，缺少同版裝備表。");
        var current = old;
        foreach (var expected in new[] { source, other })
        {
            var before = Post(current, expected.Member.Id);
            Check(before.Current == null && before.ShipGuid == expected.ShipGuid, "待命或船隻比對");
            var vacancy = before.Targets.Single(p => p.Guid == expected.Current!.Guid && p.PersonId == 0);
            current = new SaveFile(current.WithCrewAssignment(before, vacancy), 2);
        }
        Check(Post(current, 6149).Current == source.Current && Post(current, 6258).Current == target &&
            Post(current, 6008).Current == Post(old, 6008).Current && current.ReadSeamen().SequenceEqual(old.ReadSeamen()) &&
            current.ReadFleet().SelectMany(s => s.Gear).Select(s => s.Id)
                .SequenceEqual(old.ReadFleet().SelectMany(s => s.Gear).Select(s => s.Id)) &&
            current.FleetExperience == old.FleetExperience && current.Coins == old.Coins, "補建職務、舊艙或其餘資源");
        var transfer = Post(current, 6149);
        var vacant = transfer.Targets.First(t => t.PersonId == 0 && t.CabinId == 104);
        var moved = new SaveFile(current.WithCrewAssignment(transfer, vacant), 2);
        Check(Post(moved, 6149).Current == (vacant with { PersonId = 6149 }) &&
            Post(moved, 6149).Targets.Any(t => t.Guid == source.Current!.Guid && t.PersonId == 0), "空艙轉任");

        // 直接定位舊的任職者與職務，分別模擬重複人員、未同步職務與施工中的艙位。
        var bytes = Raw(original);
        int Int(int offset) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset));
        int changedId = -1, changedJob = -1, differences = 0;
        var after = Raw(swapped);
        Check(bytes.Length == after.Length, "互換不應擴充存檔");
        for (int offset = 0; offset < bytes.Length; offset += 4)
        {
            int from = Int(offset), to = BinaryPrimitives.ReadInt32LittleEndian(after.AsSpan(offset));
            if (from == to) continue;
            differences++;
            if (from == 6149 && to == 6258) changedId = offset;
            else if (from == 17 && to == 3) changedJob = offset;
            else Check((from, to) is (6258, 6149) or (3, 17), "無關欄位有變動");
        }
        Check(differences == 4 && changedId > 0 && changedJob > 0, "互換應只更新兩個職務及兩個艙室的任職者");
        void Invalid(Action<byte[]> mutate, string reason)
        {
            var bad = (byte[])bytes.Clone();
            mutate(bad);
            Reject(() => new SaveFile(Packed.Deflate(bad), 2).WithCrewAssignment(source, target), reason);
        }
        Invalid(b => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(changedId), 6258), "重複派任");
        Invalid(b => BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(changedJob), 3), "艙室及職務不一致");
        int room = changedId - 12;
        Invalid(b =>
        {
            BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(room - Int(room) + 4 + 2 * 3), 6);
            b[room + 6] = 1;
        }, "施工艙室");
        Console.WriteLine("通過 36 筆已雇用船員的派任核對、交換、撤任、待命派入、空位轉任與異常攔截。");
    }
}
