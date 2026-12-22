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
    internal Dictionary<int,List<CrewMeeting>> Meetings { get; }=new();
    internal List<CrewTopic> CrewTopics { get; }=[];
    internal Dictionary<int,List<string>> Encounters { get; }=new();
    internal string? PeopleError { get; private set; }="同版角色設定未載入。";

    private void LoadPeople(AtlasTables t)
    {
        try
        {
            foreach (int row in t.Rows(6894052))
                Seas.Add(t.Number(row,0),t.Caption(row,2));
            var heroes=t.Rows(2179968).ToDictionary(r=>t.Number(r,0));
            // Port.Npc 是 PortFacilityNPC.Tid。酒館常恰巧與角色同號，不能直接當 RoleId。
            var npcs=t.Rows(4778384).ToDictionary(r=>t.Number(r,0));
            var topics=t.Rows(37900520).ToDictionary(r=>t.Number(r,0));
            var talks=t.Rows(12051924).ToDictionary(r=>t.Number(r,0));
            // 同行話題依同一列的條件、話題向量逐項配對，另核對話題開放組與開場段。
            foreach (int owner in t.Rows(4874756))
            {
                var keys=t.Strings(owner,2);
                var ids=t.Values(owner,3);
                if (keys.Length!=ids.Length) continue;
                for (int i=0;i<ids.Length;i++)
                    if (topics.TryGetValue(ids[i],out int topic) && t.Strings(topic,4).Contains(keys[i]) &&
                        talks.ContainsKey(t.Number(topic,5)))
                        CrewTopics.Add(new(t.Number(owner,1),keys[i],ids[i],t.Number(topic,5)));
            }
            var rewards=t.Rows(5017592).ToDictionary(r=>t.Text(r,0));
            var links=new List<(int Id,int Port)>();
            foreach (int portRow in t.Rows(4104808))
            foreach (int key in t.Values(portRow,41).Where(id=>id>0))
            {
                if (!npcs.TryGetValue(key,out int npc)) continue;
                int id=t.Number(npc,1),port=t.Number(portRow,0);
                links.Add((id,port));
                foreach (int topic in t.Values(npc,6).Distinct())
                {
                    if (!topics.TryGetValue(topic,out int row)) continue;
                    var phases=new[]{(5,"開場"),(6,"等待"),(8,"結束"),(9,"結束後")};
                    foreach (var dialog in phases.GroupBy(p=>t.Number(row,p.Item1)).Where(p=>p.Key>0 && talks.ContainsKey(p.Key)))
                    {
                        if (!Meetings.TryGetValue(dialog.Key,out var at)) Meetings[dialog.Key]=at=[];
                        at.Add(new(port,key,id,topic,dialog.Key,string.Join("／",dialog.Select(p=>p.Item2)),
                            t.Strings(npc,2),t.Strings(row,4),t.Strings(row,7),
                            t.Values(npc,3) is [var facility]?facility:0));
                    }
                }
                if (id is <101 or >155) continue;
                if (!Encounters.TryGetValue(id,out var list)) Encounters[id]=list=new();
                var seen=new HashSet<int>();
                var matches=new List<string>();
                foreach (int topic in t.Values(npc,6))
                {
                    if (!topics.TryGetValue(topic,out int topicRow)) continue;
                    int part=t.Number(topicRow,5);
                    while (part>0 && seen.Add(part) && talks.TryGetValue(part,out int dialog))
                    {
                        foreach (string reward in t.Strings(dialog,6))
                        {
                            if (!rewards.TryGetValue(reward,out int row)) continue;
                            int[] types=t.Values(row,3),ids=t.Values(row,4);
                            if (types.Length==ids.Length && types.Where((type,i)=>type==3 && ids[i]==id).Any())
                                matches.Add($"話題 #{topic} → 對話 #{part} → 角色獎勵 {reward}");
                        }
                        part=t.Number(dialog,9);
                    }
                }
                list.Add($"{WorldPorts.Name(port)} #{port}　NPC #{key}　{string.Join("、",t.Strings(npc,2))}"+
                    (matches.Count==0?"":$"\n可能的招募線索　{string.Join("、",matches)}"));
            }
            var portIds=links.ToLookup(p=>p.Id,p=>p.Port);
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
            Encounters.Clear();
            Meetings.Clear();
            CrewTopics.Clear();
            Seas.Clear();
            PeopleError="角色或海域設定不完整，停止關聯。";
        }
    }
}

internal sealed partial class WorldCatalog
{
    internal IEnumerable<WorldPerson> PeopleForDisplay(IReadOnlyDictionary<int,WorldPerson> definitions)
    {
        foreach (var row in definitions.Values) yield return row;
        foreach (var member in Members.Values.Where(m=>!definitions.ContainsKey(m.Role.Id)))
            yield return new(member.Role.Id,member.Role.Name,0,"","","",0,[]);
        foreach (int id in Seamen.Keys.Concat(People.Select(s=>s.Person.Id)).Distinct())
            if (!definitions.ContainsKey(id) && !Members.ContainsKey(id))
                yield return new(id,PersonName(id),0,"","","",0,[]);
    }

    private readonly Func<int,string> PersonName;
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
