using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Controls;

namespace SailingEra;

internal static class TreasureArtChecks
{
    private static void Check(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException("R30.b "+message);
    }

    internal static void Run(string root)
    {
        var atlas=DiscoveryCatalog.Current.Atlas;
        Check(atlas.Loaded,"需要相符 Build 的本機寶物目錄。");
        var show=typeof(BridgeWindow).GetMethod("TreasureIllustration",BindingFlags.NonPublic|BindingFlags.Static);
        Check(show!=null,"選取寶物沒有圖片及說明區。");

        StackPanel? Card(AtlasKind kind,int id,int level=2,Func<string,Stream?>? fetch=null) =>
            (StackPanel?)show!.Invoke(null,[atlas,atlas.Entries[new(kind,id)],level,fetch]);
        string Text(StackPanel card) => string.Join("\n",card.Children.OfType<TextBlock>().Select(x=>x.Text));

        var diu=Card(AtlasKind.Treasure,10178,fetch:_=>null);
        var keys=atlas.Entries.Values.Where(e=>e.Key.Kind==AtlasKind.Treasure)
            .Select(e=>atlas.Entries.TryGetValue(new(AtlasKind.Item,e.ItemId),out var item)?item.IconKey:"")
            .Where(k=>k!="").ToArray();
        Check(keys.Length==131 && keys.Distinct().Count()==6,"寶物圖示鍵覆蓋率不符。");
        var loader=typeof(BridgeWindow).GetMethod("TreasureIcon",BindingFlags.NonPublic|BindingFlags.Static);
        Check(loader!=null,"原版圖示鍵未接到圖片顯示。");
        string key=atlas.Entries[new(AtlasKind.Item,10178)].IconKey;
        Check(key=="Assets/AssetsPackage/Img/Role/equip/icon_equip_treasure04.png","第烏原版圖示鍵不符。");
        Image? Load(string name,Func<string,Stream?> fetch)=>(Image?)loader!.Invoke(null,[name,fetch]);
        // 原安裝的獨立 PNG 僅供測試注入，產品不使用替代圖片。
        Check(Game.Build(out var path)==Game.Supported && path!=null,"缺同版原安裝。");
        using var png=File.OpenRead(Path.Combine(path!,"StreamingAssets","SaveDataIcon.png"));
        var icon=Load(key,k=>k==key?png:null);
        Check(icon?.Source is {Width:>0} && !png.CanRead,"按原始鍵顯示及釋放 PNG 失敗。");
        var sample=Card(AtlasKind.Treasure,10178,fetch:k=>k==key?
            File.OpenRead(Path.Combine(path!,"StreamingAssets","SaveDataIcon.png")):null);
        Check(sample?.Children.OfType<Image>().SingleOrDefault() is {Source.Width:>0} shown &&
            Equals(shown.ToolTip,key) && !Text(sample).Contains("本機原圖未取得"),"給定原鍵可讀圖流時，卡片仍顯示缺圖。");
        var installed=Card(AtlasKind.Treasure,10178)!;
        Check(installed.Children.OfType<Image>().SingleOrDefault() is { } actual?
            Equals(actual.ToolTip,key) && !Text(installed).Contains("本機原圖未取得"):
            Text(installed).Contains("本機原圖未取得"),"本機原圖與顯示狀態不符。");
        Check(Load(key,_=>null)==null && Load(key,_=>new MemoryStream([1,2,3]))==null &&
            Load("../test.png",_=>throw new InvalidOperationException("不得跨目錄"))==null,
            "缺檔、壞檔或跨目錄圖示不應顯示。");
        Check(diu!=null && Text(diu).Contains("原版圖示鍵"),"缺原版物品的圖示鍵與可用狀態。");
        Check(diu!=null && Text(diu).Contains("看起來很破舊的木箱，實際上卻異常堅固") &&
            Text(diu).Contains("物品 #10178") && Text(diu).Contains("本機原圖") &&
            !diu.Children.OfType<Image>().Any(),"第烏木箱缺原文、來源或原圖狀態，或顯示了未核對的代圖。");
        var hangzhou=Card(AtlasKind.Treasure,10179);
        Check(hangzhou!=null && Text(hangzhou).Contains("物品 #10179") && !Text(hangzhou).Contains("物品 #10178"),
            "同名的木箱使用了第烏物品的編號。");
        var withoutText=Card(AtlasKind.Treasure,99801);
        Check(withoutText!=null && Text(withoutText).Contains("物品 #99801") && Text(withoutText).Contains("繁中說明未核對"),
            "缺說明時未保留正確物品，或借用了不同類型的文字。");
        Check(Card(AtlasKind.Item,10178)==null && Card(AtlasKind.Clue,10178)==null &&
            Card(AtlasKind.Treasure,10178,1)==null && Card(AtlasKind.Treasure,10178,0)==null,
            "異類同號或較低劇透層仍顯示寶物說明。");
        Console.WriteLine("R30.b 繁中說明、原圖鍵、測試圖流、缺圖、同名異號及劇透層通過。第烏本機原圖"+
            (installed.Children.OfType<Image>().Any()?"可讀。":"未取得。"));
    }
}
