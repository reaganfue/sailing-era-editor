using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using static SailingEra.RunningGame;

namespace SailingEra;

internal enum PortStat { Population = 1, Technology = 2, Trade = 3, Contribution = 20 }

// 單列輸入的是畫面目標值。一鍵全滿使用指定基準，不覆蓋更高的既有值。
internal sealed record PortChange(Status Before, PortStat? Stat = null, int Value = 0)
{
    internal static readonly PortFigures Full = new(50000,1000,1000,1000);
    internal static readonly PortFigures Maximum = new(89999,9999,9999,1000);
    internal static string Name(PortStat stat) => stat switch
    {
        PortStat.Population => "人口", PortStat.Technology => "技術",
        PortStat.Trade => "貿易", PortStat.Contribution => "貢獻",
        _ => throw new ArgumentOutOfRangeException(nameof(stat))
    };

    internal static bool Available(Status? game) =>
        game is { Id: > 0, Bridge: false, Battle: false, Land: null, Data.Figures: not null } &&
        game.Session != Guid.Empty && WorldPorts.Kind(game.Data.Port) == 1;

    internal PortFigures Original => Before.Data!.Figures!;
    internal PortFigures Target => Stat is PortStat stat ? Original.Set(stat,Value) :
        new(Math.Max(Original.Population,Full.Population), Math.Max(Original.Technology,Full.Technology),
            Math.Max(Original.Trade,Full.Trade), Math.Max(Original.Contribution,Full.Contribution));

    internal bool SamePort(Status now) => Available(Before) && Available(now) &&
        Before.Id == now.Id && Before.Started == now.Started && Before.Session == now.Session &&
        Before.Data!.Port == now.Data!.Port && Before.Data.Hero == now.Data.Hero && Before.Data.Date == now.Data.Date;

    internal string? Check(Status now)
    {
        if (!SamePort(now)) return "當局或商港已變更，請重新核對。";
        if (Original != now.Data!.Figures) return "港口數值已變動，請按「重讀港口」。";
        if (!Original.ContributionKnown && Stat is null or PortStat.Contribution)
            return "貢獻有未核對的效果，暫停修改貢獻與一鍵全滿。";
        if (Stat is PortStat stat)
        {
            if (!Enum.IsDefined(stat)) return "不支援這項港口數值。";
            int min = stat == PortStat.Contribution ? 0 : 1;
            if (Value < min || Value > Maximum.Get(stat))
                return $"請輸入 {min} 至 {Game.Number(Maximum.Get(stat))} 的整數。";
        }
        return Target == Original ? Stat == null ? "四項均已達標。" : "與目前值相同。" : null;
    }

    internal string Preview => string.Join("　", Enum.GetValues<PortStat>().Where(s=>Stat==null || s==Stat)
        .Select(s=>$"{Name(s)} {Game.Number(Original.Get(s))} → {Game.Number(Target.Get(s))}"));

    internal bool Matches(Status now) => SamePort(now) && now.Data!.Figures == Target;

    internal enum Outcome { Applied, Conflict, Restored, Unknown }

    // 每步以同港、同一組屬性和全部現值核對。只撤銷可證實仍是本次寫入的值。
    internal Outcome Execute(Func<PortFigures?> read, Func<PortStat,int,bool> write, CancellationToken stop)
    {
        if (Check(Before) != null) return Outcome.Conflict;
        var expected = Original;
        var target = Target;
        var completed = new Stack<PortStat>();
        foreach (var stat in Enum.GetValues<PortStat>())
        {
            if (target.Get(stat) == Original.Get(stat)) continue;
            if (stop.IsCancellationRequested || read() != expected || stop.IsCancellationRequested) return Undo();
            var next = expected.Set(stat,target.Get(stat));
            bool sent = write(stat,target.Get(stat));
            var seen = read();
            if (seen == next)
            {
                completed.Push(stat);
                expected = next;
            }
            else if (seen != expected) return Outcome.Unknown;
            if (!sent || seen != next || stop.IsCancellationRequested) return Undo();
        }
        return Outcome.Applied;

        Outcome Undo()
        {
            if (completed.Count == 0) return Outcome.Conflict;
            while (completed.TryPop(out var stat))
            {
                if (read() != expected || !write(stat,Original.Get(stat))) return Outcome.Unknown;
                expected = expected.Set(stat,Original.Get(stat));
                if (read() != expected) return Outcome.Unknown;
            }
            return Outcome.Restored;
        }
    }
}
