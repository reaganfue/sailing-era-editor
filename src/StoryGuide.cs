using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record StorySupply(int Item,long? Have,long? Required,string Container,string Purpose,bool Completed)
{
    internal string Describe()
    {
        string value=Have?.ToString()??"未核對";
        string detail=Required is >0?$"／{Required}":"　需求數量未核對";
        if (Completed) detail+="　目標已完成，不再備料";
        else if (Have is long count && Required is >0)
            detail+=count>=Required?"　已備齊":$"　缺 {Required-count} 件";
        return $"{Purpose}　物品 #{Item}　{Container} {value}{detail}";
    }
}

internal sealed partial class WorldCatalog
{
    internal IEnumerable<StorySupply> Supplies(StoryNode node)
    {
        var seen=new HashSet<int>();
        bool done=Proofs.GetValueOrDefault(node) is {Done:true,Conflict:false};
        foreach (var e in Graph.Facts(node).Where(e=>!e.Candidate && e.To.Kind=="物品" && e.From.Kind!="獎勵")
            .OrderByDescending(e=>e.Relation=="委託交付"))
        {
            int id=e.To.Id;
            if (!seen.Add(id)) continue;
            var stock=Progress.Stock.GetValueOrDefault(id);
            bool valid=!Progress.Errors.ContainsKey(AtlasKind.Item);
            if (e.Relation=="委託交付" && Objective(node) is { } g)
            {
                yield return new(id,valid && Progress.CargoError==null?stock?.Cargo??0:null,
                    g.Param2>0?g.Param2:null,"船艙","委託設定",done);
                continue;
            }
            bool goods=e.Relation is "玩家船上貨品" or "持有商品";
            long? have=goods?valid && Progress.CargoError==null?stock?.Cargo??0:null:
                valid && Progress.BagError==null?stock?.Bag??0:null;
            string history=!valid?"未核對":stock?.Gained==true?"曾取得":"未列入";
            yield return new(id,have,null,goods?"船艙":"背包",$"{e.Relation} · 取得紀錄 {history}",done);
        }
    }
}
