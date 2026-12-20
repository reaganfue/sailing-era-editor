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
}
