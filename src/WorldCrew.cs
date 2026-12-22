using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record CrewMeeting(int Port,int Npc,int Role,int Topic,int Entry,string Phase,
    string[] Appearance,string[] Open,string[] End,int Facility=0);
internal sealed record CrewTopic(int Role,string Key,int Topic,int Entry);
internal sealed record CrewGrant(int Role,int Part,string Reward,int Position,StoryEdge[] Steps,
    StoryEvent? Event=null,CrewMeeting? Meeting=null);

internal sealed record CrewLink(int From,int To,StoryNode Event,int Group,int Item,string Condition,int Part,string Reward)
{
    internal string Describe(Func<int,string> person)=>
        $"{Event}　{person(From)} 在隊 → 獎勵 {person(To)}　·　第 {Group} 組第 {Item} 項 {Condition} → 對話 #{Part} → 獎勵 {Reward}";
}

internal sealed partial class WorldCatalog
{
    internal string RosterState(int role)=>Scanned["持有角色"]==null?"名冊未核對":
        Members.GetValueOrDefault(role)?.Status??"名冊未列入";
}

internal sealed partial class WorldStories
{
    // 僅以同一事件的在隊條件及直接對話的角色獎勵連結兩端。不將共現、姓名或港口當前置。
    private ILookup<int,CrewLink>? crewLinks;
    internal CrewLink[] Relations(int id)
    {
        crewLinks??=DirectLinks().Distinct().SelectMany(r=>new[]{(r.From,r),(r.To,r)}).ToLookup(x=>x.Item1,x=>x.r);
        return crewLinks[id].ToArray();
    }

    private IEnumerable<CrewLink> DirectLinks()
    {
        foreach (var e in Events.Values)
        {
            if (!Actions.TryGetValue(e.Action,out var action) || action.Type!=1) continue;
            var owner=new StoryNode(e.Source,e.Id);
            foreach (var rule in Links.Out(owner).Where(x=>x.To.Kind=="條件" && !x.Candidate))
            {
                if (!Conditions.TryGetValue(rule.To.Token,out var c) || !c.Aligned) continue;
                for (int i=0;i<c.Types.Length;i++)
                {
                    if (c.Types[i]!=9 || c.Param[i] is <=0 or >int.MaxValue || c.Amount[i]!=1 ||
                        c.Param2[c.Param2.Length==1?0:i]!=0) continue;
                    int from=(int)c.Param[i];
                    foreach (var talk in Links.Out(new("動作",0,e.Action)).Where(x=>x.To.Kind=="對話段"))
                    foreach (var reward in Links.Out(talk.To).Where(x=>x.To.Kind=="獎勵"))
                    foreach (var role in Links.Out(reward.To).Where(x=>x.To.Kind=="人物" && x.To.Id!=from))
                        yield return new(from,role.To.Id,owner,rule.Ordinal,i+1,c.Key,talk.To.Id,reward.To.Token);
                }
            }
        }
    }

    private IReadOnlyDictionary<int,List<CrewMeeting>> meetings=new Dictionary<int,List<CrewMeeting>>();

    private ILookup<int,CrewGrant>? byRole,byHost;

    private void IndexGrants(WorldLocations locations)
    {
        meetings=locations.Meetings;
        // 其餘角色獎勵（含五主角）保留在原圖，不推定為招募。
        var all=locations.People.Values.Where(p=>p.Companion || p.Id is >=201 and <=205)
            .SelectMany(p=>FindGrants(p.Id)).ToArray();
        byRole=all.ToLookup(g=>g.Role);
        byHost=all.Where(g=>g.Meeting!=null && g.Meeting.Role!=g.Role).ToLookup(g=>g.Meeting!.Role);
    }

    internal CrewGrant[] Grants(int id)=>byRole?[id].ToArray()??[];
    internal IEnumerable<CrewGrant> Hosted(int id)=>byHost?[id]??[];

    private CrewGrant[] FindGrants(int role)
    {
        var result=new List<CrewGrant>();
        foreach (var reward in Links.In(new("人物",role)).Where(x=>x.From.Kind=="獎勵"))
        foreach (var dialog in Links.In(reward.From).Where(x=>x.From.Kind=="對話段"))
        {
            var grant=new CrewGrant(role,dialog.From.Id,reward.From.Token,reward.Ordinal,[]);
            int count=result.Count;
            // 只逆查明確的接續欄。條件引用對話不等於從該條件進入對話。
            var pending=new Queue<(StoryNode Part,StoryEdge[] Steps)>();
            pending.Enqueue((dialog.From,[]));
            var seen=new HashSet<StoryNode>();
            while (pending.TryDequeue(out var path))
            {
                if (!seen.Add(path.Part)) continue;
                if (meetings.TryGetValue(path.Part.Id,out var found))
                    foreach (var meeting in found)
                        result.Add(grant with {Meeting=meeting,Steps=path.Steps});
                foreach (var enter in Links.In(path.Part).Where(x=>!x.Candidate))
                {
                    if (enter.From.Kind=="對話段" && enter.Relation=="接續對話")
                        pending.Enqueue((enter.From,[enter,..path.Steps]));
                    if (enter.From.Kind!="動作" || Actions.GetValueOrDefault(enter.From.Token)?.Type!=1) continue;
                    foreach (var e in Links.In(enter.From))
                        if (Events.TryGetValue((e.From.Kind,e.From.Id),out var origin))
                            result.Add(grant with {Event=origin,Steps=path.Steps});
                }
            }
            if (count==result.Count) result.Add(grant);
        }
        return result.OrderBy(x=>x.Part).ToArray();
    }

    internal IEnumerable<(int Part,StoryAction Action)> Changes(int id)
    {
        foreach (var link in Links.In(new("人物",id)).Where(e=>e.From.Kind=="動作"))
        {
            if (!Actions.TryGetValue(link.From.Token,out var action) || action.Type is not (17 or 20)) continue;
            foreach (var dialog in Links.In(link.From).Where(e=>e.From.Kind=="對話段"))
                yield return (dialog.From.Id,action);
        }
    }

    internal IEnumerable<(int Part,int Other)> Speakers(int id)
    {
        foreach (var talk in Links.In(new("人物",id)).Where(x=>x.From.Kind=="對話段" && x.Relation=="說話者"))
        foreach (var speaker in Links.Out(talk.From).Where(x=>x.Relation=="說話者" && x.To.Id!=id))
            yield return (talk.From.Id,speaker.To.Id);
    }
}
