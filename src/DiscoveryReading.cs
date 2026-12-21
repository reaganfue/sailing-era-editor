using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed partial class SaveFile
{
    // FBCollege 的閱讀旗標與 FBKnowledge.DictBook 分開判定。圖鑑記錄的 IsNew 僅為提示。
    private HashSet<int> ReadCollegeBooks(int[] root,ReadingBook[] books)
    {
        int college=Pointer(root[7]);
        var fields=Table(college,3);
        int keys=Pointer(fields[1]), flags=Pointer(fields[2]);
        int count=Int(keys);
        Require(Size(college)==16 && fields.SequenceEqual(new[]{college+4,college+8,college+12}) &&
            count==books.Length && Int(flags)==count && flags==college+Size(college) &&
            flags+4+((count+3)&~3)==keys && keys+4+4*count==Pointer(fields[0]) && Pointer(fields[0])<Pointer(root[6]),
            "學院的閱讀旗標長度或位置未核對。");
        var known=books.Select(b=>b.Id).ToHashSet();
        var read=new HashSet<int>();
        for (int i=0;i<count;i++)
        {
            int id=Int(keys+4+4*i);
            byte flag=raw[flags+4+i];
            Require(known.Remove(id) && flag<=1,"學院書籍編號重複、缺少或閱讀狀態不明。");
            if (flag==1) read.Add(id);
        }
        var (book,_)=KnowledgeFields(root);
        int end=Pointer(book[1]);
        var records=TableVector(book[2],books.Length).ToArray();
        var logged=new HashSet<int>();
        foreach (int entry in records)
        {
            var data=Table(entry,1,2);
            Require(entry+Size(entry)<=end && logged.Add(Scalar(entry,data[0])),"書籍圖鑑位置或編號未核對。");
            end=entry;
        }
        Require(logged.SetEquals(read),"學院閱讀旗標與書籍圖鑑不一致，無法核對。");
        return read;
    }

    internal DiscoveryEntry[] ReadBookEntries()
    {
        var catalog=DiscoveryCatalog.Current;
        if (catalog.Books.Length==0) throw new InvalidDataException("無法核對本機書籍、線索及關鍵詞設定。");
        var root=Table(Pointer(12),54);
        var read=ReadCollegeBooks(root,catalog.Books);
        var clues=JournalClues(root).Select(r=>r.Entry.Id).ToHashSet();
        var discovered=JournalDiscoveries(root).Select(r=>r.Entry.Id).ToHashSet();
        var roster=ReadRoleLanguages().Where(r=>r.InTeam).ToDictionary(r=>r.RoleId);
        var team=ReadRoles().Where(r=>roster.ContainsKey(r.Id)).ToArray();
        Require(team.Length>0 && team.Length==roster.Count,"同行固定隊員與語言名冊不一致。");
        var readers=team.Select(r=>new WorldMember(r,roster[r.Id])).ToArray();
        // EKeyword.Property=1、Skill=2。逐一比較同行隊員的個人最高值，不假定不同隊員能合併滿足條件。
        var skills=team.SelectMany(r=>r.Skills).GroupBy(s=>s.Id).ToDictionary(g=>g.Key,g=>g.Max(s=>s.Value));
        var stats=team.SelectMany(r=>r.Stats).GroupBy(s=>s.Id).ToDictionary(g=>g.Key,g=>g.Max(s=>s.Value));
        DiscoveryEntry Describe(ReadingBook book)
        {
            var gaps=ReadingGap.None;
            var lines=new List<string>();
            bool held=clues.Contains(book.ClueId);
            string state=read.Contains(book.Id) ? "已讀" : "未讀";
            if (book.ClueId==0) state+=" · 未列線索";
            else
            {
                state+=held ? " · 已有線索" : " · 缺少線索";
                if (!held) gaps|=ReadingGap.Clue;
            }
            lines.Add($"館藏設定　{book.School}");
            if (book.ClueId!=0)
            {
                string link=$"線索　{catalog.Clue(book.ClueId).Name} #{book.ClueId}";
                if (book.DiscoveryId!=0)
                {
                    link+=$"　→　{catalog.Discovery(book.DiscoveryId).Name} #{book.DiscoveryId}";
                    link+=discovered.Contains(book.DiscoveryId) ? "（已登錄）" : "（未登錄）";
                    if (book.Dlc!=0) link+=$"　DLC #{book.Dlc} 條件待核對";
                }
                else link+="　·　未列直接對應的發現物";
                lines.Add(link);
            }
            foreach (int language in book.Languages)
            {
                var speakers=team.Where(r=>roster[r.Id].Known.Contains(language)).Select(r=>r.Name).ToArray();
                if (speakers.Length==0) gaps|=ReadingGap.Language;
                lines.Add($"語言　{RoleLanguages.Name(language)}　"+
                    (speakers.Length==0 ? "同行隊員缺語言" : string.Join("、",speakers)));
            }
            string Compare(ReadingRequirement item)
            {
                bool skill=item.Type==2;
                string name=skill ? RoleNames.Skill(item.Id) : RoleNames.Stat(item.Id);
                if (item.Type is not (1 or 2) || !(skill ? skills : stats).TryGetValue(item.Id,out int value))
                    return $"{name} 需求 {item.Value}（未核對）";
                bool missing=value<item.Value;
                if (missing) gaps|=skill ? ReadingGap.Skill : ReadingGap.Property;
                return $"{name} {value}/{item.Value}"+(missing ? $"（缺 {item.Value-(long)value}）" : "");
            }
            lines.Add("關鍵詞　同行固定隊員各項最高值／需求");
            foreach (var term in book.Terms)
                lines.Add($"{term.Name}　{string.Join("、",term.Requirements.Select(Compare))}");
            lines.Add("逐人核對　同一條件取最高門檻，個人缺口分開計算。");
            lines.AddRange(readers.Select(r=>r.Reading(book)));
            lines.Add("僅對照現有存檔值。學院開放、實際閱讀與取得線索的條件仍須進遊戲確認。");
            return new("閱讀找線索",book.Id,book.Name,state,string.Join("\n",lines)){ ReadingGaps=gaps,BookRead=read.Contains(book.Id) };
        }
        return catalog.Books.Select(Describe).ToArray();
    }
}

public partial class BridgeWindow
{
    internal static DiscoveryEntry[] ReadingEntries(SaveFile file)
    {
        try { return file.ReadBookEntries(); }
        catch (InvalidDataException ex) { return [new("閱讀找線索",0,"書籍資料","無法查閱",ex.Message)]; }
    }
}
