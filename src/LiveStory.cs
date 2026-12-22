using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed partial class WorldCatalog
{
    internal StoryFrame? Frame { get; }
    internal WorldCatalog(StoryFrame frame):this(frame,null) { }

    internal WorldCatalog(StoryFrame frame,WorldCatalog? previousTasks)
    {
        if (frame.Build!=Game.Supported || frame.SessionId==Guid.Empty || frame.Sequence<1)
            throw new InvalidDataException("當局來源失效。");
        Frame=frame;
        PersonName=RoleNames.Hero;
        StoryHero=frame.Hero;
        StoryPort=frame.Port;
        StoryDate=frame.Date;
        Graph=DiscoveryCatalog.Current.Stories.Links;
        Progress=new(){CargoError="當局船艙未核對"};
        foreach (var kind in Enum.GetValues<AtlasKind>()) Progress.Errors[kind]="當局未讀取此紀錄";
        foreach (var item in frame.Items)
        {
            Progress.Stock[item.Id]=new(item.Count,null,false);
            Variables.Add(new("V08",item.Id,"背包件數","當局",item.Count,"當局背包","持有量不代表曾經取得或交付。"));
        }
        foreach (var goods in frame.Cargo??[])
        {
            var stock=Progress.Stock.GetValueOrDefault(goods.Id)??new(null,null,false);
            Progress.Stock[goods.Id]=stock with {Cargo=goods.Count};
            Variables.Add(new("V08",goods.Id,"船艙件數","當局",goods.Count,"當局船艙","船隊貨品總量已含特級，不含港口倉庫。"));
        }
        foreach (var role in frame.Roles)
            Variables.Add(new("V07",role.Id,"人物等級","當局",role.Level,"當局人物",role.InTeam==true?"同行":"未核對同行"));
        foreach (var clue in frame.Clues)
            Variables.Add(new("當局線索",clue.Id,"完成回傳值","當局",clue.Completed,"當局線索","取得、完成與領獎分列。"));
        Scanned["任務"]=frame.Doing!=null && frame.Done!=null?frame.Doing.Length+frame.Done.Length:null;
        if (previousTasks!=null)
        {
            foreach (var p in previousTasks.Proofs) Proofs.Add(p.Key,p.Value);
            Deadlines=previousTasks.Deadlines;
            Issues.AddRange(previousTasks.Issues);
            return;
        }
        Deadlines=(frame.Doing??[]).Select(t=>new CalendarActivity(t.Id,true,"當局進行中",t.RemainingDays)).ToArray();
        foreach (var t in frame.Doing??[])
        {
            string source=$"當局進行中　目標組 {t.Group?.ToString()??"未核對"}　剩餘日 {t.RemainingDays?.ToString()??"未核對"}";
            var def=DiscoveryCatalog.Current.Stories.Tasks.GetValueOrDefault(t.Id);
            IEnumerable<JournalGoal> Goals(StoryObjective[]? list,bool extra)=>(list??[]).Select(g=>
                new JournalGoal(g.Id,g.Index,extra,g.IsDone,g.IsActive,g.Amount));
            var goals=Goals(t.Objectives,false).Concat(Goals(t.Extra,true)).ToArray();
            // 未讀取當局委託定義。沒有同版目標可以核對的實例只保留原始任務，不掛上固定圖。
            if (def==null || goals.Length==0 || goals.Any(g=>!(g.Extra?def.Extra:def.Objectives).Contains(g.Id)))
            {
                Proofs[new("當局任務",t.Id)]=new(Active:true,Source:source+"　同版目標未配對");
                continue;
            }
            Record(def,false,goals,source);
        }
        foreach (int id in frame.Done??[])
        {
            var completed=new StoryNode("當局完成",id);
            var running=new StoryNode("任務",id);
            if (!Proofs.ContainsKey(running)) running=new("當局任務",id);
            if (Proofs.TryGetValue(running,out var existing))
            {
                // 同號可能來自不同實例。兩份來源都保留，但不自動選其中一份指路。
                var conflict=new StoryProof(Conflict:true,Source:existing.Source+"　同號亦見於當局完成名單");
                Proofs[running]=Proofs[completed]=conflict;
                foreach (var goal in Graph.Out(running).Where(e=>e.To.IsGoal && Proofs.ContainsKey(e.To)))
                    Proofs[goal.To]=conflict;
            }
            else Proofs[completed]=new(Done:true,Source:"當局完成名單，未讀取實例目標");
        }
    }

    internal string ResourceState(AtlasKey key)
    {
        if (Frame==null) return Progress.Describe(key);
        if (key.Kind==AtlasKind.Item)
        {
            var stock=Progress.Stock.GetValueOrDefault(key.Id);
            return $"當局背包 {stock?.Bag?.ToString()??"未核對"}　·　當局船艙 {stock?.Cargo?.ToString()??"未核對"}，取得紀錄未核對。";
        }
        if (key.Kind is AtlasKind.Treasure or AtlasKind.Wreck)
        {
            int[]? list=key.Kind==AtlasKind.Treasure?Frame.Treasures:Frame.Wrecks;
            if (list==null) return $"當局{key.Label}名單未核對。";
            return (list.Contains(key.Id)?"列入當局發現名單":"當局發現名單未列")+"，挖掘、打撈與領取另核。";
        }
        if (key.Kind==AtlasKind.Clue && Frame.Clues.FirstOrDefault(x=>x.Id==key.Id) is { } clue)
            return $"當局持有 {(clue.Held?"是":"否")}，完成回傳值 {clue.Completed}。";
        return "當局未讀取此紀錄。";
    }
}
