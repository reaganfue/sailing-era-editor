using System;

namespace SailingEra;

internal static class LiveInventoryChecks
{
    private sealed class TestBag(ItemTarget target) : ILiveInventoryGame
    {
        internal ItemTarget Active = target;
        internal int Count = 2, Calls, Refreshes;
        internal int? Room = 8;
        internal bool Offline, StaleDisplay, LostReply, SwitchOnRefresh, Refuse, Partial;
        public BagView? Read(ItemTarget item) => Offline ? null : new(Active, Count, Room, null);
        public bool TryGive(GiveItem request)
        {
            Calls++;
            if (Refuse || request.Target != Active || Offline) return false;
            int added = Partial ? 1 : request.Quantity;
            Count += added;
            Room -= added;
            if (LostReply) throw new TimeoutException("回覆中斷");
            return true;
        }
        public BagView RefreshAndRead(ItemTarget item)
        {
            Refreshes++;
            if (SwitchOnRefresh) Active = Active with { SessionId = Guid.NewGuid() };
            return new(Active, Count, Room, StaleDisplay ? 2 : Count);
        }
    }

    internal static void Run()
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("模擬背包驗收失敗，" + message);
        }

        var target = new ItemTarget(Guid.NewGuid(), "背包", 42001);
        var request = new GiveItem(Guid.NewGuid(), target, 3, 2, 8);
        var bag = new TestBag(target);
        var live = new LiveInventory(bag);
        Check(live.Submit(request) is { Status: GiveStatus.Verified, Count: 5 } &&
              bag.Count == 5 && bag.Refreshes == 1, "入庫及刷新");
        Check(live.Submit(request).Replay && bag.Calls == 1, "重送");
        Check(live.Submit(request with { Quantity = 1 }).Status == GiveStatus.Rejected &&
              bag.Calls == 1, "同編號異內容");

        void Reject(TestBag test, GiveItem command)
        {
            Check(new LiveInventory(test).Submit(command).Status == GiveStatus.Rejected &&
                  test.Calls == 0 && test.Count == 2, "未核對前不應發放");
        }
        Reject(new(target) { Offline = true }, request);
        Reject(new(target with { SessionId = Guid.NewGuid() }), request);
        Reject(new(target with { ContainerId = "貨艙" }), request);
        Reject(new(target with { ItemTid = 42002 }), request);
        Reject(new(target) { Room = 7 }, request);
        Reject(new(target) { Room = null }, request);
        Reject(new(target), request with { Before = 1 });
        Reject(new(target), request with { Quantity = 9 });
        Reject(new(target), request with { Quantity = 0 });
        Reject(new(target), request with { Before = int.MaxValue });
        Check(new LiveInventory(new TestBag(target) { Refuse = true }).Submit(request).Status
              == GiveStatus.Rejected, "遊戲拒絕");

        foreach (var test in new[] { new TestBag(target) { StaleDisplay = true }, new TestBag(target) { Partial = true },
                 new TestBag(target) { LostReply = true }, new TestBag(target) { SwitchOnRefresh = true } })
        {
            var session = new LiveInventory(test);
            Check(session.Submit(request).Status == GiveStatus.Unconfirmed &&
                  session.Submit(request) is { Status: GiveStatus.Unconfirmed, Replay: true } &&
                  test.Calls == 1 && test.Count == (test.Partial ? 3 : 5), "結果未確認時不重複給予");
        }
        Console.WriteLine("通過記憶體模擬背包驗收，遊戲內加入物品尚待實測。");
    }
}
