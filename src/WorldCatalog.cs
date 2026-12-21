using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record WorldVariable(string Code,int Id,string Name,string Owner,long? Original,
    string Source,string Purpose,WorldEvent? Event=null,int Field=0,int Kind=0,string? Summary=null)
{
    internal string Visible(int level)=>level==2 ? Purpose : Summary??Purpose;
}

internal sealed record WorldIssue(string Source,int Id,string Reason,WorldEvent? Event=null);

// 只屬於本次開頁的已存或草稿快照，切換來源時由 WorldPage 重新建立。
internal sealed partial class WorldCatalog
{
    internal SaveFile.SocialState[] People { get; }=[];
    internal DiscoveryEntry[] Journal { get; }=[];
    internal List<WorldVariable> Variables { get; }=new();
    internal List<WorldIssue> Issues { get; }=new();
    internal Dictionary<string,int?> Scanned { get; }=new();
    internal AtlasProgress Progress { get; }
    internal StoryIndex Graph { get; }

    internal WorldCatalog(SaveFile file,Func<int,string> personName)
    {
        QuestSave=file;
        PersonName=personName;
        Progress=file.ReadAtlasProgress();
        ReadRoster(file);
        ReadPeople(file);
        ReadPlaces(file);
        var stories=DiscoveryCatalog.Current.Stories;
        Scanned["任務設定"]=stories.TaskError==null?stories.Tasks.Count:null;
        Scanned["事件定義"]=stories.EventError==null?stories.Events.Count:null;
        Scanned["條件設定"]=stories.EventError==null?stories.Conditions.Count:null;
        if (stories.EventError!=null) Issues.Add(new("同版事件",0,stories.EventError));
        Scanned["目標設定"]=stories.TaskError==null?stories.Goals.Count:null;
        Scanned["夥伴關聯任務"]=stories.TaskError==null && DiscoveryCatalog.Current.Locations.PeopleError==null?
            stories.Tasks.Values.Count(t=>t.Matches("夥伴任務")):null;
        if (stories.TaskError!=null) Issues.Add(new("同版任務",0,stories.TaskError));
        var atlas=DiscoveryCatalog.Current.Atlas;
        foreach (var (id,reason) in Progress.UnmatchedMarks)
            Issues.Add(new("圖面標記 · 根欄 13",id,reason));
        foreach (var (kind,reason) in Progress.Errors)
            Issues.Add(new(new AtlasKey(kind,0).Label,0,reason));
        Scanned["物品紀錄"]=Progress.Errors.ContainsKey(AtlasKind.Item)?null:Progress.Stock.Count;
        if (Progress.CargoError!=null) Issues.Add(new("船艙 · 根欄 18",0,Progress.CargoError));
        if (Progress.BagError!=null) Issues.Add(new("背包 · 根欄 5",0,Progress.BagError));
        Scanned["酒館人物"]=null;
        try
        {
            People=file.ReadSocialStates().Where(s=>s.Person.Port!=0).ToArray();
            Scanned["酒館人物"]=People.Length;
            foreach (var s in People)
            {
                var p=s.Person;
                string owner=$"{personName(p.Id)}　·　{WorldPorts.Name(p.Port)}";
                Variables.Add(new("V01",p.Id,"好感度",owner,s.HasFavor ? p.Favor : null,
                    "社交紀錄 · 根欄 30／欄 1","好感點數。可在「人物與地點」核對上限及試算資格。"));
                Variables.Add(new("V02",p.Id,"人物任務階段",owner,s.HasStage ? p.CompletedStages : null,
                    "社交紀錄 · 根欄 30／欄 17","已完成的階段紀錄，與好感度及領獎分開。"));
            }
        }
        catch (InvalidDataException ex) { Issues.Add(new("社交紀錄 · 根欄 30",0,ex.Message)); }

        if (!Progress.Errors.ContainsKey(AtlasKind.Item))
        {
            var tastes=People.SelectMany(s=>(DiscoveryCatalog.Current.Profile(s.Person.Id)?.Preferences??[])
                .Select(id=>(Id:id,Person:s.Person.Id))).ToLookup(x=>x.Id,x=>x.Person);
            foreach (int id in Progress.Stock.Keys.Union(tastes.Select(g=>g.Key)))
            {
                var key=new AtlasKey(AtlasKind.Item,id);
                var item=atlas.Entries.GetValueOrDefault(key);
                string room=Progress.BagError==null?$"背包空位 {Progress.Room}。":"背包空位未核對。";
                string preference=tastes.Contains(id)?$" 偏好人物　{string.Join("、",tastes[id].Select(personName))}。{room}":"";
                Variables.Add(new("V08",id,"背包件數",item?.Name is {Length:>0} name?name:"物品名稱未核對",
                    Progress.BagError==null?Progress.Stock.GetValueOrDefault(id)?.Bag??0:null,"背包 · 根欄 5／取得紀錄 · 根欄 6／船艙 · 根欄 18",
                    Progress.Describe(key)+"。背包含穿戴裝備，不含港口倉庫。"+preference));
            }
        }

        Journal=file.ReadDiscoveryJournal(out int? tracking);
        ReadCommissions(file,stories);
        Graph=new StoryIndex(stories.Links);
        if (Local!=null) Graph.AddTasks(Local.Tasks,Local.Goals,Local.Conditions);
        Scanned["任務關聯索引"]=stories.LinkError==null && Local!=null?stories.Tasks.Count+Local.Tasks.Count:null;
        if (stories.LinkError!=null) Issues.Add(new("任務關聯索引",0,stories.LinkError));
        // 舊日曆標題以動態定義優先。世界頁遇到同號來源，只能保留進度原值。
        Journal=Journal.Select(e=>
        {
            if (e.TaskData==null) return e;
            bool partial=Local==null || stories.TaskError!=null;
            if (!partial && !(Local!.Tasks.ContainsKey(e.Id) && stories.Tasks.ContainsKey(e.Id))) return e;
            string reason=partial?"任務來源未核對":"任務來源衝突";
            Issues.Add(new("任務 · 根欄 11",e.Id,reason+"，未分派進度。"));
            return e with {Name=reason,Detail=e.TaskData.RawGoals,MonthSource=""};
        }).ToArray();
        void Count(string name,Func<DiscoveryEntry,bool> match) =>
            Scanned[name]=Journal.Any(e=>e.Category=="未核對" && e.Name==name) ? null : Journal.Count(match);
        Count("任務",e=>e.TaskData!=null);
        ReadStory(file.Hero,file.Port);
        Count("線索",e=>e.Category is "現有線索" or "完成線索");
        Count("藏寶線索",e=>e.Category=="藏寶線索");
        if (Progress.Errors.ContainsKey(AtlasKind.Treasure))
        {
            Scanned["藏寶線索"]=null;
            Journal=Journal.Where(e=>e.Category!="藏寶線索").ToArray();
        }
        if (Scanned["任務"]!=null)
            Variables.Add(new("V03",tracking ?? 0,"追蹤任務","本槽任務簿",tracking,
                "任務 · 根欄 11／TracingTask","指向目前追蹤的任務編號。追蹤不改變任務進度。"));
        foreach (var row in Journal)
        {
            if (row.Category=="未核對") Issues.Add(new(row.Name,0,row.Detail));
            if (row.TaskData is {HasTitle:false}) Issues.Add(new("任務 · 根欄 11",row.Id,"未找到本槽對應的任務譯名"));
            if (row.Category is "現有線索" or "完成線索" or "藏寶線索" && !DiscoveryCatalog.Current.HasClue(row.Id))
                Issues.Add(new(row.Category,row.Id,"線索名稱未核對"));
            if (row.Category=="現有線索")
                Variables.Add(new("V04",row.Id,"線索新訊息",row.Name,row.ClueFlag,
                    "現有線索 · 根欄 8／欄 2","1 表示未讀，0 或省略表示已讀。已讀不代表已完成。"));
        }

        Scanned["一般事件"]=null;
        try
        {
            var events=file.ReadWorldEvents(CalendarEventCatalog.Current);
            Scanned["一般事件"]=events.Length;
            foreach (var e in events)
            {
                if (e.UnlinkedFacility)
                    Issues.Add(new("設施事件表",e.Id,"設施清單未找到掛接。不可沿用同號的一般事件。"));
                string source=$"一般事件 GameEvent · 根欄 23／第 {e.Position} 列";
                if (e.Issue!=null) Issues.Add(new(source,e.Id,e.Issue,e));
                else Variables.Add(new("V05",e.Id,"事件條件標記","一般事件",null,source,
                    "按原始組序、項序列出 0／1 標記。不能據此判定已觸發或已完成。",e));
            }
        }
        catch (InvalidDataException ex) { Issues.Add(new("一般事件 · 根欄 23",0,ex.Message)); }
    }
}
