using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    internal static void CrewDetails(StackPanel body,WorldCatalog c,int id,Action<int> follow,int selected,Action<int> remember, int level=2,Action<int>? followTask=null)
    {
        var db=DiscoveryCatalog.Current;
        var s=db.Stories;
        bool companion=db.Locations.People.GetValueOrDefault(id)?.Companion==true;
        var status=Recruitment.State(c,id);
        if (companion)
        {
            body.Children.Add(Line(LabelText("入隊狀態",15,Teal,true)));
            body.Children.Add(Note($"本槽名冊　{status.Roster}　·　{status.Label}",Dark));
            body.Children.Add(Note(status.Evidence));
            CrewTasks(body,c,id,level,followTask);
        }
        if (level<2) return;
        if (s.LinkError!=null)
        {
            body.Children.Add(Note("人物事件關聯未核對。"+s.LinkError));
            return;
        }
        string Person(int who)=>$"{db.Locations.People.GetValueOrDefault(who)?.Title??"姓名未核對"} #{who}";
        void Header(string title)=>body.Children.Add(Line(LabelText(title,15,Teal,true)));

        var routes=companion?Recruitment.Routes(id):s.Grants(id)
            .Select(g=>new RecruitmentRoute(id,0,g,[],[],"")).ToArray();
        if (routes.Length>0)
        {
            Header("夥伴入隊　·　招募路徑");
            if (!companion)
                body.Children.Add(Note($"本槽名冊　{c.RosterState(id)}　·　持有及同行以根欄 19 核對。",Dark));
            body.Children.Add(Note($"本槽主角　{Person(c.StoryHero)}。可切換下拉查閱其他主角。"));
            string Title(RecruitmentRoute route)
            {
                var g=route.Grant;
                string via=g.Event is { } ev?$"{ev.Source} #{ev.Id}":g.Meeting is { } m?$"話題 #{m.Topic} · {m.Phase}":"入口未核對";
                return $"對話 #{g.Part}　·　{via}　"+(route.Hero>0?Person(route.Hero):"主角條件未確認");
            }
            var list=Menu("招募路徑",routes.Select(Title).ToArray());

            var panel=new StackPanel();
            body.Children.Add(list);
            body.Children.Add(panel);
            void Show(string text,string color=Dark)=>panel.Children.Add(Note(text,color));
            void Rules(string label,IEnumerable<string> keys)
            {
                foreach (string key in keys.Where(k=>k is not ("" or "0" or "NoCondition")))
                {
                    Show(label+"　"+key,Teal);
                    if (!s.Conditions.TryGetValue(key,out var rule)) { Show("條件定義未核對"); continue; }
                    Show(rule.Describe(s));
                    Show(c.Status(new("條件",0,key)).Evidence,Muted);
                }
            }
            list.SelectionChanged+=(_,_)=>
            {
                if (list.SelectedIndex<0) return;
                remember(list.SelectedIndex);
                var route=routes[list.SelectedIndex];
                var g=route.Grant;
                panel.Children.Clear();
                if (companion) CrewNext(panel,c,route,status,followTask);

                if (g.Meeting is { } m)
                {
                    Show($"{WorldPorts.Name(m.Port)} #{m.Port}　NPC #{m.Npc}　人物 #{m.Role} {db.Locations.People.GetValueOrDefault(m.Role)?.Title??"姓名未核對"}");
                    Show($"話題 #{m.Topic}（{m.Phase}） → 對話 #{m.Entry}");
                    if (m.Role!=id && db.Locations.People.ContainsKey(m.Role))
                        panel.Children.Add(ActionButton($"查看話題人物 #{m.Role}",()=>follow(m.Role),true));
                    Rules("人物出現",m.Appearance);
                    Rules("話題開放",m.Open);
                    Rules("話題結束（另列）",m.End);
                }
                else if (g.Event is { } ev)
                {
                    Show($"{ev.Source} #{ev.Id}　{ev.Location}　·　動作鍵 {ev.Action}");
                    Rules("事件條件",ev.Conditions);
                }
                else Show("只核對到角色獎勵與對話，入口未核對。",Muted);
                if (g.Steps.Length>0)
                {
                    Show("依接續欄逐段列出。每段獨立對照，是否必經及分支跳轉仍待驗。",Muted);
                    foreach (var step in g.Steps)
                    {
                        Show($"對話 #{step.From.Id} → #{step.To.Id}");
                        Rules($"對話 #{step.To.Id} 入口條件",[step.Evidence]);
                    }
                }
                Show($"對話 #{g.Part} → 角色獎勵 {g.Reward} 第 {g.Position} 項 → 人物 #{id}",Teal);
            };
            int own=Array.FindIndex(routes,r=>r.Hero==c.StoryHero);
            list.SelectedIndex=selected>=0 && selected<routes.Length?selected:Math.Max(0,own);
        }

        var hosted=s.Hosted(id).GroupBy(g=>g.Role).ToArray();
        if (hosted.Length>0) Header("此人話題的角色獎勵對象");
        foreach (var recipient in hosted)
        {
            foreach (var g in recipient)
                body.Children.Add(Note($"話題 #{g.Meeting!.Topic} → 對話 #{g.Part} → 角色獎勵 {g.Reward}　{Person(g.Role)}"));
            body.Children.Add(ActionButton($"查看獎勵人物 #{recipient.Key}",()=>follow(recipient.Key),true));
        }
        foreach (var group in s.Relations(id).GroupBy(r=>r.From==id?r.To:r.From))
        {
            Header("人物在隊條件與角色獎勵");
            body.Children.Add(Note("逐事件列出關係方向，其他條件另核。"));
            foreach (var r in group) body.Children.Add(Note(r.Describe(Person),Dark));
            if (db.Locations.People.ContainsKey(group.Key))
                body.Children.Add(ActionButton($"查看關聯人物 #{group.Key}",()=>follow(group.Key),true));
        }
        var changes=s.Changes(id).ToArray();
        if (changes.Length>0)
        {
            Header("離隊與重新入隊　·　設定紀錄");
            foreach (var (part,a) in changes)
            {
                string leave=a.Type==17?"　永久離隊欄 "+(a.Args.Length==2?a.Args[1]:"未核對"):"";
                body.Children.Add(Note($"對話 #{part} → {a.Name}{leave}　·　{a.Key}",Dark));
            }
        }
        var speech=s.Speakers(id).GroupBy(x=>x.Part).ToArray();
        if (speech.Length>0)
        {
            Header("共同發言　·　僅記同場");
            var shared=Menu("共同發言",speech.Select(g=>$"對話 #{g.Key}　·　另有 {g.Count()} 位發言者").ToArray());
            var others=Note("",Dark);
            shared.SelectionChanged+=(_,_)=>
            {
                if (shared.SelectedIndex<0) return;
                var group=speech[shared.SelectedIndex];
                others.Text=$"對話 #{group.Key}　"+string.Join("、",group.Select(x=>Person(x.Other)));
            };
            body.Children.Add(shared);
            body.Children.Add(others);
            shared.SelectedIndex=0;
        }
    }

    private static void CrewTasks(StackPanel body,WorldCatalog c,int id,int level,Action<int>? followTask)
    {
        var stories=DiscoveryCatalog.Current.Stories;
        var tasks=from task in stories.Tasks.Values
                  let key=StoryNode.Task(task)
                  let progress=c.Proofs.GetValueOrDefault(key)
                  let available=ReferenceEquals(c.ResolveTask(task.Id),task)
                  where level==2 || available && progress is {Conflict:false} && (progress.Active==true || progress.Done==true)
                  let links=Recruitment.ForTask(task).Where(row=>row.Role==id &&
                      (row.Hero==0 || row.Hero==c.StoryHero)).ToArray()
                  where links.Length>0
                  orderby task.Id
                  select (task,key,available,links);
        var rows=tasks.ToArray();
        if (rows.Length==0) return;
        body.Children.Add(Line(LabelText(level==2?"本槽主角的夥伴相關任務":"本槽公開任務",15,Teal,true)));
        foreach (var (task,key,available,links) in rows)
        {
            string uses=level==2?"　·　"+string.Join("、",links.Select(row=>row.Label).Distinct()):"";
            string state=available?c.Status(key).Progress:"任務實例未能唯一核對";
            body.Children.Add(Note($"{task.Name} #{task.Id}　·　{state}{uses}",Dark));
            if (available && followTask!=null)
                body.Children.Add(ActionButton($"查看任務 #{task.Id}",()=>followTask(task.Id),true));
        }
    }

    private static void CrewNext(StackPanel panel,WorldCatalog c,RecruitmentRoute route,RecruitmentStatus status,Action<int>? followTask)
    {
        var data=DiscoveryCatalog.Current;
        void Add(string action)=>panel.Children.Add(Note(action,Teal));
        if (route.Hero>0 && c.StoryHero!=route.Hero)
        {
            Add("查閱路線　"+(data.Locations.People.GetValueOrDefault(route.Hero)?.Title??$"主角 #{route.Hero}")+
                "。本槽進度適用於上方標示的本槽主角。");
            foreach (var link in route.TaskLinks.Reverse())
            {
                var task=data.Stories.Tasks[link.Task];
                panel.Children.Add(Note($"{link.Label}　{task.Name} #{task.Id}"));
                if (followTask!=null && ReferenceEquals(c.ResolveTask(task.Id),task))
                    panel.Children.Add(ActionButton($"查看任務 #{task.Id}",()=>followTask(task.Id),true));
            }
            return;
        }
        if (status.Kind==RecruitmentState.Joined)
        {
            Add($"目前已入隊（{status.Roster}）。可查看上方相關任務或回顧本路線。");
            return;
        }
        if (status.Kind==RecruitmentState.Departed)
        {
            Add("下一步　查閱下方的離隊與重逢，核對是否有本槽適用的回歸條件。");
            return;
        }
        var related=route.TaskLinks.Where(link=>c.ResolveTask(link.Task) is {Dynamic:false}).ToArray();
        var exits=related.SelectMany(link=>c.NextQuests(new("任務",link.Task),2))
            .Where(exit=>exit.Target==new StoryNode("人物",route.Role) && route.Grant.Event!=null ||
                exit.Target.Kind=="任務" && related.Any(link=>link.Task==exit.Target.Id))
            .DistinctBy(exit=>(exit.Target,exit.Step,exit.Place)).ToArray();
        if (exits.Length>0)
        {
            foreach (var next in exits)
            {
                Add("下一步　"+next.Action);
                panel.Children.Add(Note($"{next.Need}\n{next.Check}"));
            }
            return;
        }
        if (related.Select(link=>new StoryNode("任務",link.Task)).FirstOrDefault(task=>
            c.Proofs.GetValueOrDefault(task) is {Active:true,Done:not true,Conflict:false}) is {Id:>0} active)
        {
            var current=c.CurrentGoals(active).ToArray();
            foreach (var step in current)
            {
                var guide=c.GuideStep(active,step,2);
                Add("下一步　"+guide.Action);
                panel.Children.Add(Note(guide.Completion));
            }
            if (current.Length==0) Add("下一步　從任務簿核對已啟用的目標。");
            return;
        }

        if (route.Grant.Meeting is { } meeting)
        {
            Add($"下一步候選　前往{WorldPorts.Name(meeting.Port)}，確認人物是否出現及話題是否開放。");
            panel.Children.Add(Note("對話獎勵是招募線索。交談後回讀持有名冊。"));
            return;
        }
        var first=related.LastOrDefault();
        var entry=first?.Entry??route.Grant.Event;
        if (entry!=null && entry.Sites.Length>0)
        {
            string place=entry.Source=="設施事件" && data.Locations.FacilityEntrances.TryGetValue(entry.Id,out var sites)?
                string.Join("、",sites.Distinct()):entry.Location;
            Add($"下一步候選　先核對名冊及下列事件條件，再到{place}查看是否出現對話。");
        }
        else Add("接取位置未確認。先核對任務簿、已知對話及持有名冊。");
    }


}
