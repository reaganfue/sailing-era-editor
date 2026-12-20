using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static void CrewDetails(StackPanel body,WorldCatalog c,int id,Action<int> follow,int selected,Action<int> remember)
    {
        var db=DiscoveryCatalog.Current;
        var s=db.Stories;
        if (s.LinkError!=null)
        {
            body.Children.Add(Note("人物事件關聯未核對。"+s.LinkError));
            return;
        }
        string Person(int who)=>$"{db.Locations.People.GetValueOrDefault(who)?.Title??"姓名未核對"} #{who}";
        void Header(string title)=>body.Children.Add(Line(LabelText(title,15,Teal,true)));

        var grants=s.Grants(id);
        if (grants.Length>0)
        {
            Header("招募路徑　·　對話與角色獎勵");
            body.Children.Add(Note($"本槽名冊　{c.RosterState(id)}　·　持有及同行以根欄 19 核對，過去招募與完成情況另驗。",Dark));
            body.Children.Add(Note($"本槽主角　{Person(c.StoryHero)}。各路徑分開比對，是否已觸發或領取仍待核對。"));
            string Title(CrewGrant g)
            {
                var last=g.Steps.LastOrDefault();
                string[] keys=last!=null?[last.Evidence]:g.Event?.Conditions??[];
                var heroes=keys.Select(k=>s.Conditions.GetValueOrDefault(k)).OfType<StoryCondition>()
                    .Where(rule=>rule.Aligned).SelectMany(rule=>Enumerable.Range(0,rule.Types.Length)
                        .Where(i=>rule.Types[i]==33 && rule.Amount[i]==1 && rule.Param[i] is >0 and <=int.MaxValue)
                        .Select(i=>Person((int)rule.Param[i]))).Distinct().ToArray();
                string via=g.Event is { } ev?$"{ev.Source} #{ev.Id}":g.Meeting is { } m?$"話題 #{m.Topic} · {m.Phase}":"入口未核對";
                return $"對話 #{g.Part}　·　{via}　{string.Join("、",heroes)}";
            }
            var list=Menu("招募路徑",grants.Select(Title).ToArray());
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
                var g=grants[list.SelectedIndex];
                panel.Children.Clear();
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
            list.SelectedIndex=selected;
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
}
