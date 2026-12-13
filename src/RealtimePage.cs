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

    private void StopControls()
    {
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
        var state = Note("");
        var feedback = Note("",Teal);
        var scale = LabelText("",18,Teal,true);
        var stock = Note("");
        var speeds = new WrapPanel();
        var choices = new List<(float Value, Button Button)>();
        Button connect = null!, restore = null!, water = null!;
        connect = Primary("連接遊戲", Toggle);
        connect.ToolTip = "連接在同一個 Windows 帳戶執行的《風帆紀元》測試模組。每次只控制一個遊戲。";
        Heading("當局測試版　·　使用遊戲中的進度，無須選擇存檔。", connect);
        Add(Card(Stack(Split(hero, Badge($"Steam  {Game.Supported}")),Line(funds),Line(state),feedback)));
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
        Add(Card(Stack(Split(LabelText("遊戲速度",16,Dark,true),scale),
            Note("倍率影響整個海上場景。暫停、進入對話或海戰、讀檔、斷線與離開本頁都會解除控制。"),
            speeds,Line(Split(Stack(LabelText("航行水糧不減",16,Dark,true),stock),water)))));
        var items = ActionButton("選擇物品", () =>
        {
            heldOnly = false;
            inventoryContainer = 1;
            itemQuery = subgroup = "";
            Navigate(2);
            Category!.SelectedItem = "一般物品";
        });
        items.ToolTip = "前往物品圖鑑。離開本頁會解除速度與水糧控制。";
        Add(Card(Split(Stack(LabelText("當局背包",16,Dark,true),
            Note("選一般物品 → 讀取當局背包 → 加入當局。加入的物品由遊戲另存保留。")),items)));
        foreach (var button in speeds.Children) ToolTipService.SetShowOnDisabled((Button)button,true);
        ToolTipService.SetShowOnDisabled(water,true);
        Reset("請開啟已載入連接模組的遊戲，讀取隔離進度，再按「連接遊戲」。");

        void Reset(string message)
        {
            snapshot = null;
            queued = null;
            busy = false;
            hero.Text = "尚未連接當局";
            funds.Text = "金幣　—　　　水糧　—";
            state.Text = message;
            feedback.Text = "";
            feedback.Visibility = Visibility.Collapsed;
            connect.Content = "連接遊戲";
            Render();
        }

        void Render()
        {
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
            stock.Text = snapshot?.Active != true ? "一般海上航行時可用。"
                : snapshot.OwnSupply ? "已開啟，請跨日核對實際水糧。"
                : snapshot.SupplyLocked ? "遊戲已鎖定消耗或無法確認玩家艦隊，未接管。"
                : "只停止每日消耗，現有存量保持不變。";
        }

        void Queue(string action, float speed = 0)
        {
            if (snapshot?.Active != true || busy || controlSession == null) return;
            queued = new(RealtimeRequest.Version,Game.Supported,snapshot.SessionId,action,snapshot.Speed,speed);
            busy = true;
            feedback.Text = "正在核對當局與設定…";
            feedback.Visibility = Visibility.Visible;
            Render();
        }

        async void Toggle()
        {
            if (controlSession != null)
            {
                StopControls();
                Reset("已斷開連線。遊戲端會在下一次更新時解除本工具的控制。");
                return;
            }
            using var session = new CancellationTokenSource();
            controlSession = session;
            connect.Content = "中斷連線";
            state.Text = "正在連接遊戲端模組…";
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
                    LiveStatus.Text = "當局已連線";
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
                reason = ex is TimeoutException or InvalidDataException ? ex.Message : reason;
            }
            finally
            {
                if (controlSession == session) { StopControls(); Reset(reason); }
            }
        }
    }
}
