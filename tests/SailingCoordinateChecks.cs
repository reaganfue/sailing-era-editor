using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

internal static class SailingCoordinateChecks
{
    internal static void Run(string root)
    {
        Coordinates();
        TreasureCoordinates();
    }

    private static void TreasureCoordinates()
    {
        var frame=new StoryFrame(Game.Supported,Guid.NewGuid(),1,153,5,null,0,null,null,null,
            [new(53090,1,null,[new(5309001,1,0,false,true)],[]),new(50101,1,null,[new(5010101,1,0,false,true)],[])],
            [],[],[],[new(10178,true,0)]);
        var catalog=new WorldCatalog(frame);
        var quest=catalog.QuestStep(new("任務",53090),new("目標",5309001),0);
        var atlas=DiscoveryCatalog.Current.Atlas;
        var card=typeof(BridgeWindow).GetMethod("AtlasCard",BindingFlags.NonPublic|BindingFlags.Static)!;
        string CardText(AtlasKind kind,int id,bool chart)
        {
            var entry=atlas.Entries[new(kind,id)];
            var readings=new Lazy<DiscoveryEntry[]>(()=>[]);
            Action<AtlasKey,bool> open=(_,_)=>{};
            var element=(FrameworkElement)card.Invoke(null,[atlas,entry,catalog,readings,2,chart,open])!;
            return string.Join("\n",Texts(element));
        }

        static IEnumerable<string> Texts(DependencyObject element)
        {
            if (element is TextBlock text) yield return text.Text;
            foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>())
                foreach (var value in Texts(child)) yield return value;
        }

        const string expected="E70,N26";
        var chart=CardText(AtlasKind.Treasure,10178,true);
        var treasure=CardText(AtlasKind.Treasure,10178,false);
        var map=CardText(AtlasKind.Map,10178,false);
        if (!quest.Position.Contains(expected) || !chart.Contains(expected) || !treasure.Contains(expected) || !map.Contains(expected))
            throw new InvalidOperationException($"R29.b 第烏尋寶預期各處顯示 {expected}，任務實際「{quest.Position}」；"+
                $"海圖、寶物、藏寶圖出現預期值＝{chart.Contains(expected)}、{treasure.Contains(expected)}、{map.Contains(expected)}。");
        if (!quest.Position.Contains("25465.2") || !quest.Position.Contains("9410.8") || !quest.Position.Contains("710，182"))
            throw new InvalidOperationException("R29.b 原始世界座標或海圖格遺失。");

        var missing=CardText(AtlasKind.Treasure,94101,false);
        var unresolved=catalog.QuestStep(new("任務",50101),new("目標",5010101),2);
        if (!missing.Contains("無固定海圖座標") || missing.Contains("航行座標") || unresolved.Point!=null || unresolved.Position!="")
            throw new InvalidOperationException("R29.b 缺點或未分辨的共同目標不應顯示航行座標。");
        Console.WriteLine("R29.b 第烏任務、海圖、寶物和藏寶圖座標相符，並保留定位依據。");
    }

    private static void Coordinates()
    {
        void Check(double x,double z,string expected)
        {
            var actual=SailingCoordinates.Format(x,z);
            if (actual!=expected)
                throw new InvalidOperationException($"R29.a ({x:R}, {z:R}) 預期「{expected}」，實際「{actual}」。");
        }

        var lisbon=WorldPorts.Locations[129];
        Check(lisbon.X,lisbon.Z,"W10,N38");
        Check(364,-728,"E1,S2");
        Check(36409,0,"E100,N0");
        Check(910.22222900390625,-910.22222900390625,"E2,S2");
        Check(0,-0d,"E0,N0");
        Check(-180,180,"W0,N0");
        Check(-182.0444488525390625,182.0444488525390625,"W1,N1");
        Check(-65536,32768,"W180,N90");
        Check(65536,-32768,"E180,S90");
        Check(65537,0,"");
        Check(0,-32769,"");
        Check(double.NaN,0,"");
        Check(0,double.PositiveInfinity,"");
        Console.WriteLine("R29.a 航行座標通過里斯本、一至三位、零、進位、地圖界線及無效位置。");
    }
}
