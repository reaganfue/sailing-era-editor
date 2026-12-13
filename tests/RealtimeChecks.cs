using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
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

    private static readonly RealtimeRequest Read = new(RealtimeRequest.Version, Game.Supported, Guid.Empty, "Read", 0, 0);
    private static RealtimeRequest Command(RealtimeState state, string action, float speed = 0) =>
        Read with { Action = action, SessionId = state.SessionId, ExpectedSpeed = state.Speed, Speed = speed };

    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
    }

    internal static async Task Run()
    {
        Effects();
        Interruptions();
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        await CheckReplies(stop.Token);
        await Connection(stop.Token);
        Console.WriteLine("通過即時航行模擬與本機管道測試，含倍率、水糧、切場、暫停、逾時復原及重連。未連接遊戲。");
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
        var running = server.RunAsync(owner.ControlPipeName,Console.WriteLine,stop.Token);
        frames.Start();
        async Task Wait(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(25,stop.Token);
        }
        static System.Collections.Generic.IEnumerable<Button> Buttons(DependencyObject node)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                if (child is Button button) yield return button;
                else foreach (var nested in Buttons(child)) yield return nested;
        }
        Button Find(string label) => Buttons(owner.PageBody).Single(b => Equals(b.Content,label));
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
