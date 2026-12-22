using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record Advice(string Title,string Detail,StoryNode? Node=null,AtlasKey? Resource=null);
internal sealed partial class WorldCatalog
{
    internal static readonly string[] Questions=["現在可以做什麼","這個港口還有什麼","誰還沒招募",
        "人物還有哪些劇情","哪些快錯過","下一站去哪裡","拿到寶物還缺什麼","劇情為何不觸發","同次航程順路做什麼"];

    internal IEnumerable<StoryNode> CurrentGoals(StoryNode task)=>
        Proofs.GetValueOrDefault(task) is not {Active:true,Done:not true,Conflict:false}?[]:
        Graph.Out(task).Where(e=>e.To.IsGoal && !e.Candidate &&
            Proofs.GetValueOrDefault(e.To) is {Active:true,Done:not true,Conflict:false})
            .Select(e=>e.To).Distinct();

    internal IEnumerable<Advice> Answers(int q,int level,int days=30)
    {
        var d=DiscoveryCatalog.Current;
        bool full=level==2;
        var running=Proofs.Where(p=>p.Key.IsTask && p.Value is {Active:true,Done:not true,Conflict:false})
            .Select(p=>p.Key).OrderBy(n=>n.Id).ToArray();
        var steps=running.SelectMany(t=>CurrentGoals(t).Select(n=>(Task:t,Goal:n,Port:Objective(n)?.Port??0))).ToArray();
        string Port(int port)=>$"{WorldPorts.Name(port)} #{port}";
        string Step(StoryNode n)=>level==0?n.ToString():Caption(n);
        switch (q)
        {
            case 0:
            case 7:
                foreach (var t in running.OrderBy(t=>Deadlines.FirstOrDefault(a=>a.Id==t.Id)?.Remaining??int.MaxValue)
                    .ThenByDescending(t=>steps.Any(s=>s.Task==t && s.Port>0 && s.Port==StoryPort)))
                {
                    var list=steps.Where(v=>v.Task==t).ToArray();
                    if (list.Length==0) yield return new(Caption(t),"已接任務，未核對到目前目標。請先檢查遊戲任務簿。",t);
                    foreach (var s in list)
                    {
                        string where=s.Port==0?"追蹤位置未核對":(s.Port==StoryPort?"當地 · ":"下一站 · ")+Port(s.Port);
                        string hint=q==7?"核對在隊、所在設施、月份與前置對話。若仍卡住，記錄重入或自然跨日前後的差異。":
                            "先核對遊戲追蹤，再按啟用目標行動。";
                        if (q==7 && level>0)
                        {
                            var status=Status(s.Goal);
                            hint=status.Summary+"\n"+(full?status.Evidence:status.Evidence.Split('\n')[0])+"\n"+hint;
                        }
                        yield return new(Caption(t)+" › "+Step(s.Goal),where+"　"+hint,s.Goal);
                    }
                }
                break;
            case 1:
                if (StoryPort==0) {yield return new("目前在海上","入港後再核對當地設施與任務。");break;}
                yield return new(Port(StoryPort),WorldPorts.Facilities(StoryPort)+"　設施設定不代表目前開放。",new("港口",StoryPort));
                foreach (var s in steps.Where(s=>s.Port==StoryPort))
                    yield return new(Step(s.Goal),"已啟用的當地目標　"+Caption(s.Task),s.Goal);
                foreach (var p in People.Where(p=>p.Person.Port==StoryPort))
                    yield return new(PersonName(p.Person.Id),"酒館人物　·　先向本人核對目前階段。",new("人物",p.Person.Id));
                if (full)
                {
                    foreach (var item in d.Atlas.Sources)
                        foreach (var route in item.Value.Where(r=>r.Port==StoryPort))
                            yield return new(d.Atlas.Entries.GetValueOrDefault(item.Key)?.Title??item.Key.ToString(),
                                route.Method+"　"+route.Reference+"　"+route.Requirement,Resource:item.Key);
                    foreach (var p in d.Locations.People.Values.Where(p=>p.Ports.Contains(StoryPort) && p.Companion))
                        yield return new(p.Title,"設定的出現地點，出場條件未核對。",new("人物",p.Id));
                }
                break;
            case 2:
                if (!full) {yield return new("先核對持有名冊","完整流程可查其他夥伴的身分和已知地點。");break;}
                foreach (var p in d.Locations.People.Values.Where(p=>p.Companion && !Members.ContainsKey(p.Id)))
                    yield return new($"{p.Title} #{p.Id}",(Scanned.GetValueOrDefault("持有角色")==null?"名冊未核對":"持有名冊未列入")+
                        "。離隊、路線資格及招募狀態未核對。"+string.Join("、",p.Ports.Select(Port)),new("人物",p.Id));
                break;
            case 3:
                foreach (var p in d.Locations.People.Values.Where(p=>full || Members.ContainsKey(p.Id) ||
                    People.Any(s=>s.Person.Id==p.Id)))
                {
                    var links=Graph.In(new("人物",p.Id)).Where(e=>e.Relation=="指定角色" && e.From.IsTask &&
                        (full || running.Contains(e.From))).Select(e=>e.From).Distinct().ToArray();
                    var stage=Variables.FirstOrDefault(v=>v.Code=="V02" && v.Id==p.Id)?.Original;
                    if (links.Length==0 && stage==null) continue;
                    string where=full?string.Join("、",p.Ports.Select(Port)):"";
                    yield return new($"{p.Title} #{p.Id}","階段 "+(stage?.ToString()??"未核對")+"　"+where+"\n"+
                        string.Join("\n",links.Select(t=>Caption(t)+"　"+Status(t).Progress)),new("人物",p.Id));
                }
                break;
            case 4:
                foreach (var a in Deadlines.Where(x=>x.Remaining<=days).OrderBy(x=>x.Remaining).ThenBy(x=>x.Id))
                    yield return new($"任務 #{a.Id}　剩 {a.Remaining} 日","核對任務簿的剩餘日。0 日仍需核對結算，航程耗時未核對。",
                        ResolveTask(a.Id) is { } task?StoryNode.Task(task):null);
                foreach (var a in Deadlines.Where(x=>x.Remaining==null))
                    yield return new($"任務 #{a.Id}　剩餘日未記錄","只有設定期限，不推算到期日。");
                if (StoryDate is { } day)
                    foreach (var h in Journal.Where(j=>full || j.Category!="待調查").SelectMany(CalendarSeason.Read).Distinct().Where(h=>h.Includes(day)))
                        yield return new(h.Name,$"本月在 {h.First}–{h.Last} 月的提示期間。再核對觸發與重訪資格。");
                break;
            case 5:
            case 8:
                foreach (var group in steps.GroupBy(s=>s.Port).OrderBy(g=>g.Key==0).ThenByDescending(g=>g.Key==StoryPort).ThenBy(g=>g.Key))
                {
                    string note=group.Key==0?"位置未核對":Port(group.Key);
                    var shared=group.SelectMany(s=>Supplies(s.Goal)).GroupBy(s=>s.Item).Where(g=>g.Count()>1);
                    var time=group.Select(s=>Deadlines.FirstOrDefault(a=>a.Id==s.Task.Id)?.Remaining).OfType<int>().Order().ToArray();
                    string limit=time.Length==0?"倒數未核對":$"最短倒數 {time[0]} 日，先確認結算。";
                    var windows=group.Select(s=>Journal.FirstOrDefault(t=>t.Id==s.Task.Id && t.TaskData!=null))
                        .OfType<DiscoveryEntry>().Distinct().Select(CalendarSeason.Read).Select(h=>h.ToArray()).Where(h=>h.Length>0).ToArray();
                    if (windows.Length>1 && !Enumerable.Range(1,12).Any(m=>windows.All(w=>w.Any(h=>h.Includes(new DateOnly(2000,m,1))))))
                        limit+="　月份提示沒有共同月份，請分航程核對。";
                    yield return new(note+"　·　"+group.Count()+" 個目標",string.Join("\n",group.Select(s=>Step(s.Goal)))+
                        "\n"+limit+(level==0?"":string.Concat(shared.Select(g=>"\n"+StorySupply.Together(g))))+
                        "\n只按追蹤港口分組。出發前核對期限、月份、隊員與互斥。無航程模型，未估算最短路線或保證趕上。");
                    foreach (var s in group) yield return new(Step(s.Goal),note+"　"+Caption(s.Task),s.Goal);
                }
                break;
            case 6:
                foreach (var e in d.Atlas.Entries.Values.Where(e=>e.Key.Kind is AtlasKind.Treasure or AtlasKind.Map or AtlasKind.Discovery))
                {
                    if (!full && !Progress.States.ContainsKey(e.Key) && !Journal.Any(j=>j.Category=="藏寶線索" && j.Id==e.Id)) continue;
                    var detail=ResourceState(e.Key)+"。核對來源、閱讀門檻、調查及報告紀錄。";
                    if (full)
                    {
                        var target=e.Target??e.Key;
                        detail+="\n"+d.Atlas.Evidence(e.Key)+"　"+e.Detail;
                        if (target!=e.Key) detail+="\n"+target+"　"+ResourceState(target);
                        if (d.Atlas.Points.TryGetValue(target,out var point))
                            detail+=$"\n航行座標 {SailingCoordinates.Format(point.X,point.Z)}　·　世界座標 X {point.X:R}　Z {point.Z:R}　海圖格 {point.Column}，{point.Line}";
                        else detail+="\n"+d.Atlas.PositionNotes.GetValueOrDefault(target,"沒有核對到固定座標。");
                        var books=(d.Atlas.Sources.GetValueOrDefault(e.Key)??[]).Select(r=>r.BookId).Where(b=>b>0).ToHashSet();
                        foreach (var book in d.Books.Where(b=>books.Contains(b.Id)))
                            detail+="\n"+book.Name+"　"+book.School+"\n"+string.Join("\n",Members.Values
                                .Where(m=>m.Languages.InTeam).Select(m=>m.Reading(book)));
                    }
                    yield return new(e.Title,detail,Resource:e.Key);
                }
                break;
        }
    }
}
