using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace SailingEra;

internal sealed partial class SlotSnapshot
{
    // 遊戲載入後可能只更新這一槽的 timeOfLogin，並把原共用索引移到 .old。
    // 僅重建供備份核對用的歷史快照。寫回仍由 SaveEditor 鎖定目前磁碟的四個檔案。
    private bool LoginTime(out byte[] raw,out int start,out int end)
    {
        var entry=CopyEntries(out raw)[Slot];
        start=end=0;
        var reader=new Utf8JsonReader(raw.AsSpan(entry.Start,entry.End-entry.Start));
        while (reader.Read())
        {
            if (reader.TokenType!=JsonTokenType.PropertyName || reader.CurrentDepth!=1 ||
                !reader.ValueTextEquals("timeOfLogin")) continue;
            if (!reader.Read() || reader.TokenType!=JsonTokenType.String ||
                !DateTime.TryParseExact(reader.GetString(),"MM/dd/yyyy HH:mm:ss",CultureInfo.InvariantCulture,
                    DateTimeStyles.None,out _)) return false;
            start=entry.Start+(int)reader.TokenStartIndex;
            end=entry.Start+(int)reader.BytesConsumed;
            return true;
        }
        return false;
    }

    internal SlotSnapshot? BeforeShipLogin(IEnumerable<BackupRecord> records)
    {
        if (files[3]==null) return null;
        var older=new SlotSnapshot(GameDataPath,Slot,[files[0],files[1],files[3],null]);
        if (!LoginTime(out var now,out int a,out int b) || !older.LoginTime(out var prior,out int c,out int d) ||
            !now.AsSpan(0,a).SequenceEqual(prior.AsSpan(0,c)) || !now.AsSpan(b).SequenceEqual(prior.AsSpan(d)) ||
            now.AsSpan(a,b-a).SequenceEqual(prior.AsSpan(c,d-c))) return null;
        SlotSnapshot? match=null;
        foreach (var record in records.Where(r=>r.After!=null))
        {
            var oldHistory=Read(Path.Combine(record.Path,names[3]),4<<20);
            var check=new SlotSnapshot(GameDataPath,Slot,[files[0],files[1],files[3],oldHistory]);
            if (check.Fingerprint!=record.After) continue;
            if (match!=null && match.Fingerprint!=check.Fingerprint)
                throw new InvalidDataException("登入前有多個相符的換型紀錄，無法唯一核對。");
            match=check;
        }
        return match;
    }
}

// 只接受能用本工具完整重播的換型與後續變動。不從其他槽位取指標，也不直接刪除艙位。
internal sealed class ShipModelReturn
{
    private readonly SlotSnapshot current;
    private readonly SlotSnapshot.BackupRecord[] records;
    private readonly SaveFile original;
    private readonly Dictionary<int,int> gear=new();
    private readonly Dictionary<long,int> cabins=new();
    private readonly int? figurehead;
    private readonly byte[] candidate;
    internal FleetShip From { get; }
    internal FleetShip To { get; }
    internal ShipRefit Layout { get; }
    internal bool FreshLayout { get; }
    internal string BackupTime=>records[^1].Time;

    private static SlotSnapshot Previous(SlotSnapshot after,SlotSnapshot.BackupRecord record)
    {
        var before=after.PreviewRestore(record.Path);
        if (after.Fingerprint!=record.After || before.Fingerprint!=record.Before ||
            !after.History.AsSpan().SequenceEqual(before.History))
            throw new IOException("換型備份或共用索引已變更。");
        var staged=after.Stage(before.Data,after.History);
        if (staged.Fingerprint!=before.Fingerprint) throw new IOException("換型前後的舊檔不一致。");
        return staged;
    }

    // 同步名稱之前也可能已讀過遊戲。每一步都先找整組雜湊相符的備份，
    // 僅在無直接銜接時核對本槽登入時間。確認寫入時按同一規則重查。
    private static SlotSnapshot MatchIndex(SlotSnapshot cursor,ILookup<string?,SlotSnapshot.BackupRecord> lookup)
    {
        if (lookup.Count==0 || lookup.Contains(cursor.Fingerprint)) return cursor;
        return cursor.BeforeShipLogin(lookup.SelectMany(group=>group)) ?? cursor;
    }

    internal static ShipModelReturn Latest(SlotSnapshot current,long guid)
    {
        var file=new SaveFile(current.Data,current.Slot);
        SlotIndex.Read(current.History,file);
        var ship=file.ReadFleet().SingleOrDefault(s=>s.Guid==guid)
            ?? throw new InvalidDataException("請先選取現役船。");
        var lookup=current.BackupRecords().Where(r=>r.After!=null).ToLookup(r=>r.After);
        var records=new List<SlotSnapshot.BackupRecord>();
        var seen=new HashSet<string>();
        var cursor=MatchIndex(current,lookup);
        while (seen.Add(cursor.Fingerprint))
        {
            var matching=lookup[cursor.Fingerprint].ToArray();
            if (matching.Length==0) break;
            if (matching.Any(r=>r.Before!=matching[0].Before))
                throw new InvalidDataException("相同結果有多個不同來源，無法唯一核對換型前的存檔。");
            records.Add(matching[0]);
            var prior=Previous(cursor,matching[0]);
            var before=new SaveFile(prior.Data,current.Slot);
            var old=before.ReadFleet().SingleOrDefault(s=>s.Guid==guid)
                ?? throw new InvalidDataException("換型前後找不到同一艘船。");
            if (old.ShipId!=ship.ShipId)
            {
                var model=new SaveFile(cursor.Data,current.Slot);
                var converted=model.ReadFleet().SingleOrDefault(s=>s.Guid==guid)
                    ?? throw new InvalidDataException("換型後找不到同一艘船。");
                // 舊版只改船型。先逐位元組核對換型當下的快照，再比對其後的換裝及名稱同步。
                bool fresh=true;
                try { before.VerifyShipChanges(cursor.Data,guid,ship.ShipId,new Dictionary<long,int>()); }
                catch (InvalidDataException)
                {
                    before.VerifyLegacyShipModel(cursor.Data,guid,ship.ShipId,
                        converted.Name==old.Name && converted.Name!=converted.Type.Name);
                    fresh=false;
                }
                if (ship.Name!=converted.Name)
                {
                    if (!converted.Type.HasFixedName || ship.Name!=converted.Type.Name)
                        throw new InvalidDataException("換型後另改船名，無法保留此變動。");
                    model=new SaveFile(model.WithShipModelName(guid),current.Slot);
                }
                return new(current,records.ToArray(),file,ship,before,old,model,converted,fresh);
            }
            cursor=MatchIndex(prior,lookup);
        }
        throw new InvalidDataException("找不到能連續核對到本船換型前的備份。保留目前船型。");
    }

    private ShipModelReturn(SlotSnapshot current,SlotSnapshot.BackupRecord[] records,SaveFile file,
        FleetShip ship,SaveFile before,FleetShip old,SaveFile model,FleetShip converted,bool fresh)
    {
        this.current=current;
        this.records=records;
        From=ship;
        FreshLayout=fresh;
        Layout=fresh ? old.Plan(ship.Type) : old.PlanLegacy(ship.Type);
        original=before.Coins==file.Coins ? before : new SaveFile(before.WithCoins(file.Coins),file.Slot);
        if (model.Coins!=file.Coins) model=new SaveFile(model.WithCoins(file.Coins),file.Slot);
        if (ship.Gear.Length!=Layout.Gear.Length || ship.Cabins.Length!=Layout.Rooms.Length)
            throw new InvalidDataException("換型後的配置長度不符。");
        var addedGear=new Dictionary<int,int>();
        for (int i=0;i<ship.Gear.Length;i++)
        {
            var item=ship.Gear[i];
            if (item.Id==converted.Gear[i].Id) continue;
            int source=Layout.Gear[i];
            if (source<0) throw new InvalidDataException($"換型後新增的{item.Name}已換裝，原船沒有對應位置。");
            if (item.Kind==1) figurehead=item.Id;
            else
            {
                gear.Add(old.Gear[source].Position,item.Id);
                addedGear.Add(item.Position,item.Id);
            }
        }
        for (int i=0;i<ship.Cabins.Length;i++)
        {
            var room=ship.Cabins[i];
            if (room.Id==converted.Cabins[i].Id) continue;
            int source=Layout.Rooms[i];
            if (source<0 || old.Cabins[source].Guid!=room.Guid)
                throw new InvalidDataException($"換型後新增的第 {room.Position} 艙已改建，無法回復。");
            cabins.Add(room.Guid,room.Id);
        }
        // 任何額外派任、詞條、日期、能力或其他進度的變動都會使全檔比對失敗。
        try { model.VerifyShipChanges(current.Data,ship.Guid,ship.ShipId,cabins,figurehead,addedGear); }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException("換型後還有無法帶回原船的變動，已停止回復。"+ex.Message,ex);
        }
        candidate=original.WithShipChanges(old.Guid,old.ShipId,cabins,figurehead,gear);
        To=new SaveFile(candidate,file.Slot).ReadFleet().Single(s=>s.Guid==ship.Guid);
    }

    internal void CheckSource()
    {
        var lookup=current.BackupRecords().Where(r=>r.After!=null).ToLookup(r=>r.After);
        var cursor=current;
        foreach (var record in records)
        {
            cursor=MatchIndex(cursor,lookup);
            var matching=lookup[cursor.Fingerprint];
            if (!matching.Any(r=>Game.Same(r.Path,record.Path)) || matching.Any(r=>r.Before!=record.Before))
                throw new IOException("換型前的備份來源已變更或不再唯一。");
            cursor=Previous(cursor,record);
        }
    }

    internal byte[] Build()
    {
        CheckSource();
        return (byte[])candidate.Clone();
    }

    internal void Verify(byte[] data)
    {
        original.VerifyShipChanges(data,To.Guid,To.ShipId,cabins,figurehead,gear);
        CheckSource();
    }
}
