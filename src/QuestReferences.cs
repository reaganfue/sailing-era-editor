using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

// 只有定義、沒有引用者的條件鍵不參與反查。書目、議會及線索都保留原表的欄位用途。
internal sealed record QuestReference(StoryNode Target,string Name,string Key,string[] Opening,string Place="",
    ReadingBook? Book=null);

internal sealed partial class WorldStories
{
    internal Dictionary<StoryNode,List<QuestReference>> References { get; }=[];
    internal Dictionary<int,List<StoryEvent>> DiscoveryEvents { get; }=[];
    internal Dictionary<int,(string Key,int Dlc)> DiscoveryGates { get; }=[];

    internal void LoadReferences(AtlasTables t,ReadingBook[] books)
    {
        void Register(QuestReference reference)
        {
            if (Conditions.GetValueOrDefault(reference.Key) is not {Aligned:true,Result:null} rule) return;
            for (int i=0;i<rule.Types.Length;i++)
            {
                if (rule.Types[i] is not (4 or 6) || rule.Amount[i]!=1 || rule.SubjectId(i)<=0 ||
                    rule.Param2[rule.Param2.Length==1?0:i]!=0) continue;
                var source=new StoryNode(rule.Types[i]==4?"對話段":"任務",rule.SubjectId(i));
                if (!References.TryGetValue(source,out var list)) References[source]=list=[];
                list.Add(reference);
            }
        }
        foreach (int row in t.Rows(158012))
            Register(new(new("線索",t.Number(row,0)),t.Caption(row,1),t.Text(row,8),[]));
        var targets=t.Rows(4084168).ToDictionary(r=>t.Number(r,0));
        foreach (int row in t.Rows(4087864))
        {
            int id=t.Number(row,0);
            string name=t.Caption(row,4);
            string[] open=t.Strings(row,2);
            foreach (string key in open) Register(new(new("議會任務",id),name,key,[]));
            if (targets.TryGetValue(t.Number(row,8),out int target))
                foreach (string key in t.Strings(target,2)) Register(new(new("議會目標",id),name,key,open));
        }
        var events=t.Rows(1683964).ToDictionary(r=>t.Number(r,0));
        foreach (int row in t.Rows(252452))
        {
            int discovery=t.Number(row,0);
            if (t.Strings(row,15) is [var key]) DiscoveryGates[discovery]=(key,t.Number(row,20));
            foreach (int id in t.Values(row,16))
            {
                if (!events.TryGetValue(id,out int ev)) continue;
                if (!DiscoveryEvents.TryGetValue(discovery,out var list)) DiscoveryEvents[discovery]=list=[];
                list.Add(new("發現事件",id,t.Strings(ev,2),t.Text(ev,3),[]));
            }
        }
        var catalog=books.ToDictionary(b=>b.Id);
        foreach (int college in t.Rows(228388))
        {
            int[] ids=t.Values(college,7);
            string[] keys=t.Strings(college,8);
            if (ids.Length!=keys.Length) continue;
            string school=t.Names.GetValueOrDefault($"College_Name_{t.Number(college,0)}","");
            for (int i=0;i<ids.Length;i++)
                if (catalog.TryGetValue(ids[i],out var book) && school!="" && book.School.Split('、').Contains(school))
                    Register(new(new("書籍",ids[i]),book.Name,keys[i],[],school,book));
        }
    }
}

internal sealed partial class WorldCatalog
{
    private IEnumerable<QuestReference> EndReferences(HashSet<StoryNode> last)=>
        last.SelectMany(n=>DiscoveryCatalog.Current.Stories.References.GetValueOrDefault(n)??[])
            .Where(r=>Applicable(r.Key)).Distinct();

    private IEnumerable<QuestExit> RelatedChecks(HashSet<StoryNode> last)
    {
        var stories=DiscoveryCatalog.Current.Stories;
        foreach (var r in EndReferences(last))
        {
            if (r.Target.Kind=="線索") continue;
            string proof=$"{r.Target}　{r.Name}，條件 {r.Key}。"+Conditions(r.Key);
            string need=TriggerNeeds(stories.Conditions[r.Key]);
            if (r.Book is { } book)
            {
                string language=string.Join("、",book.Languages.Select(RoleLanguages.Name));
                need+="\n閱讀語言　"+(language==""?"未確認":language);
                foreach (var term in book.Terms)
                {
                    string values=string.Join("、",term.Requirements.Select(x=>x.Type switch
                    {
                        2=>$"{RoleNames.Skill(x.Id)} {x.Value}",1=>$"{RoleNames.Stat(x.Id)} {x.Value}",_=>"需求未確認"
                    }));
                    need+=$"\n「{term.Name}」"+(values==""?"需求未確認":values);
                }
                var readers=Members.Values.Where(m=>m.Languages.InTeam).Select(m=>m.Reading(book)).ToArray();
                if (readers.Length==0) need+="\n同行者的語言與技能未讀。";
                else
                {
                    need+="\n展開接續依據，逐人核對語言與能力差額。";
                    proof+="\n"+string.Join("\n",readers);
                }
                string check="先核對學院藏書及閱讀條件。";
                if (book.DiscoveryId>0)
                {
                    check+=$"閱讀後另查「{GuideAtlas(AtlasKind.Discovery,book.DiscoveryId,"發現物")}」的線索與發現紀錄。";
                    foreach (var ev in stories.DiscoveryEvents.GetValueOrDefault(book.DiscoveryId)??[])
                    foreach (string key in ev.Conditions.Where(Applicable))
                    {
                        var rule=stories.Conditions[key];
                        for (int i=0;i<rule.Types.Length;i++)
                        {
                            if (rule.Types[i]!=26 || !stories.Goals.ContainsKey(rule.SubjectId(i))) continue;
                            var step=new StoryNode("目標",rule.SubjectId(i));
                            foreach (var owner in Graph.In(step).Where(e=>!e.Candidate && Definition(e.From)?.Type==1))
                            {
                                if (Definition(owner.From)?.Role!=StoryHero) continue;
                                check+=$"回查「{Definition(owner.From)?.Name}」{step}，啟用參數 {rule.Amount[i]}，結算另查。";
                                proof+=$"\n發現物 #{book.DiscoveryId} → 發現事件 #{ev.Id} → {key}。"+Conditions(key);
                            }
                        }
                    }
                }
                yield return new(r.Target,null,r.Place,$"到{r.Place}查找{r.Name}。",need,check,proof,Trigger:stories.Conditions[r.Key]);
                continue;
            }
            bool goal=r.Target.Kind=="議會目標";
            if (goal)
            {
                var keys=r.Opening.Where(Applicable).ToArray();
                if (keys.Length==0) continue;
                need="接取條件　"+string.Join(" 或 ",keys.Select(k=>TriggerNeeds(stories.Conditions[k])))+"\n目標條件　"+need;
                proof+="接取另查　"+string.Join(" 或 ",keys.Select(Conditions));
            }
            string action=goal?"查看議會任務「"+r.Name+"」的目標結算。":"查看議會是否開放「"+r.Name+"」。";
            yield return new(r.Target,null,"",action,need,"在議會核對是否可接、已接或已完成。",proof,Trigger:stories.Conditions[r.Key]);
        }
    }
}
