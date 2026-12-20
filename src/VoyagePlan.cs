using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed class VoyagePlan
{
    internal (double X,double Z)? Origin { get; }
    internal FleetShip[] Ships { get; }=[];
    internal VoyageWeather? Weather { get; }
    private readonly string resources="水糧未核對";
    private readonly List<string> issues=new();

    internal VoyagePlan(SaveFile file)
    {
        if (WorldPorts.Locations.TryGetValue(file.Port,out var port)) Origin=(port.X,port.Z);
        if (file.Port==0)
        {
            try { var sea=file.ReadAnchorage(); Origin=(sea.X,sea.Z); }
            catch (InvalidDataException ex) { issues.Add(ex.Message); }
            try { Weather=file.ReadWeather(); }
            catch (InvalidDataException ex) { issues.Add(ex.Message); }
        }
        try { Ships=file.ReadFleet(); }
        catch (InvalidDataException ex) { issues.Add(ex.Message); }
        try
        {
            var food=file.ReadVoyageResources();
            resources=$"水糧 {food.Supply:N0}　"+(food.SupplyIssue??$"容量 {food.Capacity:N0}");
        }
        catch (InvalidDataException ex) { issues.Add(ex.Message); }
    }

    internal string Basis(FleetShip? ship)
    {
        string fleet=ship==null ? $"全船隊 {Ships.Length} 艘" :
            $"{ship.Name}　#{ship.Guid}　"+string.Join("　",new[]{16,17,35,36}.Select(id=>
                ShipStat.Names[id]+" "+(ship.Stats.GetValueOrDefault(id)?.Base.ToString()??"未核對")));
        string wind=Weather?.Direction is { } d ? $"本海域風向指向{d}　風力 {Weather.Wind}" : "本海域風向未核對";
        return $"{fleet}\n{resources}　·　{wind}\n缺航路、船隊耗時與每日消耗模型，無法估算抵達日或保證準時。"+
            (issues.Count>0?"\n"+string.Join("\n",issues):"");
    }

    // 與 ChartArea 的世界座標一致，東西環接。只比較直線，不推定可航行或沿途同風。
    private static double East(double x)=>Math.IEEERemainder(x,131072);
    private static double Distance(double x,double z)=>Math.Sqrt(x*x+z*z);

    internal static string Total((double X,double Z)? start,IEnumerable<int> ports)
    {
        if (start is not { } from) return "起點未核對";
        double distance=0;
        foreach (int id in ports)
        {
            var next=WorldPorts.Locations[id];
            distance+=Distance(East(next.X-from.X),next.Z-from.Z);
            from=(next.X,next.Z);
        }
        return $"直線合計 {distance:0.##} 座標單位";
    }

    internal static string Segment((double X,double Z) from,(double X,double Z) to,VoyageWeather? wind)
    {
        double x=East(to.X-from.X),z=to.Z-from.Z;
        var distance=Distance(x,z);
        if (distance==0) return "同一出口座標";
        double projection=x*(wind?.X??0)+z*(wind?.Z??0);
        string bearing=wind?.Direction==null || wind.Wind<=0 ? "風向未核對" :
            projection>0 ? "偏順風" : projection<0 ? "偏逆風" : "側風";
        return $"直線參考 {distance:0.##} 座標單位　{bearing}";
    }

    internal static string Window(CalendarSeason[][] windows,DateOnly? day,int? limit)
    {
        var known=windows.Where(w=>w.Length>0).ToArray();
        if (known.Length==0) return "月份未核對";
        var common=Enumerable.Range(1,12).Where(m=>known.All(w=>w.Any(s=>s.Includes(new(2000,m,1))))).ToArray();
        if (common.Length==0) return "同站沒有共同月份，請分航程核對";
        string summary="提示月份 "+string.Join("、",common)+" 月"+(known.Length<windows.Length?"（部分目標未核對）":"");
        if (day is not { } start) return summary;
        int offset=common.Min(m=>(m-start.Month+12)%12);
        if (offset==0) return summary+"　當月符合提示";
        if (start.Year==9999 && start.Month+offset>12) return summary+"　下次日期未核對";
        var next=new DateOnly(start.Year,start.Month,1).AddMonths(offset);
        return summary+$"　下次 {next:yyyy-MM-dd}"+(next.DayNumber-start.DayNumber>limit?"　超過期限，請另選目標":"");
    }

    internal static IEnumerable<string> Materials(IEnumerable<StorySupply> needs)
    {
        foreach (var same in needs.Where(n=>!n.Completed).GroupBy(n=>(n.Item,n.Container)))
        {
            var key=new AtlasKey(AtlasKind.Item,same.Key.Item);
            string name=DiscoveryCatalog.Current.Atlas.Entries.GetValueOrDefault(key)?.Name??"名稱未核對";
            yield return name+"　"+(same.Count()==1?same.First().Describe():StorySupply.Together(same));
        }
    }

    internal static string Limit(DateOnly? day,int? remaining,int? configured)
    {
        if (!remaining.HasValue) return (configured>0?$"設定 {configured} 日，":"")+"倒數未核對";
        if (remaining==0) return "剩 0 日，請立即核對遊戲結算";
        var date=day is { } start && remaining>=0 && remaining<=DateOnly.MaxValue.DayNumber-start.DayNumber ?
            $"　參考日 {start.AddDays(remaining.Value):yyyy-MM-dd}" : "　日期未核對";
        return $"剩 {remaining} 日"+date;
    }
}
