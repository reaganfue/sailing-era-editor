using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed partial class SaveFile
{
    internal (ShipType[] Types, string? Reason) ReadShipModelChoices(long shipGuid)
    {
        var fleet = FleetRows(out int capacityField);
        var row = fleet.SingleOrDefault(candidate=>candidate.Ship.Guid==shipGuid);
        if (row == null) return ([],"所選船隻不在主角艦隊。");
        if (row.Ship.TypeLockReason is string blocked) return ([],blocked);
        Dictionary<int,int> posts;
        long freeIds;
        try
        {
            posts = ShipPostsToClear(fleet,row);
            freeIds = LastItemGuid(shipGuid)-NextItemGuid(shipGuid,1)+1;
        }
        catch (InvalidDataException ex) { return ([],ex.Message); }

        var types = FleetCatalog.Types.Values.Where(target=>
        {
            if (target.Id==row.Ship.ShipId || target.CabinCount>freeIds) return false;
            try
            {
                var layout = row.Ship.Plan(target);
                _ = PlanShipStatWrites(ShipRefitStats(row,target),ShipRefitFields(row,target,capacityField,layout,posts));
                return true;
            }
            catch (InvalidDataException) { return false; }
        }).ToArray();
        return (types,types.Length==0 ? "目前沒有符合這艘船與艦隊容量的可換船型。" : null);
    }

    private byte[] BuildShipChanges(long shipGuid, int shipId, IReadOnlyDictionary<long,int> cabins,
        int? figureheadId, IReadOnlyDictionary<int,int>? gear,bool legacyModel=false,bool keepLegacyName=false)
    {
        var rows = FleetRows(out int capacityField);
        var row = rows.SingleOrDefault(x => x.Ship.Guid == shipGuid)
            ?? throw new InvalidDataException("所選船隻不在主角艦隊。");
        var ship = row.Ship;
        var writes = new SortedDictionary<int,int>();
        void Set(int field, int value)
        {
            Require(field > 0 && field % 4 == 0 && writes.TryAdd(field, value), "船隻欄位缺失或重疊。");
        }

        var target = shipId == ship.ShipId ? ship.Type : FleetCatalog.Types.GetValueOrDefault(shipId)
            ?? throw new InvalidDataException("未收錄指定的船型。");
        if (shipId != ship.ShipId && !legacyModel)
        {
            Require(gear is null or { Count:0 } && figureheadId == null,
                "換型會重設船裝。請先更換船型，再編輯新配置。");
            return ResetShipModel(rows,row,target,capacityField,ship.Plan(target,cabins));
        }
        var plan = ship.PlanLegacy(target, cabins);
        if (plan.Rearranges && (cabins.Count != 0 || gear?.Count > 0 || figureheadId != ship.Figurehead?.Id && figureheadId != null))
            throw new InvalidDataException("新船的艙位或裝備位置不同，請先單獨更換船型，再編輯新配置。");
        if (shipId != ship.ShipId)
        {
            Set(row.TypeField, shipId);
            foreach (var (id, value) in target.Values())
            {
                // 保留實際水手人數。完整耐久、基礎值與原值同步更新。
                foreach (int field in row.Properties[id].Fields.Skip(id == 8 ? 1 : 0))
                    if (Int(field) != value) Set(field, value);
            }
            if (plan.Space.Base != ship.Space.Base) Set(capacityField, plan.Space.Base);
        }
        if (plan.Space.Ratio != ship.Space.Ratio)
            Set(row.RatioField, BitConverter.SingleToInt32Bits(plan.Space.Ratio));
        PlanShipGear(row, gear, Set);

        if (figureheadId is int figure && figure != ship.Figurehead?.Id)
        {
            Require(ship.FigureheadOptions.Any(f => f.Id == figure), "此船沒有可用的船首像槽，或船首像不相容。");
            Set(row.FigureheadField, figure);
        }

        foreach (var (guid, id) in cabins)
        {
            var cabin = ship.Cabins.SingleOrDefault(x => x.Guid == guid)
                ?? throw new InvalidDataException("所選艙室不在這艘船上。");
            if (id == cabin.Id) continue;
            Require(cabin.Options.Any(c => c.Id == id), cabin.LockReason ?? $"第 {cabin.Position} 艙無法改成指定類型。");
            Set(row.CabinFields[guid], id);
        }
        if (writes.Count == 0) return raw;
        byte[] copy = (byte[])raw.Clone();
        foreach (var (offset, value) in writes)
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(offset, 4), value);
        byte[] Finish(byte[] data) => !keepLegacyName && shipId!=ship.ShipId && ship.Name!=target.Name
            ? AppendShipName(data,row.NameField,row.NameBoundary,ship.Guid,target.Name) : data;
        if (!plan.Rearranges) return Finish(copy);

        // FlatBuffers 只能向前引用。舊艙與裝備整列複製，保留原 GUID、任職、狀態與槽序。
        using var writer = new InventoryWriter(copy);
        writer.Write(row.GearField);
        writer.Write(row.CabinField);
        int first = writer.Vector(row.GearField, plan.Gear.Length);
        for (int i = 0; i < plan.Gear.Length; i++)
        {
            int source = plan.Gear[i], item;
            if (source >= 0) item = writer.CopyItem(raw, row.GearRows[source]);
            else
            {
                int kind = target.EquipmentSlots[i];
                int index = target.EquipmentSlots.Take(i).Count(x => x == kind);
                item = index == 0 ? writer.BeginTable(12, 4, 0, 0, 0, 8) : writer.BeginTable(16, 4, 0, 0, 8, 12);
                writer.Write(plan.GearIds[i]);
                if (index > 0) writer.Write(index);
                writer.Write(kind);
            }
            writer.Point(first + i * 4, item);
        }
        first = writer.Vector(row.CabinField, plan.Rooms.Length);
        int count = plan.Rooms.Count(x => x < 0);
        long nextGuid = count == 0 ? 0 : NextItemGuid(ship.Guid, count);
        for (int i = 0; i < plan.Rooms.Length; i++)
        {
            int source = plan.Rooms[i], room;
            if (source >= 0) room = writer.CopyItem(raw, row.Rooms[source]);
            else
            {
                room = writer.BeginRow(20, 12, 8, 12, 0, 0, 0, 0, 7);
                writer.Write(1 << 24); // +7 IsFixedCabin，來源為船型的預設艙位表
                writer.Write(plan.CabinIds[i]);
                writer.Write(nextGuid++);
            }
            writer.Point(first + i * 4, room);
        }
        return Finish(writer.Finish());
    }

    private byte[] ResetShipModel(ShipRow[] fleet, ShipRow row, ShipType target, int capacityField, ShipRefit plan)
    {
        var ship = row.Ship;
        var posts = ShipPostsToClear(fleet,row);
        var writes = ShipRefitFields(row,target,capacityField,plan,posts);
        byte[] copy = WriteShipStats(ShipRefitStats(row,target),writes);
        using var writer = new InventoryWriter(copy);
        writer.Write(row.GearField);
        writer.Write(row.CabinField);
        int first = writer.Vector(row.GearField,target.EquipmentSlots.Length);
        for (int i=0;i<target.EquipmentSlots.Length;i++)
        {
            int kind = target.EquipmentSlots[i];
            int index = target.EquipmentSlots.Take(i).Count(x=>x==kind);
            int part = index==0 ? writer.BeginTable(12,4,0,0,0,8) : writer.BeginTable(16,4,0,0,8,12);
            writer.Write(target.EquipmentIds[i]);
            if (index>0) writer.Write(index);
            writer.Write(kind);
            writer.Point(first+i*4,part);
        }
        first = writer.Vector(row.CabinField,target.CabinCount);
        long identity = NextItemGuid(ship.Guid,target.CabinCount);
        for (int i=0;i<target.CabinCount;i++)
        {
            int id = target.CabinIds[i];
            int captain = id==103 ? ship.Captain : 0;
            int room = captain==0 ? writer.BeginRow(20,12,8,12,0,0,0,0,7) :
                writer.BeginRow(24,16,8,16,0,0,0,12,7);
            writer.Write(1<<24);
            writer.Write(id);
            if (captain!=0) writer.Write(captain);
            writer.Write(identity++);
            writer.Point(first+i*4,room);
        }
        var data = writer.Finish();
        return ship.Name==target.Name ? data : AppendShipName(data,row.NameField,row.NameBoundary,ship.Guid,target.Name);
    }

    private static Dictionary<int,int> ShipRefitFields(ShipRow row, ShipType target, int capacityField, ShipRefit plan,
        IReadOnlyDictionary<int,int> posts)
    {
        var writes = new Dictionary<int,int>(posts);
        Require(writes.TryAdd(row.TypeField,target.Id) &&
            (plan.Space.Base==row.Ship.Space.Base || writes.TryAdd(capacityField,plan.Space.Base)) &&
            (plan.Space.Ratio==row.Ship.Space.Ratio || writes.TryAdd(row.RatioField,BitConverter.SingleToInt32Bits(plan.Space.Ratio))),
            "船型變更或艦隊容量欄位重疊。");
        return writes;
    }

    private static (ShipStatRow Property, ShipStat Change)[] ShipRefitStats(ShipRow row, ShipType target)
    {
        var changes = new List<(ShipStatRow,ShipStat)>();
        foreach (var (id,value) in target.Values())
        {
            var property = row.Properties[id];
            var change = property.Stat with { Base=value, Origin=value };
            if (id==1) change = change with { Current=value };
            if (id==8) change = change with { Current=row.Ship.CrewAfterRefit(target) };
            if (property.Stat!=change) changes.Add((property,change));
        }
        foreach (int id in new[] {3,4})
            if (row.Properties.TryGetValue(id,out var property) && property.Stat.Current<property.Stat.Base)
                changes.Add((property,property.Stat with { Current=property.Stat.Base }));
        return changes.ToArray();
    }

    private Dictionary<int,int> ShipPostsToClear(ShipRow[] fleet, ShipRow row)
    {
        var ship = row.Ship;
        Require(ship.Cabins.Count(c=>c.Id==103)==1 && ship.Cabins.Single(c=>c.Id==103).HeroId==ship.Captain,
            "原船的船長與船長室紀錄不符。");
        var writes = new Dictionary<int,int>();
        var occupied = row.Ship.Cabins.Where(c=>c.HeroId!=0 && c.Id!=103).ToArray();
        if (occupied.Length==0) return writes;
        var captains = fleet.Select(r=>r.Ship.Captain).ToHashSet();
        var assignments = fleet.SelectMany(r=>r.Ship.Cabins).Where(c=>c.HeroId!=0).ToLookup(c=>c.HeroId);
        var hired = SeamanRows().Where(r=>r.Person.Employed).ToDictionary(r=>r.Person.Id);
        var root = Table(Pointer(12),54);
        var holding = Table(Pointer(root[19]),7);
        var roles = TableVector(holding[1],512).Order().ToArray();
        int limit = Pointer(root[18]);
        foreach (var cabin in occupied)
        {
            int id = cabin.HeroId;
            string message = $"第 {cabin.Position} 艙的人員職務無法核對。請先撤任再換型。";
            Require(id!=Hero && !captains.Contains(id) && assignments[id].Count()==1,message);
            var post = new CrewPost(cabin.Guid,cabin.Position,cabin.Id,cabin.Name,OfficerJob(cabin.Id),id);
            Require(AvailablePost(row,post),message);
            CrewJobRow job;
            int title;
            if (hired.TryGetValue(id,out var person))
            {
                job = ReadCrewJob(person);
                title = CrewJob(cabin.Id);
            }
            else
            {
                int index = Array.FindIndex(roles,t=>OptionalInt(t,Table(t,19,20),2)==id);
                Require(id is >=101 and <=132 or >=151 and <=155 && index>=0,message);
                int at = roles[index];
                var fields = Table(at,19,20);
                Require(Flag(fields[17]),message);
                job = ReadOfficerJob(at,fields,index+1<roles.Length ? roles[index+1] : limit);
                title = post.JobId;
            }
            Require(title!=0 && job.JobId==title && job.ValueField>0 && writes.TryAdd(job.ValueField,0),message);
        }
        return writes;
    }

    // 回復舊備份時重播原有保留配置的換型。
    internal void VerifyLegacyShipModel(byte[] candidate,long guid,int model,bool keepLegacyName=true)
    {
        var expected=BuildShipChanges(guid,model,new Dictionary<long,int>(),null,null,true,keepLegacyName);
        var read=new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(expected) && read.ReadFleet().Any(s=>s.Guid==guid && s.ShipId==model),
            "舊版換型與備份紀錄不符。");
    }

    internal byte[] WithShipChanges(long shipGuid, int shipId, IReadOnlyDictionary<long,int> cabins,
        int? figureheadId = null, IReadOnlyDictionary<int,int>? gear = null)
    {
        byte[] copy = BuildShipChanges(shipGuid, shipId, cabins, figureheadId, gear);
        if (ReferenceEquals(copy, raw)) return original;
        var candidate = Packed.Deflate(copy);
        VerifyShipChanges(candidate, shipGuid, shipId, cabins, figureheadId, gear);
        return candidate;
    }

    internal void VerifyShipChanges(byte[] candidate, long shipGuid, int shipId, IReadOnlyDictionary<long,int> cabins,
        int? figureheadId = null, IReadOnlyDictionary<int,int>? gear = null)
    {
        byte[] expected = BuildShipChanges(shipGuid, shipId, cabins, figureheadId, gear);
        var read = new SaveFile(candidate, Slot);
        Require(read.raw.AsSpan().SequenceEqual(expected), "船艦數值不符或其他資料遭到修改。");
        var actual = read.ReadFleet().SingleOrDefault(s => s.Guid == shipGuid);
        var before=ReadFleet().Single(s=>s.Guid==shipGuid);
        Require(actual != null && actual.ShipId == shipId &&
            actual.Name==(shipId==before.ShipId ? before.Name : actual.Type.Name) &&
            (figureheadId == null || actual.Figurehead?.Id == figureheadId) &&
            (gear == null || gear.All(pair => actual.Gear.Any(g => g.Position == pair.Key && g.Id == pair.Value))) &&
            cabins.All(change => actual.Cabins.Any(c => c.Guid == change.Key && c.Id == change.Value)),
            "船型、船名、船裝或艙室回讀與預覽不符。");
        if (shipId!=before.ShipId)
            Require(actual!.Cabins.Select(c=>c.Id).SequenceEqual(actual.Type.CabinIds) &&
                actual.Cabins.All(c=>c.HeroId==(c.Id==103 ? before.Captain : 0)) &&
                actual.Gear.Select(g=>g.Id).SequenceEqual(actual.Type.EquipmentIds) &&
                actual.Crew==before.CrewAfterRefit(actual.Type) && actual.Stats[1].Current==actual.Type.Hull,
                "出廠艙室、船裝或人員回讀與預覽不符。");
    }
}
