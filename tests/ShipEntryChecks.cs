using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class ShipEntryChecks
{
    internal static void Run(string root)
    {
        SaveFile Open(int slot) => new(File.ReadAllBytes(Path.Combine(root,"PlayerData",slot.ToString())),slot);
        void Check(bool ok,string reason)
        {
            if (!ok) throw new InvalidOperationException("船隻詞條驗收失敗，"+reason);
        }
        void Reject(Action action,string reason)
        {
            try { action(); }
            catch (InvalidDataException ex) when (ex.Message.Contains(reason)) { return; }
            throw new InvalidOperationException("船隻詞條未拒絕異常資料，"+reason);
        }
        var original=Open(0);
        var flag=original.ReadFleet()[0];
        long guid=flag.Guid;
        var native=Open(7);
        var ships=native.ReadFleet();
        if (Game.Build()!=Game.Supported)
        {
            Check(!native.ReadShipEntries(ships[0].Guid).CatalogAvailable,"版本不符仍使用本機資料");
            Reject(()=>original.WithFactoryEntries(guid),"核對");
            Console.WriteLine("未執行特殊船固定詞條比對與補回，未安裝相符版本的遊戲。");
            return;
        }
        var catalog=ShipEntryCatalog.Local.Value;
        Check(catalog?.Definitions.Count==50 && catalog.Factory.Count==206 &&
            catalog.Factory.Count(p=>p.Value.Length>0)==27 && catalog.Definitions.Count(p=>p.Value.Level.HasValue)==35,
            "本機船型、特殊船型、詞條或分級數不符");
        int total=0, count=0, special=0;
        foreach (string path in Directory.GetFiles(Path.Combine(root,"PlayerData")))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(path),out int slot) || slot is <0 or >7 ||
                Path.GetFileName(path)!=slot.ToString() && (slot==7 || Path.GetFileName(path)!=slot+".old")) continue;
            var file=new SaveFile(File.ReadAllBytes(path),slot);
            foreach (var ship in file.ReadFleet())
            {
                var result=file.ReadShipEntries(ship.Guid);
                Check(result.CatalogAvailable && result.Current.All(e=>e.Type>0 && e.Effect!="" && e.Name!="") &&
                    result.RestoreLockReason!=null,"原生資料未核對或誤開補回");
                total++;
                count+=result.Current.Length;
                if (!result.Special) continue;
                Check(result.MatchesFactory && result.Current.Length==5,"第七槽特殊船與原廠不符");
                special++;
            }
        }
        Check((total,count,special)==(57,43,5),"基準樣本數不符");
        Reject(()=>original.WithFactoryEntries(guid),"固定詞條");
        Reject(()=>original.WithFactoryEntries(-1),"主角艦隊");
        SaveFile Convert(SaveFile file,long key,int type) =>
            new(file.WithShipChanges(key,type,new Dictionary<long,int>()),file.Slot);
        foreach (int id in new[] { 261,262,264 })
        {
            var sample=native.ReadShipEntries(ships.Single(s=>s.ShipId==id).Guid);
            var converted=Convert(original,guid,id);
            var empty=converted.ReadShipEntries(guid);
            Check(empty is { Special:true, MatchesFactory:false, Current.Length:0, RestoreLockReason:null } &&
                empty.Factory.SequenceEqual(sample.Current),"換型後空詞條與原生船比對");
            var result=new SaveFile(converted.WithFactoryEntries(guid),0);
            Check(result.ReadShipEntries(guid).Current.SequenceEqual(sample.Current) &&
                result.ReadFleet()[0].Space==converted.ReadFleet()[0].Space,"詞條、共用貨艙回讀");
            Reject(()=>result.WithFactoryEntries(guid),"已有");
            if (id!=262) continue;
            Check(sample.Current.Select(e=>e.Id).SequenceEqual([20,15,9,45,50]) &&
                sample.Current.Select(e=>e.Level).SequenceEqual(new int?[] {5,5,4,null,null}),"皇家太陽號原生詞條");
            Reject(()=>converted.VerifyFactoryEntries(result.WithCoins(1),guid),"以外");
            Reject(()=>Convert(result,guid,264).WithFactoryEntries(guid),"已有");
            var custom=new SaveFile(converted.WithShipStats(guid,new Dictionary<int,int> { [1]=2401 }),0);
            Reject(()=>custom.WithFactoryEntries(guid),"基準");
            var officer=result.ReadOfficerAssignment(131);
            var duty=officer.Targets.First(p=>p.PersonId==0);
            var moved=new SaveFile(result.WithOfficerAssignment(officer,duty),0);
            Check(moved.ReadOfficerAssignment(131).Current?.Guid==duty.Guid &&
                moved.ReadShipEntries(guid).MatchesFactory,"補回後調職遺失派任或詞條");
        }
        Check(ships[0].Space is {Base:46,Warehouses:29,EntryBonus:8,Total:112,Goods:56,Reserved:56} &&
            native.ReadVoyageResources().Supply==11200,"第七槽原生艦隊載量與補給實占");
        var five=Open(5);
        var fleet=five.ReadFleet();
        long second=original.ReadFleet()[1].Guid;
        var promotedZero=new SaveFile(original.WithFleetOrder(guid,second),0);
        foreach (var (file,targetId,type,min,expected) in new[] {
            (original,guid,263,75,63), (five,fleet[3].Guid,252,35,30), (promotedZero,second,252,35,30) })
        {
            var converted=Convert(file,targetId,type);
            var before=converted.ReadVoyageResources();
            if (type==252 && file.Slot==0)
            {
                // 補給艙 31 格、貨品 9 件、補給占用 19 格。保留比例，不將 8 格全數加到某一側。
                converted=new SaveFile(converted.WithVoyageResources(before.Experience,before.Supply,31),0);
                before=converted.ReadVoyageResources();
            }
            var source=converted.ReadFleet().Single(s=>s.Guid==targetId);
            var sample=ships.Single(s=>s.ShipId==type);
            var changes=converted.ReadShipEntries(targetId);
            Check(source.Type.MinimumCrew==min && source.Stats[45].Base==min && sample.Stats[45].Base==expected &&
                sample.Stats[45].Origin==expected && changes.RestoreLockReason==null &&
                changes.RestoreImpact.Contains($"{min} → {expected}"),"原廠最低水手對照與補回預覽");
            var restored=new SaveFile(converted.WithFactoryEntries(targetId),file.Slot);
            var ship=restored.ReadFleet().Single(s=>s.Guid==targetId);
            var space=source.Space with { EntryBonus=source.Space.EntryBonus+(type==252 ? 8 : 0) };
            Check(ship.Stats[45]==sample.Stats[45] && ship.Crew==source.Crew && ship.Stats[14]==source.Stats[14] &&
                ship.Space==space && restored.ReadVoyageResources()==(before with { Space=space }) &&
                restored.ReadShipEntries(targetId).Current.SequenceEqual(native.ReadShipEntries(sample.Guid).Current),
                "最低水手原值、船員、基礎載量、實際載量、貨品與補給");
            if (type==252 && file.Slot==0)
                Check(space is {Total:58,Goods:22,Reserved:19,Used:9} && changes.RestoreImpact.Contains("19 → 22"),
                    "非對半的貨艙比例計算");
            var reverted=restored.WithShipStats(targetId,new Dictionary<int,int> { [45]=min });
            Reject(()=>converted.VerifyFactoryEntries(reverted,targetId),"以外");
            Check(ship.LegacyTypeLockReason!=null && new SaveFile(reverted,file.Slot).ReadFleet()
                .Single(s=>s.Guid==targetId).LegacyTypeLockReason==null,"詞條變更最低水手後的原廠基準判定");
            var custom=new SaveFile(converted.WithShipStats(targetId,new Dictionary<int,int> { [45]=min-1 }),file.Slot);
            Reject(()=>custom.WithFactoryEntries(targetId),"基準");
        }

        // 船長欄由換旗艦補建，詞條與船長的欄位索引已搬到檔尾。
        long key=fleet[2].Guid;
        foreach (var (file,blank,type,position) in new[] { (five,key,262,2), (original,second,252,1) })
        {
            var empty=Convert(file,blank,type);
            var entries=empty.ReadShipEntries(blank);
            Check(entries.RestoreLockReason==null && entries.RestoreImpact.Contains("船長欄"),"保留空船長的預覽");
            var recorded=new SaveFile(empty.WithFactoryEntries(blank),file.Slot);
            var before=recorded.ReadFleet();
            Check(before[position].Captain==0 && !before[position].Flagship &&
                before[position].Cabins.Single(c=>c.Id==103).HeroId==0,"補回後誤派船長");
            long old=before[0].Guid;
            var available=recorded;
            // 出廠艙位可能沒有現役旗艦的特殊職務艙。先在原旗艦撤任，獨立驗證舊船長欄及詞條往返。
            foreach (int person in before[0].Cabins.Where(c=>c.Id!=103 && c.HeroId!=0).Select(c=>c.HeroId))
            {
                var hired=available.ReadSeamen().SingleOrDefault(p=>p.Id==person && p.Employed);
                byte[] unassigned=hired==null
                    ? available.WithOfficerAssignment(available.ReadOfficerAssignment(person),null)
                    : available.WithCrewAssignment(available.ReadCrewAssignment(hired),null);
                available=new SaveFile(unassigned,file.Slot);
            }
            var switched=new SaveFile(available.WithFleetOrder(old,blank),file.Slot);
            var returned=new SaveFile(switched.WithFleetOrder(blank,old),file.Slot);
            Check(switched.ReadFleet()[0].Captain==file.Hero && switched.ReadShipEntries(blank).MatchesFactory &&
                returned.ReadFleet()[position].Captain==0 && returned.ReadShipEntries(blank).MatchesFactory &&
                returned.ReadFleet()[position].Space==before[position].Space,"先補詞條再換旗艦及換回");
        }
        var promoted=new SaveFile(five.WithFleetOrder(fleet[0].Guid,key),5);
        var promotedBytes=promoted.WithShipChanges(key,262,new Dictionary<long,int>());
        var larger=new SaveFile(promotedBytes,5);
        var fixedShip=new SaveFile(larger.WithFactoryEntries(key),5);
        var target=fixedShip.ReadFleet()[0];
        var gear=target.Gear.First(g=>g.Options.Length>1);
        int nextGear=gear.Options.First(g=>g.Id!=gear.Id).Id;
        var cabin=target.Cabins.First(c=>c.Id!=118 && c.Options.Any(x=>x.Id!=118 && x.Id!=c.Id));
        int nextCabin=cabin.Options.First(x=>x.Id!=118 && x.Id!=cabin.Id).Id;
        var edited=new SaveFile(fixedShip.WithShipChanges(key,262,new Dictionary<long,int> { [cabin.Guid]=nextCabin },
            gear:new Dictionary<int,int> { [gear.Position]=nextGear }),5);
        var back=new SaveFile(edited.WithFleetOrder(key,fleet[0].Guid),5);
        var final=new SaveFile(back.WithFleetOrder(fleet[0].Guid,key),5);
        var after=final.ReadFleet()[0];
        Check(after.Guid==key && after.Captain==five.Hero && final.ReadShipEntries(key).MatchesFactory &&
            after.Cabins.Single(c=>c.Guid==cabin.Guid).Id==nextCabin && after.Gear[gear.Position-1].Id==nextGear,
            "補建船長後換型、補詞條、改船裝、艙室與換旗艦");

        // 換型後舊船裝向量已不再使用。偽造詞條指標指向其中的零值，不能當作空詞條。
        var data=Packed.Inflate(original.WithShipChanges(guid,262,new Dictionary<long,int>()),32<<20);
        int Read(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Follow(int p)=>p+Read(p);
        int Field(int t,int i)=>t+BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(t-Read(t)+4+2*i));
        int Child(int t,int i)=>Follow(Field(t,i));
        int Ship(int index)
        {
            int team=Child(Child(Child(Follow(12),18),0),0);
            return Follow(Child(team,2)+4+4*index);
        }
        int field=Field(Ship(0),22), fake=Follow(field)+4;
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(fake),0);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(field),fake-field);
        Reject(()=>new SaveFile(Packed.Deflate(data),0).WithFactoryEntries(guid),"詞條位置");
        // 只抹掉既有詞條數，原五筆資料仍在裝備前，不能視為真正的原生空向量。
        data=Packed.Inflate(File.ReadAllBytes(Path.Combine(root,"PlayerData","7")),32<<20);
        Array.Clear(data,Child(Ship(2),22),4);
        Reject(()=>new SaveFile(Packed.Deflate(data),7).WithFactoryEntries(ships[2].Guid),"詞條位置");
        // 補建船長後，船長 vtable 與詞條向量的來源標記皆不可遺失。
        data=Packed.Inflate(promotedBytes,32<<20);
        int promotedRow=Ship(0);
        Array.Clear(data,promotedRow-Read(promotedRow)-4,4);
        Reject(()=>new SaveFile(Packed.Deflate(data),5).WithFactoryEntries(key),"船長欄位");
        data=Packed.Inflate(promotedBytes,32<<20);
        Array.Clear(data,Child(promotedRow,22)-4,4);
        Reject(()=>new SaveFile(Packed.Deflate(data),5).WithFactoryEntries(key),"船隻詞條");
        data=Packed.Inflate(five.WithShipChanges(key,262,new Dictionary<long,int>()),32<<20);
        data[Ship(2)+6]=1;
        Reject(()=>new SaveFile(Packed.Deflate(data),5).WithFactoryEntries(key),"船長欄");
        Console.WriteLine($"通過 {total} 艘、{count} 筆詞條、{special} 艘原生特殊船比對，五型空詞條補回、最低水手、載量與後續艙室、船裝、派任及編隊。");
    }
}
