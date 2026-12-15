using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    internal string ControlPipeName { get; init; } = RealtimeRequest.Name;
    private CancellationTokenSource? controlSession;
    private CancellationTokenSource? gameMonitor;
    private Action<RunningGame.Status>? onGameChanged;
    private RunningGame.Status? lastGame;
    private bool pausedReading;
    private readonly RunningGame reader = new();
    private CancellationTokenSource? balanceWrite;
    private int balanceRevision;
    private CancellationTokenSource? watchLifetime;
    private string? watchIssue;

    // 只記住此視窗內的選擇。餘額、容量與命令則只屬於一次當局。
    private FleetEffect requestedEffects;
    private RunningGame.Watch? fleetWatch;
    private bool ReadOriginal => !pausedReading && controlSession == null &&
        (onGameChanged != null || requestedEffects != FleetEffect.None);
    internal long? CoinFloor => fleetWatch?.Coins?.Value;
    internal FleetEffect ActiveEffects => fleetWatch?.Effects ?? FleetEffect.None;

    private void ChooseEffects(FleetEffect effects, RunningGame.Status? game)
    {
        requestedEffects = effects;
        SetWatch(pausedReading ? null : RunningGame.Watch.Bind(game, effects, fleetWatch));
    }

    private void SetWatch(RunningGame.Watch? watch, string? issue = null)
    {
        watchLifetime?.Cancel();
        watchLifetime?.Dispose();
        if ((ActiveEffects.HasFlag(FleetEffect.LandTime) || reader.LandTimeHeld) &&
            (watch?.Session != fleetWatch?.Session || watch?.Effects.HasFlag(FleetEffect.LandTime) != true) &&
            !reader.ReleaseLandTime())
        {
            watch = null;
            issue = "探險時間解除未確認。請按「全部關閉」重試，仍無法解除時請重新啟動遊戲。";
        }
        watchLifetime = watch == null ? null : new CancellationTokenSource();
        fleetWatch = watch;
        watchIssue = issue;
        balanceRevision++;
    }

    private async void MonitorGame()
    {
        if (gameMonitor != null) return;
        using var lifetime = gameMonitor = new CancellationTokenSource();
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                if (balanceWrite != null)
                {
                    await Task.Delay(150, lifetime.Token);
                    continue;
                }
                int revision = balanceRevision;
                bool read = ReadOriginal;
                var watch = fleetWatch;
                var token = watchLifetime?.Token ?? lifetime.Token;
                var result = await Task.Run(() => read && watch != null
                    ? reader.Poll(watch, token) : new RunningGame.Observation(reader.Detect(read), null));
                if (lifetime.IsCancellationRequested) return;
                if (revision != balanceRevision || read != ReadOriginal) continue;
                if (result.Issue != null && watch?.Session == result.Game.Session)
                    SetWatch(null, result.Issue);
                else if (result.Watch != null) fleetWatch = result.Watch;
                UpdateGame(result.Game);
                int delay = (ActiveEffects & (FleetEffect.Supply | FleetEffect.Experience | FleetEffect.LandTime)) != 0 ? 200 :
                    (requestedEffects & ~FleetEffect.Coins) != 0 && read ? 500 :
                    onGameChanged != null || read ? 1000 : 2000;
                await Task.Delay(delay, lifetime.Token);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            gameMonitor = null;
            if (!reader.ReleaseLandTime()) LiveStatus.Text = "探險時間解除未確認，請重新啟動遊戲。";
        }
    }

    internal void UpdateGame(RunningGame.Status game)
    {
        if (watchIssue != null && lastGame?.Session != game.Session) SetWatch(null);
        if (lastGame != null && (lastGame.Id != game.Id || lastGame.Started != game.Started))
        {
            StopControls();
            StopBag("遊戲已關閉或重啟，請重新讀取背包。");
        }
        lastGame = game;
        if (watchIssue == null)
        {
            var next = ReadOriginal ? RunningGame.Watch.Bind(game, requestedEffects, fleetWatch) : null;
            if (next != fleetWatch) SetWatch(next);
        }
        if (readingBag != null || controlSession != null) return;
        bool paused = pausedReading;
        LiveStatus.Text = paused ? "已停止讀取" : onGameChanged == null && requestedEffects != FleetEffect.None
            ? fleetWatch != null ? "即時控制中" : "即時控制暫停" : game.Title;
        LiveStatus.ToolTip = paused ? "在即時修改頁按「繼續讀取」可恢復自動偵測。" : game.Detail;
        LiveDot.Fill = LiveStatus.Foreground = Ink(game.Data != null && !pausedReading ? Teal : "#7D632F");
        onGameChanged?.Invoke(game);
    }

    private void StopControls(bool keepFleet = false)
    {
        if (!keepFleet) SetWatch(null);
        balanceWrite?.Cancel();
        if (controlSession == null) return;
        controlSession.Cancel();
        controlSession = null;
        LiveStatus.Text = "未連接遊戲";
        LiveStatus.Foreground = Ink("#7D632F");
        LiveDot.Fill = Ink("#D19943");
    }

    private void RealtimePage()
    {
        RealtimeState? snapshot = null;
        RealtimeRequest? queued = null;
        bool busy = false;
        var hero = LabelText("",18,Dark,true);
        var funds = Note("",Dark);
        var portStats = Note("",Dark);
        var state = Note("");
        var feedback = Note("",Teal);
        var scale = LabelText("",18,Teal,true);
        var stock = Note("");
        var moduleHullInfo = Note("");
        CheckBox moduleArmor = null!, moduleAge = null!;
        StackPanel moduleHulls = null!;
        var speeds = new WrapPanel();
        var choices = new List<(float Value, Button Button)>();
        Button connect = null!, restore = null!, water = null!;
        Border moduleSupply = null!;
        Action<RunningGame.Status?> showBalances = null!;
        connect = Primary("連接遊戲", Toggle);
        connect.ToolTip = "連接在同一個 Windows 帳戶執行的《風帆紀元》測試模組。每次只控制一個遊戲。";
        Heading("原版遊戲自動讀取當局　·　偵測到即時模組時自動連線", connect);
        Add(Card(Stack(Split(hero, Badge($"支援版本  {Game.Supported}")),funds,portStats,state,feedback),12));
        showBalances = BalancePanel();
        foreach (float value in new[] { 0.5f, 1, 2, 3, 5 })
        {
            var button = ActionButton($"{value:0.#}×", () => Queue("Speed",value));
            button.ToolTip = $"將整個海上場景調為 {value:0.#} 倍速，其他船隻與時間也會受影響。";
            button.Margin = new Thickness(0,10,8,0);
            button.MinWidth = 64;
            choices.Add((value, button));
            speeds.Children.Add(button);
        }
        restore = ActionButton("恢復原倍率", () => Queue("Restore"));
        restore.ToolTip = "恢復本次接管前的倍率。若遊戲已自行改速，保留遊戲的新設定。";
        restore.Margin = new Thickness(0,10,0,0);
        speeds.Children.Add(restore);
        water = Primary("開啟", () => Queue(snapshot?.OwnSupply == true ? "SupplyOff" : "SupplyOn"));
        water.MinWidth = 96;
        water.ToolTip = "只控制主角艦隊的每日水糧消耗。原有水糧、零存量時的飢餓與事件消耗仍由遊戲處理。";
        moduleSupply = Line(Split(Stack(LabelText("航行水糧不減",16,Dark,true),stock),water));
        moduleArmor = ModuleSwitch("船體耐久不減", "Hull");
        moduleAge = ModuleSwitch("耐久上限不減", "Age");
        moduleHulls = Stack(Line(Split(Stack(LabelText("耐久上限不減",15,Dark,true),
            Note("自動回復老化降低的船體上限，不改原始值。")),moduleAge)),
            Line(Split(Stack(LabelText("船體耐久不減",15,Dark,true),moduleHullInfo),moduleArmor)));
        Add(Card(Stack(Split(LabelText("遊戲速度　·　需即時模組",16,Dark,true),scale),
            Note("倍率影響整個海上場景。暫停、進入對話或海戰、讀檔、斷線與離開本頁都會解除控制。"),
            speeds,moduleSupply,moduleHulls)));
        var items = ActionButton("選擇物品", () =>
        {
            heldOnly = false;
            inventoryContainer = 1;
            itemQuery = subgroup = "";
            Navigate(2);
            Category!.SelectedItem = "一般物品";
        });
        items.ToolTip = "前往物品圖鑑。離開本頁會解除模組控制，原版開關會繼續運作。";
        Add(Card(Split(Stack(LabelText("當局背包",16,Dark,true),
            Note("需遊戲端模組。選一般物品 → 讀取當局背包 → 加入當局。")),items)));
        foreach (var button in speeds.Children) ToolTipService.SetShowOnDisabled((Button)button,true);
        ToolTipService.SetShowOnDisabled(water,true);
        bool attempted = false;
        string? connectionIssue = null;
        (int Id, DateTime Started) target = default;
        Reset("正在偵測遊戲，無須選擇存檔。");
        if (gameMonitor != null && lastGame == null)
        {
            connect.IsEnabled = false;
            connect.Content = "偵測中";
        }
        onGameChanged = ShowGame;
        if (lastGame != null)
            UpdateGame(requestedEffects != FleetEffect.None && !lastGame.Bridge
                ? lastGame : lastGame with { Data = null, Bridge = false });

        CheckBox ModuleSwitch(string title, string action)
        {
            var button = new CheckBox { Style = (Style)FindResource("FleetToggle"),
                ToolTip = $"僅作用於目前的主角艦隊。切換航行與海戰時需重新開啟「{title}」。" };
            System.Windows.Automation.AutomationProperties.SetName(button, "模組" + title);
            button.Click += (_,_) => Queue(action + (button.IsChecked == true ? "On" : "Off"));
            return button;
        }

        void ShowGame(RunningGame.Status game)
        {
            moduleSupply.Visibility = game.Bridge ? Visibility.Visible : Visibility.Collapsed;
            showBalances(pausedReading ? null : game);
            connect.IsEnabled = true;
            var identity = (game.Id,game.Started);
            if (target != identity || !game.Bridge)
            {
                attempted = false;
                connectionIssue = null;
            }
            target = identity;
            if (pausedReading)
            {
                Reset("已停止讀取與即時控制。按「繼續讀取」恢復自動偵測。");
                connect.Content = "繼續讀取";
                connect.ToolTip = "恢復讀取目前的遊戲。重新核對當局後，會恢復已勾選的原版開關。";
                return;
            }
            Reset(connectionIssue ?? game.Detail);
            connect.Content = "停止讀取";
            connect.ToolTip = "暫停當局讀取與控制，保留原版開關設定。";
            if (game.Data is { } data)
            {
                string location = data.Port > 0 ? PortName(data.Port) : game.Land != null ? $"陸地探險 #{game.Land.Map}" : game.Battle ? "海戰中" : "海上";
                hero.Text = $"{Game.Hero(data.Hero)}　·　{location}　·　{data.Date:yyyy 年 M 月 d 日}";
                var capacity = game.SupplyValid ? $" / {Number(game.SupplyLimit)}" : "";
                funds.Text = $"金幣　{Number(data.Coins)}　　　水糧　{Number(data.Supply)}{capacity}　　　艦隊歷練　{Number(data.Experience)}";
                if (game.Land != null)
                {
                    funds.Text += $"　　　探險補給　{Number(game.Land.Supply)}";
                    if (game.Land.Days >= 0) funds.Text += $"　　　本趟探險　{game.Land.Days} 天";
                }
                if (data.Port > 0 && !PortChange.Available(game))
                {
                    portStats.Text = data.Figures is { } port
                        ? $"人口　{Number(port.Population)}　　技術　{Number(port.Technology)}　　貿易　{Number(port.Trade)}　　貢獻　{(port.ContributionKnown ? Number(port.Contribution) : "未核對")}　·　僅供查閱"
                        : "尚未核對港口數值，暫停港口修改。";
                    portStats.Visibility = Visibility.Visible;
                }
            }
            else hero.Text = game.Title;
            if (game.Bridge && !attempted)
            {
                attempted = true;
                Connect();
            }
        }

        void Reset(string message)
        {
            snapshot = null;
            queued = null;
            busy = false;
            hero.Text = "尚未連接當局";
            funds.Text = "金幣　—　　　水糧　—";
            portStats.Text = "";
            portStats.Visibility = Visibility.Collapsed;
            state.Text = message;
            feedback.Text = "";
            feedback.Visibility = Visibility.Collapsed;
            connect.Content = "連接遊戲";
            Render();
        }

        void Render()
        {
            var fleet = snapshot?.Fleet ?? HullState.None;
            moduleHulls.Visibility = fleet.HasFlag(HullState.Available) ? Visibility.Visible : Visibility.Collapsed;
            moduleAge.IsEnabled = moduleArmor.IsEnabled = !busy && fleet.HasFlag(HullState.Available);
            moduleAge.IsChecked = fleet.HasFlag(HullState.Aging);
            moduleArmor.IsChecked = fleet.HasFlag(HullState.Repair);
            moduleHullInfo.Text = fleet.HasFlag(HullState.Prevent)
                ? "已讀回玩家船體保護，請在遊戲確認。進出海戰需重新開啟。"
                : "自動修復。僅在遊戲設定限定玩家全隊時啟用傷害保護。進出海戰需重新開啟。";
            bool active = snapshot?.Active == true && !busy;
            scale.Text = snapshot == null || snapshot.SessionId == Guid.Empty ? "—" :
                $"{snapshot.Speed:0.##}×　{(snapshot.OwnSpeed ? "修改器控制" : "遊戲控制")}";
            foreach (var (value,button) in choices)
            {
                button.IsEnabled = active && snapshot!.Speed != value;
                button.Background = Ink(snapshot?.Speed == value ? "#D7F0EB" : "#FFFFFF");
            }
            restore.IsEnabled = active && snapshot!.OwnSpeed;
            water.IsEnabled = active && (snapshot!.OwnSupply || !snapshot.SupplyLocked);
            water.Content = snapshot?.OwnSupply == true ? "關閉" : "開啟";
            stock.Text = snapshot == null ? "需即時模組連線後，在一般海上航行時啟用。"
                : !snapshot.Active ? "一般海上航行時可用。"
                : snapshot.OwnSupply ? "已開啟，請跨日核對實際水糧。"
                : snapshot.SupplyLocked ? "遊戲已鎖定消耗或無法確認玩家艦隊，未接管。"
                : "只停止每日消耗，現有存量保持不變。";
        }

        void Queue(string action, float speed = 0)
        {
            if (snapshot == null || busy || controlSession == null) return;
            if (action is "HullOn" or "HullOff" or "AgeOn" or "AgeOff"
                ? !snapshot.Fleet.HasFlag(HullState.Available) : !snapshot.Active) return;
            queued = new(RealtimeRequest.Version,Game.Supported,snapshot.SessionId,action,snapshot.Speed,speed);
            busy = true;
            feedback.Text = "正在核對當局與設定…";
            feedback.Visibility = Visibility.Visible;
            Render();
        }

        void Toggle()
        {
            if (lastGame != null)
            {
                pausedReading = !pausedReading;
                attempted = false;
                connectionIssue = null;
                StopControls();
                UpdateGame(lastGame with { Data = null, Bridge = false, Title = "偵測中", Detail = "正在重新核對當局…" });
            }
            else if (controlSession != null)
            {
                StopControls();
                Reset("已斷開連線。遊戲端會在下一次更新時解除本工具的控制。");
            }
            else Connect();
        }

        async void Connect()
        {
            moduleSupply.Visibility = Visibility.Visible;
            using var session = new CancellationTokenSource();
            controlSession = session;
            showBalances(null);
            Reset("正在連接遊戲端模組…");
            connect.Content = lastGame == null ? "中斷連線" : "停止讀取";
            LiveStatus.Text = "連接中";
            string reason = "遊戲連線中斷，請核對遊戲端模組後重新連接。";
            try
            {
                using var pipe = new RealtimePipe(ControlPipeName);
                var read = new RealtimeRequest(RealtimeRequest.Version,Game.Supported,Guid.Empty,"Read",0,0);
                while (controlSession == session)
                {
                    var outgoing = queued ?? read;
                    queued = null;
                    var now = await pipe.SendAsync(outgoing,session.Token);
                    if (controlSession != session) return;
                    if (snapshot?.SessionId != now.SessionId)
                    {
                        queued = null;
                        busy = false;
                        feedback.Visibility = Visibility.Collapsed;
                    }
                    snapshot = now;
                    LiveStatus.Text = now.SessionId == Guid.Empty ? "等待讀檔" : "當局已連線";
                    LiveStatus.ToolTip = now.Message;
                    LiveDot.Fill = LiveStatus.Foreground = Ink(Teal);
                    hero.Text = now.SessionId == Guid.Empty ? "等待載入進度" :
                        $"{Game.Hero(now.HeroId)}　·　{(now.PortId == 0 ? "海上" : PortName(now.PortId))}";
                    funds.Text = now.SessionId == Guid.Empty ? "金幣　—　　　水糧　—" :
                        $"金幣　{Number(now.Coins)}　　　水糧　{Number(now.Supply)}";
                    if (outgoing.Action == "Read")
                    {
                        state.Text = now.Message;
                        if (!busy && !now.OwnSpeed && !now.OwnSupply) feedback.Visibility = Visibility.Collapsed;
                    }
                    else
                    {
                        busy = false;
                        feedback.Text = now.Message;
                        feedback.Visibility = Visibility.Visible;
                    }
                    Render();
                    if (queued == null) await Task.Delay(500, session.Token);
                }
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            catch (Exception ex) when (ex is TimeoutException or InvalidDataException or IOException or UnauthorizedAccessException)
            {
                reason = ex switch
                {
                    TimeoutException or InvalidDataException => ex.Message,
                    UnauthorizedAccessException => "無法存取即時模組。請確認遊戲與修改器使用同一個 Windows 帳戶。",
                    _ => reason
                };
            }
            finally
            {
                if (controlSession == session)
                {
                    StopControls();
                    connectionIssue = reason;
                    if (lastGame == null) Reset(reason);
                    else UpdateGame(lastGame with { Data = null, Bridge = true, Title = "連線中斷", Detail = reason });
                }
            }
        }
    }
}
