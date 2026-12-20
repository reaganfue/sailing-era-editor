using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

// 同一原鍵只列一次。反查仍按表、持有者、用途、項序保留每一處引用。
internal sealed record ResearchEntry(string Group,StoryNode Key,string Detail,string Next,StoryEdge[] Links)
{
    internal bool DuplicateId {get;init;}
    internal bool LocalRecord {get;init;}
    internal bool Matches(object? category)=>category is null or "全部" || Equals(category,Group) ||
        DuplicateId && Equals(category,"跨表同號");
    internal IEnumerable<StoryNode> Origins=>Links.Select(l=>l.From).Prepend(Key).Distinct();
    internal string Sources=>string.Join("\n",Links.Select(l=>
        $"{l.From}　·　{l.Label}"+(l.Ordinal>0?$"　位置 {l.Ordinal}":"")+$"　{l.Evidence}"));
}

internal sealed partial class WorldCatalog
{
    private ResearchEntry[]? candidates;
    internal ResearchEntry[] Candidates=>candidates??=ScanCandidates(DiscoveryCatalog.Current.Stories).ToArray();

    internal string Proof(ResearchEntry row)
    {
        var messages=new List<string>();
        foreach (var origin in row.Origins.Where(o=>o.Kind=="一般事件"))
        {
            if (Scanned["一般事件"]==null) messages.Add($"{origin}　本槽拒讀");
            else if (Variables.FirstOrDefault(v=>v.Code=="V05" && v.Id==origin.Id)?.Event is { } ev)
                messages.Add($"{origin}　具存檔對照（根欄 23）\n"+string.Join("\n",ev.Flags.Select((g,i)=>
                    $"第 {i+1} 組　原始標記　{string.Join(" ／ ",g)}")));
            else messages.Add($"{origin}　本槽無唯一可配對紀錄");
        }
        string basis=row.Links.Length switch
        {
            0=>row.Group=="本槽查漏"?"查漏紀錄":"僅定義，未找到引用",
            1=>"單一引用",_=>$"多處引用（{row.Links.Length} 處）"
        };
        string local=row.LocalRecord?"具存檔對照，見本槽原值或定義":messages.Count>0?string.Join("\n",messages):"本槽未核對";
        return $"Build {Game.Supported}　·　本槽主角 #{StoryHero}，適用主角依條件另核\n{basis}　·　遊戲效果未驗\n{local}";
    }

    private IEnumerable<ResearchEntry> ScanCandidates(WorldStories stories)
    {
        const string lookup="比對同版原表與引用處，先核對原鍵和欄位長度。";
        const string observe="比較同一進度操作前、未操作及操作後的紀錄，再進遊戲重讀核對。";
        var ambiguous=stories.Events.Values.GroupBy(e=>e.Id).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        foreach (var e in stories.Events.Values)
        {
            bool unbound=e.Source is "港口事件" or "設施事件" or "海域事件" && e.Sites.Length==0;
            if (!unbound && !ambiguous.Contains(e.Id)) continue;
            var key=new StoryNode(e.Source,e.Id);
            var detail=$"{e.Location}\n條件鍵　{string.Join("、",e.Conditions)}\n動作鍵　{e.Action}";
            if (ambiguous.Contains(e.Id)) detail+="\n跨表同號，條件、動作和當局狀態分開核對。";
            yield return new(unbound?"未掛接":"跨表同號",key,detail,lookup,Graph.In(key).Distinct().ToArray()){DuplicateId=ambiguous.Contains(e.Id)};
        }
        foreach (var group in Graph.Unresolved().GroupBy(e=>e.To))
            yield return new("引用待查",group.Key,"未找到唯一對應的定義，保留原引用。",lookup,group.Distinct().ToArray());

        IEnumerable<ResearchEntry> Rules(IEnumerable<StoryCondition> rules,string kind)
        {
            foreach (var c in rules)
            {
                string question=c.Types.Any(t=>StoryCondition.KnownLabel(t)==null)?"含未辨識類型":"各組比較與回傳方式待驗";
                var key=new StoryNode(kind,0,c.Key);
                yield return new(c.Aligned?"語意待驗":"欄位錯長",key,question+"\n"+c.Describe(stories),
                    c.Aligned?observe:lookup,Graph.In(key).Distinct().ToArray()){LocalRecord=kind=="委託條件"};
            }
        }
        foreach (var row in Rules(stories.Conditions.Values,"條件")) yield return row;
        if (Local!=null)
            foreach (var row in Rules(Local.Conditions.Values,"委託條件")) yield return row;
        foreach (var a in stories.Actions.Values.Where(a=>a.KnownName==null))
        {
            var key=new StoryNode("動作",0,a.Key);
            yield return new("語意待驗",key,a.Caption,observe,Graph.In(key).Distinct().ToArray());
        }
        foreach (var issue in Issues)
        {
            var raw=issue.Event is { } ev ? "\n"+string.Join("\n",ev.Flags.Select((g,i)=>
                $"第 {i+1} 組　原始標記　{string.Join(" ／ ",g)}")):"";
            yield return new("本槽查漏",new(issue.Source,issue.Id),issue.Reason+raw,observe,[]){LocalRecord=issue.Event!=null};
        }
    }
}
