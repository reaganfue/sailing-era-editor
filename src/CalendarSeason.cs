using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SailingEra;

// 月份來自本機的任務目標及線索文字。只用於安排日期，不推定事件前置或獎勵。
internal sealed record CalendarSeason(int Id,string Name,string Category,int First,int Last)
{
    private const string Month=@"(?<![0-9零一二三四五六七八九十])(?:1[012]|[1-9]|十一|十二|十|[一二三四五六七八九])";
    private static readonly Regex Clue=new($@"(?:每年[在的]?|每逢)(?<m>{Month})月(?:或者(?<m>{Month})月)?");
    private static readonly Regex Objective=new($@"(?<m>{Month})月份");
    private static readonly Regex Way=new($@"(?<m>{Month})月?至(?<n>{Month})月|(?<m>{Month})、(?<m>{Month})月份");
    private static int Parse(string value)=>value switch
    {
        "一"=>1,"二"=>2,"三"=>3,"四"=>4,"五"=>5,"六"=>6,"七"=>7,"八"=>8,"九"=>9,"十"=>10,
        "十一"=>11,"十二"=>12,_=>int.Parse(value,System.Globalization.CultureInfo.InvariantCulture)
    };

    internal static IEnumerable<CalendarSeason> Read(DiscoveryEntry entry)
    {
        if (entry.Category=="待調查" && DiscoveryCatalog.Current.DiscoveryMonths(entry.Id) is { Length:>0 } months)
        {
            foreach (int month in months) yield return new(entry.Id,entry.Name,entry.Category,month,month);
            yield break;
        }
        var pattern=entry.Category switch
        {
            "進行中任務"=>Objective, "現有線索"=>Clue, "待調查"=>Way, _=>null
        };
        if (pattern==null) yield break;
        var text=entry.Category=="現有線索" ? entry.Detail : entry.MonthSource;
        foreach (Match match in pattern.Matches(text))
        foreach (Capture capture in match.Groups["m"].Captures)
        {
            int start=Parse(capture.Value);
            int end=match.Groups["n"].Success ? Parse(match.Groups["n"].Value) : start;
            if (end>=start) yield return new(entry.Id,entry.Name,entry.Category,start,end);
        }
    }

    internal bool Includes(DateOnly day)=>day.Month>=First && day.Month<=Last;
    internal DateOnly? Eve(DateOnly day)
    {
        if (Includes(day)) return null;
        int year=day.Year+(day.Month>Last ? 1 : 0);
        return year>9999 ? null : new DateOnly(year,First,1).AddDays(-1);
    }

    public override string ToString()=>(First==Last ? $"{First} 月" : $"{First}–{Last} 月")+
        $"　·　{Category}　{Name} #{Id}";

    internal static string Preview(DateOnly from,DateOnly to,CalendarSeason[] hints)
    {
        if (to==from) return "";
        int a=from.Year*12+from.Month-1,b=to.Year*12+to.Month-1;
        var result=new StringBuilder($"\n跨月 {Math.Abs(b-a)} 次　·　跨季度 {Math.Abs(b/3-a/3)} 次　·　跨年 {Math.Abs(to.Year-from.Year)} 次");
        if (to<from) return result.ToString();
        foreach (var hint in hints)
        {
            // 計算首月和末月均落在兩端之間的完整區間。跨多年也只列一行。
            int start=from.Year+(from.Month>=hint.First ? 1 : 0);
            int end=to.Year-(to.Month<=hint.Last ? 1 : 0);
            var notes=new List<string>();
            if (hint.Includes(from) && (from.Year!=to.Year || !hint.Includes(to))) notes.Add("離開目前提示月份");
            if (start<=end) notes.Add(start==end ? $"略過 {start} 年的提示月份" : $"略過 {end-start+1} 次提示期間");
            if (hint.Includes(to)) notes.Add("目標日在提示月份內");
            if (hint.Eve(from)==to) notes.Add("已選提示月份前一天");
            if (notes.Count>0) result.Append($"\n{hint}　·　{string.Join("、",notes)}");
        }
        return result.ToString();
    }
}
