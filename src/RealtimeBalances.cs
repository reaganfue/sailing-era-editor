using System;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    internal Func<BalanceChange, CancellationToken, RunningGame.Receipt> ApplyBalance { get; init; }

    private Action<RunningGame.Status?> BalancePanel()
    {
        RunningGame.Status? latest = null;
        Action<RunningGame.Status?,bool> showPort = null!;
        BalanceChange? applied = null;
        bool needsReset = false;
        var result = Note("");
        var supplies = Note("");
        var warning = Note("", "#AA4019");
        var fleet = Note("");
        var landStatus = Note("");
        var timeStatus = Note("");
        var shipStats = Note("", Dark);
        var details = new Expander { Header = "逐艘查看耐久、士氣與水手",
            Content = shipStats, Margin = new Thickness(0,6,0,4), Foreground = Ink(Teal) };
        var rows = Stack();
        var switches = Stack();
        Button fill = null!, reset = null!, off = null!;
        var resources = Card(Stack(rows, result));
        var controls = Card(switches);
        Action<bool> coins = null!, experience = null!;
        CheckBox crew = null!, land = null!, landTime = null!, water = null!, aging = null!, hull = null!;
        CheckBox coinLock = null!, experienceLock = null!, morale = null!, rigging = null!;
        reset = ActionButton("重設", () =>
        {
            if (needsReset) ChooseEffects(requestedEffects, latest);
            needsReset = false;
            ClearResult();
            Render(true);
        }, true);
        reset.ToolTip = "重新帶入最新餘額，不會復原已送出的修改。";
        rows.Children.Add(Split(LabelText("港內資源", 17, Dark, true), reset));
        coins = Amount(BalanceKind.Coins, "金幣");
        experience = Amount(BalanceKind.Experience, "艦隊歷練");
        fill = Primary("補至上限", () =>
        {
            if (latest != null) Submit(new(latest, BalanceKind.Supply, latest.SupplyLimit));
        });
        ToolTipService.SetShowOnDisabled(fill, true);
        rows.Children.Add(Line(Split(Stack(LabelText("水糧", 15, Dark, true), supplies), fill)));
        rows.Children.Add(Note("只改當局，請在遊戲確認後另存。要復原可重新輸入原值或讀回先前進度。"));
        showPort = PortPanel(() => Render(false));
        Add(resources);

        off = ActionButton("全部關閉", () => { ChooseEffects(FleetEffect.None, null); Render(false); }, true);
        off.ToolTip = "停止所有持續控制，恢復探險計時，保留已回補的數值。";
        switches.Children.Add(Split(LabelText("主角艦隊　·　持續控制", 17, Dark, true), off));
        switches.Children.Add(warning);
        switches.Children.Add(fleet);
        switches.Children.Add(details);
        switches.Children.Add(LabelText("資源", 15, Teal, true));
        coinLock = Toggle(FleetEffect.Coins, "金幣不減", "消費後回補金幣，保留收入。可直接設定新餘額，之後從新金額繼續回補。");
        experienceLock = Toggle(FleetEffect.Experience, "艦隊歷練不減", "遊戲資料表未指定餘額上限。升級後回補共用歷練，保留新取得的歷練。");
        switches.Children.Add(LabelText("補給", 15, Teal, true));
        water = Toggle(FleetEffect.Supply, "航行水糧不減", "隨時可開關。港內、海戰或讀檔時待命，正常航行後依當前艙位自動補滿水糧。");
        switches.Children.Add(LabelText("陸地探險", 15, Teal, true));
        land = Toggle(FleetEffect.LandSupply, "陸地探險補給不減", "同次探險中維持開啟後的最高補給量。事件期間暫停，丟棄補給也會回補，需要減重時請先關閉。");
        switches.Children.Add(landStatus);
        landTime = Toggle(FleetEffect.LandTime, "鎖定探險時間", "移動、紮營和探險事件都不推進本趟天數與世界日期。可能影響限時事件及結算經驗。關閉後恢復計時。");
        switches.Children.Add(timeStatus);
        switches.Children.Add(LabelText("船艦", 15, Teal, true));
        aging = Toggle(FleetEffect.Aging, "耐久上限不減", "老化使船體上限降低時，恢復原始上限。保留更高的加成與當前耐久。");
        hull = Toggle(FleetEffect.Hull, "船體耐久不減", "風暴或海戰受損後自動回滿。無法攔截瞬間致命傷，不復活沉船。");
        rigging = Toggle(FleetEffect.Rigging, "船帆與船舵耐久不減", "分別依各船的帆、舵上限回補。保留船體傷勢，跳過已沉船隻。");
        switches.Children.Add(LabelText("船員", 15, Teal, true));
        morale = Toggle(FleetEffect.Morale, "全隊士氣不減", "依每艘船的士氣上限回補，保留超額值。海戰時只補我方參戰船，陸地探險事件期間暫停。");
        crew = Toggle(FleetEffect.Crew, "全隊水手不減", "依各船水手上限回補。海戰及接舷只補我方參戰船，陸地探險事件期間暫停。保留士氣、船體耐久與隊員體力。");
        switches.Children.Add(Note("切頁後繼續運作。切場、讀檔、換主角或重開遊戲後自動重新核對。關閉修改器會清空開關設定。"));
        Add(controls);
        ClearResult();
        Render(true);
        return status =>
        {
            var next = status is { Data: not null, Bridge: false } && status.Session != Guid.Empty ? status : null;
            bool resetInputs = next == null || latest?.Session != next.Session;
            if (resetInputs && !needsReset) ClearResult();
            if (next?.HasCombatShips == true && latest?.HasCombatShips != true) details.IsExpanded = true;
            latest = next;
            Render(resetInputs);
        };

        void ClearResult()
        {
            result.Text = "";
            result.Visibility = Visibility.Collapsed;
        }

        Action<bool> Amount(BalanceKind kind, string title)
        {
            var input = NumberInput(title + "目標", 0);
            input.Width = 142;
            input.MaxLength = 32;
            input.Height = 36;
            input.ToolTip = $"輸入修改後的{title}，範圍 1 至 {Number(SaveFile.Maximum)}。";
            var preview = Note("");
            RunningGame.Status? before = null;
            BalanceChange? pending = null;
            var submit = Primary("修改", () => { if (pending != null) Submit(pending); });
            AutomationProperties.SetName(submit, "修改" + title);
            ToolTipService.SetShowOnDisabled(submit, true);
            rows.Children.Add(Line(Split(Stack(LabelText(title, 15, Dark, true), preview), Split(input, submit))));
            input.TextChanged += (_, _) => Refresh(false);
            return Refresh;

            void Refresh(bool resetInput)
            {
                pending = null;
                submit.IsEnabled = false;
                input.IsEnabled = latest?.Data?.Port > 0 && balanceWrite == null && !needsReset;
                if (latest?.Data?.Port is not > 0)
                {
                    before = null;
                    input.Text = preview.Text = "";
                    return;
                }
                if (kind == BalanceKind.Experience && requestedEffects.HasFlag(FleetEffect.Experience))
                {
                    input.IsEnabled = false;
                    before = null;
                    input.Text = new BalanceChange(latest, kind, 0).Original.ToString(CultureInfo.InvariantCulture);
                    preview.Text = $"先關閉「{title}不減」即可手動設定。";
                    submit.ToolTip = preview.Text;
                    return;
                }
                if (!resetInput && before != null && applied != null && applied.Before.Session == before.Session &&
                    applied.Before.Data == before.Data && applied.Before.Reserved == before.Reserved)
                {
                    before = latest;
                    resetInput = applied.Kind == kind;
                }
                if (before?.Data != null && before.Session == latest.Session && before.Reserved == latest.Reserved &&
                    before.SupplySlots == latest.SupplySlots && before.Data.Figures != latest.Data.Figures &&
                    latest.Data == (before.Data with { Figures = latest.Data.Figures }))
                    before = latest;
                if (kind == BalanceKind.Coins && before?.Data != null && before.Data != latest.Data)
                {
                    // 未編輯時跟隨最新餘額，輸入中的目標不隨輪詢變動。
                    resetInput |= !input.IsKeyboardFocusWithin &&
                        input.Text == before.Data.Coins.ToString(CultureInfo.InvariantCulture);
                    before = latest;
                }
                if (resetInput || before == null)
                {
                    before = latest;
                    input.Text = new BalanceChange(before, kind, 0).Original.ToString(CultureInfo.InvariantCulture);
                }
                bool valid = Game.TryTarget(input.Text, out var target);
                var change = new BalanceChange(before, kind, valid ? target : 0);
                string? issue = change.Check(latest);
                preview.Text = issue == null ? $"{Number(change.Original)} → {Number(target)}" :
                    before.Data != latest.Data || !valid ? issue : $"目前　{Number(change.Original)}";
                submit.ToolTip = issue ?? $"只修改當局{title}，送出後回讀核對。";
                if (input.IsEnabled && issue == null)
                {
                    pending = change;
                    submit.IsEnabled = true;
                }
            }
        }

        CheckBox Toggle(FleetEffect effect, string name, string description)
        {
            var toggle = new CheckBox { Style = (Style)FindResource("FleetToggle"), ToolTip = description };
            AutomationProperties.SetName(toggle, name);
            ToolTipService.SetShowOnDisabled(toggle, true);
            switches.Children.Add(Line(Split(Stack(LabelText(name, 15, Dark, true), Note(description)), toggle)));
            toggle.Click += (_, _) =>
            {
                if (!toggle.IsEnabled) return;
                // 預先勾選時，保留上一筆修改未確認的暫停狀態，避免重送。
                if ((watchIssue != null || needsReset) && (effect is FleetEffect.Supply or FleetEffect.LandSupply or
                    FleetEffect.Crew or FleetEffect.Morale or FleetEffect.Hull ||
                    effect == FleetEffect.LandTime && (needsReset || !requestedEffects.HasFlag(effect))))
                    requestedEffects ^= effect;
                else
                    ChooseEffects(requestedEffects ^ effect, latest);
                Render(false);
            };
            return toggle;
        }

        void Render(bool resetInputs)
        {
            bool port = latest?.Data?.Port > 0;
            bool ready = balanceWrite == null && !needsReset;
            showPort(latest,ready);
            rows.Visibility = port ? Visibility.Visible : Visibility.Collapsed;
            resources.Visibility = port || needsReset ? Visibility.Visible : Visibility.Collapsed;
            reset.IsEnabled = balanceWrite == null;
            coins(resetInputs);
            experience(resetInputs);
            supplies.Text = latest?.SupplyValid == true
                ? $"{Number(latest.Data!.Supply)} / {Number(latest.SupplyLimit)}　·　分配 {latest.SupplySlots} 格補給艙"
                : "無法核對艙位與存量，暫停補充。";
            fill.IsEnabled = ready && port && latest!.SupplyValid && latest.Data!.Supply < latest.SupplyLimit;
            fill.ToolTip = !fill.IsEnabled ? supplies.Text : $"水糧 {Number(latest!.Data!.Supply)} → {Number(latest.SupplyLimit)}，保留貨品和艙位比例。";
            controls.Visibility = lastGame?.Bridge == true || controlSession != null
                ? Visibility.Collapsed : Visibility.Visible;
            var waiting = requestedEffects & ~ActiveEffects & ~(FleetEffect.LandSupply | FleetEffect.LandTime);
            crew.IsChecked = requestedEffects.HasFlag(FleetEffect.Crew);
            land.IsChecked = requestedEffects.HasFlag(FleetEffect.LandSupply);
            landStatus.Visibility = land.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            landStatus.Text = latest?.Land is { } trip && fleetWatch?.LandFloor is int floor
                ? trip.InEvent ? "事件進行中，暫停回補。" : $"探險補給　{Number(trip.Supply)}　→　維持 {Number(floor)}"
                : "探險待命中　·　進入陸地地圖後記錄出發補給。";
            landTime.IsChecked = requestedEffects.HasFlag(FleetEffect.LandTime);
            timeStatus.Visibility = landTime.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
            timeStatus.Text = watchIssue != null ? "探險時間鎖定未確認。" :
                pausedReading ? "已暫停讀取，探險時間未鎖定。" :
                latest?.Land == null ? "探險時間待命中，登陸後自動核對天數與日期。" :
                latest.Land.Days < 0 ? "無法核對本趟天數，探險時間未鎖定。" :
                $"{latest.Land.Days} 天　·　{latest.Data!.Date:yyyy 年 M 月 d 日}　→　" +
                (ActiveEffects.HasFlag(FleetEffect.LandTime) && reader.LandTimeHeld ? "已鎖定，請在遊戲確認" : "等待鎖定");
            warning.Text = watchIssue ?? (latest?.Land?.InEvent == true && !ActiveEffects.HasFlag(FleetEffect.LandSupply) &&
                (ActiveEffects & (FleetEffect.Morale | FleetEffect.Crew)) != 0 ? "探險事件中，暫停回補士氣與水手。" :
                waiting == FleetEffect.None ? "" :
                pausedReading ? "已暫停讀取。按「繼續讀取」後恢復勾選項目。" :
                latest == null ? "已保留開關，等待重新核對原版當局。" :
                latest.Land != null ? "陸地探險期間可控制探險時間、補給、士氣和水手。其餘開關待命。" :
                latest.Battle && !latest.HasCombatShips && (waiting & ~FleetEffect.Supply) != 0
                    ? "海戰待命中，等待核對我方參戰船。" :
                waiting == FleetEffect.Supply && (port || latest.Battle)
                    ? "航行水糧待命中，進入一般航行後會依當時容量補滿。"
                    : "部分開關正等待核對艦隊數值或容量，資料有效後自動恢復。");
            warning.Foreground = Ink(watchIssue == null && latest != null ? Teal : "#AA4019");
            warning.Visibility = warning.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            fleet.Text = latest?.ShipCount > 0
                ? $"{latest.ShipCount} 艘　·　上限降低 {latest.Aged} 艘　·　船體受損 {latest.Damaged} 艘"
                : latest == null ? "" : "無法核對主角艦隊的船體，暫停耐久控制。";
            details.Visibility = latest?.Readings != null ? Visibility.Visible : Visibility.Collapsed;
            var lines = new System.Text.StringBuilder();
            static string Pair(RunningGame.Gauge? stat) => stat == null ? "未確認" : $"{Number(stat.Value)} / {Number(stat.Maximum)}";
            int index = 0;
            for (var h = latest?.Readings; h != null; h = h.Next)
            {
                if (index > 0) lines.AppendLine();
                string type = FleetCatalog.Types.TryGetValue(h.Type, out var ship) ? ship.Name : $"船型 #{h.Type}";
                string participation = h.Fighting && h.Value > 0 ? "參戰　" : "";
                lines.AppendLine($"{++index:00}　{participation}{(h.Flagship ? "旗艦" : "僚艦")}　{type}　船體 {Number(h.Value)} / {Number(h.Maximum)}　原始上限 {Number(h.Original)}");
                lines.Append($"　　 船帆 {Pair(h.Sail)}　　船舵 {Pair(h.Rudder)}　　士氣 {Pair(h.Morale)}　　水手 {Pair(h.Crew)}");
            }
            shipStats.Text = lines.ToString();
            var effects = requestedEffects;
            off.IsEnabled = effects != FleetEffect.None || reader.LandTimeHeld;
            coinLock.IsChecked = effects.HasFlag(FleetEffect.Coins);
            experienceLock.IsChecked = effects.HasFlag(FleetEffect.Experience);
            morale.IsChecked = effects.HasFlag(FleetEffect.Morale);
            rigging.IsChecked = effects.HasFlag(FleetEffect.Rigging);
            coinLock.IsEnabled = coinLock.IsChecked == true || ready && latest is { Data.Coins: >= 0, EarnedCoins: >= 0 };
            experienceLock.IsEnabled = experienceLock.IsChecked == true || ready && latest is { Data.Experience: >= 0, EarnedExperience: >= 0 };
            rigging.IsEnabled = rigging.IsChecked == true || ready && latest?.ShipEffects.HasFlag(FleetEffect.Rigging) == true;
            water.IsChecked = effects.HasFlag(FleetEffect.Supply);
            aging.IsChecked = effects.HasFlag(FleetEffect.Aging);
            hull.IsChecked = effects.HasFlag(FleetEffect.Hull);
            aging.IsEnabled = aging.IsChecked == true || ready && latest?.ShipCount > 0;
        }

        async void Submit(BalanceChange change)
        {
            if (latest == null || balanceWrite != null || needsReset || onGameChanged == null || change.Check(latest) != null) return;
            var page = onGameChanged;
            using var work = balanceWrite = new CancellationTokenSource();
            balanceRevision++;
            Render(false);
            result.Text = "正在核對當局與餘額…";
            result.Foreground = Ink(Muted);
            result.Visibility = Visibility.Visible;
            RunningGame.Receipt receipt;
            try { receipt = await Task.Run(() => ApplyBalance(change, work.Token)); }
            finally { balanceWrite = null; balanceRevision++; }
            if (receipt.Verified && change.Kind == BalanceKind.Coins &&
                receipt.After is { Data: not null } after && fleetWatch?.Session == after.Session &&
                fleetWatch.Coins != null)
                SetWatch(fleetWatch with { Coins = new(after.Data.Coins, after.EarnedCoins) });
            if (work.IsCancellationRequested || page != onGameChanged) return;
            needsReset = !receipt.Verified;
            if (needsReset) SetWatch(null, "單次修改未確認，請核對後按「重設」恢復控制。");
            applied = receipt.Verified ? change : null;
            if (receipt.After != null) UpdateGame(receipt.After);
            applied = null;
            Render(false);
            result.Text = receipt.Message;
            result.Foreground = Ink(receipt.Verified ? Teal : "#AA4019");
            result.Visibility = Visibility.Visible;
        }
    }
}
