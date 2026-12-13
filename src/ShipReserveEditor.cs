using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private SaveEditor ShipReserveEditor(SlotRow row)
    {
        var file=row.File!;
        var reserves=file.ReadShipReserves();
        var lines=file.ReadShipProduction().OrderByDescending(l=>l.PortId==file.Port).ThenBy(l=>l.PortId).ToArray();
        var mode=Menu("港口船務類別",new[] { $"港口存船　{reserves.Length} 艘", $"自然造船　{lines.Length} 線" });
        mode.Width=220;
        string PortTitle(int id) => $"{PortName(id)}　#{id}" + (id==file.Port ? "（所在港）" : "");
        var reserveLabels=reserves.ToDictionary(s=>$"{PortTitle(s.PortId)}　·　{s.Name}　·　識別碼 {s.Guid}");
        var reserve=Menu("港口存船",reserveLabels.Keys.ToArray());
        DescribeOptions<string>(reserve,label=>FleetCatalog.Types[reserveLabels[label].ShipId].Tip);
        var shipName=LabelText("",16,Dark,true);
        var condition=Note("");
        var repair=new CheckBox { Content="修復船體、舵與帆耐久" };
        var age=new CheckBox { Content="重設累計航行日" };
        var changes=Note("",Teal);
        const string reserveNote="僅修改所選寄放船。停放港口、水手、裝備、艙室與主角艦隊維持不變。老化效果待遊戲重算確認。";
        ShipReserve SelectedShip() => reserve.SelectedIndex>=0 ? reserves[reserve.SelectedIndex] :
            throw new InvalidDataException("此槽沒有可核對的港口存船。");
        static string Difference(ShipReserve before, ShipReserve after)
        {
            var items=before.Condition.Zip(after.Condition).Where(pair=>pair.First!=pair.Second)
                .Select(pair=>$"{pair.First.Name} {pair.First.Current} → {pair.Second.Current}").ToList();
            if (before.SailingDays!=after.SailingDays) items.Add($"累計航行日 {before.SailingDays} → 0");
            return items.Count==0 ? "維持原值" : string.Join("　·　",items);
        }
        void UpdateShip()
        {
            if (reserve.SelectedIndex<0) return;
            var ship=SelectedShip();
            changes.Text=Difference(ship,ship.Plan(repair.IsChecked==true,age.IsChecked==true));
        }
        reserve.SelectionChanged+=(_,_) =>
        {
            if (reserve.SelectedIndex<0) return;
            var ship=SelectedShip();
            shipName.Text=$"{ship.Name}　·　{FleetCatalog.Types[ship.ShipId].Name}　#{ship.ShipId}";
            shipName.ToolTip=FleetCatalog.Types[ship.ShipId].Tip;
            condition.Text=string.Join("　·　",ship.Condition.Select(s=>$"{s.Name} {s.Current} / {s.Base}")) +
                $"\n水手 {ship.Crew} 人　·　累計航行 {ship.SailingDays} 日";
            repair.IsEnabled=ship.Plan(true,false)!=ship;
            repair.IsChecked=repair.IsEnabled;
            age.IsEnabled=ship.SailingDays>0;
            age.IsChecked=false;
            UpdateShip();
        };
        repair.Checked+=(_,_)=>UpdateShip();
        repair.Unchecked+=(_,_)=>UpdateShip();
        age.Checked+=(_,_)=>UpdateShip();
        age.Unchecked+=(_,_)=>UpdateShip();
        reserve.SelectedIndex=reserves.Length==0 ? -1 : 0;
        var rename=ActionButton("修改船名",()=>
        {
            if (reserve.SelectedIndex<0 || Window.GetWindow(reserve) is not SaveEditor dialog) return;
            var ship=SelectedShip();
            dialog.Close();
            if (dialog.IsVisible || selected!=row) return;
            Edit(next=>ShipNameEditor(next,ship.Guid,ship.Name,FleetCatalog.Types[ship.ShipId],
                $"寄放在 {PortTitle(ship.PortId)}"));
        });
        void UpdateNameAction()
        {
            if (reserve.SelectedIndex<0) { rename.IsEnabled=false; return; }
            var ship=SelectedShip();
            ConfigureShipName(rename,FleetCatalog.Types[ship.ShipId],ship.Name,false);
            rename.ToolTip+="\n另開視窗，未確認的修復與航行日設定不會套用。";
        }
        reserve.SelectionChanged+=(_,_)=>UpdateNameAction();
        UpdateNameAction();
        var ships=reserves.Length==0 ? Stack(Note("此槽沒有寄放在商港的船隻，可切換到「自然造船」查看船廠。")) :
            Stack(Line(reserve),Line(Split(shipName,rename)),Line(condition),Line(Split(repair,age,50)),Line(changes),Note(reserveNote));

        string LineTitle(ShipProduction l) =>
            $"{PortTitle(l.PortId)}　·　第 {l.Line} 線　·　{FleetCatalog.Types[l.ShipId].Name}　#{l.ShipId}";
        var productionLabels=lines.ToDictionary(LineTitle);
        var production=Menu("自然造船線",productionLabels.Keys.ToArray());
        DescribeOptions<string>(production,label=>FleetCatalog.Types[productionLabels[label].ShipId].Tip);
        var current=Note("");
        var day=Menu("自然造船進度",Array.Empty<string>());
        var progress=Note("",Teal);
        ShipProduction SelectedLine() => production.SelectedIndex>=0 ? lines[production.SelectedIndex] :
            throw new InvalidDataException("此槽沒有可核對的自然造船線。");
        string ChangeDay(ShipProduction line,int n) =>
            $"進度 {line.Day} → {n} 日　·　{line.Progress(line.Day):P1} → {line.Progress(n):P1}";
        day.SelectionChanged+=(_,_) =>
        {
            if (day.SelectedIndex>=0) progress.Text=ChangeDay(SelectedLine(),day.SelectedIndex);
        };
        production.SelectionChanged+=(_,_) =>
        {
            if (production.SelectedIndex<0) return;
            var line=SelectedLine();
            string order=line.Order is null or -1 or 0 ? "未見有效訂單" : "另有未核對訂單，僅供查閱";
            current.Text=$"目前累計 {line.Day} / {line.Duration} 日　·　每日 {line.Speed:P2}　·　本港待售 {line.ForSale} 艘　·　{order}";
            day.ItemsSource=Enumerable.Range(0,line.Duration).Select(d=>$"{d} 日　·　{line.Progress(d):P1}").ToArray();
            day.SelectedIndex=line.Day;
            day.IsEnabled=line.Order is null or -1 or 0;
        };
        production.SelectedIndex=lines.Length==0 ? -1 : 0;
        const string productionNote="此為船廠自行建造的船。只改所選線的進度，保留船型、速度、另一線、訂單及待售船。完工與上架由遊戲判定。";
        var building=Stack(Line(production),Line(current),Line(Split(LabelText("目標進度"),day,35)),
            Line(progress),Note(productionNote));
        mode.SelectionChanged+=(_,_) =>
        {
            ships.Visibility=mode.SelectedIndex==0 ? Visibility.Visible : Visibility.Collapsed;
            building.Visibility=mode.SelectedIndex==1 ? Visibility.Visible : Visibility.Collapsed;
        };
        mode.SelectedIndex=reserves.Length>0 ? 0 : 1;
        var content=Card(Stack(Split(LabelText("選擇港口船務",17,Dark,true),mode),ships,building));
        SavePlan Prepare()
        {
            if (mode.SelectedIndex==0)
            {
                var ship=SelectedShip();
                bool fix=repair.IsChecked==true, reset=age.IsChecked==true;
                string summary=$"{PortTitle(ship.PortId)}　·　{shipName.Text}\n識別碼 {ship.Guid}\n\n" +
                    Difference(ship,ship.Plan(fix,reset)) + "\n\n" + reserveNote;
                return new(summary,()=>file.WithShipReserve(ship,fix,reset),bytes=>file.VerifyShipReserve(bytes,ship,fix,reset));
            }
            var line=SelectedLine();
            int n=day.SelectedIndex;
            return new($"{LineTitle(line)}\n\n{ChangeDay(line,n)}\n\n{productionNote}",
                ()=>file.WithShipProduction(line,n),bytes=>file.VerifyShipProduction(bytes,line,n));
        }
        return new(this,row,"港口船務","港口存船依識別碼區分同名船。自然造船與玩家訂單、主角艦隊分開處理。",
            content,Prepare,870,600);
    }
}
