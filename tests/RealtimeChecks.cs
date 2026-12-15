using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace SailingEra;

internal static class RealtimeChecks
{
    private sealed class Supply(int id) : ISupplyLock
    {
        public IntPtr Identity { get; } = new(id);
        public bool Locked { get; set; }
        public bool External { get; set; }
    }

    private sealed class GameStub(Supply supply) : IVoyageGame
    {
        public float Speed { get; set; } = 1.25f;
        internal Voyage Current = new(Guid.NewGuid(), 153, 0, 4000000000L, 230, "", supply);
        internal bool Loaded = true;
        public Voyage? Read() => Loaded ? Current : null;
    }

    private sealed class TestHulls : IPlayerHulls
    {
        public IntPtr Identity => new(321);
        public bool Locked { get; set; }
        public bool PlayerOnly { get; set; }
        public bool Valid = true;
        public (bool Aging, bool Repair) Last;
        public bool Maintain(bool aging, bool repair)
        {
            Last = (aging, repair);
            return Valid;
        }
    }

    private static readonly RealtimeRequest Read = new(RealtimeRequest.Version, Game.Supported, Guid.Empty, "Read", 0, 0);
    private static RealtimeRequest Command(RealtimeState state, string action, float speed = 0) =>
        Read with { Action = action, SessionId = state.SessionId, ExpectedSpeed = state.Speed, Speed = speed };

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    internal static async Task Run()
    {
        Balances();
        LandClock();
        TestProtection();
        Effects();
        Interruptions();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await CheckReplies(stop.Token);
        await Connection(stop.Token);
        Console.WriteLine("通過即時航行模擬與本機管道測試，含倍率、水糧、切場、暫停、逾時復原及重連。未連接遊戲。");
    }

    private static void TestProtection()
    {
        var hulls = new TestHulls();
        var game = new GameStub(new Supply(1));
        game.Current = game.Current with { Hulls = hulls };
        var controls = new RealtimeControls(game);
        var first = controls.Handle(Read);
        var reply = controls.Handle(Command(first,"HullOn"));
        Check(!hulls.Locked && reply.Fleet == (HullState.Available | HullState.Repair), "不可讓共用設定保護 NPC。");
        controls.Handle(Command(first,"AgeOn"));
        controls.Handle(null);
        Check(hulls.Last == (true,true), "未在遊戲更新時維護船體。");
        controls.Handle(Command(first,"HullOff"));
        Check(hulls.Last == (true,false), "關閉當幀仍在修復船體。");
        controls.Handle(null);
        Check(hulls.Last == (true,false), "關閉耐久誤停上限復原。");
        hulls.PlayerOnly = true;
        reply = controls.Handle(Command(first,"HullOn"));
        Check(hulls.Locked && reply.Fleet.HasFlag(HullState.Prevent), "玩家專屬船體保護未回讀。");
        game.Current = game.Current with { Blocked = "戰鬥", Lock = null };
        var battle = controls.Handle(Read);
        Check(!hulls.Locked && !battle.Active && battle.SessionId != first.SessionId, "進戰鬥未解除原控制。");
        reply = controls.Handle(Command(battle, "HullOn"));
        Check(hulls.Locked && reply.Valid(Game.Supported) && !reply.OwnSpeed, "戰鬥期間無法獨立開啟保護。");
        hulls.PlayerOnly = false;
        controls.Handle(null);
        Check(!hulls.Locked, "陣營篩選改變後未停止保護。");
        hulls.PlayerOnly = hulls.Locked = true;
        controls.Handle(Command(battle, "HullOn"));
        controls.Restore();
        Check(hulls.Locked, "覆蓋外部啟用的船體保護。");
        hulls.Locked = false;
        var lockSupply = new Supply(9);
        game.Current = game.Current with { Blocked = "", Lock = lockSupply };
        var next = controls.Handle(Read);
        controls.Handle(Command(next, "HullOn"));
        controls.Handle(Command(next, "SupplyOn"));
        controls.Handle(Command(next, "Speed", 2));
        Check(game.Speed == 2 && lockSupply.Locked, "未同時啟用航行控制。");
        hulls.Valid = false;
        controls.Handle(null);
        Check(!hulls.Locked && !lockSupply.Locked && game.Speed == next.Speed, "失去艦隊後未復原。");
        Console.WriteLine("通過模組船體模擬，含玩家限定、敵我共用拒絕、老化、進戰鬥、外部開關與失效復原。");
    }

    private static void LandClock()
    {
        var game = new RunningGame.Status(42, DateTime.UtcNow, "", "", false,
            new(153, 0, 100, 20, 0, new DateOnly(1453, 12, 31)), Guid.NewGuid(), Land: new(101, 50, false, 0));
        var watch = RunningGame.Watch.Bind(game, FleetEffect.LandTime, null)!;
        var during = game with { Land = game.Land! with { Supply = 30, InEvent = true } };
        Check(watch.Accepts(during) && watch.LandTarget(during) == null && !watch.Accepts(game with { Land = null }) &&
            !watch.Accepts(game with { Bridge = true }) && !watch.Accepts(game with { Session = Guid.NewGuid() }) &&
            RunningGame.Watch.Bind(game with { Land = new(101, 50, false) }, FleetEffect.LandTime | FleetEffect.LandSupply,
                watch)?.Effects == FleetEffect.LandSupply, "時間控制誤用其他場景、補給或缺少天數的資料。");

        // 僅使用測試程序內不可執行的資料副本，驗證實際讀回及復原，不連接遊戲。
        byte[] before = new byte[224];
        Convert.FromHexString("48895C2408574883").CopyTo(before, 0);
        Convert.FromHexString("E800B54700488B0D").CopyTo(before, 0x8B);
        Convert.FromHexString("899FC8000000488B").CopyTo(before, 0xC9);
        var buffer = Marshal.AllocHGlobal(before.Length);
        try
        {
            Marshal.Copy(before, 0, buffer, before.Length);
            using var self = Process.GetCurrentProcess();
            var clock = new RunningGame.LandTimeLock(self.SafeHandle, buffer, game.Session, 0, game.Data!.Date);
            Check(!clock.Hold(game, new CancellationToken(true)) && Marshal.ReadByte(buffer) == before[0],
                "已取消仍鎖定。");
            Check(clock.Hold(game, default) && clock.Hold(during, default) && Marshal.ReadByte(buffer) == 0xC3,
                "探險開始或事件期間未維持時間控制。");
            Check(!clock.Hold(game with { Data = game.Data with { Date = game.Data.Date.AddDays(1) } }, default) &&
                !clock.Hold(game with { Land = game.Land with { Days = 1 } }, default), "日期或天數異常仍宣告鎖定。");
            using var other = Process.GetCurrentProcess();
            var second = new RunningGame.LandTimeLock(other.SafeHandle, buffer, game.Session, 0, game.Data.Date);
            Check(!second.Hold(game, default) && second.Restore() && Marshal.ReadByte(buffer) == 0xC3,
                "接管或解除其他來源的控制。");
            Marshal.WriteByte(buffer, 1, 0);
            Check(!clock.Hold(game, default) && !clock.Restore() && Marshal.ReadByte(buffer, 1) == 0,
                "偵測到外部變動仍覆寫。");
            Marshal.WriteByte(buffer, 1, before[1]);
            Check(clock.Restore(), "無法解除探險時間鎖定。");
            byte[] after = new byte[before.Length];
            Marshal.Copy(buffer, after, 0, after.Length);
            Check(before.SequenceEqual(after), "停用後計時入口未完整復原。");
        }
        finally { Marshal.FreeHGlobal(buffer); }
        Console.WriteLine("通過探險時間隔離讀寫、跨年與天數變動偵測、取消、事件、外部變動和復原。");
    }

    private static void Balances()
    {
        RealtimePortChecks.Run();
        var current = new RunningGame.Status(10, DateTime.UtcNow, "原版當局", "", false,
            new(153, 177, 123456, 5304, 230, new DateOnly(1453,3,27)), Guid.NewGuid(), 27, 48, 1,
            Readings: new(260, true, 60, 80, 100, null));
        var coins = new BalanceChange(current, BalanceKind.Coins, 456789);
        var paid = current with { Data = current.Data! with { Coins = 7 } };
        Check(coins.WithLatestCoins(paid).Original == 7 && coins.WithLatestCoins(paid).Target == coins.Target &&
            coins.WithLatestCoins(paid with { Session = Guid.NewGuid() }) == coins &&
            coins.WithLatestCoins(paid with { Data = paid.Data! with { Supply = 1 } }) == coins,
            "金幣絕對設定未保留目標或套用了其他當局、物資。");
        var water = new BalanceChange(current, BalanceKind.Supply, 9600);
        var exp = new BalanceChange(current, BalanceKind.Experience, 999999);
        Check(coins.Check(current) == null && coins.Matches(current with { Data = current.Data! with { Coins = 456789 } }),
            "金幣由 123456 設為 456789 後回讀不符。");
        Check(exp.Check(current) == null && exp.Matches(current with { Data = current.Data! with { Experience = 999999 } }),
            "應修改艦隊共用歷練。");
        Check(water.Check(current) == null && (water with { Target = 5400 }).Check(current) != null &&
            (water with { Target = 9601 }).Check(current) != null && water.Check(current with { Reserved = 26 }) != null &&
            water.Check(current with { SupplySlots = 47 }) != null, "水糧只能依分配上限補滿。");
        var filled = current with { Reserved = 48, Data = current.Data! with { Supply = 9600 } };
        Check(water.Matches(filled) && !water.Matches(filled with { Reserved = 27 }) &&
            (water with { Before = filled }).Check(filled) != null, "未同步占用、已滿仍補給或回讀失敗。");
        Check(RunningGame.SupplySpace(95, 0.49999f, 13) == 48 && RunningGame.SupplySpace(95, 0.49999f, 48) == 0 &&
            RunningGame.SupplySpace(95, float.NaN, 0) == 0 && RunningGame.SupplySpace(100, 0.4f, 10) == 60,
            "艙位加成、貨物超載或比例驗證失敗。");
        Check(RunningGame.RestoreHull(60, 80, 100, FleetEffect.Aging) == (60,100) &&
            RunningGame.RestoreHull(60, 80, 100, FleetEffect.Hull) == (80,80) &&
            RunningGame.RestoreHull(60, 80, 100, FleetEffect.Aging | FleetEffect.Hull) == (100,100) &&
            RunningGame.RestoreHull(0, 80, 100, FleetEffect.Hull) == (0,80) &&
            RunningGame.RestoreHull(90, 120, 100, FleetEffect.Aging) == (90,120), "船體修復混用現值與上限或改到沉船。");
        var sea = current with { Data = current.Data! with { Port = 0 } };
        var watch = RunningGame.Watch.Start(sea,FleetEffect.Supply | FleetEffect.Hull);
        var empty = sea with { Data = sea.Data! with { Supply = 0 }, Reserved = 0 };
        var bigger = sea with { SupplySlots = 50 };
        var smaller = sea with { SupplySlots = 30 };
        var invalid = sea with { SupplySlots = 25 };
        Check(watch.SupplyTarget(sea) == 9600 && watch.SupplyTarget(empty) == 9600 &&
            watch.SupplyTarget(sea with { Reserved = 48, Data = sea.Data! with { Supply = 9600 } }) == null &&
            watch.SupplyTarget(sea with { Reserved = 26 }) == null && watch.SupplyTarget(bigger) == null,
            "半艙與零存量應直接補滿，已滿、錯誤格數或艙位變更不得沿用舊命令。");
        Check(RunningGame.Watch.Bind(bigger, FleetEffect.Supply, watch)?.SupplyTarget(bigger) == 10000 &&
            RunningGame.Watch.Bind(smaller, FleetEffect.Supply, watch)?.SupplyTarget(smaller) == 6000 &&
            RunningGame.Watch.Bind(invalid, FleetEffect.Supply, watch) == null &&
            RunningGame.Watch.Bind(invalid, watch.Effects, watch)?.Effects == FleetEffect.Hull &&
            RunningGame.Watch.Bind(current, watch.Effects, watch)?.Effects == FleetEffect.Hull &&
            RunningGame.Watch.Bind(sea with { Battle = true }, watch.Effects, watch) == null &&
            RunningGame.Watch.Bind(sea with { Battle = true, Readings = sea.Readings! with { Fighting = true } },
                watch.Effects, watch)?.Effects == FleetEffect.Hull,
            "未依新艙位補滿、誤改超額值，或待命時連帶停用船體。");
        var ledger = new RunningGame.BalanceFloor(100, 300);
        Check(ledger.Observe(80,300)?.Value == 100 && ledger.Observe(120,320)?.Value == 120 &&
            ledger.Observe(90,310)?.Value == 110 && ledger.Observe(90,299) == null &&
            new RunningGame.BalanceFloor(long.MaxValue,0).Observe(1,1) == null, "消費與同輪收入、累計倒退或溢位未正確處理。");
        var initial = RunningGame.Watch.Start(sea, FleetEffect.Coins | FleetEffect.Experience);
        var changed = sea with { Data = sea.Data! with { Coins = 3, Experience = 2 } };
        var switched = RunningGame.Watch.Start(changed, initial.Effects | FleetEffect.Hull, initial);
        Check(switched.Coins == initial.Coins && switched.Experience == initial.Experience &&
            RunningGame.Watch.Start(changed, FleetEffect.Hull, switched).Coins == null &&
            RunningGame.Watch.Start(changed with { Session = Guid.NewGuid() }, initial.Effects, initial).Coins?.Value == 3,
            "切換船體控制時遺失回補值，或新當局沿用原餘額。");
        Check((sea.ShipEffects & (FleetEffect.Morale | FleetEffect.Rigging | FleetEffect.Crew)) == 0 &&
            new RunningGame.Gauge(0,200).NeedsFill && !new RunningGame.Gauge(360,160).NeedsFill, "未核對數值、零值或高值保護失效。");
        Check(watch.Accepts(sea) && !watch.Accepts(current) && !watch.Accepts(sea with { Session = Guid.NewGuid() }) &&
            !watch.Accepts(sea with { Bridge = true }) && !watch.Accepts(sea with { SupplySlots = 50 }),
            "舊當局或改變艙位仍可繼續控制。");
        Check((coins with { Target = 123456 }).Check(current) != null &&
            (coins with { Target = 0 }).Check(current) != null && (exp with { Target = long.MaxValue }).Check(current) != null,
            "相同金額、非正數或超出工具範圍仍可送出。");
        foreach (var other in new[] { current with { Id = 11 }, current with { Started = current.Started.AddSeconds(1) },
            current with { Session = Guid.NewGuid() }, current with { Bridge = true }, current with { Data = null },
            current with { Data = current.Data! with { Port = 0 } }, current with { Data = current.Data! with { Coins = 1 } } })
            Check(coins.Check(other) != null, "程序、當局、場景或原值已變仍可寫入。");
        Check(!coins.Matches(current) && !coins.Matches(current with { Data = current.Data! with { Coins = 456789, Supply = 1 } }),
            "回讀目標不符或其他餘額改變時不應顯示成功。");
        Console.WriteLine("通過原版資源設定的範圍、同槽換局、原值衝突與回讀判定，未修改遊戲。");
    }

    private static int submissions;
    internal static RunningGame.Receipt SimulateBalance(BalanceChange change, CancellationToken stop)
    {
        Interlocked.Increment(ref submissions);
        if (change.Kind == BalanceKind.Supply)
        {
            Check(change.Target == 800 && change.Before.Reserved == 2, "未按當前艙位補滿。");
            var full = change.Before with { Reserved = 4, Data = change.Before.Data! with { Supply = change.Target } };
            return new(change.Matches(full), "模擬已補滿", full);
        }
        if (change.Kind == BalanceKind.Coins && change.Target == 777)
            return new(false, "模擬回讀失敗", change.Before with { Data = null, Session = Guid.Empty });
        if (change.Kind == BalanceKind.Coins)
        {
            Check((change.Original, change.Target) is (120000, 500) or (500, 350000) && !stop.IsCancellationRequested,
                "開啟不減後未按指定金額調整。");
            var updated = change.Before with { Data = change.Before.Data! with { Coins = change.Target } };
            return new(change.Matches(updated), $"金幣已設定 {change.Target}", updated);
        }
        Check(change.Kind == BalanceKind.Experience && change.Original == 3490 && change.Target == 5555 &&
            !stop.IsCancellationRequested, "未送出正確的艦隊歷練變更。");
        var after = change.Before with { Data = change.Before.Data! with { Experience = 5555 } };
        return new(change.Matches(after), "模擬已回讀", after);
    }

    private static void Effects()
    {
        var supply = new Supply(1);
        var game = new GameStub(supply);
        var controls = new RealtimeControls(game);
        var first = controls.Handle(Read);
        Check(first is { Active: true, Speed: 1.25f, Coins: 4000000000L, Supply: 230 } &&
            first.SessionId != Guid.Empty, "首筆當局或長整數金額讀取錯誤。");
        var state = controls.Handle(Command(first, "SupplyOn"));
        Check(state.OwnSupply && supply.Locked && !state.OwnSpeed && state.Speed == first.Speed, "水糧開關誤改倍率。");
        game.Current = game.Current with { Supply = 180, Coins = 42 };
        foreach (float speed in new[] { 0.5f, 1, 2, 3, 5 })
        {
            state = controls.Handle(Command(state, "Speed", speed));
            Check(state.SessionId == first.SessionId && state.Speed == speed && game.Speed == speed &&
                state.OwnSpeed && state.OwnSupply && state.SupplyLocked && state.Supply == 180 && state.Coins == 42,
                "倍率切換後當局、實際餘額或水糧開關不符。");
        }
        state = controls.Handle(Command(state, "Restore"));
        Check(game.Speed == first.Speed && !state.OwnSpeed && supply.Locked, "復原倍率須回到首次控制前的速度。");
        state = controls.Handle(Command(state, "SupplyOff"));
        Check(!supply.Locked && !state.OwnSupply && state.Supply == 180, "解除水糧不得寫回舊存量。");
        supply.External = true;
        state = controls.Handle(Command(state, "SupplyOn"));
        Check(!state.OwnSupply && !supply.Locked && state.SupplyLocked, "共用水糧設定已啟用時不可搶佔。");
        supply.External = false;
        supply.Locked = true;
        state = controls.Handle(Command(state, "SupplyOn"));
        Check(!state.OwnSupply && supply.Locked, "不應接管外部水糧鎖。");
        controls.Handle(Command(state, "Speed", 2));
        game.Speed = 3;
        controls.Handle(Command(state, "Speed", 5));
        controls.Restore();
        Check(supply.Locked && game.Speed == 3, "舊倍率請求或復原覆蓋了外部變更。");
    }

    internal static async Task Page(BridgeWindow owner, Func<string,Task> shot)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(16));
        var supply = new Supply(1);
        var game = new GameStub(supply);
        var controls = new RealtimeControls(game);
        var server = new RealtimeServer();
        var frames = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        frames.Tick += (_, _) => server.Update(controls.Handle, controls.Restore);
        var running = Task.CompletedTask;
        async Task Wait(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(25,stop.Token);
        }
        static System.Collections.Generic.IEnumerable<T> Elements<T>(DependencyObject node) where T : DependencyObject
        {
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                if (child is T match) yield return match;
                else foreach (var nested in Elements<T>(child)) yield return nested;
        }
        Button Find(string label) => Elements<Button>(owner.PageBody).Single(b => Equals(b.Content,label));
        void Click(string label)
        {
            var button = Find(label);
            Check(button.IsEnabled && button.ToolTip != null, "按鈕停用或缺少說明 " + label);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        try
        {
            owner.Navigate(10);
            Check(!Find("開啟").IsEnabled && !Find("2×").IsEnabled, "未連線前允許修改。");
            await shot("realtime-start");
            Click("連接遊戲");
            await Wait(() => owner.LiveStatus.Text == "未連接遊戲");
            await shot("realtime-unavailable");
            Check(Elements<TextBlock>(owner.PageBody).Any(t => t.Text.Contains("未連上即時模組")) &&
                !Find("開啟").IsEnabled && !Find("2×").IsEnabled, "沒有遊戲端服務時缺少模組提示或允許修改。");
            var sailing = game.Current;
            game.Current = sailing with { PortId = 175, Blocked = "港內可查閱金幣與水糧。", Lock = null };
            running = server.RunAsync(owner.ControlPipeName,Console.WriteLine,stop.Token);
            frames.Start();
            Click("連接遊戲");
            await Wait(() => owner.LiveStatus.Text == "當局已連線");
            Check(Elements<TextBlock>(owner.PageBody).Any(t => t.Text.Contains("亞丁")) &&
                Elements<TextBlock>(owner.PageBody).Any(t => t.Text.Contains("4,000,000,000") && t.Text.Contains("230")) &&
                !Find("開啟").IsEnabled && !Find("2×").IsEnabled, "港內重連未顯示當局資源或啟用了航行控制。");
            await shot("realtime-port");
            game.Current = sailing;
            await Wait(() => Find("2×").IsEnabled);
            Click("2×");
            await Wait(() => game.Speed == 2 && Find("開啟").IsEnabled);
            Click("開啟");
            await Wait(() => supply.Locked && Find("恢復原倍率").IsEnabled);
            await shot("realtime-sailing");
            Click("選擇物品");
            await Wait(() => !supply.Locked && game.Speed == 1.25f);
            Check(owner.ActiveTab == 2 && Equals(owner.Category!.SelectedItem,"一般物品") &&
                owner.LiveStatus.Text == "未連接遊戲", "離頁後未解除控制或未帶入一般物品。");
            var waiting = new RunningGame.Status(0,default,"等待遊戲","等待啟動",false);
            var direct = new RunningGame.Status(42,DateTime.UtcNow,"原版當局","原版測試",false,
                new(153,177,123456,202,3490,new DateOnly(1453,3,27),new(7612,81,95,0)),Guid.NewGuid(),2,4,4,1,2);
            bool Shows(string value) => Elements<TextBlock>(owner.PageBody).Any(t => t.Text.Contains(value));
            owner.UpdateGame(waiting);
            owner.Navigate(10);
            Check(!owner.AllowDrop && owner.SlotChoice.Visibility == Visibility.Collapsed && Shows("等待啟動"), "即時頁混入存檔或遺失等待狀態。");
            var lockWater = Named<CheckBox>("航行水糧不減");
            void SwitchWater() => lockWater.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(lockWater.IsVisible && lockWater.IsEnabled, "等待遊戲時無法預先開啟航行水糧。");
            SwitchWater();
            Check(lockWater.IsChecked == true && owner.ActiveEffects == FleetEffect.None, "等待遊戲時應只記住開關。");
            owner.UpdateGame(direct);
            Check(lockWater.IsChecked == true && owner.ActiveEffects == FleetEffect.None && Shows("待命中"),
                "載入港口時應保持待命。");
            SwitchWater();
            Check(Shows("吉達") && Shows("1453 年 3 月 27 日") && Shows("123,456") && Shows("3,490") && Shows("7,612") &&
                !Find("開啟").IsEnabled && !Find("2×").IsEnabled, "原版當局資料不完整或開放未驗證控制。");
            T Named<T>(string name) where T : DependencyObject => Elements<T>(owner.PageBody).Single(e =>
                System.Windows.Automation.AutomationProperties.GetName(e) == name);
            var input = Named<TextBox>("金幣目標");
            var exp = Named<TextBox>("艦隊歷練目標");
            var submit = Named<Button>("修改金幣");
            var submitExp = Named<Button>("修改艦隊歷練");
            var population = Named<TextBox>("人口目標");
            var tech = Named<TextBox>("技術目標");
            var trade = Named<TextBox>("貿易目標");
            var contribution = Named<TextBox>("貢獻目標");
            var applyPort = Named<Button>("修改人口");
            Check(population.Text=="7612" && tech.Text=="81" && trade.Text=="95" && contribution.Text=="0" &&
                !applyPort.IsEnabled && Find("一鍵全滿").IsEnabled,"當港數值或初始按鈕狀態");
            population.Text="90,000";
            Check(!applyPort.IsEnabled && Shows("89,999"),"人口超額未攔截");
            population.Text="８９，９９９";
            tech.Text="900";
            owner.UpdateGame(direct);
            Check(applyPort.IsEnabled && Shows("7,612 → 89,999") && tech.Text=="900","港口預覽或輪詢覆寫");
            await shot("realtime-port-edit");
            Check(contribution.TranslatePoint(new Point(0,contribution.ActualHeight),owner.Viewport).Y <=
                owner.Viewport.ActualHeight,"最小視窗無法直接看見四項商港數值");
            exp.Text="5000";
            applyPort.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!Find("一鍵全滿").IsEnabled && !input.IsEnabled,"修改中仍可重複送出");
            await Wait(()=>Shows("模擬人口已回讀"));
            Check(population.Text=="89999" && tech.Text=="900" && Named<Button>("修改技術").IsEnabled &&
                input.Text=="123456" && exp.Text=="5000" && submitExp.IsEnabled,"單欄修改丟失其他輸入或變更餘額");
            Click("一鍵全滿");
            await Wait(()=>Shows("模擬全滿已回讀"));
            Check(population.Text=="89999" && tech.Text=="1000" && trade.Text=="1000" && contribution.Text=="1000" &&
                !Find("一鍵全滿").IsEnabled,"全滿未跳過超額或重複發送");
            contribution.Text="０";
            Check(Named<Button>("修改貢獻").IsEnabled,"貢獻不能歸零");
            owner.UpdateGame(direct with { Data = direct.Data! with { Port = 2671 } });
            Check(!population.IsEnabled && !Find("一鍵全滿").IsEnabled,"補給港不應開放當港修改");
            owner.UpdateGame(direct);
            trade.Text="888";
            owner.UpdateGame(direct with { Data = direct.Data! with { Figures = new(7612,81,96,0) } });
            Check(trade.Text=="888" && !Named<Button>("修改貿易").IsEnabled,"覆寫變動中的貿易值");
            Click("重讀港口");
            Check(trade.Text=="96","未重讀當前港口");
            owner.UpdateGame(direct);
            tech.Text="999";
            Named<Button>("修改技術").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(()=>Shows("模擬港口未確認"));
            Check(!Find("一鍵全滿").IsEnabled && !tech.IsEnabled,"未確認仍允許重送");
            Click("重讀港口");
            Check(tech.IsEnabled && tech.Text=="81","未確認後重讀失敗");
            owner.UpdateGame(direct with {Data=direct.Data! with {Figures=new(7612,81,95,0,false)}});
            Check(!contribution.IsEnabled && !Find("一鍵全滿").IsEnabled && tech.IsEnabled,"貢獻效果影響其他發展項目");
            owner.UpdateGame(direct);
            tech.Text="777";
            owner.UpdateGame(direct with {Session=Guid.NewGuid()});
            Check(tech.Text=="81" && !Named<Button>("修改技術").IsEnabled,"同槽讀檔沿用舊港口目標");
            owner.UpdateGame(direct);
            Console.WriteLine("通過商港四列介面、原值衝突、重讀、全滿、超額保留、補給港與未確認重送攔截。");
            Check(owner.Viewport.VerticalScrollBarVisibility == ScrollBarVisibility.Visible &&
                Elements<TextBox>(owner.PageBody).Count() == 6 && !Elements<ComboBox>(owner.PageBody).Any() &&
                new[]{"人口","技術","貿易","貢獻"}.All(name=>Named<TextBox>(name+"目標").IsEnabled) &&
                !submit.IsEnabled && input.Text == "123456", "未條列顯示，仍有水糧輸入框，或未變更時允許寫入。");
            input.Text = "888,888";
            owner.UpdateGame(direct);
            Check(input.Text == "888,888" && submit.IsEnabled && Shows("123,456 → 888,888"), "輪詢清除輸入或缺少預覽。");
            owner.UpdateGame(direct with { Data = direct.Data! with { Coins = 1 } });
            Check(submit.IsEnabled && input.Text == "888,888" && Shows("1 → 888,888"), "原金額變動後未保留絕對目標。");
            Click("重設");
            Check(input.Text == "1" && !submit.IsEnabled, "重設未帶入新餘額。");
            owner.UpdateGame(direct with { Session = Guid.NewGuid() });
            Check(input.Text == "123456", "同槽重讀未更新原值。");
            int count = submissions;
            exp.Text = "５５５５";
            Check(Shows("202 / 800") && Find("補至上限").IsEnabled, "補給艙容量未正確顯示。");
            Click("補至上限");
            await Wait(() => Shows("模擬已補滿"));
            count++;
            Check(!Find("補至上限").IsEnabled && Shows("800 / 800") && submissions == count && exp.Text == "５５５５",
                "補給已滿仍可重複送出，或另一列尚未送出的輸入被清除。");
            await shot("realtime-balances");
            Check(submitExp.IsEnabled && submitExp.ToolTip != null, "艦隊歷練按鈕未開放。");
            submitExp.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => Shows("模擬已回讀"));
            Check(exp.Text == "5555" && Shows("5,555") && submissions == count+1 && !submitExp.IsEnabled,
                "單擊未回讀艦隊歷練或重複送出。");
            input.Text = "777";
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => Shows("模擬回讀失敗"));
            owner.UpdateGame(direct);
            Check(Shows("模擬回讀失敗") && !submit.IsEnabled && !input.IsEnabled && submissions == count+2,
                "未確認結果在輪詢後遺失，或重新送出命令。");
            Click("重設");
            Check(input.IsEnabled && input.Text == "123456" && !Shows("模擬回讀失敗"), "重設後未恢復最新餘額。");
            var lockCoins = Named<CheckBox>("金幣不減");
            var lockExp = Named<CheckBox>("艦隊歷練不減");
            var morale = Named<CheckBox>("全隊士氣不減");
            var rigging = Named<CheckBox>("船帆與船舵耐久不減");
            var crew = Named<CheckBox>("全隊水手不減");
            var land = Named<CheckBox>("陸地探險補給不減");
            var landTime = Named<CheckBox>("鎖定探險時間");
            Check(Elements<CheckBox>(owner.PageBody).Count(c => c.IsVisible) == 10 &&
                !Shows("海戰全隊回滿") && !Shows("探索士氣與水手回滿"), "持續控制應有十個獨立開關。");
            Check(morale.IsEnabled && crew.IsEnabled && !rigging.IsEnabled, "缺少船況時應可預開士氣及水手。");
            void Flip(CheckBox box) => box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Flip(morale);
            Flip(crew);
            Check(owner.ActiveEffects == FleetEffect.None, "缺少船舶屬性仍可送出。");
            Click("全部關閉");
            var ship = new RunningGame.ShipReading(260,true,100,110,120,null,new(20,60),new(0,100),new(80,90),new(31,188));
            owner.UpdateGame(direct with { Readings = ship, ShipCount = 1 });
            foreach (var box in new[] { lockCoins,lockExp,morale,rigging })
            {
                Check(box.IsEnabled && box.ToolTip != null, "缺少持續控制或開關說明。");
                box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
                Check(box.IsChecked == true, "未能個別啟用資源與艦隊開關。");
            }
            Check(input.IsEnabled && !exp.IsEnabled, "開啟不減後金幣應可設定，歷練仍獨立。");
            input.Text = "500";
            owner.UpdateGame(direct with { Readings = ship, ShipCount = 1, Data = direct.Data! with { Coins = 120000 } });
            Check(submit.IsEnabled && Shows("120,000 → 500"), "輸入金額期間的消費使目標失效。");
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => Shows("金幣已設定 500"));
            Check(input.Text == "500" && lockCoins.IsChecked == true && owner.CoinFloor == 500,
                "調低後金幣不減仍使用原金額。");
            input.Text = "350000";
            submit.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Wait(() => Shows("金幣已設定 350000"));
            Check(input.Text == "350000" && owner.CoinFloor == 350000 && owner.ActiveEffects.HasFlag(FleetEffect.Morale),
                "調高後未更新回補值或誤關其他控制。");
            Console.WriteLine("通過金幣不減開啟時調低與調高，保留輸入目標和其他開關。");
            lockCoins.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(input.IsEnabled && !exp.IsEnabled && morale.IsChecked == true && rigging.IsChecked == true,
                "關閉金幣連動其他設定。");
            Click("全部關閉");
            Check(input.IsEnabled && exp.IsEnabled, "全部關閉後未恢復編輯。");
            var lockAging = Named<CheckBox>("耐久上限不減");
            var lockHull = Named<CheckBox>("船體耐久不減");
            Check(lockWater.IsEnabled && lockAging.IsEnabled && lockHull.IsEnabled, "港內無法預開水糧或使用船體控制。");
            int beforeDockSwitch = submissions;
            SwitchWater();
            Check(lockWater.IsChecked == true && Shows("待命中") && owner.ActiveEffects == FleetEffect.None &&
                Find("補至上限").IsEnabled && submissions == beforeDockSwitch, "港內預開應只待命，保留單次補滿。");
            var atSea = direct with { Session = Guid.NewGuid(), Data = direct.Data! with { Port = 0, Figures = null } };
            owner.UpdateGame(atSea);
            Check(!submit.IsEnabled && input.Text == "" && lockWater.IsEnabled, "離港後仍可送出資源修改或無法控制水糧。");
            Check(owner.ActiveEffects == FleetEffect.Supply && lockWater.IsChecked == true, "預開後出港未自動生效。");
            SwitchWater();
            owner.UpdateGame(atSea with { Battle = true });
            SwitchWater();
            Check(lockWater.IsEnabled && lockWater.IsChecked == true && owner.ActiveEffects == FleetEffect.None,
                "海戰時無法預開或誤啟用補給。");
            owner.UpdateGame(atSea with { Reserved = 3 });
            Check(owner.ActiveEffects == FleetEffect.None && lockWater.IsChecked == true, "無法核對艙位時應待命。");
            owner.UpdateGame(atSea);
            Check(owner.ActiveEffects == FleetEffect.Supply, "艙位核對後未自動啟用。");
            SwitchWater();
            Console.WriteLine("通過遊戲未開、港內、海戰預開航行水糧，艙位待命及出港自動啟用。");
            var voyage = atSea with { Readings = ship };
            var combatant = ship with { Fighting = true };
            var fight = atSea with { Battle = true, Readings = combatant, Session = Guid.NewGuid() };
            Flip(lockHull);
            Flip(crew);
            Flip(morale);
            owner.UpdateGame(fight);
            const FleetEffect three = FleetEffect.Hull | FleetEffect.Crew | FleetEffect.Morale;
            Check(owner.ActiveEffects == three && Shows("水手 31 / 188") && Shows("海戰中"),
                "海戰未自動套用獨立控制或顯示逐艘水手。");
            await shot("realtime-battle");
            foreach (var (toggle, effect) in new[] { (lockHull,FleetEffect.Hull), (crew,FleetEffect.Crew), (morale,FleetEffect.Morale) })
            {
                Flip(toggle);
                Check(owner.ActiveEffects == (three & ~effect), "海戰中關閉一項仍被其他開關回補。");
                Flip(toggle);
            }
            foreach (var (reading, expected) in new[] {
                (combatant with { Value = 0 }, FleetEffect.None), (combatant with { Fighting = false }, FleetEffect.None),
                (combatant with { Crew = null }, three & ~FleetEffect.Crew),
                (combatant with { Morale = null }, three & ~FleetEffect.Morale) })
            {
                owner.UpdateGame(fight with { Readings = reading });
                Check(owner.ActiveEffects == expected && crew.IsChecked == true && morale.IsChecked == true &&
                    lockHull.IsChecked == true, "沉船、退場或缺欄位時未獨立待命。");
            }
            owner.UpdateGame(voyage);
            Check(owner.ActiveEffects == three, "離戰後未依新場景繼續回補。");
            Flip(lockHull);
            Flip(land);
            owner.UpdateGame(fight);
            const FleetEffect sailors = FleetEffect.Morale | FleetEffect.Crew;
            Check(owner.ActiveEffects == sailors, "海戰誤用探險補給或重新啟動船體回補。");
            Console.WriteLine("通過海戰逐船核對、三個開關獨立取消、沉船、退場、缺欄位及離戰續用。");
            Flip(landTime);
            Check(landTime.IsChecked == true && Shows("探險時間待命中") && owner.ActiveEffects == sailors,
                "海戰中應只保留探險時間的勾選。");
            var trip = voyage with { Land = new(101, 80, false, 3), Session = Guid.NewGuid() };
            owner.UpdateGame(trip);
            const FleetEffect expedition = FleetEffect.LandSupply | sailors;
            Check(owner.ActiveEffects == (expedition | FleetEffect.LandTime) && Shows("3 天　·　1453 年 3 月 27 日") &&
                Shows("等待鎖定") && !Shows("已鎖定，請在遊戲確認"), "探險時間未正確預覽，或將勾選誤報為生效。");
            owner.UpdateLayout();
            owner.Viewport.ScrollToVerticalOffset(landTime.TranslatePoint(new Point(), owner.PageBody).Y - 180);
            await shot("realtime-land-time");
            owner.Viewport.ScrollToTop();
            Flip(landTime);
            Check(owner.ActiveEffects == expedition && Shows("維持 80") && !trip.SupplyValid, "陸地補給誤用船艙容量。");
            var tripWatch = RunningGame.Watch.Bind(trip, expedition | FleetEffect.Supply | FleetEffect.Hull, null)!;
            var consumed = trip with { Land = new(101, 0, false, 4) };
            Check(tripWatch.Effects == expedition && tripWatch.LandTarget(consumed) == 80 &&
                tripWatch.SupplyTarget(consumed) == null && tripWatch.LandTarget(trip) == null, "探險補給目標錯誤。");
            var pickup = trip with { Land = new(101, 95, false, 5) };
            tripWatch = RunningGame.Watch.Bind(pickup, expedition, tripWatch)!;
            var inEvent = trip with { Land = new(101, 25, true, 5) };
            owner.UpdateGame(inEvent);
            Check(Shows("事件進行中") && tripWatch.LandTarget(inEvent) == null && tripWatch.LandTarget(consumed) == 95,
                "事件期間應暫停，結束後保留拾取量。");
            var another = trip with { Land = new(102, 15, false, 0), Session = Guid.NewGuid() };
            Check(!tripWatch.Accepts(another) && RunningGame.Watch.Bind(another, expedition, tripWatch)?.LandFloor == 15 &&
                RunningGame.Watch.Bind(trip with { Land = new(101, -1, false, 3) }, expedition, tripWatch) == null,
                "沿用舊地圖補給或接受無效存量。");
            owner.UpdateGame(another);
            Flip(land);
            Check(owner.ActiveEffects == sailors, "關閉探險補給誤關船員保護。");
            Flip(morale);
            Check(owner.ActiveEffects == FleetEffect.Crew, "關閉士氣連帶關閉水手。");
            Flip(crew);
            Flip(landTime);
            Check(owner.ActiveEffects == FleetEffect.LandTime && Shows("0 天　·　1453 年"), "出發當天無法單開探險時間。");
            owner.UpdateGame(inEvent);
            Check(owner.ActiveEffects == FleetEffect.LandTime && Shows("5 天　·　1453 年"), "探險事件未保留時間控制。");
            owner.UpdateGame(inEvent with { Land = inEvent.Land! with { Days = -1 } });
            Check(owner.ActiveEffects == FleetEffect.None && Shows("無法核對本趟天數"), "天數異常仍鎖定。");
            owner.UpdateGame(atSea);
            Check(owner.ActiveEffects == FleetEffect.None && landTime.IsChecked == true, "離開探險仍控制航行日期。");
            Flip(landTime);
            owner.UpdateGame(trip);
            Check(owner.ActiveEffects == FleetEffect.None, "在海上取消待命後又自行鎖定。");
            owner.UpdateGame(atSea);
            Check(owner.ActiveEffects == FleetEffect.None, "停止後重新啟動了探索控制。");
            Console.WriteLine("通過探索士氣與水手、陸地補給、拾取、事件暫停、換圖、手動關閉及隔離船艙。");
            foreach (var toggle in new[]{ lockWater, lockAging, lockHull })
                toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(lockWater.IsChecked == true && lockAging.IsChecked == true && lockHull.IsChecked == true,
                "無法分別開啟三個控制。");
            lockAging.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Check(lockWater.IsChecked == true && lockAging.IsChecked == false && lockHull.IsChecked == true,
                "關閉老化誤關閉其他控制。");
            await shot("realtime-fleet");
            Click("全部關閉");
            Check(!Elements<CheckBox>(owner.PageBody).Any(c=>c.IsChecked == true), "全部關閉後仍有控制。");
            lockWater.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            owner.UpdateGame(atSea with { Data = null, Session = Guid.Empty });
            owner.UpdateGame(direct with { Session = Guid.NewGuid() });
            Check(lockWater.IsChecked == true && lockWater.IsEnabled, "入港後遺失開關或無法手動關閉。");
            owner.UpdateGame(atSea with { Session = Guid.NewGuid(), SupplySlots = 8 });
            Check(lockWater.IsChecked == true, "再次出港沒有保留水糧開關。");
            var loaded = atSea with { Readings = ship, Session = Guid.NewGuid(), Data = atSea.Data! with { Hero = 151, Supply = 0, Coins = 23 }, Reserved = 0 };
            owner.UpdateGame(loaded);
            foreach (var toggle in new[] { lockCoins, lockExp, morale, rigging, lockHull, lockAging, crew, land, landTime })
                toggle.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            var all = FleetEffect.Coins | FleetEffect.Experience | FleetEffect.Hull | FleetEffect.Supply |
                FleetEffect.Aging | FleetEffect.Morale | FleetEffect.Rigging | FleetEffect.Crew;
            Check(owner.ActiveEffects == all, "換主角或空艙後未恢復全部控制。");
            owner.UpdateGame(loaded with { Battle = true, Readings = combatant });
            Check(owner.ActiveEffects == (all & ~FleetEffect.Supply) && lockWater.IsChecked == true, "海戰未保留水糧待命。");
            owner.UpdateGame(waiting);
            Check(owner.ActiveEffects == FleetEffect.None && lockWater.IsChecked == true, "遊戲關閉仍在控制或遺失設定。");
            loaded = loaded with { Started = loaded.Started.AddMinutes(2), Session = Guid.NewGuid() };
            owner.UpdateGame(loaded);
            Check(owner.ActiveEffects == all, "重開遊戲未重新核對開關。");
            owner.Navigate(0);
            Check(owner.ActiveEffects == all, "切頁時關閉了原版控制。");
            owner.UpdateGame(direct with { Readings = ship });
            Check(owner.ActiveEffects == (all & ~FleetEffect.Supply) && owner.CoinFloor == 123456,
                "背景入港誤關其他開關或沿用舊金額。");
            owner.Navigate(10);
            var activeWater = Named<CheckBox>("航行水糧不減");
            Check(activeWater.IsChecked == true && Named<CheckBox>("陸地探險補給不減").IsChecked == true &&
                Named<CheckBox>("鎖定探險時間").IsChecked == true && Shows("探險時間待命中"), "回到頁面未顯示待命。");
            activeWater.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            owner.UpdateGame(loaded);
            Check(activeWater.IsChecked == false && owner.ActiveEffects == (all & ~FleetEffect.Supply) && owner.CoinFloor == 23,
                "手動取消水糧後出港又啟用，或換主角後帶入舊餘額。");
            Click("停止讀取");
            Check(owner.ActiveEffects == FleetEffect.None, "手動暫停後仍在控制。");
            Click("繼續讀取");
            owner.UpdateGame(loaded);
            Check(owner.ActiveEffects == (all & ~FleetEffect.Supply), "暫停後遺失其他設定。");
            Click("全部關閉");
            owner.UpdateGame(atSea);
            Check(owner.ActiveEffects == FleetEffect.None, "手動全部關閉後仍自動啟用。");
            Console.WriteLine("通過十項開關進出港、空艙、海戰、換主角、重開遊戲、切頁、停止讀取與手動關閉。");
            Check(Shows("海上") && !Shows("7,612") && !Shows("吉達"), "離港後殘留港口數值。");
            Click("停止讀取");
            owner.UpdateGame(direct with { Bridge = true });
            Check(!Shows("123,456") && owner.LiveStatus.Text == "已停止讀取", "手動暫停後自行重連或殘留舊值。");
            Click("繼續讀取");
            Check(!Shows("123,456"), "恢復前顯示舊值。");
            owner.UpdateGame(direct with { Bridge = true });
            await Wait(() => Find("2×").IsEnabled);
            Check(Shows("4,000,000,000") && !Shows("123,456"), "模組就緒後未自動連線或混用來源。");
            Click("2×");
            await Wait(() => game.Speed == 2);
            owner.UpdateGame(waiting);
            await Wait(() => game.Speed == 1.25f);
            Check(!Shows("4,000,000,000") && !Find("2×").IsEnabled, "遊戲離開後未清除當局或還原效果。");
            owner.UpdateGame(direct with { Started = direct.Started.AddMinutes(1), Data = null });
            Check(!Shows("吉達") && !Shows("123,456"), "重啟後顯示前一局。");
            owner.Navigate(2);
            owner.Category!.SelectedItem = "一般物品";
            Check(owner.AllowDrop && owner.SlotChoice.Visibility == Visibility.Visible, "離開即時頁後遺失存檔選單或拖放。");
            Console.WriteLine("通過模擬等待遊戲、原版讀值、暫停、模組自動連線、重啟與介面分頁。");
            Console.WriteLine("通過港內資源模擬介面、單次設定、金幣絕對設定、水糧範圍及回讀失敗後禁止重送。");
            Console.WriteLine("通過即時修改介面、調速、水糧開關與離頁復原，使用模擬當局。");
        }
        finally
        {
            frames.Stop();
            stop.Cancel();
            await running.WaitAsync(TimeSpan.FromSeconds(4));
        }
    }

    private static void Interruptions()
    {
        foreach (var reason in new[] { "切場", "對話", "暫停", "重讀同槽", "入港", "海上實例改變", "回標題" })
        {
            var supply = new Supply(1);
            var other = new Supply(2) { Locked = true };
            var game = new GameStub(supply);
            var controls = new RealtimeControls(game);
            var first = controls.Handle(Read);
            controls.Handle(Command(first, "SupplyOn"));
            controls.Handle(Command(first, "Speed", 2));
            Check(supply.Locked && game.Speed == 2, "中斷前未能套用模擬效果。");
            var original = game.Current;
            game.Current = reason switch
            {
                "重讀同槽" => original with { SessionId = Guid.NewGuid() },
                "入港" => original with { PortId = 175 },
                "海上實例改變" => original with { Lock = other },
                _ => original with { Blocked = reason }
            };
            game.Loaded = reason != "回標題";
            controls.Handle(null);
            Check(!supply.Locked && other.Locked && game.Speed == first.Speed, reason + "後沒有正確復原原場景。");
            var changed = controls.Handle(Command(first, "Speed", 3));
            Check(changed.SessionId != first.SessionId && game.Speed == first.Speed &&
                !changed.OwnSpeed && !changed.OwnSupply, reason + "後仍採用失效命令。");
            if (reason is "重讀同槽" or "海上實例改變") continue;
            Check(!changed.Active, reason + "期間不應啟用航行修改。");
            game.Current = original;
            game.Loaded = true;
            var resumed = controls.Handle(Command(first, "SupplyOn"));
            Check(resumed.Active && resumed.SessionId != first.SessionId && !supply.Locked, reason + "結束後誤用舊操作。");
        }
    }

    private static async Task Connection(CancellationToken token)
    {
        string name = $"SailingEra.Controls.Tests.{Guid.NewGuid():N}";
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var supply = new Supply(1);
        var game = new GameStub(supply);
        var controls = new RealtimeControls(game);
        var server = new RealtimeServer();
        int thread = Environment.CurrentManagedThreadId, commands = 0, restored = 0;
        bool wrongThread = false;
        void Step() => server.Update(request =>
        {
            wrongThread |= Environment.CurrentManagedThreadId != thread;
            if (request != null) commands++;
            return controls.Handle(request);
        }, () =>
        {
            wrongThread |= Environment.CurrentManagedThreadId != thread;
            restored++;
            controls.Restore();
        });
        var frames = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        frames.Tick += (_, _) => Step();
        var running = server.RunAsync(name, Console.WriteLine, stop.Token);
        frames.Start();
        try
        {
            string valid = JsonSerializer.Serialize(Read);
            var invalidRequests = new[] { "{", valid.Replace("Read", "Write"), valid.Replace(Game.Supported, "0"),
                valid.Replace("\"Speed\":0", "\"Speed\":2"), valid.Replace(",\"Speed\":0", ""),
                JsonSerializer.Serialize(Read with { SessionId = Guid.NewGuid(), Action = "Speed", Speed = 4, ExpectedSpeed = 1 }),
                valid[..^1] + ",\"Speed\":0}", valid[..^1] + ",\"Unknown\":0}", valid.PadRight(4097) };
            foreach (string invalid in invalidRequests)
            {
                using var raw = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await raw.ConnectAsync(3000, token);
                await raw.WriteAsync(Encoding.UTF8.GetBytes(invalid), token);
                Check(await raw.ReadAsync(new byte[1], token) == 0, "遊戲端未拒絕異常命令。");
            }
            Check(commands == 0, "無效命令已送交主執行緒。");
            using var first = new RealtimePipe(name);
            var state = await first.SendAsync(Read, token);
            Check(restored == invalidRequests.Length && state.Active && state.Speed == 1.25f, "無效果斷線通知或首次查詢錯誤。");
            state = await first.SendAsync(Command(state, "Speed", 2), token);
            state = await first.SendAsync(Command(state, "SupplyOn"), token);
            Check(state.OwnSpeed && state.OwnSupply && commands == 3, "同一條管道未逐筆執行。");
            int before = restored;
            // 保持管道開啟，模擬桌面控制台失去心跳。
            while (restored == before) await Task.Delay(20, token);
            Check(game.Speed == 1.25f && !supply.Locked, "缺少心跳時未還原。");
            using (var again = new RealtimePipe(name))
            {
                var current = await again.SendAsync(Read, token);
                Check(current.SessionId != state.SessionId && current.Active, "連線重建時沿用舊預覽。");
                var applied = await again.SendAsync(Command(current, "Speed", 3), token);
                Check(game.Speed == 3, "重連後無法再控制。");
                frames.Stop();
                // 主緒尚未處理時取消，不得留給下一個客戶端。
                using var cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
                var abandoned = again.SendAsync(Command(applied, "Speed", 5), cancel.Token);
                await Task.Delay(60, token);
                cancel.Cancel();
                try { await abandoned; throw new InvalidOperationException("已取消的請求仍回傳結果。"); }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            }
            // 等待服務端重新接受連線，確定上一筆已失效再恢復主緒。
            using (var probe = new NamedPipeClientStream(".", name, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
                await probe.ConnectAsync(3000, token);
            using var last = new RealtimePipe(name);
            frames.Start();
            var latest = await last.SendAsync(Read, token);
            Check(latest.Speed == 1.25f && commands == 6, "重連時重放舊命令或繼承舊倍率。");
            await last.SendAsync(Command(latest, "SupplyOn"), token);
            stop.Cancel();
            await running.WaitAsync(token);
            Step();
            Check(!supply.Locked && !wrongThread, "伺服器停止未復原或在背景執行緒操作遊戲。");
        }
        finally
        {
            frames.Stop();
            stop.Cancel();
            await running.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private static async Task CheckReplies(CancellationToken token)
    {
        string silent = $"SailingEra.Controls.Silent.{Guid.NewGuid():N}";
        using (var server = new NamedPipeServerStream(silent, PipeDirection.InOut, 1, PipeTransmissionMode.Message,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        using (var pipe = new RealtimePipe(silent))
        {
            var reply = pipe.SendAsync(Read, token);
            await server.WaitForConnectionAsync(token);
            Check(await server.ReadAsync(new byte[4096], token) > 0, "未收到測試查詢。");
            try { await reply; throw new InvalidOperationException("遊戲無回覆仍回報成功。"); }
            catch (TimeoutException ex) { Check(ex.Message.Contains("遊戲回覆逾時"), "已連線後逾時誤報為未連上模組。"); }
        }
        string valid = JsonSerializer.Serialize(new RealtimeControls(new GameStub(new Supply(1))).Handle(Read));
        foreach (string invalid in new[] { valid.Replace(Game.Supported, "0"), valid.Replace("\"PortId\":0,", ""),
            valid[..^1] + ",\"Active\":true}", valid[..^1] + ",\"Unknown\":1}", valid.PadRight(4097) })
        {
            string name = $"SailingEra.Controls.Replies.{Guid.NewGuid():N}";
            using var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Message,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, 8192, 8192);
            using var pipe = new RealtimePipe(name);
            var reply = pipe.SendAsync(Read, token);
            await server.WaitForConnectionAsync(token);
            Check(await server.ReadAsync(new byte[4096], token) > 0, "桌面端沒有送出當局查詢。");
            await server.WriteAsync(Encoding.UTF8.GetBytes(invalid), token);
            try { await reply; throw new InvalidOperationException("桌面端接受異常當局回覆。"); }
            catch (InvalidDataException) { }
        }
    }
}
