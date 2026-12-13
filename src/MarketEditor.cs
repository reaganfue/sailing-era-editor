using System;
using System.IO;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static string MarketLabel(MarketStock stock)
    {
        string name = Items.FirstOrDefault(i => i.Category == "貨物" && i.Id == stock.Item)?.Name ?? "未核對";
        return $"{name}  #{stock.Item}";
    }

    private static string MarketInfo(MarketStock stock) =>
        $"{MarketLabel(stock)}　·　原始庫存 {Number(stock.Amount)}　·　基礎儲量 {Number(stock.Storage)}　·　{stock.Protection ?? "可補貨"}";

    private SaveEditor MarketFundsEditor(SlotRow row, MarketFunds funds)
    {
        if (funds.Protection is string reason) throw new InvalidDataException(reason);
        string port=$"{PortName(funds.Port)}  #{funds.Port}";
        string amount=$"交易所原始資金 {Number(funds.Money)} → {Number(MarketFunds.Typical)}";
        const string note="樣本常見值為 1,000,000，也有 1,002,587 的紀錄。資金上限、讀檔後的可用金額與月結結果仍待遊戲內確認。";
        const string keep="保留主角金幣、累計收入、貨艙、交易所庫存、議價次數及其他商港。";
        var panel=Card(Stack(LabelText(port,17,Dark,true),Line(LabelText(amount,16,Teal,true)),
            Line(Note(note)),Note(keep)));
        SavePlan Prepare()=>new($"{port}\n{amount}\n\n{note}\n{keep}",
            ()=>row.File!.WithMarketFunds(funds),bytes=>row.File!.VerifyMarketFunds(bytes,funds));
        return new(this,row,"交易所資金回補","只回補所選商港的交易所資金。",panel,Prepare,820,500);
    }

    private SaveEditor MarketEditor(SlotRow row, MarketStock[] market)
    {
        string port = $"{PortName(market[0].Port)}  #{market[0].Port}";
        var options = market.Where(s => s.Protection == null).Select(s =>
        {
            var box = new CheckBox { Content = $"{MarketLabel(s)}　·　原始庫存 {Number(s.Amount)} → 基礎儲量 {Number(s.Storage)}" };
            AutomationProperties.SetName(box,MarketLabel(s));
            return (Stock:s,Box:box);
        }).ToArray();
        var select = ActionButton("全選可補貨商品",() =>
        {
            foreach (var item in options) item.Box.IsChecked = true;
        });
        var reset = ActionButton("清除選取",() =>
        {
            foreach (var item in options) item.Box.IsChecked = false;
        });
        var panel = Stack(Split(LabelText("選擇在售商品",17,Dark,true),Split(select,reset,gap:8)));
        foreach (var item in options) panel.Children.Add(Line(Split(item.Box,Note($"基礎產量 {Number(item.Stock.Output)}"))));
        foreach (var item in market.Where(s => s.Protection != null)) panel.Children.Add(Line(Note(MarketInfo(item))));
        const string note = "只補到基礎儲量。遊戲可買數量受港口與其他效果影響，需讀檔確認。保留價格、議價次數、金幣、主角貨艙與其他商港，月初仍由遊戲結算。";
        panel.Children.Add(Line(Note(note)));
        SavePlan Prepare()
        {
            var chosen = options.Where(item => item.Box.IsChecked == true).Select(item => item.Stock).ToArray();
            if (chosen.Length == 0) throw new InvalidDataException("請先選擇要補貨的商品。");
            string changes = string.Join("\n",chosen.Select(s =>
                $"{MarketLabel(s)}　·　原始庫存 {Number(s.Amount)} → {Number(s.Storage)}"));
            return new($"{port}　·　交易所補貨\n{changes}\n\n{note}",
                () => row.File!.WithMarketRefill(chosen), bytes => row.File!.VerifyMarketRefill(bytes,chosen));
        }
        return new(this,row,$"交易所補貨　·　{port}","只列出此港在售商品。未解鎖商品、道具店與黑市不變。",Card(panel),Prepare,830,560);
    }
}
