using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using static SailingEra.AtlasKind;

namespace SailingEra;

internal sealed partial class WorldAtlas
{
    private const int FloatingObjectsTable=369324;
    private const int GameConstantsTable=1467044;

    private void LoadSeaTreasures(AtlasTables t)
    {
        ReadSeaSources("海上漂浮物",()=>FloatingTreasureSources(t));
        ReadSeaSources("航行事件",()=>SailingTreasureSources(t));
        ReadSeaSources("沉船打撈",WreckTreasureSources);
    }

    private void ReadSeaSources(string label,Func<IEnumerable<TreasureSource>> read)
    {
        try
        {
            var rows=read().ToArray();
            if (rows.Any(r=>r.Id<=0) || rows.Select(r=>(r.Kind,r.Id)).Distinct().Count()!=rows.Length)
                throw new InvalidDataException("來源編號無效或重複。");
            TreasureSources.AddRange(rows);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidDataException)
        {
            Issues.Add($"{label}拒讀，僅列其他可讀來源（{ex.GetType().Name}）。");
        }
    }

    private void RegisterFloatingRewards(AtlasTables t,Action<IEnumerable<string>,AtlasSource> register)
    {
        try
        {
            var rows=t.Rows(FloatingObjectsTable).Select(r=>(Rewards:t.Strings(r,3),
                Route:new AtlasSource("漂浮物",$"FloatingObject #{t.Number(r,0)}",Condition("條件",string.Join("、",t.Strings(r,1)))))).ToArray();
            foreach (var (rewards,route) in rows) register(rewards,route);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidDataException)
        {
            Issues.Add($"漂浮物獎勵拒讀，保留其他物品來源（{ex.GetType().Name}）。");
        }
    }

    private static bool SeaConditionKey(string key)=>key is not ("" or "0" or "NoCondition");

    private IEnumerable<TreasureSource> FloatingTreasureSources(AtlasTables t)
    {
        var rows=t.Rows(FloatingObjectsTable).ToArray();
        if (rows.Length==0) yield break;
        // FloatingObject.seaSection 與 SeaSection.tid 同為 Int64，海域 ID 是另一欄。
        var sections=t.Long is { } readLong?t.Rows(6899456).ToDictionary(r=>readLong(r,0)):new Dictionary<long,int>();
        var areas=t.Rows(6894052).ToDictionary(r=>t.Number(r,0),r=>t.Caption(r,2));
        var rewardRows=t.Rows(5017592).ToLookup(r=>t.Text(r,0),StringComparer.Ordinal);
        foreach (int row in rows)
        {
            int id=t.Number(row,0);
            long section=t.Long?.Invoke(row,4)??0;
            float probability=BitConverter.Int32BitsToSingle(t.Number(row,2));
            string area="海域未核對";
            if (section>0 && sections.TryGetValue(section,out int seaRow))
            {
                int areaId=t.Number(seaRow,1);
                string name=areas.GetValueOrDefault(areaId,"");
                string sectionName=t.Caption(seaRow,11);
                string location=sectionName.Length==0?section.ToString(CultureInfo.InvariantCulture):$"{sectionName}（{section}）";
                area=$"海域 #{areaId} {name} · 區段 {location} · 區段上限 {t.Number(seaRow,13)}";
            }
            else if (section>0) area+=$" · 區段 {section}";
            string conditions=string.Join("、",t.Strings(row,1).Where(SeaConditionKey));
            var rewards=t.Strings(row,3).Where(SeaConditionKey).Select(key=>FloatingReward(t,rewardRows,key));
            bool valid=float.IsFinite(probability) && probability is >=0 and <=1;
            string chance=valid?FormattableString.Invariant($"出現機率設定 {probability:R}"):"出現機率未核對";
            string reward=string.Join("、",rewards);
            yield return new("海上漂浮物",id,$"漂浮補給 #{id}",valid?"隨機生成":"未核對",
                $"{area}\n{chance} · {(conditions.Length==0?"無額外條件鍵":$"條件 {conditions}")}\n"+
                $"獎勵 {(reward.Length==0?"未核對":reward)}\n刷新間隔未核對 · 本次拾取未核對");
        }
    }

    private string FloatingReward(AtlasTables t,ILookup<string,int> rows,string key)
    {
        if (rows[key].Count()!=1) return $"{key} 未核對";
        int row=rows[key].Single();
        int[] types=t.Values(row,3),ids=t.Values(row,4),amounts=t.Values(row,6);
        if (types.Length!=ids.Length || types.Length!=amounts.Length) return $"{key} 欄位錯長";
        var items=types.Select((type,i)=>(Type:type,Id:ids[i],Amount:amounts[i]))
            .Where(item=>item.Type==2 && item.Id>0 && item.Amount>0).Select(item=>SeaItem(item.Id,item.Amount));
        string names=string.Join("、",items);
        return names.Length==0?$"{key} 未核對":$"{names}（{key}）";
    }

    private Dictionary<int,int> SeaTreasureItems()=>Entries.Values.Where(e=>e.Key.Kind==Treasure && e.ItemId>0)
        .GroupBy(e=>e.ItemId).Where(g=>g.Count()==1).ToDictionary(g=>g.Key,g=>g.Single().Id);

    private string SeaItem(int id,int amount)=>$"{Entries.GetValueOrDefault(new(Item,id))?.Title??$"物品 #{id}"} × {amount}";

    private HashSet<int>? SailingEventDailyChecks(AtlasTables t)
    {
        try
        {
            var matches=t.Rows(GameConstantsTable).Where(row=>t.Text(row,0)=="SailingEventDailyCheckUp").ToArray();
            if (matches is not [var match]) return null;
            var ids=new HashSet<int>();
            foreach (string value in t.Text(match,1).Split('|'))
                if (!int.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out int id) || id<=0 || !ids.Add(id))
                    return null;
            return ids;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidDataException)
        {
            Issues.Add($"航行事件日檢設定拒讀，事件仍可查閱（{ex.GetType().Name}）。");
            return null;
        }
    }

    private IEnumerable<TreasureSource> SailingTreasureSources(AtlasTables t)
    {
        var options=t.Rows(6828180).ToLookup(r=>t.Number(r,0));
        var treasureItems=SeaTreasureItems();
        var dailyChecks=SailingEventDailyChecks(t);
        foreach (int row in t.Rows(1757528))
        {
            int id=t.Number(row,0);
            string name=t.Caption(row,1);
            string conditions=string.Join("、",t.Strings(row,4).Where(SeaConditionKey));
            string action=t.Text(row,5);
            int repeatable=t.Number(row,6);
            string daily=dailyChecks==null?"每日事件檢查設定未核對":
                dailyChecks.Contains(id)?"列入每日事件檢查設定":"未列入日檢設定";
            var lines=new List<string>{$"觸發比率設定 {t.Number(row,3)} · 重複欄 {repeatable} · 出現海域未核對",
                $"{daily} · 刷新間隔未核對 · 本次拾取未核對",
                conditions.Length==0?"無額外條件鍵":$"條件 {conditions}"};
            if (SeaConditionKey(action)) lines.Add($"動作 {action}");
            var treasures=new HashSet<int>();
            foreach (int option in t.Values(row,9).Where(x=>x>0).Distinct())
            {
                if (options[option].Count()!=1) { lines.Add($"選項 #{option} 未核對"); continue; }
                int opt=options[option].Single();
                string caption=t.Caption(opt,1);
                string optionRule=t.Text(opt,3);
                foreach (var (first,result) in new[]{(12,"成功"),(15,"失敗")})
                {
                    int[] types=t.Values(opt,first),ids=t.Values(opt,first+1),amounts=t.Values(opt,first+2);
                    string label=$"選項 #{option} {caption} {result}";
                    if (types.Length!=ids.Length || types.Length!=amounts.Length)
                    { lines.Add(label+"，獎勵欄位錯長"); continue; }
                    var gifts=new List<string>();
                    for (int i=0;i<types.Length;i++)
                    {
                        // 航行選項的物品類型是 3。負值是消耗，0 或缺欄不確認發放。
                        if (types[i]!=3 || ids[i]<=0 || amounts[i]<=0) continue;
                        int treasure=treasureItems.GetValueOrDefault(ids[i]);
                        if (treasure>0) treasures.Add(treasure);
                        gifts.Add(SeaItem(ids[i],amounts[i])+(treasure>0?$" → 寶物 #{treasure}":""));
                    }
                    if (gifts.Count==0) continue;
                    string rule=SeaConditionKey(optionRule)?$" · 選項條件 {optionRule}":"";
                    lines.Add($"{label} · 成功率設定 {t.Number(opt,4)}{rule} · {string.Join("、",gifts)}");
                }
            }
            if (treasures.Count==0) lines.Add("未核對到對應寶物。");
            yield return new("航行事件",id,name.Length==0?$"航行事件 #{id}":$"{name}　#{id}",
                repeatable switch {1=>"可重複",0=>"不可重複",_=>"未核對"},string.Join("\n",lines),
                treasures.Count==1?treasures.Single():0);
        }
    }

    private IEnumerable<TreasureSource> WreckTreasureSources()
    {
        var items=SeaTreasureItems();
        var routes=Sources.Where(p=>p.Key.Kind==Item && items.ContainsKey(p.Key.Id))
            .SelectMany(p=>p.Value.Where(s=>s is {Method:"打撈",Owner.Kind:Wreck,Amount:>0})
                .Select(s=>(Wreck:s.Owner!.Value,Route:s,Item:p.Key.Id))).GroupBy(x=>x.Wreck);
        foreach (var group in routes)
        {
            int id=group.Key.Id;
            var treasures=group.Select(x=>items[x.Item]).Distinct().ToArray();
            string detail=string.Join("\n",group.Select(x=>$"{SeaItem(x.Item,x.Route.Amount!.Value)} → 寶物 #{items[x.Item]} · {x.Route.Reference} {x.Route.Requirement}").Distinct());
            yield return new("沉船打撈",id,Entries.GetValueOrDefault(group.Key)?.Title??$"沉船 #{id}","未核對",
                detail+"\n打撈結果與重生規則待實機核對。",treasures.Length==1?treasures[0]:0);
        }
    }
}
