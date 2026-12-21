using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class SeaTreasureChecks
{
    private static void Check(bool ok,string detail)
    {
        if (!ok) throw new InvalidOperationException("R30.d "+detail);
    }

    internal static void Run(string root)
    {
        var atlas=DiscoveryCatalog.Current.Atlas;
        var rows=atlas.TreasureSources;
        var floating=rows.Where(row=>row.Kind=="海上漂浮物").ToArray();
        var events=rows.Where(row=>row.Kind=="航行事件").ToArray();
        Check(atlas.Loaded && floating.Length==114 && events.Length==10,
            $"同版應有 114 筆漂浮來源與 10 筆航行事件，實際 {floating.Length}、{events.Length}。");
        var common=floating.Single(row=>row.Id==10101);
        string description=common.Detail;
        Check(atlas.Entries.ContainsKey(new(AtlasKind.Treasure,10101)) &&
            common is {Rule:"隨機生成",TreasureId:0} &&
            description.Contains("829330115623124992") && description.Contains("海域 #11") &&
            description.Contains("0.7") && description.Contains("上限 3") && description.Contains("水糧") && description.Contains("21100"),
            "漂浮 #10101 與寶物錯配、截斷區段鍵或遺漏真實生成設定。");
        Check(floating.All(row=>row.TreasureId==0 && row.Detail.Contains("21100")),
            "普通水糧漂浮物被標成寶箱或獎勵漏列。");
        foreach (var (id,option,treasure) in new[]{(7,38,96002),(8,41,96002),(9,50,96001)})
        {
            var row=events.Single(item=>item.Id==id);
            Check(row.Rule=="可重複" && row.TreasureId==treasure && row.Detail.Contains($"選項 #{option}") && row.Detail.Contains($"#{treasure}"),
                $"航行事件 #{id} 的選項、重複設定或寶物關係錯誤。");
        }
        Check(rows.Where(row=>row.Kind is "海上漂浮物" or "航行事件" or "沉船打撈")
            .GroupBy(row=>(row.Kind,row.Id)).All(g=>g.Count()==1),
            "海上來源編號在同一類重複。");
        Check(rows.Any(row=>row is {Kind:"沉船打撈",TreasureId:10093,Rule:"未核對"} &&
            row.Detail.Contains("Reward_Wreck_10093")),"有獎勵依據的沉船打撈未分流。");

        var fixture=new WorldAtlas();
        fixture.Load(new AtlasTables(table=>table switch
        {
            369324=>throw new InvalidDataException("異常漂浮物"),
            2420316=>[1], 1757528=>[2], _=>[]
        },(row,field)=>field==0?row:0,(_,_)=>"",(_,_)=>[],(_,_)=>[],new Dictionary<string,string>(),(_,_)=>0));
        Check(fixture.Loaded && fixture.Entries.ContainsKey(new(AtlasKind.Item,1)) &&
            fixture.TreasureSources.Any(row=>row is {Kind:"航行事件",Id:2}) &&
            fixture.Issues.Any(issue=>issue.Contains("漂浮") && issue.Contains("拒讀")),"漂浮表拒讀影響主 Atlas 或航行事件。");

        var collision=new WorldAtlas();
        var tables=new AtlasTables(table=>table switch {369324=>[1],6899456=>[2,3],_=>[]},
            (row,field)=>(row,field) switch {(1,2)=>BitConverter.SingleToInt32Bits(0.7f),(2,1)=>11,(3,1)=>12,(_,0)=>row,_=>0},
            (_,_)=>"",(_,_)=>[],(_,_)=>[],new Dictionary<string,string>(),(_,_)=>0,
            (row,field)=>(row,field) switch {(1,4) or (3,0)=>8589934607,(2,0)=>4294967311,_=>0});
        collision.Load(tables);
        Check(collision.TreasureSources.Single(row=>row.Kind=="海上漂浮物").Detail.Contains("海域 #12"),
            "64 位海區鍵的低 32 位相同時配對到錯誤海域。");
        var narrow=new WorldAtlas();
        narrow.Load(tables with {Long=null});
        Check(narrow.TreasureSources.Single(row=>row.Kind=="海上漂浮物").Detail.Contains("海域未核對"),
            "缺 64 位資料時以其他欄位補造海域。");
        Console.WriteLine("R30.d 通過漂浮水糧、完整海域鍵、航行獎勵及子來源拒讀。");
        SectionName(root);
        DailyEventSettings(root);
    }

    private static void SectionName(string root)
    {
        var floating=DiscoveryCatalog.Current.Atlas.TreasureSources.Where(row=>row.Kind=="海上漂浮物");
        Check(floating.Single(row=>row.Id==10101).Detail.Contains("東亞西部") &&
            floating.Single(row=>row.Id==10001).Detail.Contains("楚科奇海"),
            "R33.a 漂浮補給缺 SeaSection 原版區段名稱。");
    }

    private static void DailyEventSettings(string root)
    {
        const string daily="列入每日事件檢查";
        var events=DiscoveryCatalog.Current.Atlas.TreasureSources.Where(row=>row.Kind=="航行事件");
        Check(events.Where(row=>row.Detail.Contains(daily)).Select(row=>row.Id).Order().SequenceEqual([5,6,8,9]) &&
            events.Single(row=>row.Id==7).Detail.Contains("未列入日檢設定"),
            "R33.a 每日檢查應只列出同版常數 #5、#6、#8、#9，與可重複事件分開。");
        Check(events.All(row=>row.Detail.Contains("刷新間隔未核對") && row.Detail.Contains("本次拾取未核對")),
            "R33.a 航行事件每日檢查被誤當成刷新週期或拾取。");

        var malformed=new WorldAtlas();
        malformed.Load(new AtlasTables(table=>table switch {1467044=>[1],1757528=>[8],_=>[]},
            (row,field)=>field==0?row:0,
            (row,field)=>(row,field) switch {(1,0)=>"SailingEventDailyCheckUp",(1,1)=>"8|?",_=>""},
            (_,_)=>[],(_,_)=>[],new Dictionary<string,string>(),(_,_)=>0));
        Check(malformed.TreasureSources.Single(row=>row.Kind=="航行事件").Detail.Contains("每日事件檢查設定未核對"),
            "R33.a 日檢設定不完整時仍宣告列入或排除。");
    }
}
