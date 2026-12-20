using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

public partial class BridgeWindow
{
    private static StoryNode ReadingKey(ReadingTarget t)=>new(t.Type switch
        {0=>"語言",1=>"屬性",2=>"技能",_=>"未核對"},t.Id);

    internal static SavePlan PrepareReadingTrial(SaveFile file,int bookId,int roleId,StoryNode[] changes,WorldCatalog? source=null)
    {
        var db=DiscoveryCatalog.Current;
        var book=db.Books.SingleOrDefault(b=>b.Id==bookId) ?? throw new InvalidDataException("書籍設定未核對。");
        var reader=BookReader.ForBook(file,book).SingleOrDefault(r=>r.Role.Id==roleId)
            ?? throw new InvalidDataException("請選擇一位同行隊員。");
        var selected=reader.Targets.Where(t=>t.Selectable && changes.Contains(ReadingKey(t))).ToArray();
        if (selected.Length==0 || selected.Length!=changes.Length || changes.Distinct().Count()!=changes.Length ||
            book.Terms.Length==0 || book.Terms.Any(t=>t.Requirements.Length==0) ||
            selected.Any(t=>t.Type==2 && reader.Role.Skills.Single(s=>s.Id==t.Id).Omitted))
            throw new InvalidDataException("請只勾選已核對且仍有缺口的項目。");

        var plan=ReadingPlan(file,roleId,selected,"");
        var bytes=plan.Build();
        plan.Verify(bytes);
        var candidate=new SaveFile(bytes,file.Slot);
        var before=new WorldMember(reader.Role,reader.Languages);
        var after=new WorldMember(candidate.ReadRoles().Single(r=>r.Id==roleId),
            candidate.ReadRoleLanguages().Single(r=>r.RoleId==roleId));
        var state=file.ReadBookEntries().Single(e=>e.Id==bookId).State;
        source??=new WorldCatalog(file,SocialName);
        var graph=source.Graph;
        var related=changes.SelectMany(k=>graph.In(k)).Where(e=>e.From.Kind=="書籍" && !e.Candidate)
            .Select(e=>e.From.Id).ToHashSet();
        var shared=db.Books.Where(b=>b.Id!=bookId && related.Contains(b.Id)).ToArray();
        string Channel(ReadingBook b)=>b.ClueId==0?"未列直接線索":$"線索 #{b.ClueId}"+
            (b.DiscoveryId>0?$" → 發現物 #{b.DiscoveryId}":"");
        var lines=new List<string>
        {
            $"{book.Name} #{bookId}　·　{reader.Role.Name} #{roleId}　·　{state}",
            string.Join("、",selected.Select(t=>t.Text)),
            "試算前　"+before.ReadingStatus(book),
            "試算後　"+after.ReadingStatus(book),
            Channel(book)+"　·　閱讀、取得與登錄狀態不變"
        };
        var remaining=BookReader.ForBook(candidate,book).Single(r=>r.Role.Id==roleId).Targets
            .Where(t=>t.Selectable).Select(t=>t.Type switch
            {
                0=>RoleLanguages.Name(t.Id),
                1=>after.Role.Stats.Single(s=>s.Id==t.Id).Name+" "+t.Value,
                _=>after.Role.Skills.Single(s=>s.Id==t.Id).Name+" "+t.Value
            }).ToArray();
        if (remaining.Length>0) lines.Add("仍缺（本次不改）　"+string.Join("、",remaining));
        lines.Add($"共用門檻　另有 {shared.Length} 本書引用所選條件");
        var resources=shared.Prepend(book).SelectMany(b=>new[]{new StoryNode("線索",b.ClueId),
            new StoryNode("發現物",b.DiscoveryId)}).Where(n=>n.Id>0).Distinct();
        var branches=resources.SelectMany(k=>graph.Dependents(k,false))
            .Select(path=>string.Join(" → ",path.Select(e=>$"{e.From} · {e.Label}"+(e.Ordinal>0?$" {e.Ordinal}":""))
                .Append(path[^1].To.ToString()))).Distinct().ToArray();
        lines.Add("引用線索或發現物的任務與分支　"+(source.Scanned.GetValueOrDefault("任務關聯索引")==null?"索引未核對\n":"") + (
            branches.Length==0?"目前索引未找到直接引用":string.Join("\n",branches)));
        lines.Add("只補所選隊員的已知缺口。同項取最高門檻，保留高值、其他人、技能點、歷練、任務與獎勵。");
        lines.Add("範圍未確認　學院、互斥、觸發與跨日重算須由遊戲核對。實際閱讀可能推進劇情，請先另存。");
        foreach (var other in shared)
            lines.Add($"{other.Name} #{other.Id}　{Channel(other)}\n{before.ReadingStatus(other)} → {after.ReadingStatus(other)}");
        return plan with {Summary=string.Join("\n",lines),Build=()=>bytes.ToArray()};
    }
}
