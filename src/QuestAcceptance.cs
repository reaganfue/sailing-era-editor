using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed partial class WorldCatalog
{
    private static string MeetingPlace(CrewMeeting m,WorldPorts.Place port)=>
        m.Facility>0 && port.Facilities.Contains(m.Facility)?
            $"{port.Name} · {WorldPorts.Facility(port,m.Facility)}":port.Name;

    private static string DialogNeed(int id)
    {
        var locations=DiscoveryCatalog.Current.Locations;
        var meetings=locations.Meetings.GetValueOrDefault(id);
        if (meetings is [var m] && locations.People.TryGetValue(m.Role,out var npc) &&
            WorldPorts.Locations.TryGetValue(m.Port,out var port))
            return $"核對對話 #{id} 是否完成（{MeetingPlace(m,port)}，{npc.Title}的話題{m.Phase}）。";
        return $"核對對話 #{id} 是否完成。";
    }

    // 部分接取藏在主角台詞分流後。只對比話題與接受動作的歸屬，不把這些對話判成必經。
    private bool TopicAccepts(StoryNode entry,StoryNode target)
    {
        var seen=new HashSet<StoryNode>();
        while (seen.Add(entry))
        {
            if (Graph.Facts(entry).Any(e=>TaskAcceptance(e) && e.To==target)) return true;
            if (Graph.Out(entry).Where(e=>!e.Candidate && e.Relation=="接續對話").ToArray() is not [var next]) break;
            if (next.Evidence is not ("" or "0" or "NoCondition") &&
                Clause(new("條件",0,next.Evidence)) is not {Aligned:true,Types:[33],Amount:[1],Param2:[0],Result:null}) break;
            entry=next.To;
        }
        return false;
    }

    private IEnumerable<StoryNode> EarlierEntries(StoryNode part)
    {
        var seen=new HashSet<StoryNode>();
        while (seen.Add(part))
        {
            yield return part;
            if (Graph.In(part).Where(e=>!e.Candidate && e.Relation=="接續對話").ToArray() is not [var previous] ||
                previous.Evidence is not ("" or "0" or "NoCondition")) yield break;
            part=previous.From;
        }
    }

    private QuestExit? AcceptanceSite(StoryEdge link)
    {
        if (link.OriginStep is not { } step || QuestEndDialogs(step) is not [var part] ||
            !TopicAccepts(part,link.To)) return null;
        var locations=DiscoveryCatalog.Current.Locations;
        foreach (var entry in EarlierEntries(part))
        {
            string prior="先查任務簿，接取對話可能已在前篇出現。";
            if (DialogEvents(entry).ToArray() is [var ev] && ev.Conditions.Where(Applicable).ToArray() is [var key] &&
                Clause(new("條件",0,key)) is { } rule && EventResults(new(ev.Source,ev.Id)).Contains(link.To))
            {
                string site=EventPlace(ev);
                return new(link.To,null,site,prior,EventTiming(new(ev.Source,ev.Id),site)+TriggerNeeds(rule),
                    "",$"{ev.Source} #{ev.Id} → {entry}。{link.Evidence}。"+Conditions(key),Trigger:rule);
            }
            if (locations.Meetings.GetValueOrDefault(entry.Id)?.Where(m=>m.Phase.StartsWith("開場",StringComparison.Ordinal))
                    .ToArray() is not [var meeting] || !locations.People.TryGetValue(meeting.Role,out var person) ||
                !WorldPorts.Locations.TryGetValue(meeting.Port,out var port) ||
                meeting.Open.Where(Applicable).ToArray() is not [var open] ||
                Clause(new("條件",0,open)) is not { } condition) continue;
            return new(link.To,null,MeetingPlace(meeting,port),prior,
                TriggerNeeds(condition)+"話題至接取動作間的對話分流與人物出現須另查。","",
                $"人物 #{meeting.Role} → 話題 #{meeting.Topic} → {entry}。{link.Evidence}。"+Conditions(open),
                person.Title,Trigger:condition);
        }
        return null;
    }
}
