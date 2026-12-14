using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record CrewEmployment(PortSeaman Member, int Count, int Salary, int Total, string? LockReason)
{
    // 12609440 的 RECRUITSAILORLIMIT 與本機名冊對照。只計酒館雇員。
    internal const int Limit = 3;
    internal int NextCount => Count + (Member.Employed ? -1 : 1);
    internal int NextTotal => Total + (Member.Employed ? -Salary : Salary);

    private static readonly Lazy<int[]> Salaries = new(LoadSalaries);
    internal static int Monthly(int id)
    {
        if (id is < 6001 or > 6314 || Salaries.Value.Length != 314)
            throw new InvalidDataException("無法核對這名船員或本機的雇用與薪資資料。");
        return Salaries.Value[id-6001];
    }

    private static int[] LoadSalaries()
    {
        byte[] data;
        try { data = ShipImages.ReadTextAssets(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return []; }
        // 只讀取通過雜湊核對的本機 Sailor 表。以 roleid 核對薪資，避免把水手單價當成月薪。
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p,4));
        const int table = 6861756;
        if (Int(table) != 314 || data[1481360] != '0' + Limit ||
            !data.AsSpan(1481368,18).SequenceEqual("RECRUITSAILORLIMIT"u8)) return [];
        var result = new int[314];
        for (int i = 0; i < result.Length; ++i)
        {
            int field = table + 4 + i * 4;
            int row = field + Int(field);
            if (Int(row+4) != 6001+i || Int(row+12) != 6001+i || Int(row+16) <= 0) return [];
            result[i] = Int(row+16);
        }
        return result;
    }
}

internal sealed partial class SaveFile
{
    internal CrewEmployment ReadCrewEmployment(PortSeaman member) => EmploymentStatus(member, out _, out _);

    private CrewEmployment EmploymentStatus(PortSeaman member, out SeamanRow selected, out SeamanRow[] people)
    {
        people = SeamanRows();
        selected = people.SingleOrDefault(r => r.Person == member)
            ?? throw new InvalidDataException("所選船員、港口或雇用狀態已變動。");
        var hired = people.Where(p => p.Person.Employed).ToArray();
        int salary = CrewEmployment.Monthly(member.Id);
        int total = hired.Sum(r => CrewEmployment.Monthly(r.Person.Id));
        var job = ReadCrewJob(selected);
        var fleet = ReadFleet();
        string? reason =
            member.Id == Hero || fleet.Any(s => s.Captain == member.Id) ? "船長身分受保護。" :
            job.JobId != 0 || fleet.Any(s => s.Cabins.Any(c => c.HeroId == member.Id))
                ? member.Employed ? "請先在「艙室派任」撤任，再解僱。" : "這名船員仍有職務或艙室紀錄。" :
            !member.Employed && hired.Length >= CrewEmployment.Limit ? "雇用已滿，請先解僱一名待命船員。" :
            null;
        return new(member, hired.Length, salary, total, reason);
    }

    private byte[] PlanCrewEmployment(CrewEmployment expected)
    {
        var actual = EmploymentStatus(expected.Member, out var row, out var roster);
        Require(actual == expected && actual.LockReason == null, actual.LockReason ?? "雇用名冊或薪資與預覽不符。");
        // 裝備與在隊固定角色須能對照，不能留下指向離隊者的物品。
        Require(!ReadRoleEquipment().Any(g => g.Owner == actual.Member.Id), "請先核對船員的裝備歸屬。");
        bool hire = !actual.Member.Employed;
        var template = roster.FirstOrDefault(p => p.Person.Employed == hire);
        var offsets = CrewRoleLayout(hire);
        byte[] copy;
        int vt;
        if (template != null)
        {
            int table = template.Table;
            Require(Size(table) == 40 && Table(table,offsets.Length)
                .Select(p => p == 0 ? 0 : p-table).SequenceEqual(offsets), "同類船員欄位格式不符。");
            vt = Vtable(table);
            copy = (byte[])raw.Clone();
        }
        else
        {
            // 原存檔沒有同狀態的船員。追加獨立 vtable，原本共用的欄位索引不可覆寫。
            using var writer = new InventoryWriter(raw);
            vt = writer.Position;
            writer.Write((ushort)(4 + offsets.Length * 2));
            writer.Write((ushort)40);
            foreach (int offset in offsets) writer.Write((ushort)offset);
            copy = writer.Finish();
        }
        BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(row.Table,4), row.Table-vt);
        copy[row.Table+6] = hire ? (byte)1 : (byte)0;
        return copy;
    }

    internal byte[] WithCrewEmployment(CrewEmployment expected)
    {
        byte[] result = Packed.Deflate(PlanCrewEmployment(expected));
        VerifyCrewEmployment(result,expected);
        return result;
    }

    internal void VerifyCrewEmployment(byte[] candidate, CrewEmployment expected)
    {
        var read = new SaveFile(candidate, Slot);
        var target = expected.Member with { Employed = !expected.Member.Employed };
        Require(read.raw.AsSpan().SequenceEqual(PlanCrewEmployment(expected)) &&
            read.ReadSeamen().SequenceEqual(ReadSeamen().Select(p => p == expected.Member ? target : p)) &&
            read.ReadAllSeamanValues(target).SequenceEqual(ReadAllSeamanValues(expected.Member)) &&
            read.Coins == Coins && read.FleetExperience == FleetExperience,
            "雇用資料、船員能力或其他存檔資料有變動。");
        var after = read.ReadCrewEmployment(target);
        Require(after.Count == expected.NextCount && after.Total == expected.NextTotal &&
            after.Salary == expected.Salary && read.ReadCrewJob(read.FindSeaman(target)).JobId == 0,
            "船員人數、月薪或待命狀態與預覽不符。");
    }
}
