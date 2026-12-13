using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record CrewPost(long Guid, int Position, int CabinId, string Name, int JobId, int PersonId);
internal sealed record CrewAssignment(PortSeaman Member, long ShipGuid, string ShipName, CrewPost? Current,
    CrewPost[] Targets, string? LockReason, bool CanRemove);

internal sealed partial class SaveFile
{
    // Build 12609440 的 ERoleJobTitleType。僅開放已核對有酒館雇員任職的旗艦艙種。
    private static int CrewJob(int cabin) => cabin switch
    {
        104 => 2, 105 => 3, 110 => 8, 117 => 14, 122 => 17, _ => 0
    };

    private sealed record CrewJobRow(int PointerField, int ValueField, int JobId);

    // 雇用與名冊中的船員同為 40 位元組。未雇用者的 IsInTeam 在 +7，雇用後改到 +6。
    private static int[] CrewRoleLayout(bool employed) => employed
        ? [8,0,12,16,0,0,0,20,0,0,0,0,0,0,24,28,32,6,36,0,7]
        : [8,0,12,16,0,0,0,20,0,0,0,0,0,0,24,28,32,7,36];

    private CrewJobRow ReadCrewJob(SeamanRow member)
    {
        int row = member.Table;
        bool employed = member.Person.Employed;
        int[] offsets = CrewRoleLayout(employed);
        var fields = Table(row, offsets.Length);
        Require(Size(row) == 40 && fields.Select(p => p == 0 ? 0 : p - row).SequenceEqual(offsets) &&
            Flag(fields[17]) && (employed ? Flag(fields[20]) : raw[row+6] == 0), "船員身分、在隊狀態或雇用資料異常。");
        int job = Pointer(fields[7]), owner = Pointer(fields[0], member.End);
        int talents = Pointer(fields[14], member.End);
        var title = Table(job, 0, 1);
        // 未派任的原生空表恰在特性空向量和屬性表之間。補建後以來源指標識別新表。
        // 第一個原生空職務有時自帶 4 位元組的 vtable，其他空職務則共用它。
        bool AtJobStart(int t) => t == talents + 4 ||
            t == talents + 8 && Vtable(t) == talents + 4 && Short(talents + 4) == 4;
        bool appended = job >= Pointer(Table(Pointer(12), 54)[1]) + 12 && Int(job - 12) == fields[7] &&
            Vtable(job) == job - 8 && title.Length == 1 && AtJobStart(owner - 4) &&
            Table(owner - 4, 0).Length == 0 && Size(owner - 4) == 4;
        Require(talents >= row + Size(row) && Int(talents) == 0 &&
            (appended || AtJobStart(job) && job + Size(job) == owner) &&
            (title.Length == 0 ? Size(job) == 4 : Size(job) == 8 && title[0] == job + 4),
            "船員職務位置或內容尚未核對。");
        return new(fields[7], title.Length == 0 ? 0 : title[0], OptionalInt(job, title, 0) ?? 0);
    }

    internal CrewAssignment ReadCrewAssignment(PortSeaman member) => CrewPlan(member, out _, out _);

    private CrewAssignment CrewPlan(PortSeaman member, out ShipRow ship, out Dictionary<int,CrewJobRow> jobRows)
    {
        var people = SeamanRows();
        Require(people.Any(p => p.Person == member), "船員、港口或雇用狀態已改變。");
        var fleet = FleetRows(out _);
        var flagship = fleet.Single(r => r.Ship.Flagship);
        ship = flagship;
        var vessel = flagship.Ship;
        var jobs = new Dictionary<int,CrewJobRow>();
        jobRows = jobs;
        var posts = vessel.Cabins.Select(c =>
            new CrewPost(c.Guid, c.Position, c.Id, c.Name, CrewJob(c.Id), c.HeroId)).ToArray();
        var current = posts.FirstOrDefault(p => p.PersonId == member.Id);
        CrewAssignment Locked(string why) => new(member, vessel.Guid, vessel.Name, current, [], why, false);
        if (!member.Employed || member.Id is < 6001 or > 6314) return Locked("只可派任已雇用的酒館船員。");
        if (!FleetCatalog.Types.ContainsKey(vessel.ShipId) || vessel.Type.CabinCount != posts.Length ||
            !vessel.Cabins.Take(vessel.Type.FixedCabins.Length).Select(c => c.Id).SequenceEqual(vessel.Type.FixedCabins))
            return Locked("旗艦船型或艙位配置尚未核對。");
        var hired = people.Where(p => p.Person.Employed).ToArray();
        var known = ReadRoles().Select(r => r.Id).Concat(hired.Select(h => h.Person.Id)).ToHashSet();
        var occupied = fleet.SelectMany(r => r.Ship.Cabins).Where(c => c.HeroId != 0).ToArray();
        if (occupied.Any(c => !known.Contains(c.HeroId)) || occupied.Select(c => c.HeroId).Distinct().Count() != occupied.Length)
            return Locked("艙室人員重複或不在隊伍內。");
        foreach (var person in hired)
        {
            int id = person.Person.Id;
            var post = posts.SingleOrDefault(p => p.PersonId == id);
            if (id is < 6001 or > 6314 || id == Hero || fleet.Any(r => r.Ship.Captain == id) ||
                post == null && occupied.Any(c => c.HeroId == id) || post?.JobId == 0)
                return Locked("有船員擔任船長、在其他船上或職務尚未核對。");
            var job = ReadCrewJob(person);
            if (job.JobId != (post?.JobId ?? 0) || job.ValueField != 0 && jobs.Values.Any(j => j.ValueField == job.ValueField))
                return Locked("船員職務與旗艦艙位不符，或職務欄位重複。");
            jobs.Add(id, job);
        }
        if (current != null && !AvailablePost(flagship, current)) return Locked("原艙室鎖定、施工中或狀態尚未核對。");
        var targets = posts.Where(p => p != current && AvailablePost(flagship, p) &&
            (p.PersonId == 0 || current != null && jobs.ContainsKey(p.PersonId))).ToArray();
        if (current == null && targets.Length == 0) return Locked("旗艦目前沒有可派任的空位。");
        return new(member, vessel.Guid, vessel.Name, current, targets, null, current != null);
    }

    private bool AvailablePost(ShipRow flagship, CrewPost post)
    {
        if (post.JobId == 0) return false;
        int room = flagship.Rooms[post.Position - 1];
        var f = Table(room, 7);
        return f[2] == 0 && f[3] == 0 && f[4] == 0 && Flag(f[6]) &&
            (f[5] == 0 ? Size(room) >= 20 : Size(room) >= 24);
    }

    private byte[] PlanCrewAssignment(CrewAssignment assignment, CrewPost? target)
    {
        var actual = CrewPlan(assignment.Member, out var ship, out var jobs);
        Require(actual.LockReason == null && actual.ShipGuid == assignment.ShipGuid &&
            actual.ShipName == assignment.ShipName && actual.Current == assignment.Current &&
            actual.Targets.SequenceEqual(assignment.Targets) && (target == null ? actual.CanRemove : actual.Targets.Contains(target)),
            actual.LockReason ?? "派任資料已變動或目標艙位不適用。");
        return WriteAssignment(ship, jobs, actual.Member.Id, actual.Current, target);
    }

    // 酒館雇員與固定同伴各自核對資格。進入此處後只修改兩側已核對的職務與艙位引用。
    private byte[] WriteAssignment(ShipRow ship, Dictionary<int,CrewJobRow> jobs, int id,
        CrewPost? current, CrewPost? target)
    {
        var job = jobs[id];
        var copy = (byte[])raw.Clone();
        void Set(int field, int value)
        {
            Require(field >= 12 && field % 4 == 0, "派任欄位缺失或位置不符。");
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(field, 4), value);
        }
        int PersonField(CrewPost post) => Table(ship.Rooms[post.Position - 1], 7)[5];
        bool addCabinField = target != null && PersonField(target) == 0;
        if (current is { } source)
        {
            if (!addCabinField) Set(PersonField(source), target?.PersonId ?? 0);
            if (target is { PersonId: > 0 }) Set(jobs[target.PersonId].ValueField, source.JobId);
        }
        if (job.ValueField != 0) Set(job.ValueField, target?.JobId ?? 0);
        if (target != null && !addCabinField) Set(PersonField(target), id);
        if (job.ValueField != 0 && !addCabinField) return copy;

        using var writer = new InventoryWriter(copy);
        if (job.ValueField == 0)
        {
            writer.Write(job.PointerField);
            int title = writer.BeginTable(8, 4);
            writer.Write(target!.JobId);
            writer.Point(job.PointerField, title);
        }
        if (addCabinField)
        {
            // 空艙通常省略 JobHeroId。沿用換船型的雙向量配置，保留舊艙室、船裝和共用索引。
            // writer 已保存舊向量，原艙的撤任只反映在接下來複製的新向量。
            if (current != null) Set(PersonField(current), 0);
            writer.Write(ship.GearField);
            writer.Write(ship.CabinField);
            int first = writer.Vector(ship.GearField, ship.GearRows.Length);
            for (int i = 0; i < ship.GearRows.Length; i++)
                writer.Point(first + i * 4, writer.CopyItem(copy, ship.GearRows[i]));
            first = writer.Vector(ship.CabinField, ship.Rooms.Length);
            for (int i = 0; i < ship.Rooms.Length; i++)
            {
                int room = ship.Rooms[i], item;
                if (i + 1 != target!.Position) item = writer.CopyItem(copy, room);
                else
                {
                    item = writer.BeginRow(24, 16, 8, 16, 0, 0, 0, 12, 7);
                    writer.Write(copy, room + 4, 8);
                    writer.Write(id);
                    writer.Write(target.Guid);
                }
                writer.Point(first + i * 4, item);
            }
        }
        return writer.Finish();
    }

    internal byte[] WithCrewAssignment(CrewAssignment assignment, CrewPost? target)
    {
        var candidate = Packed.Deflate(PlanCrewAssignment(assignment, target));
        VerifyCrewAssignment(candidate, assignment, target);
        return candidate;
    }

    internal void VerifyCrewAssignment(byte[] bytes, CrewAssignment assignment, CrewPost? target)
    {
        var read = new SaveFile(bytes, Slot);
        Require(read.raw.AsSpan().SequenceEqual(PlanCrewAssignment(assignment, target)) &&
            read.ReadSeamen().SequenceEqual(ReadSeamen()), "派任寫回內容不符或名冊有變動。");
        var after = read.ReadCrewAssignment(assignment.Member);
        Require(after.LockReason == null && after.ShipGuid == assignment.ShipGuid &&
            after.Current == (target == null ? null : target with { PersonId = assignment.Member.Id }) &&
            (assignment.Current == null || after.Targets.Contains(assignment.Current with { PersonId = target?.PersonId ?? 0 })),
            "派任後職務、原艙位或目標艙位與預覽不符。");
    }
}
