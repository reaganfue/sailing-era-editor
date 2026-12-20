using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed partial class WorldCatalog
{
    // 當甲、乙皆引用兩段對話的零值，且各自導向其中一段，才列為可能互斥。
    private IEnumerable<string> SharedChecks(StoryNode node)
    {
        var s=DiscoveryCatalog.Current.Stories;
        int[] Talks(StoryNode n)
        {
            if (!s.Events.TryGetValue((n.Kind,n.Id),out var ev) || ev.Conditions is not [var key] ||
                !s.Conditions.TryGetValue(key,out var g) || !g.Aligned) return [];
            return Enumerable.Range(0,g.Types.Length).Where(i=>g.Types[i]==4 && g.Param[i] is >0 and <=int.MaxValue &&
                g.Amount[i]==0 && g.Param2[g.Param2.Length==1?0:i]==0).Select(i=>(int)g.Param[i]).Distinct().Order().ToArray();
        }
        IEnumerable<StoryNode> Sources(int id)=>Graph.In(new("對話段",id))
            .Where(e=>e.Relation=="對話" && !e.Candidate && e.From.Kind=="動作")
            .SelectMany(e=>Graph.In(e.From)).Where(e=>!e.Candidate && e.Relation=="後續動作").Select(e=>e.From);
        var checks=Talks(node);
        foreach (int own in checks.Where(i=>Sources(i).Contains(node)))
            foreach (int other in checks.Where(i=>i!=own))
                foreach (var peer in Sources(other).Where(n=>n!=node && Talks(n).SequenceEqual(checks)))
                    yield return $"與 {peer} 共同要求核對對話 {string.Join("、",checks)} 的完成值 0。"+
                        $"各自導向 #{own}、#{other}，可能互斥，完成登記與重入未核對。";
    }

    // 這裡的互斥限一次選項結算。未取得選中紀錄時，不用出口、共同結果或歷史標記代推。
    private StoryStatus PathEvidence(StoryNode node,StoryStatus status,StoryEdge[] groups,StockTrial? trial)
    {
        var lines=new List<string>();
        if (node.Kind=="選項")
        {
            var exits=Graph.Out(node).Where(x=>x.Relation is "成功出口" or "失敗出口").ToArray();
            foreach (var exit in exits)
            {
                string hint=exit.Candidate?"　候選，停止推論":exit.To==node?"　循環，停止推論":"";
                lines.Add($"{exit.Relation}　{exit.To}　·　TalkOption 欄 {exit.Ordinal}{hint}");
            }
            if (exits.Any(x=>x.Relation=="成功出口") && exits.Any(x=>x.Relation=="失敗出口"))
                lines.Add("成功與失敗單次互斥，重入及實際選擇另核。");
            foreach (var edge in groups.Where(e=>e.Relation=="隱藏條件"))
            {
                var checks=CheckGroup(edge.To,trial).ToArray();
                bool? match=!edge.Candidate && checks.Length==1?checks[0].Match:null;
                lines.Add(match==true?"命中隱藏條件，是否仍可選待驗。":match==false?
                    "未命中此隱藏條件，仍須核對啟用條件。":"隱藏方向或組合未核對。");
            }
        }
        if (node.Kind=="對話段")
        {
            var inbound=Graph.In(node).Where(e=>!e.Candidate && e.From.Kind=="選項" &&
                e.Relation is "成功出口" or "失敗出口").ToArray();
            if (inbound.Length>1)
                lines.Add("匯合　"+string.Join("、",inbound.Select(e=>$"{e.From} {e.Relation}"))+"。不能反推已選路徑。");
        }
        if (groups.Length==1 && node.Kind.EndsWith("事件",StringComparison.Ordinal)) lines.AddRange(SharedChecks(node));
        if (groups.Length>1 && DiscoveryCatalog.Current.Stories.Events.TryGetValue((node.Kind,node.Id),out var ev))
            lines.Add($"同果 {groups.Length} 組 → 動作 {ev.Action}。保留原組序，組合方式未核對。");
        return lines.Count==0?status:status with {Evidence=status.Evidence+"\n"+string.Join("\n",lines)};
    }
}
