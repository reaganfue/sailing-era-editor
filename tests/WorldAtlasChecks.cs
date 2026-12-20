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
        Check(Count(物品)==1267 && Count(藏寶圖)==118 && Count(寶物)==132 &&
            Count(沉船)==62 && Count(發現物)==237 && Count(線索)==442,"六表筆數或物件分界錯誤");
        Check(all.Values.Count(x=>x.Key.Kind==物品 && x.Name!="")==1246 &&
            all[new(物品,41015)] is {Name:"",NameKey:"Item_Name_41015"} &&
            all[new(物品,34046)].NameKey=="Item_Name_34000","繁中鍵缺失或被編號覆寫");
        Check(all[new(藏寶圖,60101)] is {Name:"地中海藏寶圖",Target:{Kind:寶物,Id:90101}} &&
            all[new(藏寶圖,60102)] is {Name:"地中海藏寶圖",Target:{Kind:寶物,Id:90102}} &&
            all[new(藏寶圖,10171)] is {ClueId:99802,Target:{Kind:寶物,Id:99801}},"同名或異號錯配");
        Check(all.Values.Where(e=>e.Key.Kind==寶物 && e.ItemId==10180).Select(e=>e.Id).Order()
            .SequenceEqual(new[]{10180,10181,10182,10183,10184,109949,109979,109999}) &&
            all[new(藏寶圖,10181)].ClueId==0 && all[new(藏寶圖,10181)].ItemId==0 &&
            a.Issues.Any(s=>s.Contains("10181")),"共用物品、缺線索或缺物品被隱藏");
    }

    internal static void Sources()
    {
        var a=DiscoveryCatalog.Current.Atlas;
        AtlasSource[] For(int id,AtlasKind kind=物品) => a.Sources.TryGetValue(new(kind,id),out var routes) ? routes.ToArray() : [];
        Check(For(36005).Any(s=>s is {Port:101,Method:"商店",Amount:1} && s.Requirement=="刷新 Population_40000_T_300") &&
            For(10004).Any(s=>s.Port==101 && s.Requirement=="顯示 Item_Condtion_10004") &&
            For(71031).Any(s=>s.Port==117 && s.Method=="黑市"),"商店、隱藏品與黑市條件混用");
        Check(For(22108).Any(s=>s.Port==101 && s.Method=="交易所") &&
            For(21309).Any(s=>s.Method=="生產" && s.Amount==1 && s.Requirement.Contains("#21116")) &&
            !For(21116).Any(s=>s.Method=="生產" && s.Reference=="Product #1"),"貨品、材料或製成物錯配");
        Check(For(60101).Any(s=>s.Role==306) && !For(60102).Any(s=>s.Role==306) &&
            For(62003,發現物).Count(s=>s.Method=="閱讀")==2 &&
            For(62003,發現物).Any(s=>s.Method=="陸地探索" && s.Reference.Contains("雅典")),"人物、藏書或探索來源遺漏");
        Check(For(23118).Any(s=>s is {Owner:{Kind:寶物,Id:90403},Amount:3,Method:"開箱"}) &&
            For(22316).Any(s=>s is {Owner:{Kind:寶物,Id:90403},Amount:2}) &&
            For(21301).Any(s=>s is {Owner:{Kind:沉船,Id:40101},Amount:10}) &&
            a.Related[new(寶物,90403)].Contains(new(藏寶圖,60403)),"獎勵順序或反查錯誤");
        Check(a.Issues.Any(s=>s.Contains("RewordFish_50001")) &&
            !For(80002).Any(s=>s.Reference.Contains("RewordFish_50001")),"錯長的獎勵被視為確定來源");
    }

    internal static void Positions()
    {
        var a=DiscoveryCatalog.Current.Atlas;
        Check(a.Points.Count==118 && a.Points.Keys.Count(k=>k.Kind==寶物)==67 &&
            a.Points.Keys.Count(k=>k.Kind==沉船)==49 && a.Points.Keys.Count(k=>k.Kind==發現物)==2,"固定座標分母或物件分類錯誤");
        Check(a.Points[new(寶物,90403)] is {Row:90403,X:23459,Z:9213,Column:695,Line:184} &&
            a.Points[new(寶物,10183)] is { X:<-29151f,Z:0,Line:256 } &&
            a.Points[new(沉船,40101)].Z==15473,"座標軸、負數、零或換算有誤");
        Check(!a.Points.ContainsKey(new(物品,90403)) && !a.Points.ContainsKey(new(發現物,61002)) &&
            !a.Points.ContainsKey(new(寶物,95101)) && a.Issues.Any(s=>s.Contains("55552")) &&
            a.Sources[new(寶物,95101)].Any(s=>s.Method=="陸地探索"),"錯層或孤鍵被畫成大地圖點位");
        Check(a.Entries.Values.Where(e=>e.Key.Kind==藏寶圖).All(e=>e.Target is {} k && a.Points.ContainsKey(k)),
            "有地圖未按目標查到點位");
    }
}
