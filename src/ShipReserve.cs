using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record ShipReserve(int PortId, long Guid, int ShipId, string Name, int Crew, int SailingDays,
    ShipStat Hull, ShipStat Rudder, ShipStat Sail)
{
    internal ShipStat[] Condition => [Hull,Rudder,Sail];
    internal ShipReserve Plan(bool repair, bool resetDays)
    {
        ShipStat Fix(ShipStat stat) => repair && stat.Current < stat.Base ? stat with { Current=stat.Base } : stat;
        return this with { Hull=Fix(Hull), Rudder=Fix(Rudder), Sail=Fix(Sail), SailingDays=resetDays ? 0 : SailingDays };
    }
}

internal sealed partial class SaveFile
{
    private sealed record ReserveRow(ShipReserve Ship, int DaysField, Dictionary<int,ShipStatRow> Stats,
        int NameField,int NameBoundary);

    // ShipYard.PlayerShipDatas 是玩家寄放的船。與相鄰的 BuildShip、Store 及出航中的艦隊分開核對。
    private ReserveRow[] ReserveRows()
    {
        var fleet = ReadFleet();
        var identities = fleet.SelectMany(s=>s.Cabins.Select(c=>c.Guid).Append(s.Guid)).ToHashSet();
        var result = new List<ReserveRow>();
        foreach (var place in PortRows())
        {
            int id = place.Port.Id;
            var port = Table(place.Row,18);
            int yard = Pointer(port[4]), end = Pointer(port[3]);
            var fields = Table(yard,3);
            Require(yard >= place.Row+Size(place.Row) && yard <= end-20 && end<place.End &&
                Size(yard)==16 && fields[0]==yard+4 && fields[1]==yard+8 && fields[2]==yard+12 &&
                Scalar(yard,fields[0])==id && Scalar(yard,fields[2])==10 && Pointer(fields[1])==yard+16,
                $"港口 #{id} 的存船清單未核對。");
            var ships = TableVector(fields[1],10).ToArray();
            Require(ships.Length==0 ? yard+20==end : WorldPorts.Kind(id)==1,"存船區段與港口類型不符。");
            foreach (int row in ships)
            {
                var ship = Table(row,23);
                bool days = ship[8]!=0;
                int offset = days ? 4 : 0;
                Require(row <= end-Size(row) && Size(row)==96+offset && ship[0]==row+8 &&
                    ship[1]==row+84+offset && ship[2]==row+12 && ship[3]==row+16 && ship[4]==0 &&
                    ship[5]==row+20 && ship[6]==row+32 && ship[7]==0 && (!days || ship[8]==row+48) &&
                    ship[9]==row+48+offset && ship[10]==row+52+offset &&
                    ship[17]==0 && ship[18]==0 && ship[19]==0 && ship[20]==row+7 && Flag(ship[20]) &&
                    ship[22]==row+80+offset, "寄放船的歸屬、船長或欄位排列尚未核對。");
                int typeId = Scalar(row,ship[2]), age = OptionalInt(row,ship,8) ?? 0;
                long guid = Long(ship[1]);
                Require(age>=0 && guid>0 && identities.Add(guid),"寄放船的累計航行日異常或識別碼重複。");
                var type = FleetCatalog.Types.GetValueOrDefault(typeId)
                    ?? throw new InvalidDataException($"未核對寄放船型 #{typeId}。");
                int owner = Pointer(ship[0]);
                var (name,nameAt)=ReadShipName(ship[3],guid,owner,typeId);
                int gear = Pointer(ship[10]), rooms = Pointer(ship[9]);
                Require(row+Size(row) <= gear && gear < rooms && rooms < nameAt && owner < end,
                    "寄放船名稱或屬性區段重疊。");
                var equipment = TableVector(ship[10],64).ToArray();
                var slots = ReadShipGear(equipment,gear,rooms,type);
                Require(slots.Select(s=>s.Kind).SequenceEqual(type.EquipmentSlots),"寄放船船裝與船型不符。");
                var cabins = TableVector(ship[9],128).ToArray();
                int lower = rooms+4+cabins.Length*4;
                foreach (int cabin in cabins.Order())
                {
                    var f = Table(cabin,7);
                    Require(cabin>=lower && cabin<=nameAt-Size(cabin) && Size(cabin)>=20 && f[0]==cabin+8 &&
                        f[1]==cabin+12 && f[5]==0 && Long(f[1])>0 && identities.Add(Long(f[1])),
                        "寄放船有派任紀錄，或艙室識別碼、位置不符。");
                    lower=cabin+Size(cabin);
                }
                Require(cabins.Length==type.CabinCount && cabins.Take(type.FixedCabins.Length)
                    .Select(c=>Int(c+8)).SequenceEqual(type.FixedCabins),"寄放船固定艙位與船型不符。");
                var stats = ReadShipStats(ship[0],end,raw.Length);
                ShipStat Condition(int key)
                {
                    if (!stats.TryGetValue(key,out var stat) || stat.Stat.Current is not int now ||
                        now<0 || key==1 && now==0 || stat.Stat.Base<=0 || stat.Fields[0]==0)
                        throw new InvalidDataException($"寄放船的{ShipStat.Names[key]}尚未核對。");
                    return stat.Stat;
                }
                result.Add(new(new(id,guid,typeId,name,stats[8].Stat.Current!.Value,age,
                    Condition(1),Condition(3),Condition(4)),ship[8],stats,ship[3],nameAt));
                end = row;
            }
        }
        return result.ToArray();
    }

    internal ShipReserve[] ReadShipReserves() => ReserveRows().Select(r=>r.Ship).ToArray();

    private byte[] BuildShipReserve(ShipReserve before, bool repair, bool resetDays)
    {
        var row = ReserveRows().SingleOrDefault(r=>r.Ship==before)
            ?? throw new InvalidDataException("找不到所選寄放船，或船況已改變。");
        var expected = before.Plan(repair,resetDays);
        var days = new Dictionary<int,int>();
        if (expected.SailingDays!=before.SailingDays) days.Add(row.DaysField,0);
        var changes = expected.Condition.Where(s=>s!=row.Stats[s.Id].Stat).Select(s=>(row.Stats[s.Id],s)).ToArray();
        return WriteShipStats(changes,days);
    }

    internal byte[] WithShipReserve(ShipReserve before, bool repair, bool resetDays)
    {
        byte[] bytes = BuildShipReserve(before,repair,resetDays);
        if (ReferenceEquals(bytes,raw)) return original;
        byte[] result = Packed.Deflate(bytes);
        VerifyShipReserve(result,before,repair,resetDays);
        return result;
    }

    internal void VerifyShipReserve(byte[] candidate, ShipReserve before, bool repair, bool resetDays)
    {
        var read = new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(BuildShipReserve(before,repair,resetDays)) &&
            read.ReadShipReserves().SequenceEqual(ReadShipReserves().Select(s=>s==before ? s.Plan(repair,resetDays) : s)) &&
            read.ReadFleet().Select(s=>s.Guid).SequenceEqual(ReadFleet().Select(s=>s.Guid)),
            "寄放船的港口、耐久、航行日或其他存檔資料與預覽不符。");
    }
}
