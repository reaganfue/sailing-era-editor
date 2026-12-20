using System;
using System.IO;
using System.Linq;

namespace SailingEra;

internal static class ImpactChecks
{
    private static void Check(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException("連動試算驗收失敗，"+message);
    }

    internal static void Preview(string root)
    {
        var file=new WorldVariableChecks.Sample(root,0).FileCopy();
        var slot=SlotSnapshot.Open(root,0);
        StoryNode latin=new("語言",11),geo=new("技能",116);
        BridgeWindow.SavePlan Trial(params StoryNode[] changes)=>BridgeWindow.PrepareReadingTrial(file,70001,131,changes);
        var one=Trial(geo);
        var copy=new SaveFile(one.Build(),0);
        Check(one.Summary.Contains("仍缺") && one.Summary.Contains("拉丁語") &&
            copy.ReadRoles().Single(r=>r.Id==131).Skills.Single(s=>s.Id==116).Value==2 &&
            copy.ReadRoleLanguages().Single(r=>r.RoleId==131).Known.SequenceEqual([15]),"R10.b 單選地理應仍缺拉丁語");
        var speech=Trial(latin);
        Check(speech.Summary.Contains("地理 1/2") && speech.Summary.Contains("仍缺"),"R10.b 單選語言卻拼入另一個人的地理");
        var both=Trial(geo,latin);
        var bytes=both.Build();
        both.Verify(bytes);
        var after=new SaveFile(bytes,0);
        var other=after.ReadRoles().Single(r=>r.Id==153);
        Check(both.Summary.Contains("試算後　個人已知門檻符合") && both.Summary.Contains("共用門檻") &&
            both.Summary.Contains("#61002") && after.ReadDiscoveryJournal().SequenceEqual(file.ReadDiscoveryJournal()) &&
            after.ReadGrowth(131)==file.ReadGrowth(131) && after.ReadRoles().Single(r=>r.Id==131).Skills.Single(s=>s.Id==113).Value==99 &&
            other.Skills.SequenceEqual(file.ReadRoles().Single(r=>r.Id==153).Skills) &&
            after.ReadBookEntries().Single(b=>b.Id==70001).State=="未讀 · 缺少線索" &&
            SlotSnapshot.Open(root,0).Fingerprint==slot.Fingerprint,"R10.b 兩項門檻或技能點、他人、閱讀與磁碟改變");
        void Reject(Action action)
        {
            try { action(); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("R10.b 接受重複、錯欄、空選、已達門檻或不同隊員");
        }
        Reject(()=>Trial());
        Reject(()=>Trial(geo,geo));
        Reject(()=>Trial(new StoryNode("屬性",116)));
        Reject(()=>Trial(new StoryNode("技能",113)));
        Reject(()=>BridgeWindow.PrepareReadingTrial(file,70001,999999,[latin]));
        Reject(()=>BridgeWindow.PrepareReadingTrial(new WorldVariableChecks.Sample(root,4).FileCopy(),70002,153,[latin]));
        Check(after.ReadRoleLanguages().Single(r=>r.RoleId==131).Known.SequenceEqual([15,11]),"R10.b 丟失原語言");
        Console.WriteLine("R10.b 通過納賽爾語言、地理、合併缺口、異常輸入與其他隊員對照。");
    }

    internal static void Links(string root)
    {
        var graph=WorldGuideChecks.Slot(root,0).Graph;
        StoryNode book=new("書籍",70001),geo=new("技能",116);
        var terms=graph.Out(book).Where(e=>e.To==geo).ToArray();
        Check(terms.Length==2 && terms.Select(e=>e.Ordinal).SequenceEqual([1,2]) &&
            terms.All(e=>e.Evidence.Contains("需求 2")) && terms[0].Evidence.Contains("北非偉大巨岩") &&
            terms[1].Evidence.Contains("駐足西望"),"R10.a 地理兩個詞條缺引用或門檻錯誤");
        Check(graph.In(new("語言",11)).Any(e=>e.From==book) && !graph.In(new("屬性",11)).Any(e=>e.From==book)
            && graph.In(geo).Select(e=>e.From).Distinct().Count()>1,"R10.a 共用地理、語言與同號屬性");
        Console.WriteLine("R10.a 通過兩個關鍵詞、共用技能與同號識別。");
    }
}
