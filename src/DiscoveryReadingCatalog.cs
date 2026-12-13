using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

[Flags]
internal enum ReadingGap { None=0, Clue=1, Language=2, Skill=4, Property=8 }

internal sealed record ReadingRequirement(int Type,int Id,int Value);
internal sealed record ReadingTerm(string Name,ReadingRequirement[] Requirements);
internal sealed record ReadingBook(int Id,string Name,string School,int[] Languages,ReadingTerm[] Terms,
    int ClueId,int DiscoveryId,int Dlc);

internal sealed partial class DiscoveryCatalog
{
    internal ReadingBook[] Books { get; private set; }=[];
    private sealed record Condition(int Type,long Param,long Amount,long Param2);
    private readonly Dictionary<int,Condition[]> activation=new();

    // 本版本只有 #64097 與 #64101 的 MonthRange 起訖均為同一月份。
    // 不把線索描述或書名出現的月份當成調查條件，也不外推未知的跨月區間。
    private static int SingleMonth(Condition c)=>c.Type==15 && c.Param==c.Amount && c.Param is >=1 and <=12 &&
        c.Param2==0 ? (int)c.Param : 0;

    internal int[] DiscoveryMonths(int id)=>activation.TryGetValue(id,out var conditions)
        ? conditions.Select(SingleMonth).Where(m=>m!=0).Distinct().ToArray() : [];

    internal string ActivationHint(int id,int[] obtainedClues,int month)
    {
        if (!activation.TryGetValue(id,out var conditions) || conditions.Length==0)
            return "啟用條件未核對。";
        string Describe(Condition c)
        {
            if (SingleMonth(c) is int m && m>0)
                return $"{m}月（{(month==m ? "符合本月" : "目前月份不符")}）";
            return c.Type switch
            {
                0 => "本機表未列額外條件",
                27 when c.Param is >0 and <=int.MaxValue =>
                    $"線索 #{c.Param}（{(obtainedClues.Contains((int)c.Param) ? "已取得" : "未見紀錄")}）",
                4 => $"對話 #{c.Param} 結束紀錄待核對",
                5 => $"取得物品 #{c.Param} 的紀錄待核對",
                11 => $"任務目標 #{c.Param} 完成紀錄待核對",
                _ => "條件未核對"
            };
        }
        return "啟用條件　"+string.Join("、",conditions.Select(Describe));
    }
}
