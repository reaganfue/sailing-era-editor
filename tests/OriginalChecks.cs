using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace SailingEra;

internal static partial class ResearchChecks
{
    internal static void OriginalBatches(string source,string work)
    {
        var absent=RunningGame.ReadOptional<int>(()=>throw new System.IO.InvalidDataException());
        var empty=RunningGame.ReadOptional<int>(()=>[]);
        Expect(absent==null && empty is {Length:0} && RunningGame.ReadOptional<int>(()=>throw new OverflowException())==null,
            "缺欄和真正空集合混用");
        var game=new RunningGame();
        try
        {
            game.ReadStory(new([],[],[]),new System.Threading.CancellationToken(true));
            Expect(false,"取消後仍讀完原版批次");
        }
        catch (OperationCanceledException) { }
        var next=new RunningGame.StoryBatches();
        var query=new StoryQuery([17],[],[]);
        var a=new StoryFrame(Game.Supported,Guid.NewGuid(),1,153,3,0,137,new(1455,10,30),11,22,
            [new(22,1,0,[new(91,1,0,false,true)],[])],[15],[new(17,0)],[],[],null,[],null);
        StoryFrame? Read(StoryFrame x,StoryFrame y,long db=1)=>next.Accept(query,(nint)db,x,y);
        var first=Read(a,a);
        Expect(first is { Sequence:1, Cargo:null, Treasures.Length:0, Wrecks:null } &&
            first.Items.Single().Count==0 && first.Doing!.Single().RemainingDays==0,"未讀、空與零混用");
        var b=a with {Doing=[new(22,1,0,[new(91,1,2,true,false)],[])]};
        var second=Read(b,b);
        Expect(second?.Sequence==2 && second.SessionId==first!.SessionId,"當局內進度更新");
        Expect(Read(a,b)==null,"同一目標讀取中變動仍送出");
        var third=Read(b,b);
        Expect(third?.Sequence==1 && third.SessionId!=first!.SessionId,"斷續沿用舊局");
        var fourth=Read(b,b,2);
        Expect(fourth?.Sequence==1 && fourth.SessionId!=third!.SessionId,"任務資料置換未換局");
        var reload=b with {SessionId=Guid.NewGuid()};
        var fifth=Read(reload,reload,2);
        Expect(fifth?.Sequence==1 && fifth.SessionId!=fourth!.SessionId,"同槽重讀未換局");
        foreach (var invalid in new[]{a with {TracingTask=55},a with {Done=[22]},a with {Items=[new(17,-1)]},
            a with {Done=Enumerable.Range(100,4097).ToArray()},a with {Build="0"}})
            Expect(Read(invalid,invalid)==null,"非法資料成為有效當局");
    }

    internal static async Task OriginalSelection(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        w.Click("遊戲當局");
        w.Mode.SelectedIndex=2;
        var session=Guid.NewGuid();
        StoryFrame Frame(int n,int trace)=>new(Game.Supported,session,n,153,3,2,137,null,null,trace,
            [new(53090,1,null,[],[]),new(53103,1,null,[],[])],[],[],[],[]);
        var waiting=new TaskCompletionSource<StoryFrame?>();
        var fresh=new TaskCompletionSource<StoryFrame?>();
        var reload=new TaskCompletionSource<StoryFrame?>();
        int reads=0;
        w.Window.ReadGuideFrame=(q,token)=>++reads switch
        {
            1=>Task.FromResult<StoryFrame?>(Frame(1,53090)),
            2=>waiting.Task,
            3=>fresh.Task,
            _=>reload.Task.WaitAsync(token)
        };
        w.Click("跟隨遊戲進度");
        var lookup=w.Field<TextBox>("搜尋當局來源");
        lookup.Text="#23301";
        using var limit=new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
        while(reads<2) await Task.Delay(30,limit.Token);
        lookup.Text="#36010";
        waiting.SetResult(Frame(2,53103));
        while(reads<3) await Task.Delay(30,limit.Token);
        Expect(!w.Text().Contains("追蹤 #53103"),"來源換項後仍顯示前次回覆");
        fresh.SetResult(Frame(3,53103));
        await w.Idle();
        Expect(w.Text().Contains("追蹤 #53103"),"丟棄過期查詢後無法接續有效批次");
        while(reads<4) await Task.Delay(30,limit.Token);
        lookup.Text="#23301";
        reload.SetResult(Frame(1,53090) with {SessionId=Guid.NewGuid(),Items=[new(36010,9)]});
        await w.Idle();
        Expect(w.Text().Contains("追蹤 #53090") && w.Text().Contains("背包未查") && lookup.Text=="",
            "換局殘留舊來源查詢或批次");
        w.Click("暫停同步");
        w.Click("返回已存進度");
        Console.WriteLine("R21 通過分欄、序號、取消與來源換項。");
    }

    internal static async Task OriginalScreen(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        w.Click("遊戲當局");
        var choices=w.Field<ComboBox>("當局讀取方式");
        Expect(choices.SelectedIndex==0 && choices.Items.Cast<string>().SequenceEqual(new[]{"原版當局","攻略模組"}),
            "原版優先並保留模組");
        var pending=new TaskCompletionSource<StoryFrame?>();
        w.Window.ReadGuideFrame=(_,_)=>pending.Task;
        w.Click("跟隨遊戲進度");
        Expect(!choices.IsEnabled,"讀取中不得混用來源");
        w.Click("暫停同步");
        Expect(choices.IsEnabled,"暫停後可重選");
        choices.SelectedIndex=1;
        pending.SetResult(new(Game.Supported,Guid.NewGuid(),1,153,3,7,137,null,null,30901,
            [new(30901,1,null,[],[])],[],[],[],[]));
        await w.Idle();
        Expect(!w.Text().Contains("追蹤 #30901") && !w.Text().Contains("當局同步中"),"暫停後收到舊結果");
        w.Click("返回已存進度");
    }
}
