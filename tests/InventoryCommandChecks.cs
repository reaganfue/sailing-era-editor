using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace SailingEra;

internal static class InventoryCommandChecks
{
    private const int Item = 40001;

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException("當局物品命令驗收失敗，" + message);
    }

    private static void CheckProtocol(InventoryCommand valid)
    {
        InventoryCommand? Parse(string json) =>
            InventoryCommand.Parse(Encoding.UTF8.GetBytes(json), Game.Supported, valid.InstanceId);
        var text = JsonSerializer.Serialize(valid);
        Check(Parse(text) == valid, "發放命令讀回不符");
        var lookup = valid with { Lookup = true };
        Check(Parse(JsonSerializer.Serialize(lookup)) == lookup, "查單命令讀回不符");
        foreach (var invalid in new[]
        {
            valid with { Protocol = InventoryPipe.Protocol }, valid with { Build = "0" },
            valid with { InstanceId = Guid.NewGuid() }, valid with { WriteSession = Guid.Empty },
            valid with { OperationId = Guid.Empty }, valid with { SessionId = Guid.Empty },
            valid with { HeroId = 0 }, valid with { PortId = -1 }, valid with { ItemTid = 42003 },
            valid with { Before = -1 }, valid with { Before = int.MaxValue }, valid with { Quantity = 0 },
            valid with { Quantity = valid.Room + 1 }
        })
            Check(Parse(JsonSerializer.Serialize(invalid)) == null, "接受了無效命令 " + invalid);
        foreach (string invalid in new[]
        {
            "[]", text[..^1] + ",\"Extra\":0}", text.Replace("\"Lookup\":false", "\"Quantity\":1"),
            text.Replace("\"Lookup\"", "\"Unknown\""), text.Replace(",\"Lookup\":false", "")
        })
            Check(Parse(invalid) == null, "接受缺欄、重複或未定義的命令欄位");
    }

    private sealed class Bag : ILiveInventoryGame
    {
        internal readonly ItemTarget Target = new(Guid.NewGuid(), "背包", Item);
        internal int Count = 2, Calls, Refreshes;
        internal bool Partial;
        internal int Room => 10 - Count;
        private readonly int thread = Environment.CurrentManagedThreadId;

        internal InventoryReading? Watch(int item)
        {
            Check(Environment.CurrentManagedThreadId == thread, "監看離開主執行緒");
            return item == Item ? new(Target.SessionId, 153, 175, "背包", Count, Room, Count) : null;
        }

        public BagView Read(ItemTarget target) => new(Target, Count, Room, Count);

        public bool TryGive(GiveItem request)
        {
            Check(Environment.CurrentManagedThreadId == thread && request.Target == Target, "發放執行緒或目標錯誤");
            Calls++;
            Count += Partial ? 1 : request.Quantity;
            return true;
        }

        public BagView RefreshAndRead(ItemTarget target)
        {
            Refreshes++;
            // 送出同一幀尚未渲染，下一次查單才可核對畫面。
            return new(Target, Count, Room, null);
        }
    }

    internal static async Task Run()
    {
        var bag = new Bag();
        var live = new LiveInventory(bag);
        var queue = new InventoryRequests();
        var command = new InventoryCommand(InventoryCommand.Version, Game.Supported, Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), bag.Target.SessionId, 153, 175, Item, 2, 8, 3, false);
        CheckProtocol(command);
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = stop.Token;
        using (var cancelled = new CancellationTokenSource())
        {
            var pending = queue.ExecuteAsync(command, cancelled.Token);
            cancelled.Cancel();
            queue.Update(bag.Watch, live);
            try
            {
                await pending.WaitAsync(token);
                throw new InvalidOperationException("主執行緒取件前取消，仍取得發放結果。");
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            Check(bag.Calls == 0 && bag.Count == 2, "已取消的指令仍入庫");
        }

        string pipe = $"SailingEra.CommandTests.{Guid.NewGuid():N}";
        var received = new ConcurrentQueue<InventoryCommand>();
        async Task<GiveResult> Execute(InventoryCommand value, CancellationToken cancel)
        {
            received.Enqueue(value);
            var result = await queue.ExecuteAsync(value, cancel);
            if (!value.Lookup && value.OperationId == command.OperationId)
                throw new IOException("模擬遊戲已入庫，第一份收據送出前斷線。");
            return result;
        }
        void CheckExchange(GiveItem request)
        {
            var pair = received.ToArray();
            Check(pair.Length == 2 && !pair[0].Lookup && pair[0].Request() == request &&
                pair[1] == (pair[0] with { Lookup = true }), "未依原命令查單，或重送了發放命令");
            received.Clear();
        }

        var frames = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        frames.Tick += (_, _) => queue.Update(bag.Watch, live);
        var server = InventoryServer.RunAsync(pipe, queue.ReadAsync, Console.WriteLine, token, Execute);
        frames.Start();
        try
        {
            InventoryPipe.Reply old;
            await using (var prior = InventoryPipe.WatchAsync(pipe, Item, token).GetAsyncEnumerator())
            {
                Check(await prior.MoveNextAsync(), "未取得第一次監看資料");
                old = prior.Current;
            }
            await using var reader = InventoryPipe.WatchAsync(pipe, Item, token).GetAsyncEnumerator();
            Check(await reader.MoveNextAsync(), "重新連線時未取得背包");
            var preview = reader.Current;
            Check(preview.Bag == old.Bag && old.WriteSession != Guid.Empty && preview.WriteSession != Guid.Empty &&
                preview.WriteSession != old.WriteSession, "重連後仍沿用舊預覽");
            var stale = await InventoryPipe.GiveAsync(pipe, old, command.Request(), token);
            Check(stale.Status == GiveStatus.Rejected && received.IsEmpty && bag.Calls == 0,
                "舊連線的命令送到主執行緒");

            var confirmed = await InventoryPipe.GiveAsync(pipe, preview, command.Request(), token);
            CheckExchange(command.Request());
            Check(confirmed is { Status: GiveStatus.Verified, Replay: true, Count: 5 } &&
                bag.Count == 5 && bag.Calls == 1 && bag.Refreshes == 1, "遺失收據後未依延遲畫面確認一次入庫");

            Check(await reader.MoveNextAsync() && reader.Current.Bag.Count == 5, "未從監看讀回 5 件");
            bag.Partial = true;
            var next = new GiveItem(Guid.NewGuid(), bag.Target, 3, 5, bag.Room);
            var partial = await InventoryPipe.GiveAsync(pipe, reader.Current, next, token);
            CheckExchange(next);
            Check(partial is { Status: GiveStatus.Unconfirmed, Replay: true, Count: 6 } &&
                bag.Calls == 2 && bag.Refreshes == 2 && bag.Count == 6, "部分入庫誤報完成或重複發放");
            bag.Count = 8;
            Check(live.Lookup(next) is { Status: GiveStatus.Unconfirmed, Count: 6 } &&
                !live.Lookup(next with { Quantity = 1 }).Replay && bag.Calls == 2,
                "後續取得的物品或同編號不同內容覆蓋原收據");
        }
        finally
        {
            frames.Stop();
            stop.Cancel();
            await server.WaitAsync(TimeSpan.FromSeconds(3));
        }
        Console.WriteLine("通過當局物品命令、舊連線、取消、遺失收據與部分入庫查單，使用模擬背包。");
    }
}
