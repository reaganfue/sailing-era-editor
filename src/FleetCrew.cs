using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed partial class SaveFile
{
    // 水手是單船屬性 8 的現值。具名船長、同伴、酒館雇員與職務不參與調配。
    private byte[] BuildFleetCrew(IReadOnlyDictionary<long,int> crew,bool fillMorale)
    {
        var rows=FleetRows(out _);
        const string mismatch="請按識別碼提供所有現役船各一筆最終水手人數。";
        if (crew==null || crew.Count!=rows.Length) throw new InvalidDataException(mismatch);
        var proposed=new Dictionary<long,int>();
        foreach (var pair in crew) Require(proposed.TryAdd(pair.Key,pair.Value),mismatch);
        Require(proposed.Count==rows.Length && rows.All(r=>proposed.ContainsKey(r.Ship.Guid)),mismatch);
        long total=rows.Sum(r=>(long)r.Ship.Crew);
        Require(proposed.Values.Sum(n=>(long)n)==total,$"全隊水手總數必須保持 {total} 人。");

        var updates=new List<(ShipStatRow Property,ShipStat Change)>();
        var noEdits=new Dictionary<int,int>();
        foreach (var row in rows)
        {
            var ship=row.Ship;
            int target=proposed[ship.Guid];
            var currents=new Dictionary<int,int>();
            // 原檔可能缺員或因遊戲加成而超過基準，只檢查調動後有變化的船。
            if (target!=ship.Crew) currents.Add(8,target);
            if (fillMorale)
            {
                if (!ship.Stats.TryGetValue(18,out var morale) || morale.Base<=0 ||
                    morale.Current is not int now || now<0)
                    throw new InvalidDataException($"{ship.Name} 的士氣現值或上限無法核對。");
                if (now<morale.Base) currents.Add(18,morale.Base);
            }
            if (currents.Count==0) continue;
            try
            {
                var plan=ship.PlanStats(noEdits,currents);
                updates.AddRange(plan.Changes.Select(change=>(row.Properties[change.Id],change)));
            }
            catch (InvalidDataException ex)
            {
                throw new InvalidDataException($"{ship.Name}（{ship.Guid}）{ex.Message}",ex);
            }
        }
        // 共用單船欄位保護，一次補建省略的零現值，不在中途寫入部分船隻。
        return WriteShipStats(updates.ToArray());
    }

    internal byte[] WithFleetCrew(IReadOnlyDictionary<long,int> crew,bool fillMorale=false)
    {
        var copy=BuildFleetCrew(crew,fillMorale);
        if (ReferenceEquals(copy,raw)) return original;
        var result=Packed.Deflate(copy);
        VerifyFleetCrew(result,crew,fillMorale);
        return result;
    }

    internal void VerifyFleetCrew(byte[] data,IReadOnlyDictionary<long,int> crew,bool fillMorale=false)
    {
        var expected=BuildFleetCrew(crew,fillMorale);
        var read=new SaveFile(data,Slot);
        Require(read.raw.AsSpan().SequenceEqual(expected),"水手分配或士氣以外的資料已變動。");
        var before=ReadFleet();
        var after=read.ReadFleet();
        Require(after.Length==before.Length && after.Sum(s=>(long)s.Crew)==before.Sum(s=>(long)s.Crew) &&
            read.Coins==Coins && read.Supplies==Supplies && read.FleetExperience==FleetExperience,
            "艦隊船數、水手總數、金幣、補給或歷練回讀不符。");
        for (int i=0;i<before.Length;i++)
        {
            var a=before[i];
            var b=after[i];
            ShipStat Expected(ShipStat stat)=>stat.Id switch
            {
                8=>stat with { Current=crew[a.Guid] },
                18 when fillMorale && stat.Current<stat.Base=>stat with { Current=stat.Base },
                _=>stat
            };
            Require(a.Guid==b.Guid && a.ShipId==b.ShipId && a.Flagship==b.Flagship && a.Captain==b.Captain &&
                a.SailingDays==b.SailingDays && a.Space==b.Space && b.Crew==crew[a.Guid] &&
                a.Cabins.Select(c=>(c.Guid,c.Id,c.HeroId)).SequenceEqual(b.Cabins.Select(c=>(c.Guid,c.Id,c.HeroId))) &&
                a.Stats.Count==b.Stats.Count && a.Stats.All(p=>b.Stats.GetValueOrDefault(p.Key)==Expected(p.Value)),
                $"第 {i+1} 艘的水手、士氣、屬性或職務回讀不符。");
        }
    }
}
