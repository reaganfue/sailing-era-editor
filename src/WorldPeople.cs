using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record WorldPerson(int Id,string Name,int Type,string Identity,string Introduction,
    string Biography,int Dlc,int[] Ports)
{
    internal bool Captain=>Id is >=151 and <=155;
    internal bool Companion=>Id is >=101 and <=132;
    internal string Kind=>Captain?"主角":Companion?"固定夥伴":Type switch
    {
        1=>"其他航海士",2=>"酒館角色",3=>"劇情人物",_=>$"身分類別 #{Type}"
    };
    internal string Title=>Name.Length==0?"名稱未核對":Name;
}

internal sealed partial class WorldLocations
{
    internal Dictionary<int,WorldPerson> People { get; }=new();
    internal Dictionary<int,string> Seas { get; }=new();
    internal string? PeopleError { get; private set; }="同版角色設定未載入。";

    private void LoadPeople(AtlasTables t)
    {
        try
        {
            foreach (int row in t.Rows(6894052))
                Seas.Add(t.Number(row,0),t.Caption(row,2));
            var heroes=t.Rows(2179968).ToDictionary(r=>t.Number(r,0));
            var portIds=t.Rows(4104808).SelectMany(r=>t.Values(r,41)
                .Where(id=>id>0).Select(id=>(Id:id,Port:t.Number(r,0)))).ToLookup(p=>p.Id,p=>p.Port);
            foreach (int row in t.Rows(5276100))
            {
                int id=t.Number(row,0);
                string Hero(int col)=>heroes.TryGetValue(id,out int h)?t.Caption(h,col):"";
                People.Add(id,new(id,t.Caption(row,2),t.Number(row,1),Hero(30),Hero(18),
                    Hero(19),t.Number(row,19),portIds[id].Distinct().ToArray()));
            }
            PeopleError=null;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            People.Clear();
            Seas.Clear();
            PeopleError="角色或海域設定不完整，停止關聯。";
        }
    }
}

internal sealed partial class WorldCatalog
{
    internal Dictionary<int,PortSeaman> Seamen { get; }=new();

    private void ReadPeople(SaveFile file)
    {
        var locations=DiscoveryCatalog.Current.Locations;
        var people=locations.People.Values;
        Scanned["角色設定"]=locations.PeopleError==null?people.Count:null;
        Scanned["主角路線"]=locations.PeopleError==null?people.Count(p=>p.Captain):null;
        Scanned["固定夥伴"]=locations.PeopleError==null?people.Count(p=>p.Companion):null;
        if (locations.PeopleError!=null) Issues.Add(new("角色設定",0,locations.PeopleError));
        foreach (var p in people.Where(p=>p.Name.Length==0))
            Issues.Add(new("角色設定",p.Id,"角色名稱鍵未對應繁中。"));
        Scanned["港口雇員"]=null;
        try
        {
            foreach (var hired in file.ReadSeamen()) Seamen.Add(hired.Id,hired);
            Scanned["港口雇員"]=Seamen.Count;
        }
        catch (InvalidDataException ex) { Issues.Add(new("港口雇員 · 根欄 19",0,ex.Message)); }
    }
}
