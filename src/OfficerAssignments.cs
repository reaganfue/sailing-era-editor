using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record OfficerAssignment(int RoleId, long ShipGuid, string ShipName, CrewPost? Current,
    CrewPost[] Targets, string? LockReason);

internal sealed record ShipDuty(FleetShip Ship, int Index, ShipCabin Cabin, int JobId)
{
    internal string Title => JobId == 1 ? (Ship.Flagship ? "旗艦船長" : "僚艦艦長") : JobName(JobId);

    // Build 12609440 的 ERoleJobTitleType 與繁中 RoleJobTitle_Name 對照。
    internal static string JobName(int job) => job switch
    {
        1 => "船長", 2 => "副官", 3 => "舵手", 4 => "廚師", 5 => "樂手", 6 => "會計",
        8 => "測量員", 9 => "船匠", 10 => "揀貨員", 11 => "醫生", 13 => "維護師",
        14 => "炮手", 15 => "瞭望手", 16 => "水手長", 17 => "操帆手", _ => "職務未核對"
    };
}

internal sealed partial class SaveFile
{
    // 查閱涵蓋整支現役艦隊。艦長須同時符合船長與船長室紀錄，不能只看旗艦的可派任清單。
    internal Dictionary<int, ShipDuty> ReadShipDuties()
    {
        var duties = new Dictionary<int, ShipDuty>();
        var fleet = ReadFleet();
        for (int i = 0; i < fleet.Length; i++)
        {
            var ship = fleet[i];
            Require(ship.Cabins.Count(c => c.Id == 103) == 1 &&
                ship.Cabins.Single(c => c.Id == 103).HeroId == ship.Captain,
                $"{ship.Name} 的船長室與船長紀錄不符。");
            foreach (var cabin in ship.Cabins.Where(c => c.HeroId != 0))
            {
                int job = cabin.Id == 103 ? 1 : OfficerJob(cabin.Id);
                Require(duties.TryAdd(cabin.HeroId, new(ship, i, cabin, job)),
                    $"人物 #{cabin.HeroId} 有重複的艙室派任。");
            }
        }
        return duties;
    }

    // Build 12609440。按旗艦內固定同伴的職務與艙位逐一對照，排除船長室、無職務及未見實例的艙種。
    private static int OfficerJob(int cabin) => cabin switch
    {
        106 => 4, 107 => 5, 108 => 6, 111 => 9, 123 => 10, 113 => 11, 124 => 13, 119 => 15, 121 => 16,
        _ => CrewJob(cabin)
    };

    // 原職務表緊鄰個人屬性表。初次指派待命者會在檔尾另建一筆，特性和技能點仍以原空表作邊界。
    private int OriginalOfficerJob(int field, int owner)
    {
        int job = Pointer(field);
        if (job < owner) return job;
        int originalJob = owner - 4;
        Require(job >= ExplorationTail(Table(Pointer(12), 54)) + 12 && Int(job - 12) == field &&
            Vtable(job) == job - 8 && Table(job, 1)[0] == job + 4 && Size(job) == 8 &&
            Table(originalJob, 0).Length == 0 && Size(originalJob) == 4,
            "新增的職務表與原始空表或角色不符。");
        return originalJob;
    }

    private CrewJobRow ReadOfficerJob(int row, int[] fields, int end)
    {
        int owner = Pointer(fields[0], end);
        int native = OriginalOfficerJob(fields[7], owner);
        int job = Pointer(fields[7]);
        var title = Table(job, 0, 1);
        Require(fields[0] == row + 8 && fields[2] == row + 12 && fields[7] == row + 20 &&
            fields[14] == row + 24 && fields[17] == row + 7 && Flag(fields[17]) &&
            fields.Where((_,i) => i != 7).All(p => p == 0 || Math.Abs(p - fields[7]) >= 4) &&
            owner + Size(owner) <= end && native + Size(native) == owner &&
            Pointer(fields[14], native) >= row + Size(row) &&
            (title.Length == 0 ? Size(job) == 4 : Size(job) == 8 && title[0] == job + 4),
            "固定同伴的職務欄位或角色範圍無法核對。");
        return new(fields[7], title.Length == 0 ? 0 : title[0], OptionalInt(job, title, 0) ?? 0);
    }

    internal OfficerAssignment ReadOfficerAssignment(int roleId) => OfficerPlan(roleId, out _, out _);

    private OfficerAssignment OfficerPlan(int roleId, out ShipRow ship, out Dictionary<int,CrewJobRow> jobRows)
    {
        var fleet = FleetRows(out _);
        var flagship = fleet.Single(r => r.Ship.Flagship);
        ship = flagship;
        var vessel = flagship.Ship;
        var posts = vessel.Cabins.Select(c =>
            new CrewPost(c.Guid, c.Position, c.Id, c.Name, OfficerJob(c.Id), c.HeroId)).ToArray();
        var current = posts.FirstOrDefault(p => p.PersonId == roleId);
        var jobs = new Dictionary<int,CrewJobRow>();
        jobRows = jobs;
        OfficerAssignment Locked(string why) => new(roleId, vessel.Guid, vessel.Name, current, [], why);
        var captains = fleet.Select(r => r.Ship.Captain).ToHashSet();
        if (roleId == Hero || captains.Contains(roleId)) return Locked("主角與船長的職務受保護。");
        if (!FleetCatalog.Types.ContainsKey(vessel.ShipId) || vessel.Type.CabinCount != posts.Length ||
            !vessel.Cabins.Take(vessel.Type.FixedCabins.Length).Select(c => c.Id).SequenceEqual(vessel.Type.FixedCabins))
            return Locked("旗艦船型或艙位配置尚未核對。");
        var known = ReadRoles().Select(r => r.Id).ToHashSet();
        if (!known.Contains(roleId)) return Locked("此人不在固定隊員名冊。");
        known.UnionWith(ReadSeamen().Where(p => p.Employed).Select(p => p.Id));
        var occupied = fleet.SelectMany(r => r.Ship.Cabins).Where(c => c.HeroId != 0).ToArray();
        if (occupied.Any(c => !known.Contains(c.HeroId)) ||
            occupied.Select(c => c.HeroId).Distinct().Count() != occupied.Length)
            return Locked("有重複派任或艙室人員不在隊伍內。");

        var root = Table(Pointer(12), 54);
        var holding = Table(Pointer(root[19]), 7);
        var rows = TableVector(holding[1], 512).Order().ToArray();
        int limit = Pointer(root[18]);
        for (int i = 0; i < rows.Length; i++)
        {
            int row = rows[i], end = i+1 < rows.Length ? rows[i+1] : limit;
            var fields = Table(row, 19, 20);
            int id = Scalar(row, fields[2]);
            if (captains.Contains(id) || id == Hero || id is not (>= 101 and <= 132 or >= 151 and <= 155)) continue;
            if (!Flag(fields[17]) || fleet.Any(r => !r.Ship.Flagship && r.Ship.Cabins.Any(c => c.HeroId == id))) continue;
            var post = posts.SingleOrDefault(p => p.PersonId == id);
            if (post?.JobId == 0) continue;
            Require(row < end && row + Size(row) <= end, "固定同伴的角色表互相重疊。");
            var job = ReadOfficerJob(row, fields, end);
            if (job.JobId != (post?.JobId ?? 0) || job.ValueField != 0 && jobs.Values.Any(j => j.ValueField == job.ValueField))
                return Locked("固定同伴的職務與艙位不符，或職務欄位重複。");
            jobs.Add(id, job);
        }
        if (!jobs.ContainsKey(roleId)) return Locked("此人未在隊、在其他船上或職務未核對。");
        if (current != null && !AvailablePost(flagship, current)) return Locked("原艙位鎖定、施工中或狀態未核對。");
        var targets = posts.Where(p => p != current && AvailablePost(flagship, p) &&
            (p.PersonId == 0 || current != null && jobs.ContainsKey(p.PersonId))).ToArray();
        if (current == null && targets.Length == 0) return Locked("旗艦目前沒有可派任的空位。");
        return new(roleId, vessel.Guid, vessel.Name, current, targets, null);
    }

    private byte[] PlanOfficerAssignment(OfficerAssignment assignment, CrewPost? target)
    {
        var actual = OfficerPlan(assignment.RoleId, out var ship, out var jobs);
        Require(actual.LockReason == null && actual.ShipGuid == assignment.ShipGuid &&
            actual.ShipName == assignment.ShipName && actual.Current == assignment.Current &&
            actual.Targets.SequenceEqual(assignment.Targets) &&
            (target == null ? actual.Current != null : actual.Targets.Contains(target)),
            actual.LockReason ?? "職務或艙位已變動，請重新選擇。");
        return WriteAssignment(ship, jobs, actual.RoleId, actual.Current, target);
    }

    internal byte[] WithOfficerAssignment(OfficerAssignment assignment, CrewPost? target)
    {
        var candidate = Packed.Deflate(PlanOfficerAssignment(assignment, target));
        VerifyOfficerAssignment(candidate, assignment, target);
        return candidate;
    }

    internal void VerifyOfficerAssignment(byte[] bytes, OfficerAssignment assignment, CrewPost? target)
    {
        var read = new SaveFile(bytes, Slot);
        Require(read.raw.AsSpan().SequenceEqual(PlanOfficerAssignment(assignment, target)) &&
            read.FleetExperience == FleetExperience, "固定同伴派任寫回內容不符或艦隊歷練有變動。");
        var after = read.ReadOfficerAssignment(assignment.RoleId);
        Require(after.LockReason == null && after.ShipGuid == assignment.ShipGuid &&
            after.Current == (target == null ? null : target with { PersonId = assignment.RoleId }) &&
            (assignment.Current == null || after.Targets.Contains(assignment.Current with { PersonId = target?.PersonId ?? 0 })),
            "固定同伴職務或艙位回讀與預覽不符。");
    }
}
