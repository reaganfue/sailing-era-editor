using System;
using System.Collections.Generic;
using System.Linq;
using static SailingEra.AtlasKind;

namespace SailingEra;

internal sealed partial class WorldAtlas
{
    private void AddFleetRoutes(AtlasTables t)
    {
        Read("艦隊與主角信物",Fleet);
        Read("航行事件與選項",Sailing);

        void Read(string label,Action<AtlasTables,Action<AtlasKey,AtlasSource>> scan)
        {
            var rows=new List<(AtlasKey Key,AtlasSource Route)>();
            try { scan(t,(key,route)=>rows.Add((key,route))); }
            catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or System.IO.InvalidDataException)
            {
                Issues.Add($"{label}拒讀，僅列其他可讀來源（{ex.GetType().Name}）");
                return;
            }
            foreach (var row in rows) Source(row.Key,row.Route);
        }
    }

    private void Fleet(AtlasTables t,Action<AtlasKey,AtlasSource> add)
    {
        var n=t.Number;
        var v=t.Values;
        foreach (int r in t.Rows(3894620))
        {
            string owner=$"{t.Caption(r,1)} NpcShipTeam #{n(r,0)}";
            int[] items=v(r,8),rates=v(r,9),times=v(r,10);
            if (items.Length!=rates.Length || rates.Length!=times.Length)
            { Issues.Add($"{owner} 物品、比率與次數欄錯長"); continue; }
            for (int i=0;i<items.Length;i++)
                if (items[i]>0 && rates[i]>0 && times[i]>0)
                    add(new(Item,items[i]),new("艦隊配置",$"{owner} 第 {i+1} 項",
                        $"比率欄 {rates[i]}，次數欄 {times[i]}，觸發與實得件數未核對"));
        }
        foreach (int r in t.Rows(3591528))
            add(new(Item,n(r,10)),new("主角信物",$"MainHero #{n(r,0)}","信物設定，發放時機待驗"));

    }

    private void Sailing(AtlasTables t,Action<AtlasKey,AtlasSource> add)
    {
        var n=t.Number;
        var v=t.Values;
        // 航行選項使用自己的獎勵列舉，類型 3 指向物品。負值是消耗。
        var options=t.Rows(6828180).ToLookup(r=>n(r,0));
        foreach (int r in t.Rows(1757528))
        foreach (int id in v(r,9).Where(x=>x>0))
        {
            string owner=$"{t.Caption(r,1)} SailingEvent #{n(r,0)}";
            if (!options.Contains(id)) { Issues.Add($"{owner} 缺選項 #{id}"); continue; }
            if (options[id].Count()!=1) { Issues.Add($"{owner} 選項 #{id} 重號"); continue; }
            int opt=options[id].Single();
            foreach (var (start,label) in new[]{(12,"成功"),(15,"失敗")})
            {
                string route=$"{owner} → {t.Caption(opt,1)} 選項 #{id} {label}";
                int[] types=v(opt,start),ids=v(opt,start+1),counts=v(opt,start+2);
                if (types.Length!=ids.Length || types.Length!=counts.Length)
                { Issues.Add($"{route} 獎勵錯長"); continue; }
                for (int i=0;i<types.Length;i++)
                    if (types[i]==3 && ids[i]>0 && counts[i]>0)
                        add(new(Item,ids[i]),new("航行事件",$"{route} 第 {i+1} 項","事件觸發與結果未核對",
                            counts[i],EventConditions:string.Join("、",t.Strings(r,4)),OptionCondition:t.Text(opt,3)));
            }
        }
    }

    private void AddMapLeads()
    {
        foreach (var map in Entries.Values.Where(e=>e.Key.Kind==Map && e.ItemId>0 && e.ClueId>0))
        {
            var clue=new AtlasKey(Clue,map.ClueId);
            if (!Entries.TryGetValue(clue,out var entry) || entry.Target is not { } target ||
                target!=map.Target || !Entries.ContainsKey(target) || !Sources.TryGetValue(clue,out var leads)) continue;
            if (!entry.MatchesMap(map.Id,map.Target)) continue;
            string result=entry.ReverseMap==map.Id?"雙向對應":"相關線索，反向未核對";
            foreach (var lead in leads)
                Source(new(Item,map.ItemId),lead with {Owner=map.Key,ViaClue=clue.Id,Amount=null,
                    Reference=$"{map.Key} → {clue}（{result}）　{lead.Reference}"});
        }
    }
}
