using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed partial class WorldLocations
{
    internal Dictionary<int,int[]> PortEvents { get; }=new();
    internal Dictionary<int,List<string>> Facilities { get; }=new();
    internal Dictionary<int,List<string>> FacilityEntrances { get; }=new();
    internal Dictionary<int,List<string>> FacilityExits { get; }=new();
    internal string? Error { get; private set; }="未讀取地點設定";
    internal static string Keys(IEnumerable<int> ids)=>string.Join("、",ids.Where(id=>id>0).Select(id=>"#"+id));

    internal void Load(AtlasTables t)
    {
        LoadPeople(t);
        try
        {
            foreach (int row in t.Rows(4104808))
                PortEvents.Add(t.Number(row,0),t.Values(row,33));
            foreach (int row in t.Rows(4260252))
            {
                int port=t.Number(row,5),id=t.Number(row,0);
                if (!WorldPorts.Locations.TryGetValue(port,out var place) ||
                    !place.Facilities.Contains(t.Number(row,6))) continue;
                if (!Facilities.TryGetValue(port,out var list)) Facilities[port]=list=new();
                var attached=t.Values(row,10);
                void Bind(Dictionary<int,List<string>> index,int[] triggers)
                {
                    foreach (int trigger in triggers.Where(n=>n>0))
                    {
                        if (!index.TryGetValue(trigger,out var sites)) index[trigger]=sites=[];
                        sites.Add($"{place.Name} · {WorldPorts.Facility(place,t.Number(row,6))}");
                    }
                }
                Bind(FacilityEntrances,attached);
                Bind(FacilityExits,t.Values(row,11));
                string events=Keys(attached);
                list.Add($"{WorldPorts.Facility(place,t.Number(row,6))} #{id}"+(events==""?"":$"　進入事件 {events}"));
            }
            Error=null;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            PortEvents.Clear();
            Facilities.Clear();
            FacilityEntrances.Clear();
            FacilityExits.Clear();
            Error="地點事件關聯未核對。";
        }
    }
}

internal sealed partial class WorldCatalog
{
    internal Dictionary<int,WorldVariable> Places { get; }=new();
    internal CalendarActivity[] Deadlines { get; private set; }=[];

    private void ReadPlaces(SaveFile file)
    {
        Scanned["世界時間"]=null;
        try
        {
            var (day,total)=file.WorldClock();
            StoryDate=day;
            int[] values=[day.Year,day.Month,day.Day,total];
            string[] names=["遊戲年","遊戲月","遊戲日","累計遊戲日"];
            for(int i=0;i<values.Length;i++)
                Variables.Add(new("V09",i,names[i],$"世界日期 {day:yyyy-MM-dd}",values[i],
                    $"世界時間 · 根欄 25／欄 {i}","遊戲年月日與累計日各自記錄。與實際存檔時間分開。"));
            Scanned["世界時間"]=4;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException)
        { Issues.Add(new("世界時間 · 根欄 25",0,ex.Message)); }
        try
        {
            var activities=file.ReadTaskCalendar(out _);
            Deadlines=activities.Where(a=>a.IsTask && (a.Remaining.HasValue || a.Limit>0)).ToArray();
            Scanned["任務期限"]=Deadlines.Length;
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException)
        { Scanned["任務期限"]=null; Issues.Add(new("任務期限",0,ex.Message)); }

        Variables.Add(new("V10",file.Port,"目前所在港",file.Port==0?"海上":WorldPorts.Name(file.Port),
            file.StoredPort,"所在地 · 根欄 3／欄 0","省略或 0 表示未入港。與已發現、曾停靠分列。",Kind:1));
        var locations=DiscoveryCatalog.Current.Locations;
        string SeaName(int id)=>locations.Seas.GetValueOrDefault(id,"名稱未核對");
        int? afloat=null;
        try
        {
            int sea=file.SeaArea;
            string description="出港海域與港區可能不同，不能由港名推定。";
            if (file.Port==0)
            {
                try
                {
                    var ship=file.ReadAnchorage();
                    afloat=ship.Sea;
                    description+=$"\n航行座標 {SailingCoordinates.Format(ship.X,ship.Z)}　·　旗艦 X {ship.X}，Z {ship.Z}　·　艦隊 {ship.ShipCount} 艘（根欄 18）";
                }
                catch (InvalidDataException ex)
                {
                    description+="\n海上位置未核對。";
                    Issues.Add(new("海上位置",0,ex.Message));
                }
            }
            Variables.Add(new("V10",sea,"存檔海域",SeaName(sea),sea,"海域 · 根欄 21／欄 0",
                description,Kind:2));
        }
        catch (InvalidDataException ex) { Issues.Add(new("海域",0,ex.Message)); }
        PortHistory? history=null;
        Scanned["港口圖鑑"]=null;
        try
        {
            history=file.ReadExploration();
            Scanned["港口圖鑑"]=history.Ports.Length;
        }
        catch (InvalidDataException ex) { Issues.Add(new("港口圖鑑",0,ex.Message)); }
        if (locations.Error!=null) Issues.Add(new("地點設定",0,locations.Error));
        var known=history?.Ports.ToDictionary(p=>p.Id);
        foreach (var p in WorldPorts.Locations.Values)
        {
            var record=known?.GetValueOrDefault(p.Id);
            string Mark(int[]? ids)=>ids==null?"未核對":ids.Contains(p.Id)?"有紀錄":"無紀錄";
            string status=$"發現 {Mark(history?.Discovered)}　·　停靠 {Mark(history?.Stayed)}　·　"+
                (p.Id==file.Port?"目前所在":"非目前所在")+(p.Sea==afloat?"　·　出港點與旗艦同海域":"");
            string summary=$"{status}\n港區 #{p.Region}　·　出港海域 #{p.Sea}（{SeaName(p.Sea)}）　·　圖鑑區域 "+
                (record==null?"未核對":$"#{record.Area}")+$"\n設施設定　{WorldPorts.Facilities(p.Id)}";
            string events=WorldLocations.Keys(locations.PortEvents.GetValueOrDefault(p.Id)??[]);
            string extra=$"\n出港點 {SailingCoordinates.Format(p.X,p.Z)}　X {p.X}，Z {p.Z}（非實際航程）";
            if (p.Kind!=3) extra+=$"　港口設定 {p.Coordinates}";
            if (events!="") extra+=$"\n港口事件　{events}";
            if (locations.Facilities.TryGetValue(p.Id,out var facilities)) extra+="\n"+string.Join("\n",facilities);
            if (locations.Error!=null) extra+="\n"+locations.Error;
            var entry=new WorldVariable("V10",p.Id,"地點紀錄",p.Name,record?.Area,
                "根欄 3／發現與停靠、根欄 40／圖鑑區域、地點及設施表",summary+extra,Summary:summary);
            Places.Add(p.Id,entry);
            Variables.Add(entry);
        }
    }
}
