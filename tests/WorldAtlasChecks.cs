using System;
using System.Linq;
using static SailingEra.AtlasKind;

namespace SailingEra;

internal static class WorldAtlasChecks
{
    private static void Check(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException("大地圖驗收失敗，"+message);
    }

    internal static void Index()
    {
        var a=DiscoveryCatalog.Current.Atlas;
        var all=a.Entries;
        int Count(AtlasKind kind) => all.Keys.Count(k=>k.Kind==kind);
        Check(Count(Item)==1267 && Count(Map)==118 && Count(Treasure)==132 &&
            Count(Wreck)==62 && Count(Discovery)==237 && Count(Clue)==442,"六表筆數或物件分界錯誤");
        Check(all.Values.Count(x=>x.Key.Kind==Item && x.Name!="")==1246 &&
            all[new(Item,41015)] is {Name:"",NameKey:"Item_Name_41015"} &&
            all[new(Item,34046)].NameKey=="Item_Name_34000","繁中鍵缺失或被編號覆寫");
        Check(all[new(Map,60101)] is {Name:"地中海藏寶圖",Target:{Kind:Treasure,Id:90101}} &&
            all[new(Map,60102)] is {Name:"地中海藏寶圖",Target:{Kind:Treasure,Id:90102}} &&
            all[new(Map,10171)] is {ClueId:99802,Target:{Kind:Treasure,Id:99801}},"同名或異號錯配");
        Check(all.Values.Where(e=>e.Key.Kind==Treasure && e.ItemId==10180).Select(e=>e.Id).Order()
            .SequenceEqual(new[]{10180,10181,10182,10183,10184,109949,109979,109999}) &&
            all[new(Map,10181)].ClueId==0 && all[new(Map,10181)].ItemId==0 &&
            a.Issues.Any(s=>s.Contains("10181")),"共用物品、缺線索或缺物品被隱藏");
    }

    internal static void Sources()
    {
        var a=DiscoveryCatalog.Current.Atlas;
        AtlasSource[] For(int id,AtlasKind kind=Item) => a.Sources.TryGetValue(new(kind,id),out var routes) ? routes.ToArray() : [];
        Check(For(36005).Any(s=>s is {Port:101,Method:"商店",Amount:1} && s.Requirement=="刷新 Population_40000_T_300") &&
            For(10004).Any(s=>s.Port==101 && s.Requirement=="顯示 Item_Condtion_10004") &&
            For(71031).Any(s=>s.Port==117 && s.Method=="黑市"),"商店、隱藏品與黑市條件混用");
        Check(For(22108).Any(s=>s.Port==101 && s.Method=="交易所") &&
            For(21309).Any(s=>s.Method=="生產" && s.Amount==1 && s.Requirement.Contains("#21116")) &&
            !For(21116).Any(s=>s.Method=="生產" && s.Reference=="Product #1"),"貨品、材料或製成物錯配");
        Check(For(60101).Any(s=>s.Role==306) && !For(60102).Any(s=>s.Role==306) &&
            For(62003,Discovery).Count(s=>s.Method=="閱讀" && s.ViaClue==62003)==2 &&
            For(62003,Discovery).Any(s=>s.Method=="陸地探索" && s.Reference.Contains("雅典")),"人物、藏書或探索來源遺漏");
        Check(For(23118).Any(s=>s is {Owner:{Kind:Treasure,Id:90403},Amount:3,Method:"開箱"}) &&
            For(22316).Any(s=>s is {Owner:{Kind:Treasure,Id:90403},Amount:2}) &&
            For(21301).Any(s=>s is {Owner:{Kind:Wreck,Id:40101},Amount:10}) &&
            a.Related[new(Treasure,90403)].Contains(new(Map,60403)),"獎勵順序或反查錯誤");
        Check(a.Issues.Any(s=>s.Contains("RewordFish_50001")) &&
            !For(80002).Any(s=>s.Reference.Contains("RewordFish_50001")),"錯長的獎勵被視為確定來源");
        Check(For(95101,Treasure).Any(s=>s.Requirement.Contains("0_-6")) &&
            For(100000).Any(s=>s.Method=="船型獎勵" && s.Reference.Contains("#110")),"陸地圖格或船型獎勵遺漏");
        Check(For(60403,Map).Any(s=>s.Method=="酒館線索" && s.ViaClue==90403 && s.Role==0) &&
            For(60101,Map).Any(s=>s.Role==306) && For(90403,Treasure).Any(s=>s.Method=="藏寶圖" && s.Reference.Contains("60403")) &&
            For(10180).Count(s=>s.Method=="寶物關聯")==8,"圖、目標及物品無法逐層反查");
        Check(a.Entries[new(Map,5300701)].Name!=a.Entries[new(Clue,61001)].Name,"目標衝突仍沿用無關線索的名稱");
        Check(a.Entries[new(Treasure,94101)].Detail.Contains("打撈沉船") && !a.Points.ContainsKey(new(Treasure,94101)) &&
            For(94101,Treasure).All(s=>s.Owner?.Kind!=Wreck),"沉船寶箱缺文字途徑或錯借同尾碼位置");
        Check(a.Entries.Values.Where(e=>e.Key.Kind==Treasure).All(e=>For(e.Id,Treasure).Length>0 || e.Detail!=""),
            "寶物缺少來源及原始說明");
    }

    internal static void Positions()
    {
        var a=DiscoveryCatalog.Current.Atlas;
        Check(a.Points.Count==118 && a.Points.Keys.Count(k=>k.Kind==Treasure)==67 &&
            a.Points.Keys.Count(k=>k.Kind==Wreck)==49 && a.Points.Keys.Count(k=>k.Kind==Discovery)==2,"固定座標分母或物件分類錯誤");
        Check(a.Points[new(Treasure,90403)] is {Row:90403,X:23459,Z:9213,Column:695,Line:184} &&
            a.Points[new(Treasure,10183)] is { X:<-29151f,Z:0,Line:256 } &&
            a.Points[new(Wreck,40101)].Z==15473,"座標軸、負數、零或換算有誤");
        Check(!a.Points.ContainsKey(new(Item,90403)) && !a.Points.ContainsKey(new(Discovery,61002)) &&
            !a.Points.ContainsKey(new(Treasure,95101)) && a.Issues.Any(s=>s.Contains("55552")) &&
            a.Sources[new(Treasure,95101)].Any(s=>s.Method=="陸地探索"),"錯層或孤鍵被畫成大地圖點位");
        Check(a.Entries.Values.Where(e=>e.Key.Kind==Map).All(e=>e.Target is {} k && a.Points.ContainsKey(k)),
            "有地圖未按目標查到點位");
        foreach (var g in a.Entries.Values.GroupBy(e=>e.Key.Kind))
            Console.WriteLine($"R04 {g.Key} {g.Count()} 命名 {g.Count(e=>e.Name.Length>0)}，"+
                string.Join("、",g.GroupBy(e=>a.Evidence(e.Key)).Select(l=>$"{l.Key} {l.Count()}")));
        Console.WriteLine($"R04.a–c 通過六表、來源、118 個海圖點位與負值對照，診斷 {a.Issues.Count} 筆。");
    }

    internal static void Anomalies()
    {
        // 小型合成表，與同版固定樣本分開。有效點與動態列共用目標。
        AtlasTables Fixture(bool duplicate) => new(
            root=>root switch { 38033624=>[10],1786716=>[11,12],38050980=>[13],
                4260252 when duplicate=>[20,20],_=>[] },
            (r,i)=>(r,i) switch { (11 or 12,1)=>3,(11 or 12,2)=>10,(13,1)=>3,(13,2)=>99,(_,0)=>r,_=>0 },
            (_,_)=>"",(_,i)=>i==5?[0,0]:[],(r,i)=>r==10 && i==6?["missing_reward"]:[],
            new System.Collections.Generic.Dictionary<string,string>(),(r,_)=>r==12?(byte)1:(byte)0);
        var fixture=Fixture(false);
        var repeated=new WorldAtlas();
        repeated.Load(fixture with {Rows=root=>root==2420316?[21]:root==5017592?[30]:[],
            Text=(r,i)=>r==30?"Twice":"", Values=(_,i)=>i switch {3=>[2,2],4=>[21,21],6=>[1,1],_=>[]}});
        Check(repeated.Sources[new(Item,21)].Distinct().Count()==2,"同鍵同數獎勵丟失原始列序");
        var conflict=new WorldAtlas();
        conflict.Load(fixture with {Rows=root=>root==2420316?[21,21]:[]});
        Check(!conflict.Entries.ContainsKey(new(Item,21)) && conflict.Issues.Any(x=>x.Contains("21")),"重複定義漏診斷或被用於關聯");
        var a=new WorldAtlas();
        a.Load(fixture);
        Check(a.Points.Count==0 && a.Issues.Any(s=>s.Contains("missing_reward")),"動態衝突未停用或遺漏反向孤鍵");
        Check(a.PositionNotes[new(Treasure,10)].Contains("#11") && a.PositionNotes[new(Treasure,10)].Contains("#12"),
            "停用後遺失位置候選");
        Check(a.Entries[new(Map,13)].Target==new AtlasKey(Treasure,99) && !a.Related.ContainsKey(new(Treasure,99)),
            "孤立目標未保留原始鍵或被當成有效連結");
        var bad=new WorldAtlas();
        bad.Load(Fixture(true));
        Check(bad.Issues.Any(s=>s.Contains("拒讀")) && bad.Entries.Count==0,"結構異常不能破壞既有文字或發佈半份索引");
    }
}
