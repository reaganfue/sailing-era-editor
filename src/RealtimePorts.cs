using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    internal Func<PortChange,CancellationToken,RunningGame.Receipt> ApplyPort { get; init; }

    private Action<RunningGame.Status?,bool> PortPanel(Action refresh)
    {
        RunningGame.Status? latest = null;
        PortChange? applied = null;
        bool ready = false, blocked = false;
        var title = LabelText("",17,Dark,true);
        var result = Note("");
        var hint = Note("");
        var fields = new List<Action<bool>>();
        Button reload = null!, full = null!;
        Border panel = null!;
        reload = ActionButton("重讀港口",() =>
        {
            if (balanceWrite != null) return;
            blocked = false;
            result.Visibility = Visibility.Collapsed;
            Render(true);
        },true);
        reload.ToolTip = "重新帶入最近一次讀到的四項數值，不會撤銷已送出的修改。";
        full = Primary("一鍵全滿",() =>
        {
            if (latest != null) Submit(new(latest));
        });
        ToolTipService.SetShowOnDisabled(full,true);
        var rows = Stack(Split(title,Split(reload,full,gap:8)),hint,result);
        foreach (var stat in Enum.GetValues<PortStat>()) AddField(stat);
        rows.Children.Add(Note("只改當前商港。請在遊戲確認後另存。要復原可輸入原值或讀回先前進度。"));
        panel = Card(rows,12);
        Add(panel);
        return (game,enabled) =>
        {
            bool reset = latest == null || game == null || !new PortChange(latest).SamePort(game);
            latest = PortChange.Available(game) ? game : null;
            ready = enabled;
            if (reset)
            {
                blocked = false;
                result.Text = "";
                result.Visibility = Visibility.Collapsed;
            }
            Render(reset);
        };

        void Render(bool reset)
        {
            panel.Visibility = latest == null ? Visibility.Collapsed : Visibility.Visible;
            reload.IsEnabled = balanceWrite == null;
            full.IsEnabled = false;
            foreach (var field in fields) field(reset);
            if (latest?.Data is not { } data)
            {
                title.Text = hint.Text = "";
                full.ToolTip = null;
                return;
            }
            title.Text = $"當前商港　{PortName(data.Port)}  #{data.Port}";
            var change = new PortChange(latest);
            string? issue = change.Check(latest);
            var fill = PortChange.Full;
            hint.Text = issue ?? $"全滿目標　人口 {Number(fill.Population)}　技術 {Number(fill.Technology)}　貿易 {Number(fill.Trade)}　貢獻 {Number(fill.Contribution)}。保留更高值。";
            full.ToolTip = issue ?? change.Preview;
            full.IsEnabled = ready && !blocked && issue == null;
        }

        void AddField(PortStat stat)
        {
            string name = PortChange.Name(stat);
            int min = stat == PortStat.Contribution ? 0 : 1;
            string range = $"{min} 至 {Number(PortChange.Maximum.Get(stat))}";
            var input = NumberInput(name+"目標",0);
            input.Width = 142;
            input.Height = 36;
            input.MaxLength = 32;
            input.ToolTip = $"輸入{name}最終值，範圍 {range}。";
            var preview = Note("");
            PortChange? pending = null;
            RunningGame.Status? before = null;
            var submit = Primary("修改",() => { if (pending != null) Submit(pending); });
            AutomationProperties.SetName(submit,"修改"+name);
            ToolTipService.SetShowOnDisabled(submit,true);
            var row = Line(Split(Split(LabelText(name,15,Dark,true),preview,22),Split(input,submit)));
            row.Padding = new Thickness(1,3,1,3);
            rows.Children.Add(row);
            fields.Add(Refresh);
            bool updating = false;
            input.TextChanged += (_,_) => { if (!updating) Refresh(false); };

            void Refresh(bool reset)
            {
                pending = null;
                submit.IsEnabled = input.IsEnabled = false;
                var current = latest?.Data?.Figures;
                if (latest == null || current == null || stat == PortStat.Contribution && !current.ContributionKnown)
                {
                    before = null;
                    submit.ToolTip = null;
                    input.Text = "";
                    preview.Text = latest == null ? "" : "效果未核對";
                    return;
                }
                int value = current.Get(stat);
                string Format(int n) => n.ToString(CultureInfo.InvariantCulture);
                if (applied != null && before?.Data?.Figures == applied.Original)
                {
                    if (applied.Stat == null || applied.Stat == stat) reset = true;
                    else before = latest;
                }
                if (reset || before?.Data?.Figures == null ||
                    !input.IsKeyboardFocusWithin && input.Text == Format(before.Data.Figures.Get(stat)))
                {
                    before = latest;
                    updating = true;
                    input.Text = Format(value);
                    updating = false;
                }
                input.IsEnabled = ready && !blocked;
                bool valid = Game.TryTarget(input.Text,out long amount) ||
                    stat == PortStat.Contribution && TryReadNumber(input,out int zero) && zero == 0;
                var change = new PortChange(before,stat,valid ? (int)amount : -1);
                string? reason = change.Check(latest);
                preview.Text = reason == null ? $"{Number(value)} → {Number(amount)}" :
                    valid && amount == value ? $"目前　{Number(value)}" : reason;
                submit.ToolTip = reason ?? $"只修改{PortName(latest.Data!.Port)}的{name}，送出後回讀核對。";
                if (reason == null && input.IsEnabled)
                {
                    pending = change;
                    submit.IsEnabled = true;
                }
            }
        }

        async void Submit(PortChange change)
        {
            if (!ready || blocked || latest == null || balanceWrite != null || onGameChanged == null ||
                change.Check(latest) != null) return;
            var page = onGameChanged;
            using var work = balanceWrite = new CancellationTokenSource();
            balanceRevision++;
            refresh();
            result.Text = "正在核對商港及原值…";
            result.Foreground = Ink(Muted);
            result.Visibility = Visibility.Visible;
            RunningGame.Receipt receipt;
            try { receipt = await Task.Run(() => ApplyPort(change,work.Token)); }
            finally { balanceWrite = null; balanceRevision++; }
            if (work.IsCancellationRequested || page != onGameChanged) return;
            bool verified = receipt.Verified && receipt.After != null && change.Matches(receipt.After);
            applied = verified ? change : null;
            if (receipt.After != null) UpdateGame(receipt.After);
            applied = null;
            if (latest == null || !change.SamePort(latest)) return;
            blocked = !verified;
            refresh();
            result.Text = verified ? receipt.Message : (receipt.Verified ? "港口回讀不符。" : receipt.Message) +
                " 請核對後按「重讀港口」。";
            result.Foreground = Ink(verified ? Teal : "#AA4019");
            result.Visibility = Visibility.Visible;
        }
    }
}
