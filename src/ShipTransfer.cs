using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal enum TransferKind { Cabin, Gear, Figurehead }
internal sealed record TransferPart(TransferKind Kind,int Position,int Id,string Text,string? Locked);

// 只讀來源設定。艙位依目的船的識別碼，船裝依槽型與同類序號配對。
internal sealed class ShipTransfer
{
    private readonly SlotSnapshot source;
    private readonly SaveFile destination;
    private readonly long guid;
    private readonly Dictionary<int,int> edits;
    private readonly Dictionary<long,int> cabins=new();
    private readonly Dictionary<int,int> gear=new();
    private readonly int? figurehead;
    private readonly int shipId;
    private readonly SaveFile? refit;
    internal ShipStat[] Changes { get; }
    internal FleetSpace Space { get; }

    // 換型先在目的槽副本驗證，後續配置仍依換型後的本船位置及識別碼核對。
    internal static SaveFile ChangeModel(SaveFile file,long guid,int model,out FleetShip converted)
    {
        var bytes=file.WithShipChanges(guid,model,new Dictionary<long,int>());
        var result=new SaveFile(bytes,file.Slot);
        converted=result.ReadFleet().Single(s=>s.Guid==guid);
        return result;
    }

    internal static IEnumerable<TransferPart> Differences(FleetShip ship,FleetShip incoming)
    {
        if (ship.ShipId!=incoming.ShipId) throw new InvalidDataException("只能對照同型船的配置。");
        if (ship.Figurehead is { } bow && incoming.Figurehead is { } model && bow.Id!=model.Id)
            yield return new(TransferKind.Figurehead,0,model.Id,$"船首像　{bow} → {model}",
                ship.FigureheadOptions.Any(f=>f.Id==model.Id) ? null : "目的船無法安裝此船首像。");
        foreach (var slot in ship.Gear.Where(g=>g.Kind!=1))
        {
            var candidates=incoming.Gear.Where(g=>g.Kind==slot.Kind && g.SlotIndex==slot.SlotIndex).ToArray();
            if (candidates.Length!=1)
            {
                yield return new(TransferKind.Gear,slot.Position,slot.Id,$"{slot.Name}　{slot.Current.Name} #{slot.Id}",
                    candidates.Length==0 ? "來源船缺少對應的裝備槽。" : "來源船的同類裝備序號重複。");
                continue;
            }
            var item=candidates[0];
            if (item.Id==slot.Id) continue;
            yield return new(TransferKind.Gear,slot.Position,item.Id,
                $"{slot.Name}　{slot.Current.Name} #{slot.Id} → {item.Current.Name} #{item.Id}",
                slot.LockReason ?? item.LockReason ?? (slot.Options.Any(o=>o.Id==item.Id) ? null : "與目的船裝配限制不符。"));
        }
        foreach (var cabin in ship.Cabins)
        {
            var room=incoming.Cabins.SingleOrDefault(c=>c.Position==cabin.Position);
            if (room==null || room.Id==cabin.Id) continue;
            yield return new(TransferKind.Cabin,cabin.Position,room.Id,
                $"第 {cabin.Position} 艙　{cabin.Name} #{cabin.Id} → {room.Name} #{room.Id}",
                !incoming.KnownCabins ? "來源船的艙位配置尚未核對。" :
                !ship.KnownCabins ? "目的船的艙位配置尚未核對。" :
                cabin.LockReason ?? (cabin.Options.Any(o=>o.Id==room.Id) ? null : "此位置無法改成來源艙室。"));
        }
    }

    internal ShipTransfer(SlotRow target,long targetGuid,SlotRow other,long otherGuid,int[] selected,
        TransferPart[]? parts=null,bool changeType=false)
    {
        if (target.Snapshot==null || other.Snapshot==null || target.File==null || other.File==null ||
            target.Index==null || other.Index==null || target.Error!=null || other.Error!=null ||
            target.Slot==other.Slot || !Game.Same(target.Snapshot.GameDataPath,other.Snapshot.GameDataPath))
            throw new InvalidDataException("請選擇同一存檔目錄內已通過索引核對的另一個槽位。");
        source=other.Snapshot;
        destination=target.File;
        guid=targetGuid;
        var incoming=other.File.ReadFleet().SingleOrDefault(s=>s.Guid==otherGuid);
        var ship=destination.ReadFleet().SingleOrDefault(s=>s.Guid==guid);
        if (incoming==null || ship==null || !FleetCatalog.Types.ContainsKey(ship.ShipId) ||
            !FleetCatalog.Types.ContainsKey(incoming.ShipId))
            throw new InvalidDataException("來源與目的船必須有已核對的船型，且各自在所選槽的主角艦隊。");
        if (changeType)
        {
            if (ship.ShipId==incoming.ShipId) throw new InvalidDataException("同型船請用「同型船」套用配置。");
            destination=ChangeModel(destination,guid,incoming.ShipId,out ship);
        }
        else if (ship.ShipId!=incoming.ShipId)
            throw new InvalidDataException("船型不同。請先選擇「換型並套用」。");
        shipId=ship.ShipId;
        edits=new();
        foreach (int id in selected)
        {
            if (id==38 || !incoming.Stats.TryGetValue(id,out var value) ||
                !ship.Stats.ContainsKey(id) || !edits.TryAdd(id,value.Base))
                throw new InvalidDataException("選取的基礎屬性重複、未核對或不支援獨立設定。");
            if (id==20 && (value.Base!=incoming.Stats[38].Base || value.Origin!=incoming.Stats[38].Origin))
                throw new InvalidDataException("來源有兩個不同的接舷速度欄位，請取消此項。");
        }
        (Changes,Space)=ship.PlanStats(edits);
        if (parts is { Length:>0 })
        {
            var available=Differences(ship,incoming).Where(p=>p.Locked==null).ToHashSet();
            foreach (var part in parts)
            {
                if (!available.Remove(part))
                    throw new InvalidDataException("勾選的配置與來源不符、位置重複或受保護。");
                switch (part.Kind)
                {
                    case TransferKind.Figurehead: figurehead=part.Id; break;
                    case TransferKind.Gear: gear.Add(part.Position,part.Id); break;
                    case TransferKind.Cabin: cabins.Add(ship.Cabins[part.Position-1].Guid,part.Id); break;
                }
            }
            refit=Changes.Length==0 ? destination : new SaveFile(destination.WithShipStats(guid,edits),destination.Slot);
            var revised=refit.ReadFleet().Single(s=>s.Guid==guid);
            Space=revised.Plan(revised.Type,cabins).Space;
        }
        else if (!changeType && Changes.Length==0) throw new InvalidDataException("請勾選至少一個有差異的基礎值或配置。");
        if (Changes.Any(c=>c.Id==45 && c.Base>ship.Crew))
            throw new InvalidDataException("最低水手數高於目的船現有人數，請先補充水手或取消此項。");
        if (Space.Goods<Space.Used || Space.Total-Space.Goods<Space.Reserved)
            throw new InvalidDataException("目的艦隊無法容納現有的貨品與補給。");
    }

    internal void CheckSource()
    {
        if (SlotSnapshot.Open(source.GameDataPath,source.Slot).Fingerprint!=source.Fingerprint)
            throw new IOException($"來源槽 {source.Slot} 已變更，請重新掃描後再選擇來源船。");
    }

    internal byte[] Build()
    {
        CheckSource();
        return refit==null ? destination.WithShipStats(guid,edits) :
            refit.WithShipChanges(guid,shipId,cabins,figurehead,gear);
    }

    internal void Verify(byte[] data)
    {
        if (refit==null) destination.VerifyShipStats(data,guid,edits);
        else refit.VerifyShipChanges(data,guid,shipId,cabins,figurehead,gear);
        CheckSource();
    }
}
