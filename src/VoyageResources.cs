using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record VoyageResources(long Experience, long Supply, FleetSpace? Space, string? SupplyIssue)
{
    // Build 12609440 的 GameConst.SHIP_STORE_FOOD_UNIT。15 份樣本以向上取整核對 LockedCapacity。
    internal const int PerSlot = 200;
    internal int SupplySlots => Space is FleetSpace s ? s.Total - s.Goods : 0;
    internal long Capacity => (long)SupplySlots * PerSlot;

    internal VoyageResources Plan(long experience, long supply, int slots)
    {
        if (experience != Experience && experience <= 0)
            throw new InvalidDataException("艦隊歷練請輸入正整數。");
        // 舊檔可能含無法重建的臨時艙位加成。只改歷練時，完整保留補給和艙位。
        if (supply == Supply && slots == SupplySlots) return this with { Experience = experience };
        if (SupplyIssue != null || Space is not FleetSpace space)
            throw new InvalidDataException(SupplyIssue ?? "無法核對主角艦隊的艙位。");
        int limit = space.Total - Math.Max(1,space.Used);
        if (slots <= 0 || slots > limit)
            throw new InvalidDataException($"補給艙可分配 1 至 {limit} 格，需保留現有貨品及至少一格貨艙。");
        long capacity = (long)slots * PerSlot;
        if (supply <= 0 || supply > capacity)
            throw new InvalidDataException($"補給請輸入 1 至 {Game.Number(capacity)}。調低上限前請先確認補給量。");
        var next = space with { Reserved = (int)((supply + PerSlot - 1) / PerSlot) };
        if (slots != SupplySlots)
            next = next with { Ratio = (space.Total - slots) / (float)space.Total };
        if (next.Total - next.Goods != slots || next.Goods < next.Used ||
            Math.Round(next.Base * next.Ratio, MidpointRounding.ToEven) > 4096)
            throw new InvalidDataException("分配比例無法精確還原，或改後的貨艙超過可讀範圍。");
        return this with { Experience = experience, Supply = supply, Space = next };
    }
}

internal sealed partial class SaveFile
{
    // 貨幣表的三筆 Amount、EarningAmount 已在 SaveFile 建構時做過範圍與重疊檢查。
    private VoyageResources VoyageFields(out int experience, out int supply, out int reserved, out int ratio)
    {
        var root = Table(Pointer(12), 54);
        int wallet = Pointer(root[4]);
        experience = supply = reserved = ratio = 0;
        foreach (int row in TableVector(Table(wallet, 1)[0], 3))
        {
            var fields = Table(row, 3);
            switch (Scalar(row,fields[0]))
            {
                case 2: experience = fields[1]; break;
                case 4: supply = fields[1]; break;
            }
        }
        Require(experience != 0 && supply != 0 && experience != supply &&
            Long(experience) >= 0 && Long(supply) >= 0, "無法核對艦隊歷練或船隊補給。");
        long amount = Long(supply);
        try
        {
            var rows = FleetRows(out _);
            var space = rows[0].Ship.Space;
            var hold = Table(Pointer(root[18]), 11);
            int team = Pointer(Table(Pointer(hold[0]), 1)[0]);
            var fleet = Table(team,5,6);
            int cargo = Pointer(fleet[4]);
            var fields = Table(cargo,3);
            Require(cargo >= team + Size(team) && cargo + 16 == Pointer(fields[0]) &&
                cargo + 16 < Pointer(fleet[2]) && fields[1] == cargo + 8 && fields[2] == cargo + 12 &&
                rows.All(r => r.RatioField == fields[2]), "補給預留格或貨艙分配欄位缺失。");
            Require(space.Total > Math.Max(1,space.Used) && space.Goods > 0 && space.Ratio > 0 &&
                space.Goods <= space.Total && space.Reserved > 0 &&
                (long)(space.Reserved - 1) * VoyageResources.PerSlot < amount &&
                amount <= (long)space.Reserved * VoyageResources.PerSlot,
                "現有補給、預留格與容量不符，保留原資料。");
            reserved = fields[1];
            ratio = fields[2];
            return new(Long(experience),amount,space,null);
        }
        catch (InvalidDataException ex)
        {
            return new(Long(experience),amount,null,ex.Message);
        }
    }

    internal VoyageResources ReadVoyageResources() => VoyageFields(out _,out _,out _,out _);

    private byte[] BuildVoyageResources(long experience, long supply, int slots, out VoyageResources expected)
    {
        var before = VoyageFields(out int expField,out int supplyField,out int occupiedField,out int ratioField);
        expected = before.Plan(experience,supply,slots);
        if (expected == before) return raw;
        var copy = (byte[])raw.Clone();
        if (experience != before.Experience) BinaryPrimitives.WriteInt64LittleEndian(copy.AsSpan(expField),experience);
        if (supply != before.Supply) BinaryPrimitives.WriteInt64LittleEndian(copy.AsSpan(supplyField),supply);
        if (expected.Space is FleetSpace next && before.Space is FleetSpace prior)
        {
            if (prior.Reserved != next.Reserved)
                BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(occupiedField),next.Reserved);
            if (prior.Ratio != next.Ratio)
                BinaryPrimitives.WriteSingleLittleEndian(copy.AsSpan(ratioField),next.Ratio);
        }
        return copy;
    }

    internal byte[] WithVoyageResources(long experience, long supply, int slots)
    {
        byte[] data = BuildVoyageResources(experience,supply,slots,out _);
        if (ReferenceEquals(raw,data)) return original;
        byte[] candidate = Packed.Deflate(data);
        VerifyVoyageResources(candidate,experience,supply,slots);
        return candidate;
    }

    internal void VerifyVoyageResources(byte[] candidate, long experience, long supply, int slots)
    {
        byte[] data = BuildVoyageResources(experience,supply,slots,out var expected);
        var read = new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(data) && read.ReadVoyageResources() == expected &&
            read.FleetExperience == experience && read.Supplies == supply &&
            read.Coins == Coins && read.Earned == Earned,
            "歷練、補給或艙位與預覽不符，或其他欄位有變動。");
    }
}
