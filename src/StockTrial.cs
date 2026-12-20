using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed partial class WorldCatalog
{
    // 只改條件求值時看見的單一數量。取得、購買、消耗及任務紀錄沿用原快照。
    internal string StockImpact(int item,int quantity)
    {
        bool cargo=SaveFile.CargoCategory(item)!="";
        if (quantity<0 || !DiscoveryCatalog.Current.Atlas.Entries.ContainsKey(new(AtlasKind.Item,item)) ||
            Frame!=null || Progress.Errors.ContainsKey(AtlasKind.Item) || (cargo?Progress.CargoError:Progress.BagError)!=null)
            throw new InvalidDataException("物品或原數量未核對，不能試算。");
        var trial=new StockTrial(item,quantity,cargo);
        var stock=Progress.Stock.GetValueOrDefault(item);
        long original=cargo?stock?.Cargo??0:stock?.Bag??0;
        var text=new List<string>
        {
            $"{Caption(new("物品",item))}　{(cargo?"船艙":"背包")} {original} → {quantity}　·　取得紀錄不變",
            "假設持有量，未檢查入庫容量。任務、獎勵與分支選擇不變。"
        };
        var routes=Graph.Dependents(new("物品",item),includeSources:false)
            .Where(r=>r.All(e=>e.From.Kind is not ("獎勵" or "動作")))
            .ToArray();
        foreach (var route in routes)
        {
            var last=route[^1];
            bool condition=last.From.Kind is "條件" or "委託條件";
            var step=condition && route.Length>1?route[^2].From:last.From;
            var a=Status(step);
            var b=Assess(step,trial);
            string path=string.Join(" → ",route.Select(e=>Caption(e.From)+" · "+e.Label+(e.Ordinal>0?$" {e.Ordinal}":"")));
            text.Add(path+$"\n{b.Trigger}　·　前置 {a.Requirement} → {b.Requirement}");
            if (condition)
                text.Add($"試算前　{a.Evidence}\n試算後　{b.Evidence}");
            else
                text.AddRange(Supplies(step,trial).Where(s=>s.Item==item).Select(s=>s.Describe()));
        }
        if (routes.Length==0) text.Add("未找到可核對的持有需求。歷史取得或獎勵不參與數量試算。");
        if (Scanned.GetValueOrDefault("分支與目標")==null) text.Add("分支資料不完整，影響範圍未確認。");
        return string.Join("\n",text);
    }
}
