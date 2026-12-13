using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class FleetOrderChecks
{
    internal static void Run(string root)
    {
        SaveFile Open(int slot) => new(File.ReadAllBytes(Path.Combine(root,"PlayerData",slot.ToString())),slot);
        void Check(bool ok,string reason)
        {
            if (!ok) throw new InvalidOperationException("編隊驗收失敗，"+reason);
        }
        void Reject(Action action,string reason)
        {
            try { action(); }
            catch (InvalidDataException ex) when (ex.Message.Contains(reason)) { return; }
            throw new InvalidOperationException("編隊未拒絕異常資料，"+reason);
        }
        foreach (int slot in new[] { 1,4,7 })
        {
            var file=Open(slot);
            var fleet=file.ReadFleet();
            if (slot==4)
                Check(fleet[1].Crew>=fleet[1].Stats[45].Base && !fleet[1].Cabins.Take(fleet[1].Type.FixedCabins.Length)
                    .Select(c=>c.Id).SequenceEqual(fleet[1].Type.FixedCabins),"第 4 槽應由固定艙不符而非缺員擋下");
            Reject(()=>file.WithFleetOrder(fleet[0].Guid,fleet[1].Guid),slot==4 ? "固定艙" : "商港");
            if (slot==4) Reject(()=>file.WithFleetOrder(fleet[2].Guid,fleet[0].Guid),"會計室");
        }
        var zero=Open(0);
        var ships=zero.ReadFleet();
        // 用能擔任旗艦的原生僚艦，只把現有水手減至最低要求以下一人。
        var data=Packed.Inflate(File.ReadAllBytes(Path.Combine(root,"PlayerData","0")),32<<20);
        int Read(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p));
        int Follow(int p)=>p+Read(p);
        int Field(int table,int index)=>table+BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(table-Read(table)+4+2*index));
        int Child(int table,int index)=>Follow(Field(table,index));
        int team=Child(Child(Child(Follow(12),18),0),0);
        int second=Follow(Child(team,2)+8);
        int bars=Child(Child(second,0),1);
        int sailors=Enumerable.Range(1,Read(bars)).Select(i=>Follow(bars+4*i))
            .Single(row=>Read(Field(Child(row,0),0))==8);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(Field(sailors,1)),ships[1].Stats[45].Base-1);
        var shortHanded=new SaveFile(Packed.Deflate(data),0);
        Check(shortHanded.ReadFleet()[1].Crew==24 && ships[1].Crew==63,"僅缺少一名水手的對照");
        Reject(()=>shortHanded.WithFleetOrder(ships[0].Guid,ships[1].Guid),"最低水手");
        Reject(()=>zero.WithFleetOrder(ships[1].Guid,ships[1].Guid),"不同的船");
        Reject(()=>zero.WithFleetOrder(ships[0].Guid,-1),"不同的船");
        var order=zero.WithFleetOrder(ships[1].Guid,ships[2].Guid);
        var swapped=new SaveFile(order,0);
        Check(swapped.ReadFleet()[1].Guid==ships[2].Guid &&
            Packed.Inflate(swapped.WithFleetOrder(ships[2].Guid,ships[1].Guid),32<<20)
                .SequenceEqual(Packed.Inflate(File.ReadAllBytes(Path.Combine(root,"PlayerData","0")),32<<20)),
            "僚艦交換再換回須還原全部位元組");
        Reject(()=>zero.VerifyFleetOrder(swapped.WithCoins(swapped.Coins==1 ? 2 : 1),
            ships[1].Guid,ships[2].Guid),"編隊以外");
        int changes=0, posts=0;
        foreach (var (slot,index) in new[] { (0,1),(0,2),(0,3),(2,1),(2,2),(2,3),(3,1),(5,2),(6,2) })
        {
            var file=Open(slot);
            var fleet=file.ReadFleet();
            long a=fleet[0].Guid, b=fleet[index].Guid;
            var next=new SaveFile(file.WithFleetOrder(b,a),slot);
            var result=next.ReadFleet();
            Check(result[0].Guid==b && result[index].Guid==a && result.Count(s=>s.Flagship)==1 &&
                result[index].Captain==fleet[index].Captain && next.Coins==file.Coins &&
                next.FleetExperience==file.FleetExperience,"船長、旗艦、金額或歷練不符");
            var hired=next.ReadSeamen().Where(s=>s.Employed).ToDictionary(s=>s.Id);
            foreach (var cabin in result[0].Cabins.Where(c=>c.HeroId!=0 && c.Id!=103))
            {
                var post=hired.TryGetValue(cabin.HeroId,out var member)
                    ? next.ReadCrewAssignment(member).Current : next.ReadOfficerAssignment(cabin.HeroId).Current;
                Check(post?.Guid==cabin.Guid && post.CabinId==cabin.Id && post.PersonId==cabin.HeroId,"派任未跟隨旗艦");
                posts++;
            }
            var restored=new SaveFile(next.WithFleetOrder(a,b),slot).ReadFleet();
            Check(fleet.Select(s=>(s.Guid,s.Captain,s.SailingDays)).SequenceEqual(
                restored.Select(s=>(s.Guid,s.Captain,s.SailingDays))) && fleet[0].Cabins.Select(c=>(c.Id,c.HeroId))
                .Order().SequenceEqual(restored[0].Cabins.Select(c=>(c.Id,c.HeroId)).Order()),"換回後遺失人員或職務");
            var reset=new SaveFile(next.WithFleetRepair(false,[b]),slot).ReadFleet();
            Check(reset[0].SailingDays==0 && reset[index].SailingDays==fleet[0].SailingDays,"換船後歸零目標不符");
            changes++;
        }
        // 原生無船長僚艦補建 Captain 後，換成更大船型及調職均會改寫裝備與艙室向量。
        // 再次換回並切回此船，驗證船長欄、原詞條與累計航行日仍能核對。
        long flagship=ships[0].Guid, target=ships[1].Guid;
        SaveFile Next(byte[] bytes)=>new(bytes,0);
        byte[] promotedBytes=zero.WithFleetOrder(flagship,target);
        var promoted=Next(promotedBytes);
        foreach (var input in new[] { File.ReadAllBytes(Path.Combine(root,"PlayerData","0")),promotedBytes })
        {
            // ForwardSpeed 偽指到船長、艙室、船裝或詞條。原生及補建後的資料分別測試。
            foreach (int alias in new[] { 7,9,10,22 })
            {
                data=Packed.Inflate(input,32<<20);
                int row=Follow(Child(team,2)+(alias==7 ? 4 : 8));
                int speed=row-Read(row)+4+12*2;
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(speed),checked((ushort)(Field(row,alias)-row)));
                Reject(()=>Next(Packed.Deflate(data)).WithFleetOrder(flagship,target),"船長");
            }
        }
        var larger=Next(promoted.WithShipChanges(target,190,new Dictionary<long,int>()));
        var crew=Next(larger.WithShipStats(target,new Dictionary<int,int>(),new Dictionary<int,int> { [8]=62 }));
        var officer=crew.ReadOfficerAssignment(131);
        var officerPost=officer.Targets.First(p=>p.PersonId==0);
        var moved=Next(crew.WithOfficerAssignment(officer,officerPost));
        var employee=moved.ReadSeamen().Single(p=>p.Id==6149 && p.Employed);
        var hire=moved.ReadCrewAssignment(employee);
        var hirePost=hire.Targets.First(p=>p.PersonId==0);
        var assigned=Next(moved.WithCrewAssignment(hire,hirePost));
        Check(assigned.ReadCrewAssignment(employee).Current?.Guid==hirePost.Guid &&
            assigned.ReadOfficerAssignment(131).Current?.Guid==officerPost.Guid,"補建船長後的同伴及雇員調職");
        var officerBack=assigned.ReadOfficerAssignment(131);
        var returned=Next(assigned.WithOfficerAssignment(officerBack,null));
        var hireBack=returned.ReadCrewAssignment(employee);
        var ready=Next(returned.WithCrewAssignment(hireBack,null));
        Check(ready.ReadOfficerAssignment(131).Current==null && ready.ReadCrewAssignment(employee).Current==null,
            "新船可撤銷派任後再換旗艦");
        var switched=Next(ready.WithFleetOrder(target,flagship));
        var again=Next(switched.WithFleetOrder(flagship,target));
        var final=Next(again.WithFleetRepair(false,[target])).ReadFleet();
        Check(final[0].Guid==target && final[0].Captain==zero.Hero && final[0].SailingDays==0 &&
            final[0].ShipId==190 && final[0].Crew==62 && final[0].Cabins.Length==18 &&
            final[0].Gear.Select(g=>g.Id).SequenceEqual(larger.ReadFleet()[0].Gear.Select(g=>g.Id)) &&
            final[1].SailingDays==ships[0].SailingDays && final[1].Captain==0,"多次換旗艦後的換型、水手與船況");
        Console.WriteLine($"通過僚艦互換、{changes} 次換旗艦與換回、{posts} 筆非船長職務及換型後連續調職，拒絕海上、缺員與缺艙。");
    }
}
