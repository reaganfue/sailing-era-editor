using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record PostTransfer(ShipCabin From, ShipCabin To);
internal sealed record FleetOrder(FleetShip[] Ships, int First, int Second, PostTransfer[] Transfers);

internal sealed partial class SaveFile
{
    // 只交換兩個艦隊清單位置。第 1 位另須同步旗艦狀態、船長和全體職務。
    internal FleetOrder ReadFleetOrder(long left, long right) => PlanFleetOrder(left,right,out _,out _);

    private FleetOrder PlanFleetOrder(long left, long right, out int vector, out ShipRow[] rows)
    {
        Require(Port > 0 && WorldPorts.Kind(Port) == 1, "請在商港內存檔。海上位置與航行隊形不在編隊修改範圍。");
        rows = FleetRows(out _);
        int hold = Pointer(Table(Pointer(12),54)[18]);
        int team = Pointer(Table(Pointer(Table(hold,11)[0]),1)[0]);
        var f = Table(team,5,6);
        vector = Pointer(f[2]);
        Require(f[2] == team + 8 && f[3] == 0 && (f.Length == 5 || f[5] == 0) &&
            vector >= team + Size(team) && vector < rows.Min(r => r.TypeField - 12) && rows[0].Ship.Flagship,
            "隊形或旗艦位置尚未核對，無法調整編隊。");
        int a = Array.FindIndex(rows,r => r.Ship.Guid == left);
        int b = Array.FindIndex(rows,r => r.Ship.Guid == right);
        Require(a >= 0 && b >= 0 && a != b, "請選擇艦隊中兩艘不同的船。");
        if (a > b) (a,b) = (b,a);
        var ships = rows.Select(r => r.Ship).ToArray();
        if (a != 0) return new(ships,a,b,[]);
        var original = ships[0];
        var target = ships[b];
        foreach (var row in new[] { rows[0],rows[b] })
        {
            var ship = row.Ship;
            Require(FleetCatalog.Types.ContainsKey(ship.ShipId) && ship.Cabins.Length == ship.Type.CabinCount &&
                ship.Cabins.Take(ship.Type.FixedCabins.Length).Select(c => c.Id).SequenceEqual(ship.Type.FixedCabins),
                $"{ship.Name} 的艙位數或固定艙與船型資料不符。");
            Require(ship.Cabins.Count(c => c.Id == 103) == 1 && ship.Cabins.Single(c => c.Id == 103).HeroId == ship.Captain,
                $"{ship.Name} 的船長室或任職者與船長紀錄不符。");
            Require(ship.Stats[1].Current > 0,$"{ship.Name} 的船體耐久不足，請先修復。");
            Require(ship.Crew >= ship.Stats[45].Base,
                $"{ship.Name} 目前 {ship.Crew} 人，低於最低水手數 {ship.Stats[45].Base} 人。");
            int t = row.TypeField - 12;
            var fields = Table(t,23);
            Require(fields[5] == t+20 && fields[6] == t+32 && ship.SailingDays.HasValue &&
                (fields[4] != 0 || raw[t+6] == 0) && (fields[7] != 0 ||
                    fields[22] != 0 && Pointer(fields[22]) == t+Size(t) && Size(t) <= 112),
                $"{ship.Name} 的船長欄位或船隻詞條尚未核對。");
        }
        Require(target.Cabins.All(c => c.Id == 103 || c.HeroId == 0), "僚艦有其他派任，不能直接對調。");
        var assigned = ships.SelectMany(s=>s.Cabins).Where(c=>c.HeroId!=0).Select(c=>c.HeroId).ToArray();
        Require(assigned.Distinct().Count()==assigned.Length && (target.Captain == 0 ||
            ReadRoles().Any(r=>r.Id==target.Captain)), "艦隊人員重複或船長不在名冊。");
        var hired = ReadSeamen().Where(p=>p.Employed).ToDictionary(p=>p.Id);
        var transfers = new List<PostTransfer>();
        bool Ready(ShipRow row, ShipCabin cabin)
        {
            int room = row.Rooms[cabin.Position-1];
            var fields = Table(room,7);
            return fields[2]==0 && fields[3]==0 && fields[4]==0 && Flag(fields[6]) &&
                Size(room) >= (fields[5]==0 ? 20 : 24);
        }
        var destinationRow = rows[b];
        var vacancies = target.Cabins.Where(c=>Ready(destinationRow,c)).ToList();
        foreach (var cabin in original.Cabins.Where(c=>c.HeroId!=0))
        {
            Require(Ready(rows[0],cabin), $"原旗艦第 {cabin.Position} 艙鎖定或施工中。");
            if (cabin.Id != 103)
            {
                string? reason = hired.TryGetValue(cabin.HeroId,out var person)
                    ? ReadCrewAssignment(person).LockReason : ReadOfficerAssignment(cabin.HeroId).LockReason;
                Require(reason==null, $"第 {cabin.Position} 艙職務無法移轉。{reason}");
            }
            var destination = vacancies.FirstOrDefault(c=>c.Id==cabin.Id && c.Position==cabin.Position)
                ?? vacancies.FirstOrDefault(c=>c.Id==cabin.Id)
                ?? throw new InvalidDataException($"新旗艦缺少可使用的{cabin.Name}，請先安排原第 {cabin.Position} 艙的人員。");
            transfers.Add(new(cabin,destination));
            vacancies.Remove(destination);
        }
        return new(ships,a,b,transfers.ToArray());
    }

    // 船長欄與旗艦旗標用獨立 vtable 登記。呼叫前核對空間，保留船長空缺時亦沿用相同配置。
    private void WriteCaptainLayout(InventoryWriter writer,int row,int[] fields)
    {
        int size=Size(row);
        int captainOffset=fields[7]==0 ? size : fields[7]-row;
        writer.Write(row);
        int vt=writer.Position;
        writer.Write((ushort)50);
        writer.Write(checked((ushort)(size+(fields[7]==0 ? 4 : 0))));
        for (int i=0;i<23;i++)
            writer.Write(checked((ushort)(i==4 ? 6 : i==7 ? captainOffset : fields[i]==0 ? 0 : fields[i]-row)));
        writer.Write((ushort)0);
        // vtable 的偏移為有號數，獨立索引位於表之後。
        writer.BaseStream.Position=row;
        writer.Write(row-vt);
        writer.BaseStream.Position=vt+52;
    }

    private byte[] BuildFleetOrder(long left, long right, out FleetOrder plan)
    {
        plan = PlanFleetOrder(left,right,out int vector,out var rows);
        int first = plan.First, second = plan.Second;
        var copy = (byte[])raw.Clone();
        void Set(int at,int value) => BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(at,4),value);
        int p = vector + 4 + first*4, q = vector + 4 + second*4;
        Set(p,Pointer(q)-p);
        Set(q,Pointer(p)-q);
        if (first != 0) return copy;

        var old = rows[0];
        var next = rows[second];
        int oldRow = old.TypeField-12, newRow = next.TypeField-12;
        var from = Table(oldRow,23);
        var to = Table(newRow,23);
        copy[from[4]] = 0;
        Set(from[7],next.Ship.Captain);
        foreach (var move in plan.Transfers)
            Set(Table(old.Rooms[move.From.Position-1],7)[5],move.From.Id == 103 ? next.Ship.Captain : 0);

        // 無船長的原生僚艦省略 Captain。分離共用 vtable，將緊鄰表尾的詞條向量移到檔尾，
        // 只回收原向量長度的四個位元組。保留原始船名、屬性、船艙、裝備與所有 GUID。
        bool addCaptain = to[7]==0;
        int size = Size(newRow);
        int captain = addCaptain ? newRow+size : to[7];
        copy[newRow+6] = 1;
        Set(captain,Hero);
        using var writer = new InventoryWriter(copy);
        if (to[4]==0 || addCaptain) WriteCaptainLayout(writer,newRow,to);
        if (addCaptain)
        {
            int entries = Pointer(to[22]), count = Int(entries);
            writer.Write(to[22]);
            writer.Point(to[22],writer.Position);
            writer.Write(raw,entries,4+count*4);
        }
        writer.Write(next.GearField);
        writer.Write(next.CabinField);
        int start = writer.Vector(next.GearField,next.GearRows.Length);
        for (int i=0;i<next.GearRows.Length;i++)
            writer.Point(start+4*i,writer.CopyItem(raw,next.GearRows[i]));
        start = writer.Vector(next.CabinField,next.Rooms.Length);
        var people = plan.Transfers.ToDictionary(t=>t.To.Position,t=>t.From.HeroId);
        for (int i=0;i<next.Rooms.Length;i++)
        {
            int room = next.Rooms[i], item;
            if (!people.TryGetValue(i+1,out int id)) item = writer.CopyItem(raw,room);
            else
            {
                item = writer.BeginRow(24,16,8,16,0,0,0,12,7);
                writer.Write(raw,room+4,8);
                writer.Write(id);
                writer.Write(next.Ship.Cabins[i].Guid);
            }
            writer.Point(start+i*4,item);
        }
        return writer.Finish();
    }

    internal byte[] WithFleetOrder(long left,long right)
    {
        var candidate = Packed.Deflate(BuildFleetOrder(left,right,out _));
        VerifyFleetOrder(candidate,left,right);
        return candidate;
    }

    internal void VerifyFleetOrder(byte[] candidate,long left,long right)
    {
        var expected = BuildFleetOrder(left,right,out var plan);
        var read = new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(expected), "編隊以外的資料已變動。");
        var actual = read.ReadFleet();
        var ordered = plan.Ships;
        (ordered[plan.First],ordered[plan.Second]) = (ordered[plan.Second],ordered[plan.First]);
        Require(actual.Select(s=>s.Guid).SequenceEqual(ordered.Select(s=>s.Guid)) && actual[0].Flagship &&
            actual[0].Captain==Hero && read.FleetExperience==FleetExperience, "編隊或艦隊歷練回讀不符。");
        for(int i=0;i<ordered.Length;i++)
        {
            var before = ordered[i];
            var after = actual[i];
            var occupants = before.Cabins.Select(c=>c.HeroId).ToArray();
            foreach(var move in plan.Transfers)
            {
                if (i==0) occupants[move.To.Position-1] = move.From.HeroId;
                if (i==plan.Second) occupants[move.From.Position-1] = move.To.HeroId;
            }
            Require(after.ShipId==before.ShipId && after.Name==before.Name && after.SailingDays==before.SailingDays &&
                after.Captain==(i==0 ? Hero : plan.First==0 && i==plan.Second ? ordered[0].Captain : before.Captain) &&
                after.Cabins.Select(c=>c.HeroId).SequenceEqual(occupants) &&
                after.Cabins.Select(c=>(c.Guid,c.Id)).SequenceEqual(before.Cabins.Select(c=>(c.Guid,c.Id))) &&
                after.Gear.Select(g=>g.Id).SequenceEqual(before.Gear.Select(g=>g.Id)) &&
                after.Stats.Count==before.Stats.Count && before.Stats.All(p=>after.Stats[p.Key]==p.Value) &&
                after.Space==before.Space, $"{before.Name} 的船況、裝備、派任或艙位回讀不符。");
        }
    }
}
