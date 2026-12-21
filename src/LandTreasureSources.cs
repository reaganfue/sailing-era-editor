using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed partial class WorldAtlas
{
    private const int LandEventGroupTable=2865184;
    private const int LandEventSeedTable=3043988;
    private const int LandMapSeasonTable=3311808;
    private const int LandTraditionalTextTable=36231880;
    private const string CommonDigGraph="Assets/AssetsPackage/Prefab/LandExplore/EventGraph/wajue.asset";
    private const int RainbowEventId=21101;
    private const string RainbowTitleKey="Landexplore_Event_10089";
    private const string RainbowGraph="Assets/AssetsPackage/Prefab/LandExplore/EventGraph/caihongbaozang.asset";
    private TreasureSource? rainbowTreasureEvent;
    private int[] rainbowTreasureMaps=[];
    private string[] rainbowEntrances=[];
    private readonly List<(int Map,string Entrance,int Seed,(int Id,string Name)[] Events)> rainbowPools=new();

    internal IEnumerable<TreasureSource> ReadLandTreasureEvents(Func<int,int,bool?>? finished)
    {
        if (!Loaded || rainbowTreasureEvent is not { } source) yield break;
        var records=rainbowTreasureMaps.Select(mapId=>finished?.Invoke(mapId,source.Id) switch
        {
            true=>$"地圖 #{mapId}　本槽已列入完成事件",
            false=>$"地圖 #{mapId}　本槽未列入完成事件",
            null=>$"地圖 #{mapId}　完成事件紀錄未核對"
        });
        string route=rainbowEntrances.Length>0?"從"+string.Join("、",rainbowEntrances)+"進入內陸探索。":"入口未核對。";
        var comparisons=new List<string>();
        foreach (var pool in rainbowPools)
        {
            comparisons.Add($"{pool.Entrance}　種子 #{pool.Seed}　同池事件與本槽完成紀錄");
            foreach (var (id,name) in pool.Events)
            {
                string state=finished?.Invoke(pool.Map,id) switch {true=>"已列入",false=>"未列入",null=>"未核對"};
                comparisons.Add($"{name} #{id}　{state}");
            }
        }
        yield return source with { Detail=route+"先看問號的事件名稱。「獵物」和「趁火打劫」都不算找到彩虹寶藏。\n"+
            "此事件隨機出現，完成紀錄只列事件，獎勵分支未記錄。權重不代表實際機率。\n"+
            "AI 再生未確認。再訪時請核對同一格、事件名稱與實際獎勵。\n"+
            string.Join("\n",records.Concat(comparisons))+"\n"+source.Detail };
    }

    private void LoadLandTreasures(AtlasTables t)
    {
        rainbowTreasureEvent=null;
        rainbowTreasureMaps=[];
        rainbowEntrances=[];
        rainbowPools.Clear();
        var routes=new List<(AtlasKey Key,AtlasSource Route)>();
        var treasures=new Dictionary<int,TreasureSource>();
        var issues=new List<string>();
        var number=t.Number;
        var eventGroups=ReadLandSettings(t,LandEventGroupTable,"陸地事件組");
        var seasons=ReadLandSettings(t,LandMapSeasonTable,"陸地季節配置");
        var seeds=ReadLandSettings(t,LandEventSeedTable,"陸地事件種子");
        try
        {
            var entrances=t.Rows(4104808).SelectMany(port=>t.Values(port,38).Where(id=>id>0)
                .Select(id=>(Map:id,Port:number(port,0)))).ToLookup(x=>x.Map,x=>x.Port);
            var targets=t.Rows(3579908).ToDictionary(row=>number(row,0));
            foreach (int map in t.Rows(3211356))
            {
                int mapId=number(map,0);
                string place=t.Caption(map,5)+t.Caption(map,6);
                int[] ids=t.Values(map,14).Concat(t.Values(map,15)).Where(id=>id>0).ToArray();
                int treasureTargets=ids.Count(id=>targets.TryGetValue(id,out int row) && number(row,1)==3);
                string? cell=treasureTargets==1 && t.Strings(map,11) is [var grid] ? grid : null;
                int eventId=cell!=null ? number(map,12) : 0;
                bool exactGrid=mapId>0 && eventId>0 && cell!=null && IsLandGrid(cell) && ids.All(targets.ContainsKey);
                foreach (int id in ids)
                {
                    if (!targets.TryGetValue(id,out int row))
                    {
                        issues.Add($"陸地圖 #{mapId} 缺少目標 #{id}");
                        continue;
                    }
                    int type=number(row,1);
                    if (type is not (1 or 3)) continue;
                    var key=new AtlasKey(type==1?AtlasKind.Discovery:AtlasKind.Treasure,number(row,2));
                    string tools=string.Join("、",t.Strings(row,6).Where(k=>k is not ("0" or ""))
                        .Select(k=>t.Names.GetValueOrDefault(k,k)));
                    string conditions=$"地圖等級欄 {number(map,8)}，探索等級欄 {number(map,9)}，線索欄 {t.Flag(row,5)}";
                    string gridText=type==3 && cell!=null ? $"陸地圖格 {cell}，尋寶事件 #{eventId}" : "";
                    string requirements=string.Join("　",new[]{gridText,conditions,tools}.Where(text=>text!=""));
                    foreach (int port in entrances[mapId].Distinct().DefaultIfEmpty())
                        routes.Add((key,new("陸地探索",$"{place} LandExploreMap #{mapId}／目標 #{id}",requirements,Port:port)));

                    // 地圖格與尋寶事件已對應到單一寶物，季節池關係另外按設定鍵核對。
                    if (key.Kind!=AtlasKind.Treasure || !exactGrid || !Entries.TryGetValue(key,out var entry)) continue;
                    int group=number(row,3);
                    string eventGroup=group>0 ? $"　目標事件組 #{group}" : "";
                    string title=entry.Name.Length>0 ? entry.Name : $"寶物 #{entry.Id}";
                    var (rule,detail)=LandEventDetails(t,eventGroups,eventId);
                    string seasonal=LandSeasonDetails(t,seasons,seeds,map,eventId);
                    string sourceDetail=string.Join("\n",new[]{$"{place}　地圖 #{mapId}　{requirements}{eventGroup}",detail,seasonal}
                        .Where(s=>s.Length>0));
                    var source=new TreasureSource("陸地尋寶",id,title,rule,sourceDetail,entry.Id);
                    if (!treasures.TryAdd(id,source)) throw new InvalidDataException($"陸地尋寶目標 #{id} 重複。");
                }
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidDataException)
        {
            Issues.Add($"陸地尋寶拒讀，保留其他來源（{ex.GetType().Name}）。");
            return;
        }
        Issues.AddRange(issues);
        foreach (var (key,route) in routes) Source(key,route);
        TreasureSources.AddRange(treasures.Values);
        LoadCommonLandDig(t,eventGroups);
        LoadRainbowTreasure(t,eventGroups,seasons,seeds);
    }

    private void LoadRainbowTreasure(AtlasTables t,Dictionary<int,int> eventGroups,
        Dictionary<int,int> seasons,Dictionary<int,int> seeds)
    {
        if (!eventGroups.TryGetValue(RainbowEventId,out int row)) return;
        try
        {
            // 同版陸地事件文字以此鍵對應「彩虹寶藏」，黃金與找到寶藏有不同分支。
            if (t.Text(row,2)!=RainbowTitleKey || t.Text(row,5)!=RainbowGraph) return;
            var entrances=t.Rows(4104808).SelectMany(port=>t.Values(port,38).Where(id=>id>0)
                .Select(id=>(Map:id,Port:t.Number(port,0)))).Where(e=>e.Port>0).ToLookup(e=>e.Map,e=>e.Port);
            var locations=new SortedDictionary<int,string>();
            var namedPools=new Dictionary<(int Map,int Seed),int[]>();
            bool separateHut=false;
            foreach (int map in t.Rows(3211356))
            {
                int mapId=t.Number(map,0);
                if (mapId<=0) continue;
                var pools=new List<string>();
                int[] configured=t.Values(map,4);
                foreach (int seasonId in configured.Where(id=>id>0).Distinct().Order())
                {
                    if (!seasons.TryGetValue(seasonId,out int season)) continue;
                    var matched=new Dictionary<(int Terrain,int Seed),int[]>();
                    var memberships=LandPoolMemberships(t,seeds,season,RainbowEventId,out bool known,matched);
                    if (known && memberships.Count>0)
                    {
                        pools.Add($"季節配置 #{seasonId}　{string.Join("　",memberships)}");
                        if (entrances[mapId].Any(WorldPorts.Locations.ContainsKey))
                            foreach (var (key,ids) in matched) namedPools[(mapId,key.Seed)]=ids;
                        if (mapId==129 && seasonId==12901 && entrances[mapId].Contains(129) &&
                            matched.TryGetValue((1,1290101),out var plains) && !plains.Contains(21111))
                        {
                            var huts=new Dictionary<(int Terrain,int Seed),int[]>();
                            LandPoolMemberships(t,seeds,season,21111,out bool complete,huts);
                            separateHut=complete && huts.TryGetValue((4,1290104),out var hills) && !hills.Contains(RainbowEventId);
                        }
                    }
                }
                if (pools.Count==0) continue;
                string place=t.Caption(map,5)+t.Caption(map,6);
                string[] ports=entrances[mapId].Distinct().Order().Select(id=>$"{WorldPorts.Name(id)} #{id}").ToArray();
                string entrance=ports.Length>0?"入口 "+string.Join("、",ports):"入口未核對";
                string summary=configured.Length>1 && configured.All(id=>id==configured[0])
                    ? $"{configured.Length} 欄都引用 #{configured[0]}"
                    : $"配置共 {configured.Where(id=>id>0).Distinct().Count()} 種";
                locations.Add(mapId,$"地圖 #{mapId}　{place}　{entrance}　{summary}\n"+string.Join("\n",pools));
            }
            if (locations.Count==0) return;
            var (rule,detail)=LandEventDetails(t,eventGroups,RainbowEventId);
            rainbowTreasureEvent=new("陸地事件",RainbowEventId,"彩虹寶藏",rule,
                detail+"\n隨機事件池　固定格未核對。刷新週期未核對。本次取得未核對。\n"+string.Join("\n",locations.Values));
            rainbowTreasureMaps=locations.Keys.ToArray();
            rainbowEntrances=rainbowTreasureMaps.SelectMany(id=>entrances[id]).Distinct().Order()
                .Where(WorldPorts.Locations.ContainsKey).Select(id=>WorldPorts.Name(id)).ToArray();
            // 陸地事件另有繁中表。數字字串也是文字鍵，不是事件編號或一般物品名稱。
            var titles=t.Rows(LandTraditionalTextTable).ToLookup(r=>t.Text(r,0),r=>t.Text(r,1));
            string Name(int id)
            {
                if (eventGroups.TryGetValue(id,out int group) &&
                    titles[t.Text(group,2)].Distinct().ToArray() is [{Length:>0} title]) return title;
                return "名稱未核對";
            }
            foreach (var ((map,seed),ids) in namedPools)
            {
                string ports=string.Join("、",entrances[map].Distinct().Order().Where(WorldPorts.Locations.ContainsKey)
                    .Select(id=>$"{WorldPorts.Name(id)} #{id}"));
                rainbowPools.Add((map,ports,seed,ids.Distinct().Select(id=>(id,Name(id))).ToArray()));
            }
            // 里斯本同一次探險可遇到不同地形的問號。實測只看到了名稱，編號依配置對照。
            if (separateHut && Name(21111)=="林中小屋")
                rainbowTreasureEvent=rainbowTreasureEvent with {Detail=
                    "里斯本實測　高山問號「林中小屋」取得三種貨品，兩日後重訪未再觸發。"+
                    "同版地形 #4、種子 #1290104 與彩虹寶藏屬不同事件池。\n"+rainbowTreasureEvent.Detail};
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidDataException)
        {
            Issues.Add($"彩虹寶藏事件池拒讀，保留其他陸地來源（{ex.GetType().Name}）。");
        }
    }

    private Dictionary<int,int> ReadLandSettings(AtlasTables t,int table,string label)
    {
        try { return t.Rows(table).ToDictionary(r=>t.Number(r,0)); }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidDataException)
        {
            Issues.Add($"{label}拒讀，保留其他陸地來源（{ex.GetType().Name}）。");
            return new();
        }
    }

    private void LoadCommonLandDig(AtlasTables t,Dictionary<int,int> eventGroups)
    {
        try
        {
            var events=eventGroups.Where(pair=>pair.Key>0 && t.Text(pair.Value,5)==CommonDigGraph).ToArray();
            if (events.Length!=1) return;
            int id=events[0].Key;
            var (rule,detail)=LandEventDetails(t,eventGroups,id);
            TreasureSources.Add(new("陸地事件",id,$"普通挖掘 #{id}",rule,detail+"\n生成點未核對。寶物關聯未核對。"));
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidDataException)
        {
            Issues.Add($"普通挖掘事件拒讀，保留其他陸地來源（{ex.GetType().Name}）。");
        }
    }

    private static (string Rule,string Detail) LandEventDetails(AtlasTables t,Dictionary<int,int> eventGroups,int id)
    {
        if (!eventGroups.TryGetValue(id,out int row)) return ("未核對","");
        try
        {
            int repeat=t.Number(row,9);
            // Build 12609440 的 LandEventRepeatState 為 Repeat、SingleInArchive、ConfigByGraph。
            string rule=repeat switch {0=>"可重複",1=>"單局一次",2=>"依事件判定",_=>"未核對"};
            var lines=new List<string>{$"事件組 #{id}　觸發率設定 {t.Number(row,8)}　重複規則 {rule}"};
            string graph=t.Text(row,5);
            if (graph is not ("" or "0")) lines.Add($"事件圖 {Path.GetFileName(graph)}");
            foreach (var (column,label) in new[]{(3,"基本生成條件"),(4,"特殊生成條件")})
            {
                string conditions=string.Join("、",t.Strings(row,column).Where(k=>k is not ("" or "0" or "NoCondition")));
                if (conditions.Length>0) lines.Add($"{label} {conditions}");
            }
            return (rule,string.Join("　",lines));
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidDataException)
        {
            return ("未核對",$"事件組 #{id} 設定拒讀。");
        }
    }

    private static string LandSeasonDetails(AtlasTables t,Dictionary<int,int> seasons,Dictionary<int,int> seeds,int map,int eventId)
    {
        if (seasons.Count==0) return "";
        try
        {
            // Map.MapResource 是實際 MapSeason ID。Map.Season 是另一組欄位。
            int[] seasonIds=t.Values(map,4).Where(id=>id>0).Distinct().ToArray();
            var details=new List<string>();
            foreach (int id in seasonIds)
            {
                if (!seasons.TryGetValue(id,out int season))
                { details.Add($"季節配置 #{id} 未核對"); continue; }
                var memberships=LandPoolMemberships(t,seeds,season,eventId,out bool poolKnown);
                if (memberships.Count==0) memberships.Add(poolKnown?"隨機池未列入此事件":"隨機池未核對");
                if (t.Values(season,4).Contains(eventId)) memberships.Add("即時事件引用");
                int[] special=t.Values(season,5);
                string[] cells=t.Strings(season,6);
                if (special.Contains(eventId))
                {
                    string[] matches=special.Length==cells.Length?cells.Where((cell,i)=>special[i]==eventId).ToArray():[];
                    memberships.Add(matches.Length>0 && matches.All(IsLandGrid)?
                        "特殊事件格 "+string.Join("、",matches):"特殊事件格未核對");
                }
                details.Add($"季節配置 #{id}　{string.Join("　",memberships)}");
            }
            return string.Join("\n",details);
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException or InvalidDataException)
        {
            return "陸地季節配置或種子拒讀。";
        }
    }

    private static List<string> LandPoolMemberships(AtlasTables t,Dictionary<int,int> seeds,int season,int eventId,out bool known,
        Dictionary<(int Terrain,int Seed),int[]>? matched=null)
    {
        int[] terrain=t.Values(season,2),seedIds=t.Values(season,3);
        known=terrain.Length==seedIds.Length;
        var memberships=new List<string>();
        if (!known) return memberships;
        for (int index=0;index<terrain.Length;index++)
        {
            int seedId=seedIds[index];
            if (seedId==0) continue;
            if (!seeds.TryGetValue(seedId,out int seed)) { known=false; continue; }
            int[] groups=t.Values(seed,1),weights=t.Values(seed,2);
            if (groups.Length!=weights.Length) { known=false; continue; }
            for (int i=0;i<groups.Length;i++)
                if (groups[i]==eventId && weights[i]>0)
                {
                    string pool="";
                    if (matched!=null)
                    {
                        var ids=groups.Where((id,j)=>id>0 && weights[j]>0).ToArray();
                        pool=$"（同池 {ids.Length} 筆正權重事件）";
                        matched[(terrain[index],seedId)]=ids;
                    }
                    memberships.Add($"地形 #{terrain[index]} 種子 #{seedId} 權重 {weights[i]}{pool}");
                }
        }
        return memberships;
    }

    private static bool IsLandGrid(string cell) => cell.Split('_') is [var column,var line] &&
        int.TryParse(column,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _) &&
        int.TryParse(line,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out _);
}
