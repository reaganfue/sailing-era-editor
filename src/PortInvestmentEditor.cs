using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static FrameworkElement CommerceFleetPanel(SaveFile file, PortInvestment account)
    {
        CommerceFleet[] fleets;
        try { fleets = file.ReadCommerceFleets(account); }
        catch (InvalidDataException ex) { return Note(ex.Message); }
        if (fleets.Length == 0) return Note("尚無商隊紀錄。");
        string Route(CommerceFleet f) => f.Origin == 0 ? "無航線" : f.Destination == 0 ?
            $"{PortName(f.Origin)} · 未記錄終點" : $"{PortName(f.Origin)} → {PortName(f.Destination)}";
        string Goods(CommerceCargo[] list) => list.Length == 0 ? "無" : string.Join("、",list.Select(item =>
        {
            var name = Items.FirstOrDefault(t => t.Category == "貨物" && t.Id == item.Id)?.Name ?? $"#{item.Id}";
            return $"{name} × {item.Amount}（{Number(item.Price)}）";
        }));
        var selector = Menu("商會商隊",fleets.Select(f => $"商隊 {f.Index+1}　·　{Route(f)}").ToArray());
        var history = Menu("商隊交易紀錄",Array.Empty<string>());
        var cargo = Note("");
        var detail = Note("");
        history.SelectionChanged += (_,_) =>
        {
            if (selector.SelectedIndex < 0 || history.SelectedIndex < 0) { detail.Text = ""; return; }
            var trade = fleets[selector.SelectedIndex].History[history.SelectedIndex];
            detail.Text = $"賣出　{Goods(trade.Sold)}\n買入　{Goods(trade.Bought)}";
        };
        selector.SelectionChanged += (_,_) =>
        {
            if (selector.SelectedIndex < 0) return;
            var fleet = fleets[selector.SelectedIndex];
            cargo.Text = $"在途貨品　{Goods(fleet.Cargo)}";
            history.ItemsSource = fleet.History.Select(log => $"{log.Year} 年 {log.Month} 月　·　{PortName(log.Port)}  #{log.Port}").ToArray();
            history.IsEnabled = fleet.History.Length > 0;
            if (history.IsEnabled) history.SelectedIndex = fleet.History.Length-1;
            else detail.Text = "沒有交易紀錄。";
        };
        selector.SelectedIndex = 0;
        return Stack(LabelText("商隊與交易紀錄",16,Dark,true),Line(selector),Line(cargo),Line(history),Line(detail),
            Note("括號為存檔價格。商隊與主角貨艙分開，調整投資不更改航線或交易紀錄。"));
    }

    private SaveEditor PortInvestmentEditor(SlotRow row, PortInvestment before)
    {
        string port = $"{PortName(before.Id)}  #{before.Id}";
        var player = Stack(LabelText("港口貢獻",17,Dark,true));
        var funds = Stack(LabelText("商會名稱與投資資金池",17,Dark,true));
        TextBox Field(StackPanel panel, string title, int value)
        {
            var box = NumberInput(title,value);
            panel.Children.Add(Line(Split(LabelText(title),Split(LabelText(Number(value),13,Muted),box,42),32)));
            return box;
        }
        var contribution = Field(player,"貢獻值",before.Contribution);
        player.Children.Add(Line(Note("依商港存檔樣本開放 0 至 1,000。只修改此港的貢獻值，不授予許可、不建立商會，也不改經濟佔有度。")));
        player.Children.Add(Line(Note("要直接改變港口的人口、技術或貿易值，請回到「編輯港口」。")));
        TextBox? trade = null, population = null, technology = null, name = null;
        if (before.InvestmentIssue != null) funds.Children.Add(Line(Note(before.InvestmentIssue)));
        else
        {
            name=new TextBox { Text=before.Commerce ?? "",Height=34,Padding=new Thickness(6,0,6,0),
                VerticalContentAlignment=VerticalAlignment.Center };
            AutomationProperties.SetName(name,"商會名稱");
            var length=Note("");
            void NameLength()=>length.Text=$"名稱 {Encoding.UTF8.GetByteCount(name.Text)} / {SaveFile.CommerceNameByteLimit} 個 UTF-8 位元組　·　{before.Buildings} 座建築　·　{before.Fleets} 支商隊";
            name.TextChanged+=(_,_)=>NameLength();
            NameLength();
            funds.Children.Add(Line(Split(LabelText("商會名稱"),name,29)));
            funds.Children.Add(Line(length));
            trade = Field(funds,"貿易投資",before.Trade);
            population = Field(funds,"人口投資",before.Population);
            technology = Field(funds,"技術投資",before.Technology);
            funds.Children.Add(Line(Split(Note($"每項可設 0 至 {Number(before.Limit)}，依本港投資許可計算。"),
                ActionButton("補滿資金池", () =>
                {
                    trade.Text = Math.Max(before.Trade,before.Limit).ToString();
                    population.Text = Math.Max(before.Population,before.Limit).ToString();
                    technology.Text = Math.Max(before.Technology,before.Limit).ToString();
                }))));
            funds.Children.Add(Line(Note("輸入下次讀檔時的餘額。遊戲後續結算可能消耗資金，實際發展效果待確認。")));
            player.Children.Add(Line(CommerceFleetPanel(row.File!,before)));
        }
        SavePlan Prepare()
        {
            var summary = new StringBuilder($"{port}　·　只修改此商港");
            if (before.Commerce != null) summary.Append($"　·　{before.Commerce}");
            int Value(TextBox? box, string title, int current)
            {
                if (box == null) return current;
                int value = ReadNumber(box,title);
                if (current != value) summary.Append($"\n{title}　{Number(current)} → {Number(value)}");
                return value;
            }
            var next = before with
            {
                Contribution = Value(contribution,"貢獻值",before.Contribution),
                Trade = Value(trade,"貿易投資",before.Trade),
                Population = Value(population,"人口投資",before.Population),
                Technology = Value(technology,"技術投資",before.Technology)
            };
            before.Validate(next);
            var file=row.File!;
            string label=name?.Text ?? "";
            bool rename=name!=null && label!=before.Commerce;
            if (rename)
            {
                file.ValidateCommerceName(before,label);
                summary.Append($"\n商會名稱　{before.Commerce} → {label}");
            }
            summary.Append("\n\n不扣金幣，保留許可、建築、商隊與港口發展值。讀檔後的結算與劇情效果待遊戲確認。");
            if (!rename)
                return new(summary.ToString(), () => file.WithPortInvestment(before,next),
                    bytes => file.VerifyPortInvestment(bytes,before,next));
            SaveFile Invested()=>before==next ? file : new SaveFile(file.WithPortInvestment(before,next),file.Slot);
            return new(summary.ToString(),()=>Invested().WithCommerceName(next,label),
                bytes=>Invested().VerifyCommerceName(bytes,next,label));
        }
        return new(this,row,$"貢獻與投資　·　{port}","輸入目標值。直接調整餘額，不會從艦隊扣除金幣。",
            Split(Card(player),Card(funds),48),Prepare,920,760);
    }
}
