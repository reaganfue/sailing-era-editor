using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace SailingEra;

// Build 12609440 的 Port.portType 與 facilityType。地點定義和當局已開放的設施分開。
internal static class WorldPorts
{
    private static readonly string[] FacilityNames = { "無港口設施","碼頭","酒館","交易所","行政設施",
        "驛站","造船廠","圖書館","商業行會","黑市","府邸","皇宮","商店","宗教設施","商會","議事廳","工坊" };
    // 以 Port.exitId 查 MapTiles 的出港點，再與海域多邊形及 SeaArea 設定交叉定位。
    // 出港海域未必等於港口分區。登陸點共用位置文字，僅可採用各自的出港點。
    internal sealed record Place(int Id, string Name, int Kind, int Region, int EnterDistance,
        int[] Facilities, string Coordinates, string Pub, int Sea, float X, float Z)
    {
        public override string ToString() => $"{Name}　#{Id} · {Category(Kind)}";
    }
    internal static readonly IReadOnlyDictionary<int,Place> Locations = Load();
    internal static readonly IReadOnlyList<int> Ids = Locations.Keys.Order().ToArray();
    internal static string Category(int kind) => kind switch
    {
        1 => "商港", 2 => "補給港", 3 => "登陸點", _ => "未辨識"
    };
    internal static string Name(int id) => Locations.TryGetValue(id, out var p) ? p.Name : Game.Port(id);
    internal static int Kind(int id) => Locations.TryGetValue(id, out var p) ? p.Kind : 0;
    internal static string Purpose(int id) => Kind(id) switch
    {
        1 => "商港可補給、交易與拜訪酒館，實際開放設施依遊戲進度而定。",
        2 => "補給港只有碼頭，供航程補給，沒有交易所或酒館。",
        3 => "登陸點供上岸探險，沒有港口設施。",
        _ => "未核對地點用途。"
    };
    internal static string Facility(Place p,int kind)=>kind==2 ? p.Pub : FacilityNames[kind];
    internal static string Facilities(int id) => Locations.TryGetValue(id, out var p)
        ? string.Join("、", p.Facilities.Select(n => Facility(p,n))) : "設施未核對";

    private static Dictionary<int, Place> Load()
    {
        var places = new Dictionary<int, Place>();
        using var input = new StreamReader(typeof(WorldPorts).Assembly.GetManifestResourceStream("WorldPorts.tsv")!);
        while (input.ReadLine() is string line)
        {
            string[] r = line.Split('\t');
            if (r.Length != 11) throw new InvalidDataException("地點表欄位不符。");
            var place = new Place(int.Parse(r[0]), r[1], int.Parse(r[2]), int.Parse(r[3]), int.Parse(r[4]),
                r[5].Split(',').Select(int.Parse).ToArray(), r[6], r[7], int.Parse(r[8]),
                float.Parse(r[9], CultureInfo.InvariantCulture), float.Parse(r[10], CultureInfo.InvariantCulture));
            if (place.Sea is < 1 or > 16 || !float.IsFinite(place.X) || !float.IsFinite(place.Z)
                || place.Kind is < 1 or > 3 || place.Facilities.Any(n => n < 0 || n >= FacilityNames.Length)
                || place.Kind == 1 && (!place.Facilities.Contains(3) || place.Pub == "-")
                || place.Kind == 2 && place.Facilities is not [1]
                || place.Kind == 3 && place.Facilities is not [0] || !places.TryAdd(place.Id, place))
                throw new InvalidDataException("地點類型或設施不符。");
        }
        return places;
    }
}
