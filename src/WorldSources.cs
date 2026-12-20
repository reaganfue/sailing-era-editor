using System;
using System.Collections.Generic;
using System.Linq;
using static SailingEra.AtlasKind;

namespace SailingEra;

internal sealed partial class WorldAtlas
{
    private void Link(AtlasKey left,AtlasKey right)
    {
        if (left==right || !Entries.ContainsKey(left) || !Entries.ContainsKey(right)) return;
        void Connect(AtlasKey a,AtlasKey b)
        {
            if (!Related.TryGetValue(a,out var links)) Related[a]=links=[];
            if (!links.Contains(b)) links.Add(b);
        }
        Connect(left,right);
        Connect(right,left);
    }

    private void Source(AtlasKey key,AtlasSource s)
    {
        if (key.Id<=0) return;
        if (!Entries.ContainsKey(key)) { Issues.Add($"{s.Reference} 缺少{key}"); return; }
        if (!Sources.TryGetValue(key,out var list)) Sources[key]=list=[];
        if (!list.Contains(s)) list.Add(s);
        if (s.Owner is { } owner) Link(owner,key);
    }

    private static string Condition(string label,string value) =>
        value is "" or "0" or "NoCondition" ? "" : $"{label} {value}";

    private void LoadSources(AtlasTables t)
    {
        var n=t.Number;
        var v=t.Values;
        foreach (var e in Entries.Values)
        {
            if (e.ItemId>0) Link(e.Key,new(Item,e.ItemId));
            if (e.Target is not { } target) continue;
            if (!Entries.ContainsKey(target)) { Issues.Add($"{e.Key} 找不到{target}"); continue; }
            Link(e.Key,target);
            if (e.ClueId<=0) continue;
            var clue=new AtlasKey(Clue,e.ClueId);
            if (Entries.TryGetValue(clue,out var c) && c.MatchesMap(e.Id,target))
            {
                Link(e.Key,clue);
                Link(target,clue);
            }
        }
        AddShops(t);
        foreach (int r in t.Rows(6919076))
        {
            int[] goods=v(r,5), rates=v(r,6);
            if (goods.Length!=rates.Length) { Issues.Add($"Ship #{n(r,0)} 獎勵錯長"); continue; }
            for (int i=0;i<goods.Length;i++)
                Source(new(Item,goods[i]),new("船型獎勵",$"{t.Caption(r,1)} Ship #{n(r,0)}",$"機率欄 {rates[i]}，觸發方式待查"));
        }
        foreach (int r in t.Rows(30488))
            foreach (int id in v(r,11)) Source(new(Item,id),new("酒館人物",$"Barmaid #{n(r,0)}",Role:n(r,6)));
        foreach (int r in t.Rows(4921308))
        {
            int[] input=v(r,3), amounts=v(r,4);
            if (input.Length!=amounts.Length) { Issues.Add($"Product #{n(r,0)} 材料數量錯長"); continue; }
            string materials=string.Join("、",input.Select((id,i)=>$"{Entries.GetValueOrDefault(new(Item,id))?.Title??$"#{id}"} × {amounts[i]}"));
            Source(new(Item,n(r,5)),new("生產",$"Product #{n(r,0)}",$"材料 {materials}，解鎖欄 {n(r,7)}",n(r,6)));
        }
        foreach (int r in t.Rows(7346392))
        {
            int[] items=v(r,7), amounts=v(r,8);
            if (items.Length!=amounts.Length) { Issues.Add($"SubmitList #{n(r,0)} 獎勵錯長"); continue; }
            for (int i=0;i<items.Length;i++)
                Source(new(Item,items[i]),new("交付獎勵",$"{t.Caption(r,1)} SubmitList #{n(r,0)}",Amount:amounts[i]));
        }
        foreach (int r in t.Rows(3631872))
            Source(new(Item,n(r,6)),new("開局配置",$"NewGameReward #{n(r,0)}",$"點數欄 {n(r,5)}"));
        foreach (int r in t.Rows(366988))
            Source(new(Item,n(r,1)),new("魚類轉貨物",$"Fish #{n(r,0)}"));
        var entrances=t.Rows(4104808).SelectMany(p=>v(p,38).Where(id=>id>0)
            .Select(id=>(Map:id,Port:n(p,0)))).ToLookup(x=>x.Map,x=>x.Port);
        var targets=t.Rows(3579908).ToDictionary(r=>n(r,0));
        foreach (int r in t.Rows(3211356))
        foreach (int id in v(r,14).Concat(v(r,15)).Where(x=>x>0))
        {
            if (!targets.TryGetValue(id,out int row)) { Issues.Add($"陸地圖 #{n(r,0)} 缺少目標 #{id}"); continue; }
            if (n(row,1) is not (1 or 3)) continue;
            string grid="";
            if (n(row,1)==3 && t.Strings(r,11) is [var cell] &&
                v(r,14).Concat(v(r,15)).Count(x=>targets.TryGetValue(x,out int at) && n(at,1)==3)==1)
                grid=$"陸地圖格 {cell}，尋寶事件 #{n(r,12)}";
            var tools=t.Strings(row,6).Where(k=>k is not ("0" or "")).Select(k=>t.Names.GetValueOrDefault(k,k));
            string requirements=string.Join("　",new[]{grid,
                $"地圖等級欄 {n(r,8)}，探索等級欄 {n(r,9)}，線索欄 {t.Flag(row,5)}",
                string.Join("、",tools)}.Where(s=>s!=""));
            foreach (int port in entrances[n(r,0)].Distinct().DefaultIfEmpty())
                Source(new(n(row,1)==1?Discovery:Treasure,n(row,2)),new("陸地探索",
                    $"{t.Caption(r,5)}{t.Caption(r,6)} LandExploreMap #{n(r,0)}／目標 #{id}",requirements,Port:port));
        }
        AddFleetRoutes(t);
        AddRewards(t);
        foreach (int r in t.Rows(158012))
            if (t.Text(r,6)=="Barmaid_Get_TreasureClue")
                Source(new(Clue,n(r,0)),new("酒館線索","Barmaid_Get_TreasureClue","對話設定，未核對人物",ViaClue:n(r,0)));
        // 從圖找取得處，從目標回查圖。保留「相關物品」與實際發放的區別。
        foreach (var e in Entries.Values.Where(e=>e.Key.Kind==Map))
        {
            if (e.ItemId>0 && Sources.TryGetValue(new(Item,e.ItemId),out var routes))
                foreach (var s in routes) Source(e.Key,s);
            var clue=new AtlasKey(Clue,e.ClueId);
            if (Related.TryGetValue(e.Key,out var links) && links.Contains(clue) && Sources.TryGetValue(clue,out var leads))
                foreach (var s in leads) Source(e.Key,s with {ViaClue=e.ClueId});
            if (e.Target is { } target)
                Source(target,new("藏寶圖",e.Title,"依圖尋找目標，圖的取得方式另查",Owner:e.Key));
        }
        AddMapLeads();
        // 同物品可對應數個寶箱。只回接唯一的設定關聯，不傳播圖點或開箱內容。
        foreach (var group in Entries.Values.Where(e=>e.Key.Kind==Treasure && e.ItemId>0).GroupBy(e=>e.ItemId))
        {
            if (group.Count()!=1 || !Sources.TryGetValue(new(Item,group.Key),out var routes)) continue;
            var box=group.Single();
            foreach (var route in routes.Where(s=>s.Method is not ("寶物獎勵" or "開箱") && s.Owner!=box.Key))
                Source(box.Key,route with {Method="關聯物品途徑",Amount=null,
                    Reference=$"物品 #{box.ItemId} · {route.Method}　{route.Reference}"});
        }
        foreach (var e in Entries.Values.Where(e=>e.Key.Kind==Treasure && e.ItemId>0))
            Source(new(Item,e.ItemId),new("寶物關聯",e.Key.ToString(),"設定關聯，未確認直接發放",Owner:e.Key));
    }

    private void AddShops(AtlasTables t)
    {
        var n=t.Number;
        var facilities=t.Rows(4260252).ToDictionary(r=>n(r,0));
        foreach (int table in new[]{4923580,3598136})
        foreach (int r in t.Rows(table))
        {
            bool market=table==3598136;
            int id=n(r,0);
            if (!facilities.TryGetValue(id,out int f) || (market ? n(f,6)!=3 : n(f,6) is not (9 or 12)))
            { Issues.Add($"設施 #{id} 港口或類型不符"); continue; }
            string method=n(f,6) switch {3=>"交易所",9=>"黑市",_=>"商店"};
            string reference=$"{(market?"Market":"PropStore")} #{id}";
            void ListGoods(int field,int condition,string label)
            {
                int[] goods=t.Values(r,field), amounts=field==4?t.Values(r,5):[];
                string[] rules=t.Strings(r,condition);
                if (market && rules is ["0"]) rules=[];
                if ((rules.Length!=goods.Length && !(market && rules.Length==0)) || (field==4 && amounts.Length!=goods.Length))
                { Issues.Add($"{reference} 欄 {field} 品項與條件錯長"); return; }
                for (int i=0;i<goods.Length;i++)
                    Source(new(Item,goods[i]),new(method,reference,Condition(label,rules.Length>0?rules[i]:""),
                        amounts.Length>0?amounts[i]:null,n(f,5)));
            }
            if (market) ListGoods(2,4,"條件");
            else { ListGoods(4,7,"刷新"); ListGoods(11,12,"顯示"); }
        }
    }

    private void AddRewards(AtlasTables t)
    {
        var n=t.Number;
        var refs=new Dictionary<string,List<AtlasSource>>(StringComparer.Ordinal);
        void Register(IEnumerable<string> keys,AtlasSource s)
        {
            foreach (var key in keys.Where(k=>k is not ("" or "0")))
            {
                if (!refs.TryGetValue(key,out var list)) refs[key]=list=[];
                list.Add(s);
            }
        }
        foreach (int r in t.Rows(38033624))
        {
            var key=new AtlasKey(Treasure,n(r,0));
            Register(t.Strings(r,6),new("寶物獎勵",key.ToString(),Owner:key));
            Register(t.Strings(r,7),new("開箱",key.ToString(),Condition("條件",string.Join("、",t.Strings(r,5))),Owner:key,EventConditions:string.Join("、",t.Strings(r,5))));
        }
        foreach (int r in t.Rows(38151124))
        {
            var key=new AtlasKey(Wreck,n(r,0));
            Register(t.Strings(r,3),new("打撈",key.ToString(),Condition("條件",string.Join("、",t.Strings(r,2))),Owner:key,EventConditions:string.Join("、",t.Strings(r,2))));
        }
        foreach (int r in t.Rows(252452))
        {
            var key=new AtlasKey(Discovery,n(r,0));
            Register([t.Text(r,12)],new("發現獎勵",key.ToString(),Owner:key));
            Register(t.Strings(r,13),new("報告獎勵",key.ToString(),Owner:key));
            foreach (int id in t.Values(r,14)) Link(key,new(Clue,id));
        }
        foreach (int r in t.Rows(36308)) Register(t.Strings(r,6),new("閱讀",$"{t.Caption(r,1)} Book #{n(r,0)}",BookId:n(r,0)));
        foreach (int r in t.Rows(367284)) Register([t.Text(r,6)],new("釣魚",$"{t.Caption(r,1)} FishPond #{n(r,0)}",Condition("條件",t.Text(r,3))));
        foreach (int r in t.Rows(369324)) Register(t.Strings(r,3),new("漂浮物",$"FloatingObject #{n(r,0)}",Condition("條件",string.Join("、",t.Strings(r,1)))));
        foreach (int r in t.Rows(24947312))
        {
            string task=$"{t.Caption(r,2)} Task #{n(r,0)}";
            Register(t.Strings(r,8),new("任務獎勵",task));
            Register(t.Strings(r,9),new("額外獎勵",task));
        }
        foreach (int r in t.Rows(25222404)) Register(t.Strings(r,7),new("航線任務",$"{t.Caption(r,2)} #{n(r,0)}"));
        foreach (int r in t.Rows(4087864)) Register([t.Text(r,11)],new("議會任務",$"ParliamentTask #{n(r,0)}"));
        foreach (int r in t.Rows(11982184)) Register(t.Strings(r,8),new("對話選項",$"TalkOption #{n(r,0)}"));
        foreach (int r in t.Rows(12051924)) Register(t.Strings(r,6),new("對話段落",$"TalkPart #{n(r,0)}"));
        var defined=new HashSet<string>(StringComparer.Ordinal);
        foreach (int r in t.Rows(5017592))
        {
            string reward=t.Text(r,0);
            if (!defined.Add(reward)) throw new System.IO.InvalidDataException("獎勵鍵重複");
            int[] types=t.Values(r,3), ids=t.Values(r,4), counts=t.Values(r,6), weights=t.Values(r,2);
            if (types.Length!=ids.Length || types.Length!=counts.Length)
            { Issues.Add($"獎勵 {reward} 類型、對象、數量錯長"); continue; }
            for (int i=0;i<types.Length;i++)
            {
                if (types[i] is not (2 or 10)) continue;
                var key=new AtlasKey(types[i]==2?Item:Clue,ids[i]);
                foreach (var owner in refs.GetValueOrDefault(reward) ?? [new("來源待查","獎勵鍵")])
                {
                    string weight=weights.Any(x=>x>0)?$"（權重配置 {string.Join("/",weights)}）":"";
                    var s=owner with {Reference=$"{owner.Reference} · {reward} 第 {i+1} 項{weight}",Amount=counts[i]};
                    Source(key,s);
                    if (key.Kind==Clue && Entries.GetValueOrDefault(key)?.Target is { } target)
                        Source(target,s with {Reference=$"{s.Reference} → {key}",Amount=null,ViaClue=key.Id});
                }
            }
        }
        foreach (var (key,owners) in refs)
            if (!defined.Contains(key))
                foreach (var s in owners) Issues.Add($"{s.Reference} 缺少獎勵鍵 {key}");
    }
}
