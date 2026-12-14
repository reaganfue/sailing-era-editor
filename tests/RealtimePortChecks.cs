using System;
using System.Linq;
using System.Threading;
using static SailingEra.RunningGame;

namespace SailingEra;

internal static class RealtimePortChecks
{
    private static void Check(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException("當前商港驗收失敗，"+message);
    }

    internal static Receipt Simulate(PortChange change,CancellationToken stop)
    {
        Check(!stop.IsCancellationRequested && change.Check(change.Before)==null,"送出無效操作");
        if (change.Stat == PortStat.Technology && change.Value == 999)
            return new(false,"模擬港口未確認",change.Before);
        var figures=change.Original;
        var outcome=change.Execute(()=>figures,(stat,value)=>
        {
            figures=figures.Set(stat,value);
            return true;
        },stop);
        var after=change.Before with {Data=change.Before.Data! with {Figures=figures}};
        Check(outcome==PortChange.Outcome.Applied && change.Matches(after),"介面目標回讀");
        return new(true,change.Stat==null ? "模擬全滿已回讀" : $"模擬{PortChange.Name(change.Stat.Value)}已回讀",after);
    }

    internal static void Run()
    {
        var start=new PortFigures(5550,80,73,0);
        var data=new Overview(153,177,204798,5304,261588,new DateOnly(1453,3,27),start);
        var game=new Status(42,DateTime.UtcNow,"原版當局","",false,data,Guid.NewGuid(),27,48);
        var all=new PortChange(game);
        Check(all.Check(game)==null && all.Target==new PortFigures(50000,1000,1000,1000),"常規目標");
        foreach (var stat in Enum.GetValues<PortStat>())
        {
            int min=stat==PortStat.Contribution ? 0 : 1;
            int max=stat==PortStat.Population ? 89999 : stat==PortStat.Contribution ? 1000 : 9999;
            var one=new PortChange(game,stat,max);
            Check(one.Check(game)==null && one.Target==start.Set(stat,max),"逐欄上限及其他欄位 "+stat);
            Check((one with {Value=max+1}).Check(game)!=null && (one with {Value=min-1}).Check(game)!=null &&
                (one with {Value=start.Get(stat)}).Check(game)!=null,"越界或無變更 "+stat);
            var high=game with {Data=data with {Figures=one.Target}};
            Check(new PortChange(high,stat,min).Check(high)==null && new PortChange(high).Target.Get(stat)==max,
                "逐欄下限、全滿不可回降 "+stat);
            Check(one.Matches(high) && !one.Matches(game),"逐欄回讀 "+stat);
        }
        var already=game with {Data=data with {Figures=PortChange.Maximum}};
        Check(new PortChange(already).Check(already)!=null,"全部超額仍補滿");
        var uncertain=game with {Data=data with {Figures=start with {ContributionKnown=false}}};
        Check(new PortChange(uncertain).Check(uncertain)!=null &&
            new PortChange(uncertain,PortStat.Contribution,100).Check(uncertain)!=null &&
            new PortChange(uncertain,PortStat.Trade,800).Check(uncertain)==null,"貢獻修正保護");
        Check(PortBaseValue(1000,30)==970 && PortBaseValue(1000,-20)==1020 &&
            PortBaseValue(1,2)==null && PortBaseValue(50000,int.MinValue)==null,"現值修正和整數邊界");
        foreach (var stale in new[]
        {
            game with {Id=43}, game with {Started=game.Started.AddSeconds(1)}, game with {Session=Guid.NewGuid()},
            game with {Session=Guid.Empty}, game with {Bridge=true}, game with {Battle=true},
            game with {Land=new(1,2,false)}, game with {Data=null}, game with {Data=data with {Port=0}},
            game with {Data=data with {Hero=154}}, game with {Data=data with {Date=data.Date.AddDays(1)}},
            game with {Data=data with {Port=175}}, game with {Data=data with {Figures=null}},
            game with {Data=data with {Figures=start with {Trade=74}}}
        }) Check(all.Check(stale)!=null,"舊命令或切場");
        foreach (var place in WorldPorts.Locations.Values)
            Check(PortChange.Available(game with {Data=data with {Port=place.Id}})==(place.Kind==1),"地點分類 "+place.Id);

        var ports=new[]{start,new PortFigures(7000,120,252,90)};
        var other=ports[1];
        int writes=0;
        bool Write(PortStat stat,int value)
        {
            writes++;
            ports[0]=ports[0].Set(stat,value);
            return true;
        }
        foreach (var stat in Enum.GetValues<PortStat>())
        {
            ports[0]=start;
            writes=0;
            var one=new PortChange(game,stat,PortChange.Maximum.Get(stat));
            Check(one.Execute(()=>ports[0],Write,default)==PortChange.Outcome.Applied && writes==1 &&
                ports[0]==start.Set(stat,one.Value) && ports[1]==other,"只改當港一列 "+stat);
        }
        ports[0]=start;
        writes=0;
        Check(all.Execute(()=>ports[0],Write,default)==PortChange.Outcome.Applied && ports[0]==all.Target &&
            ports[1]==other && writes==4,"四項設定或其他商港變動");
        Check(all.Execute(()=>ports[0],Write,default)==PortChange.Outcome.Conflict && writes==4,"重送");
        foreach (int failure in Enumerable.Range(1,4))
        {
            ports[0]=start;
            int attempts=0;
            var result=all.Execute(()=>ports[0],(s,n)=>++attempts!=failure && Write(s,n),default);
            Check(result==(failure==1 ? PortChange.Outcome.Conflict : PortChange.Outcome.Restored) &&
                ports[0]==start,"部分失敗復原 "+failure);
        }
        using var cancel=new CancellationTokenSource();
        var aborted=all.Execute(()=>ports[0],(s,n)=>{cancel.Cancel(); return Write(s,n);},cancel.Token);
        Check(aborted==PortChange.Outcome.Restored && ports[0]==start,"取消後復原");
        writes=0;
        Check(all.Execute(()=>writes==0 ? ports[0] : null,Write,default)==PortChange.Outcome.Unknown &&
            writes==1,"切場後沿用舊港位置");
        ports[0]=start;
        var conflict=all.Execute(()=>ports[0],(s,n)=>
        {
            Write(s,n);
            ports[0]=ports[0] with {Population=34567};
            return true;
        },default);
        Check(conflict==PortChange.Outcome.Unknown && ports[0].Population==34567,"覆蓋其他來源改動");
        Console.WriteLine("通過模擬當港逐欄、全滿、186 地點分類、修正值、換局、逐步失敗復原及回讀衝突。");
    }
}
