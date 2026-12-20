using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SailingEra;

internal static class StoryFeedChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Reject(Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("R08.live.b 接受了不符協定的當局攻略封包。");
    }

    internal static void Run()
    {
        const string request = """{"Protocol":"SailingEra.Story/1","Build":"12609440","Id":"d36e8700-22a3-439d-a2e7-ceb342208af3","Query":{"Items":[110],"Roles":[303],"Clues":[]}}""";
        StoryRequest Read(string text) => StoryWire.ReadRequest(Encoding.UTF8.GetBytes(text));
        var query = Read(request);
        Check(query.Id == Guid.Parse("d36e8700-22a3-439d-a2e7-ceb342208af3") && query.Query.Items is [110] &&
            query.Query.Roles is [303] && query.Query.Clues.Length == 0,
            "R08.live.a 未能辨識獨立的攻略唯讀查詢及其識別碼。");
        Reject(() => Read(request.Replace("\"Items\":", "\"Action\":\"Give\",\"Items\":")));
        Reject(() => Read(request.Replace("\"Items\":", "\"Items\":[],\"Items\":")));
        Reject(() => Read(request.Replace("110", "0")));
        Reject(() => Read(request.Replace("110", "110,110")));
        Reject(() => Read(request.Replace("12609440", "12609441")));
        Reject(() => Read(request.Replace("Story/1", "Controls/1")));
        Reject(() => Read(request[..^1]));
        const string reply = """{"Protocol":"SailingEra.Story/1","Build":"12609440","Id":"d36e8700-22a3-439d-a2e7-ceb342208af3","Frame":{"Build":"12609440","SessionId":"d6ea408e-aa32-42c0-af11-cad8e9be6416","Sequence":1,"Hero":153,"Scene":32,"Slot":null,"Port":237,"Date":"1478-10-19","TotalDays":52,"TracingTask":45301,"Doing":[{"Id":45301,"Group":null,"RemainingDays":null,"Objectives":null,"Extra":[]}],"Done":[123],"Items":[{"Id":110,"Count":0}],"Roles":[],"Clues":[]}}""";
        StoryFrame? Parse(string text) => StoryWire.ReadReply(Encoding.UTF8.GetBytes(text), query);
        var frame = Parse(reply)!;
        Check(frame.Date == new DateOnly(1478,10,19) && frame.Items is [{ Id:110, Count:0 }] &&
            frame.TracingTask == 45301 && frame.Doing is [{ Group:null, Objectives:null, Extra:[] }] &&
            frame.Done is [123] && frame.Roles.Length == 0,
            "R08.live.a 未收到同一查詢的當局任務、日期與庫存。");
        foreach (var (expected, bad) in new[] { ("12609440","12609441"), ("d36e8700","d36e8701"),
            ("\"Sequence\":1","\"Sequence\":0"), ("\"Count\":0","\"Count\":-1"), ("110","111"),
            ("\"Count\":0","\"Count\":2,\"Count\":0"), ("\"Group\":null,",""), ("[123]","[45301]"),
            ("\"Hero\":153","\"Hero\":0"), ("\"Slot\":null","\"Slot\":8"),
            ("\"TracingTask\":45301","\"TracingTask\":999"),
            ("[123]","[123,123]"), ("[123]","[0]"), ("10-19","02-30"), ("\"Roles\":[]","\"Roles\":[null]") })
            Reject(() => Parse(reply.Replace(expected,bad)));
        Source(frame);
        Switching(frame);
        Task.Run(() => Desktop(frame)).GetAwaiter().GetResult();
        Task.Run(Bridge).GetAwaiter().GetResult();
        Console.WriteLine("通過當局攻略的唯讀封包、切場重讀、取消與本機管道測試。僅模擬遊戲資料。");
    }

    private sealed class Bag
    {
        internal int Inventory = 1, Writes, Reads;
        internal Action? BeforeRead;
        public int GetItemAmount(int id)
        {
            Reads++;
            BeforeRead?.Invoke();
            return id switch { 110 => Inventory, 114 => 0, _ => throw new ArgumentException() };
        }
        public int GetTotalCargoAmount(int id) => id == 110 ? 7 : -1;
        public void AddItem(int id, int quantity, bool limit) => Writes++;
    }

    private sealed class People
    {
        public object? FindHoldRole(int id) => id == 303 ? new { RoleId=303, Level=4, IsInTeam=false } : null;
    }

    private sealed class Clues
    {
        public object? FindClue(int id) => id == 64097 ? new object() : null;
        public int FindCompletedClue(int id) => id == 11 ? 11 : 0;
    }

    private static void Source(StoryFrame frame)
    {
        var bag = new Bag();
        var active = new List<object> { new { TaskId=45301, CurObjectiveGroup=1, RemianDays=0,
            TaskObjectives=new List<object> { new { Id=42, Index=1, Amount=3, IsDone=false, IsActive=true } },
            ExtraTaskObjectives=new List<object>() }, new { TaskId=998201 } };
        var data = new
        {
            PlayerBag=bag, PlayerRole=new People(), ClueData=new Clues(),
            PlayerTask=new { TracingTask=45301, DoingTasks=active,
                DoneTasks=new Dictionary<int,object> { [77]=new { TaskId=77 } } },
            WorldTimeDataDB=new { GameYear=1456, GameMonth=5, GameDay=31, TotalGameDay=111 }
        };
        var query = new StoryQuery([110,114,118],[303,304],[64097,11]);
        StoryFrame Capture() => GameStoryData.Read(data,query,frame);
        var first = Capture();
        Check(first?.Doing is [{ Id:45301,Group:1,RemainingDays:0,Extra:[],
                Objectives:[{ Id:42,Index:1,Amount:3,IsActive:true,IsDone:false }] },
                { Id:998201,Group:null,RemainingDays:null,Objectives:null }] && first.Done is [77] &&
            first.Date == new DateOnly(1456,5,31) && first.TotalDays == 111 && first.TracingTask == 45301 &&
            first.Items is [{Id:110,Count:1},{Id:114,Count:0}] &&
            first.Roles is [{Id:303,Held:true,Level:4,InTeam:false},{Id:304,Held:false,Level:null}] &&
            first.Clues is [{Id:64097,Held:true,Completed:0},{Id:11,Held:false,Completed:11}],
            "R08.live.a 未能由假遊戲讀取任務、額外目標、日期及指定對象或混淆了缺欄與零。");
        bag.Inventory++;
        Check(Capture()?.Items is [{Id:110,Count:2},{Id:114,Count:0}] && first!.Items[0].Count == 1 &&
            bag.Writes == 0, "R08.live.a 背包變動未即時重讀、污染前批或曾呼叫加入物品。");
        bag.Inventory = 0;
        active[0] = new { TaskId=45301, CurObjectiveGroup=2,
            TaskObjectives=new List<object> { new { Id=42, Index=1, Amount=3, IsDone=true, IsActive=false } },
            ExtraTaskObjectives=new List<object> { new { Id=77, Index=2, Amount=0, IsDone=false, IsActive=true } } };
        Check(Capture() is { Items:[{Id:110,Count:0},_], Doing:[{ Group:2,
            Objectives:[{ Id:42,IsDone:true,IsActive:false }], Extra:[{ Id:77,IsActive:true,Amount:0 }] },_] },
            "交付歸零時遺失完成旗標，或主目標與額外目標混用。");
        var missing = GameStoryData.Read(new { PlayerTask=new { DoingTasks=1 } },query,first!);
        Check(missing is { Date:null,TotalDays:null,Doing:null,Done:null,TracingTask:null,Items:[],Roles:[],Clues:[] },
            "R08.live.a 缺欄或未知集合沿用了舊讀值。");
    }

    private static void Switching(StoryFrame frame)
    {
        var bag = new Bag();
        var data = new { PlayerBag=bag };
        var query = new StoryQuery([110],[],[]);
        var monitor = new GameStoryWatch();
        int scene = 32, generation = 1, hero = frame.Hero;
        (GameStoryIdentity,object)? Current() => (new(generation,3,scene,999,1,2,3,hero,0),data);
        StoryFrame? Capture() => monitor.Read(query,Current);
        var before = Capture()!;
        bag.BeforeRead = () => scene = 33;
        Check(Capture() == null && bag.Writes == 0,
            "R08.live.b 讀取途中切場仍回報舊局資料。");
        bag.BeforeRead = null;
        var next = Capture()!;
        Check(next.Scene == 33 && next.SessionId != before.SessionId && next.Sequence == 1 &&
            Capture() is { Sequence:2 }, "R08.live.b 切場後未取得新基線或未遞增序號。");
        scene++;
        monitor.Read(null,Current);
        scene--;
        var same = Capture()!;
        Check(same.SessionId != next.SessionId && same.Sequence == 1, "兩輪間切場再切回未換局。");
        generation++;
        bag.Inventory = 0;
        Check(Capture() == null, "同槽重讀未作廢舊查詢。");
        var reloaded = Capture()!;
        Check(reloaded.SessionId != same.SessionId && reloaded.Sequence == 1 &&
            reloaded.Items is [{ Count:0 }], "同槽載入較早進度未重讀基線。");
        hero++;
        Check(Capture() == null && Capture()?.Hero == hero, "換主角未作廢再重取。");
        Check(monitor.Read(query, () => null) == null && Capture()?.Sequence == 1, "斷線未捨棄舊局。");
    }

    private static async Task Desktop(StoryFrame frame)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        var name = "StoryFeedChecks." + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Message,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var feed = new StoryFeed(name);
        var query = new StoryQuery([110],[],[]);
        Task<StoryFrame?> Read() => feed.ReadAsync(token,query);
        var connected = pipe.WaitForConnectionAsync(token);
        var first = Read();
        Check(await Task.WhenAny(connected,first) == connected && connected.IsCompletedSuccessfully,
            "R08.live.b 桌面未建立獨立當局攻略管道。");
        pipe.ReadMode = PipeTransmissionMode.Message;
        async Task Reply()
        {
            var bytes = new byte[4096];
            int length = await pipe.ReadAsync(bytes, token);
            var request = StoryWire.ReadRequest(bytes[..length]);
            Check(request.Query.Items is [110] && pipe.IsMessageComplete, "查詢對象錯置。");
            await pipe.WriteAsync(StoryWire.Encode(new StoryReply(StoryWire.Protocol,Game.Supported,request.Id,frame)),token);
        }
        await Reply();
        Check((await first)?.Items is [{Id:110, Count:0}], "桌面未收到當局庫存。");
        var replay = Read();
        await Reply();
        try { await replay; }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("R08.live.b 桌面誤收重複批次。");
    }

    private static async Task Bridge()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        var token = timeout.Token;
        var name = "StoryFeedChecks." + Guid.NewGuid().ToString("N");
        var server = new GameStoryServer();
        var run = server.RunAsync(name, message => System.Diagnostics.Trace.WriteLine(message), token);
        var bag = new Bag();
        int generation = 1, release = 0, scene = 1;
        var data = new { PlayerBag=bag, PlayerShipHold=bag, TreasureData=new { DiscoveryTreasures=new List<int>{90101} },
            WreckData=new { DiscoveryWreck=new List<int>() } };
        Func<(GameStoryIdentity,object)?> current = () => (new(generation,2,scene,999,1,2,3,153,0),data);
        Action close = () => release++;
        void Tick() => server.Update(current,close);
        using var feed = new StoryFeed(name);
        var query = new StoryQuery([110],[],[]);
        async Task<StoryFrame?> Read()
        {
            var pending = feed.ReadAsync(token,query);
            while (!pending.IsCompleted) { Tick(); await Task.Delay(5,token); }
            return await pending;
        }
        async Task<StoryFrame?> BetweenReadAndSend(Action change)
        {
            // 先讓遊戲端完成讀取與編碼，再由下一幀核對身分，最後才允許管道傳送。
            var encoded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var resume = new ManualResetEventSlim();
            server.BeforeSend = () =>
            {
                encoded.TrySetResult();
                resume.Wait(token);
            };
            var response = feed.ReadAsync(token,query);
            try
            {
                while (!encoded.Task.IsCompleted && !response.IsCompleted) { Tick(); await Task.Delay(5,token); }
                Check(encoded.Task.IsCompleted && !response.IsCompleted, "未停在送出當局攻略前。");
                change();
                Tick();
            }
            finally
            {
                server.BeforeSend = null;
                resume.Set();
            }
            return await response;
        }
        try
        {
            Tick();
            Check(bag.Reads == 0 && release == 0, "尚未連線仍正在取進度。");
            var first = await Read();
            Check(first is { Sequence:1, Items:[{ Id:110,Count:1 }] },
                "R08.live.a 遊戲端管道未將未存檔庫存傳到桌面。");
            Check(first is {Cargo:[{Id:110,Count:7}],Treasures:[90101],Wrecks:[]}, "R16.a 管道未分列船艙與發現名單。");
            bag.Inventory = 2;
            var next = await Read();
            Check(next is { Sequence:2, Items:[{ Count:2 }] } && next.SessionId == first!.SessionId,
                "切回桌面前庫存未刷新。");
            bag.BeforeRead = () => generation++;
            Check(await Read() == null, "途中重載仍回傳了舊批次。");
            bag.BeforeRead = null;
            var reset = await Read();
            Check(reset is {Sequence:1} && reset.SessionId != first!.SessionId, "換局未建立新基線。");
            Check(await BetweenReadAndSend(() => scene++) == null,
                "R08.live.b 讀完後、送出前已切場，桌面仍收到舊場景的進度。");
            var changed = await Read();
            Check(changed is {Scene:2,Sequence:1} && changed.SessionId != reset!.SessionId,
                "切場後首批未重取。");
            Check(await BetweenReadAndSend(() => generation++) == null,
                "R08.live.b 讀完後、送出前同槽重讀，桌面仍收到舊局進度。");
            var fresh = await Read();
            Check(fresh is {Scene:2,Sequence:1} && fresh.SessionId != changed!.SessionId,
                "同槽重讀後首批未重取。");
            var stable = await BetweenReadAndSend(() => { });
            Check(stable is {Scene:2,Sequence:2} && stable.SessionId == fresh!.SessionId,
                "相同場景的正常回覆也被丟棄。");
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
            var pending = feed.ReadAsync(cancel.Token, query);
            bool refused = false;
            try { await feed.ReadAsync(token,query); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused, "未完成前送出了第二筆查詢。");
            cancel.Cancel();
            try { await pending; throw new InvalidOperationException("未取消待回覆查詢。"); }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            var again = await Read();
            Check(again is {Sequence:1} && again.SessionId != fresh!.SessionId && release > 0 &&
                bag.Writes == 0, "取消後重新連線未更換當局或觸發了寫入。");
            int prior = release, reads = bag.Reads;
            feed.Dispose();
            while (release == prior) { Tick(); await Task.Delay(5,token); }
            Tick();
            Check(bag.Reads == reads, "關閉同步後仍在讀取庫存。");
        }
        finally
        {
            timeout.Cancel();
            await run;
        }
    }
}
