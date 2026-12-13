using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class FleetCrewChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("全隊水手與士氣驗收失敗，"+reason);
    }

    private static void Reject(Action action,string reason)
    {
        try { action(); }
        catch (InvalidDataException ex) when (ex.Message.Contains(reason)) { return; }
        throw new InvalidOperationException("全隊水手與士氣未拒絕異常資料，"+reason);
    }

    // 獨立定位各船 FBModifyProperty.CurData，檢查實際變動的位元組與省略現值的情形。
    private static int CurrentField(byte[] data,int index,int id)
    {
        int Read(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Follow(int p)=>p+Read(p);
        int Field(int row,int i)
        {
            int offset=BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(row-Read(row)+4+2*i));
            return offset==0 ? 0 : row+offset;
        }
        int Child(int row,int i)=>Follow(Field(row,i));
        int team=Child(Child(Child(Follow(12),18),0),0);
        int ship=Follow(Child(team,2)+4+4*index);
        int bars=Child(Child(ship,0),1);
        int stat=Enumerable.Range(1,Read(bars)).Select(i=>Follow(bars+4*i))
            .Single(t=>Read(Field(Child(t,0),0))==id);
        return Field(stat,1);
    }

    internal static void Run(string root)
    {
        byte[] Bytes(string name)=>File.ReadAllBytes(Path.Combine(root,"PlayerData",name));
        static Dictionary<long,int> Current(FleetShip[] fleet)=>fleet.ToDictionary(s=>s.Guid,s=>s.Crew);
        int ships=0,below=0,omitted=0,unchanged=0;
        bool payroll=Game.Build()==Game.Supported;
        foreach (var name in Enumerable.Range(0,8).SelectMany(i=>i==7 ? new[] { "7" } : new[] { $"{i}",$"{i}.old" }))
        {
            byte[] original=Bytes(name);
            var file=new SaveFile(original,name[0]-'0');
            var before=file.ReadFleet();
            var crew=Current(before);
            Check(ReferenceEquals(original,file.WithFleetCrew(crew)),"預設不得補士氣或重新壓縮");
            byte[] full=file.WithFleetCrew(crew,true);
            var read=new SaveFile(full,file.Slot);
            var after=read.ReadFleet();
            var raw=Packed.Inflate(original,32<<20);
            if (ReferenceEquals(original,full)) unchanged++;
            for (int i=0;i<before.Length;i++)
            {
                var a=before[i];
                var b=after[i];
                var stat=a.Stats[18];
                ships++;
                if (stat.Current<stat.Base) below++;
                if (CurrentField(raw,i,18)==0) omitted++;
                Check(a.Guid==b.Guid && a.Crew==b.Crew && a.Captain==b.Captain &&
                    a.Stats[8]==b.Stats[8] && a.Stats[45]==b.Stats[45] &&
                    b.Stats[18]==(stat with {Current=Math.Max(stat.Current!.Value,stat.Base)}) &&
                    a.Cabins.Select(c=>(c.Guid,c.HeroId)).SequenceEqual(b.Cabins.Select(c=>(c.Guid,c.HeroId))),
                    "單獨補士氣不應改變人員、艙位與上限");
            }
            var people=file.ReadSeamen();
            var readPeople=read.ReadSeamen();
            Check(people.SequenceEqual(readPeople) && file.ReadRoles().Select(r=>r.Id).SequenceEqual(read.ReadRoles().Select(r=>r.Id)) &&
                file.ReadVoyageResources()==read.ReadVoyageResources() && file.Coins==read.Coins,"船員、同伴、歷練、金幣或補給異動");
            if (payroll)
                Check(people.Where(p=>p.Employed).Sum(p=>CrewEmployment.Monthly(p.Id))==
                    readPeople.Where(p=>p.Employed).Sum(p=>CrewEmployment.Monthly(p.Id)),"酒館雇員月薪異動");
        }
        Check((ships,below,omitted,unchanged)==(57,29,12,6),"原生士氣、滿值及零值省略樣本數");

        // 港內 2.old 兩船 87、63 人。達到旗艦上限後，另一艘仍須保留至少 25 人。
        var port=new SaveFile(Bytes("2.old"),2);
        var docked=port.ReadFleet();
        var counts=Current(docked);
        counts[docked[0].Guid]=105;
        counts[docked[1].Guid]=45;
        var moved=port.WithFleetCrew(counts);
        var expected=Packed.Inflate(Bytes("2.old"),32<<20);
        for (int i=0;i<docked.Length;i++)
            BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(CurrentField(expected,i,8)),counts[docked[i].Guid]);
        Check(port.Port>0 && expected.SequenceEqual(Packed.Inflate(moved,32<<20)),"港內只能更動兩船水手現值");
        var back=new SaveFile(moved,2).WithFleetCrew(Current(docked));
        Check(Packed.Inflate(back,32<<20).SequenceEqual(Packed.Inflate(Bytes("2.old"),32<<20)),"港內分配再調回");

        // 海上 7 號旗艦的水手現值為省略的零，最低 30 人。合計 711 人。
        var sea=new SaveFile(Bytes("7"),7);
        var fleet=sea.ReadFleet();
        var plan=Current(fleet);
        long first=fleet[0].Guid,second=fleet[1].Guid,third=fleet[2].Guid;
        Check(sea.Port==0 && CurrentField(Packed.Inflate(Bytes("7"),32<<20),0,8)==0,"海上零值樣本");
        plan[first]=30;
        plan[second]=117;
        var combined=new SaveFile(sea.WithFleetCrew(plan,true),7);
        Check(combined.ReadFleet().Select(s=>s.Crew).SequenceEqual([30,117,188,188,188]) &&
            combined.ReadFleet().All(s=>s.Stats[18].Current==60) && sea.ReadSeamen().SequenceEqual(combined.ReadSeamen()) &&
            sea.ReadVoyageResources()==combined.ReadVoyageResources(),"海上同時補建水手與補滿士氣");
        var separate=new SaveFile(sea.WithFleetCrew(plan),7);
        Check(separate.ReadFleet().All(s=>s.Stats[18].Current==20) &&
            new SaveFile(separate.WithFleetCrew(plan,true),7).ReadFleet().All(s=>s.Stats[18].Current==60),
            "水手分配與士氣可分開執行");
        Reject(()=>sea.VerifyFleetCrew(combined.WithCoins(1),plan,true),"以外");
        Reject(()=>sea.WithFleetCrew(new Dictionary<long,int>(plan) { [first]=31 }),"總數");
        Reject(()=>sea.WithFleetCrew(new Dictionary<long,int>(plan) { [first]=29,[second]=118 }),"30 至 88");
        Reject(()=>sea.WithFleetCrew(new Dictionary<long,int>(plan) { [first]=89,[second]=78,[third]=168 }),"30 至 88");
        var missing=Current(fleet);
        missing.Remove(first);
        Reject(()=>sea.WithFleetCrew(missing,true),"現役船");
        missing.Add(-1,0);
        Reject(()=>sea.WithFleetCrew(missing),"現役船");
        missing.Add(first,0);
        Reject(()=>sea.WithFleetCrew(missing),"現役船");

        // 既有超額水手與超上限士氣照原值保留。全隊總數大於 int.MaxValue 時也不能溢位。
        var synthetic=Packed.Inflate(sea.WithShipStats(second,new Dictionary<int,int> { [18]=85 }),32<<20);
        BinaryPrimitives.WriteInt32LittleEndian(synthetic.AsSpan(CurrentField(synthetic,3,8)),int.MaxValue);
        BinaryPrimitives.WriteInt32LittleEndian(synthetic.AsSpan(CurrentField(synthetic,3,18)),96);
        var high=new SaveFile(Packed.Deflate(synthetic),7);
        var exchange=Current(high.ReadFleet());
        exchange[second]++;
        exchange[third]--;
        var preserved=new SaveFile(high.WithFleetCrew(exchange,true),7).ReadFleet();
        Check(preserved[0].Crew==0 && preserved[3].Crew==int.MaxValue && preserved[3].Stats[18].Current==96 &&
            preserved[1].Stats[18].Current==85 && preserved[2].Stats[18].Current==60,"保留高值、缺員及各船不同士氣上限");
        exchange[fleet[3].Guid]--;
        exchange[second]++;
        Reject(()=>high.WithFleetCrew(exchange),"水手人數");
        if (payroll)
        {
            // 無船長的第二艘先換成卡蒂薩克號、補詞條，再調人、換旗艦、派任與調回。
            SaveFile Next(byte[] data)=>new(data,0);
            var zero=Next(Bytes("0"));
            var initial=zero.ReadFleet();
            long a=initial[0].Guid,b=initial[1].Guid;
            var larger=Next(zero.WithShipChanges(b,252,new Dictionary<long,int>()));
            var restored=Next(larger.WithFactoryEntries(b));
            var split=Current(initial);
            split[a]-=5;
            split[b]+=5;
            var changed=Next(restored.WithFleetCrew(split,true));
            var promoted=Next(changed.WithFleetOrder(a,b));
            var flagship=promoted.ReadFleet()[0];
            Check(promoted.ReadShipEntries(b).MatchesFactory && flagship.Crew==68 && flagship.Stats[45].Base==30 &&
                flagship.Captain==zero.Hero && promoted.ReadFleet().All(s=>s.Stats[18].Current==60),"補建船長、原廠詞條與全隊調配");
            var officer=promoted.ReadOfficerAssignment(131);
            var job=officer.Targets.First(p=>p.PersonId==0);
            var assigned=Next(promoted.WithOfficerAssignment(officer,job));
            var returned=Next(assigned.WithFleetCrew(Current(initial)));
            Check(returned.ReadOfficerAssignment(131).Current?.Guid==job.Guid && returned.ReadFleet()[0].Crew==63 &&
                returned.ReadShipEntries(b).MatchesFactory && returned.ReadFleet()[0].Space==flagship.Space,
                "換旗艦後依識別碼調回水手，保留任職、載量與詞條");
        }
        else Console.WriteLine("未執行月薪與特殊船詞條連動驗收，缺少同版遊戲資料。");
        Console.WriteLine($"通過 {ships} 艘船、{below} 筆士氣補滿（含 {omitted} 筆省略現值），港內與海上水手守恆、保留高值及例外攔截。");
    }
}
