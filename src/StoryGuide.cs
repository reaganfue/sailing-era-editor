using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record StorySupply(int Item,long? Have,long? Required,string Container,string Purpose,bool Completed)
{
    internal static string Together(IEnumerable<StorySupply> materials)
    {
        var rows=materials.Where(s=>!s.Completed).ToArray();
        if (rows.Length==0) return "沒有待備項目";
        var first=rows[0];
        if (rows.Any(s=>s.Item!=first.Item || s.Container!=first.Container || s.Have!=first.Have ||
            s.Purpose!="委託設定" && !s.Purpose.StartsWith("對話消耗",StringComparison.Ordinal) || s.Required is not >0))
            return $"物品 #{first.Item}　共用持有、用量或消耗方式未核對，逐項核對。";
        return (first with {Required=rows.Sum(s=>s.Required),Purpose="若逐筆交付，合計備料"}).Describe();
    }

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
    // 只採同一目標的需求物品，且只經直接引用的唯一對話核對 CostItem，不能將其他劇情費用套到本步。
    private (int? Count,string? Source) Cost(StoryNode node,int item)
    {
        if (node.Kind!="目標" || Objective(node)?.Items.Contains(item)!=true) return default;
        var dialogs=Graph.Facts(node).Where(e=>e.Relation=="對話完成狀態" && !e.Candidate)
            .Select(e=>e.To).Distinct().ToArray();
        if (dialogs.Length!=1) return default;
        var actions=Graph.Out(dialogs[0]).Where(e=>!e.Candidate && e.Relation=="對話動作")
            .Select(e=>DiscoveryCatalog.Current.Stories.Actions.GetValueOrDefault(e.To.Token))
            .OfType<StoryAction>().Where(a=>a.Type==15 && a.Args.Length>=2 && int.TryParse(a.Args[0],out int id) && id==item).ToArray();
        if (actions.Length!=1 || !int.TryParse(actions[0].Args[1],out int count) || count<=0 ||
            actions[0].Args.Skip(2).Any(a=>a!="0")) return default;
        return (count,$"對話消耗 · {dialogs[0]} · {actions[0].Key}");
    }

    private sealed record StockTrial(int Item,int Quantity,bool Cargo);

    internal IEnumerable<StorySupply> Supplies(StoryNode node)=>Supplies(node,null);

    private IEnumerable<StorySupply> Supplies(StoryNode node,StockTrial? trial)
    {
        var seen=new HashSet<int>();
        bool done=Proofs.GetValueOrDefault(node) is {Done:true,Conflict:false};
        foreach (var e in Graph.Facts(node).Where(e=>!e.Candidate && e.To.Kind=="物品" && e.From.Kind!="獎勵")
            .OrderByDescending(e=>e.Relation=="委託交付"))
        {
            int id=e.To.Id;
            if (!seen.Add(id)) continue;
            var stock=Progress.Stock.GetValueOrDefault(id);
            if (trial!=null && trial.Item==id)
            {
                stock??=new(0,0,false);
                stock=trial.Cargo?stock with {Cargo=trial.Quantity}:stock with {Bag=trial.Quantity};
            }
            bool valid=!Progress.Errors.ContainsKey(AtlasKind.Item);
            if (e.Relation=="委託交付" && Objective(node) is { } g)
            {
                yield return new(id,valid && Progress.CargoError==null?stock?.Cargo??0:null,
                    g.Param2>0?g.Param2:null,"船艙","委託設定",done);
                continue;
            }
            bool goods=SaveFile.CargoCategory(id)!="" || e.Relation is "玩家船上貨品" or "持有商品";
            long? have=goods?valid && Progress.CargoError==null?stock?.Cargo??0:null:
                valid && Progress.BagError==null?stock?.Bag??0:null;
            string history=!valid?"未核對":stock?.Gained==true?"曾取得":"未列入";
            if (Frame!=null)
            {
                have=goods?stock?.Cargo:stock?.Bag;
                history="未核對";
            }
            var cost=Cost(node,id);
            yield return new(id,have,cost.Count,goods?"船艙":"背包",cost.Source??$"{e.Relation} · 取得紀錄 {history}",done);
        }
    }
}
