using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record VoyageTarget(StoryTask Task,StoryNode Goal,int Port,bool Active,string Title,
    int? Remaining,int? Configured,CalendarSeason[] Months,string Block)
{
    internal static IEnumerable<VoyageTarget> Choices(WorldCatalog catalog)
    {
        var settings=DiscoveryCatalog.Current.Stories;
        foreach (var t in settings.Tasks.Values.Concat(catalog.Local?.Tasks.Values.AsEnumerable()??[]))
        {
            var task=StoryNode.Task(t);
            bool ambiguous=catalog.ResolveTask(t.Id)!=t;
            var activity=ambiguous ? null : catalog.Deadlines.FirstOrDefault(d=>d.Id==t.Id);

            var proof=catalog.Proofs.GetValueOrDefault(task);
            var current=catalog.CurrentGoals(task).ToHashSet();
            foreach (var id in t.GoalIds.Distinct())
            {
                var goal=StoryNode.Goal(t.Dynamic,id);
                if (catalog.Objective(goal) is not { } objective) continue;
                // 任務簿的月份來源混合了多個目標。只讀本列的目標說明。
                var entry=new DiscoveryEntry("進行中任務",id,objective.Name,"","")
                    { MonthSource=objective.Detail.Length>0 ? objective.Detail : objective.Name };
                var windows=CalendarSeason.Read(entry).ToArray();
                var step=catalog.Proofs.GetValueOrDefault(goal);
                string block=ambiguous ? "任務來源未核對" : proof?.Conflict==true || step?.Conflict==true ? "證據衝突，先核對來源" :
                    t.Type==1 && t.Person?.Captain==true && t.Role!=catalog.StoryHero ? t.Route(catalog.StoryHero) :
                    proof?.Excluded==true || step?.Excluded==true ? "已排除，請另選分支" :
                    proof?.Done==true || step?.Done==true ? "已完成，僅供回查" : "";
                bool active=block=="" && current.Contains(goal) && proof?.Active==true;
                string title=$"{task} {t.Name} › {goal} {objective.Name}";
                yield return new(t,goal,objective.Port,active,title,activity?.Remaining,activity?.Limit??t.Days,windows,block);
            }
        }
    }
}
