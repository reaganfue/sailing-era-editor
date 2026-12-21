using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed partial class WorldCatalog
{
    // 未列入主／額外目標的同名資料只供查閱。不要加入 StoryIndex、追蹤清單或完成計數。
    internal sealed record ArchivedGoal(int Id,string Detail,int Item,long Amount);
    private static readonly Lazy<Dictionary<int,ArchivedGoal[]>> Archive=new(()=>
        IndexArchive(DiscoveryCatalog.Current.Stories));

    internal static Dictionary<int,ArchivedGoal[]> IndexArchive(WorldStories data)
    {
        var referenced=data.Tasks.Values.SelectMany(t=>t.GoalIds).ToHashSet();
        var named=data.Tasks.Values.Where(t=>!t.Dynamic && t.Name.Length!=0).ToLookup(t=>t.Name);
        var rows=new List<(int Task,ArchivedGoal Goal)>();
        foreach(var g in data.Goals.Values.Where(g=>!referenced.Contains(g.Id)))
        {
            if (named[g.Name].ToArray() is not [var owner] || g.Group<=0 ||
                g.Conditions is not [var key] ||
                data.Conditions.GetValueOrDefault(key) is not
                    {Types:[128],Param:[>0 and <=int.MaxValue],Amount:[>0],Param2:[0]} condition) continue;
            bool sibling=owner.GoalIds.Select(id=>data.Goals.GetValueOrDefault(id))
                .Any(s=>s!=null && s.Group==g.Group && s.Name==g.Name &&
                    s.Conditions.Any(k=>data.Conditions.GetValueOrDefault(k) is {Types:[128],Aligned:true}));
            if (sibling) rows.Add((owner.Id,new(g.Id,g.Detail,(int)condition.Param[0],condition.Amount[0])));
        }
        return rows.GroupBy(r=>r.Task).ToDictionary(g=>g.Key,g=>g.Select(r=>r.Goal).OrderBy(x=>x.Id).ToArray());
    }

    internal static ArchivedGoal[] ArchiveFor(StoryTask? task,int level)=>
        level==2 && task is {Dynamic:false}?Archive.Value.GetValueOrDefault(task.Id)??[]:[];

    internal IEnumerable<string> ArchiveNotes(StoryTask? task,int level)
    {
        var rows=ArchiveFor(task,level);
        if (rows.Length==0) yield break;
        yield return "同名資料　·　未列入流程";
        yield return "以下目標只在原表出現。現行任務沒有引用，不計入進度，也不要求備齊。";
        foreach(var g in rows)
            yield return $"#{g.Id}　{g.Detail}　·　船艙貨品 #{g.Item}　·　設定 {g.Amount} 件";
        foreach(var dialog in task!.GoalIds.SelectMany(id=>QuestEndDialogs(StoryNode.Goal(false,id))).Distinct())
        {
            var actions=DiscoveryCatalog.Current.Stories.Actions;
            var costs=new List<string>();
            foreach(var edge in Graph.Out(dialog).Where(e=>!e.Candidate && e.Relation=="對話動作"))
                if (actions.GetValueOrDefault(edge.To.Token) is {Type:15,Args:[var item,var count,..] args} &&
                    args.Skip(2).All(p=>p=="0") && int.TryParse(item,out var id) && id>0 &&
                    int.TryParse(count,out int amount) && amount>0)
                    costs.Add($"{GuideItem(id)} × {amount}");
            if (costs.Count!=0)
                yield return $"交付對話 #{dialog.Id}　·　消耗設定　"+string.Join("、",costs);
        }
    }
}
