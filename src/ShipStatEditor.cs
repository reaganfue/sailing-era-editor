using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private SaveEditor ShipStatEditor(SlotRow row, FleetShip ship, int index)
    {
        var inputs = new Dictionary<int,TextBox>();
        var defaults = ship.Type.Values().Where(x => x.Id != 38).ToDictionary(x => x.Id, x => x.Value);
        string Digits(int value) => value.ToString(CultureInfo.InvariantCulture);

        StackPanel Section(string title, params int[] ids)
        {
            var body = Stack(Split(LabelText(title,16,Dark,true), LabelText("存檔基礎值　　　設定值",12,Muted)));
            foreach (int id in ids)
            {
                if (!ship.Stats.TryGetValue(id, out var stat)) continue;
                var input = NumberInput(stat.Name, stat.Base);
                inputs.Add(id, input);
                input.Width = 110;
                input.TextChanged += (_,_) =>
                {
                    bool changed = input.Text != Digits(stat.Base);
                    input.Background = Ink(changed ? "#E3F5F0" : "#FFFFFF");
                    input.BorderBrush = Ink(changed ? Teal : "#BED2D9");
                };
                var name = LabelText(stat.Name);
                var original = LabelText(Number(stat.Base),14,Muted);
                var values = Split(Split(name,original),input,gap:15);
                values.Margin = new Thickness(0,5,0,0);
                values.ToolTip = (stat.Current is int current ? $"目前 {Number(current)}　" : "") +
                    $"基礎 {Number(stat.Base)}　原始 {Number(stat.Origin)}" +
                    (defaults.TryGetValue(id,out int standard) ? $"　船型基準 {Number(standard)}" : "");
                body.Children.Add(values);
            }
            return body;
        }

        FrameworkElement Column(StackPanel first, StackPanel second, string hint)
        {
            second.Margin = new Thickness(0,14,0,0);
            var note = Note(hint);
            note.Margin = new Thickness(0,12,0,0);
            return Card(Stack(first,second,note),15);
        }

        var basics = Split(
            Column(Section("船體與耐久", 1,2,3,4), Section("人員與載量", 8,45,18,14,23),
                "耐久滿值會隨上限調整，已受損則保留現值至新上限。水手人數與當前士氣不變。護甲值與裝甲防護機率分開計算，護甲值的實戰效果待確認。"),
            Column(Section("帆力與航行", 16,17,13,15,12), Section("船體特性", 5,6,7,35,36),
                "帆力不含船裝、艙室或派任加成。轉向、航速與自動航行係數以 100 表示 1 倍。將滑鼠移到欄位上可查看存檔原始值。"),50);

        var extra = Split(
            Column(Section("船艦配置", 9,10,11,19,20), Section("海上作戰",25,26,27,28),
                "只修改這艘船的基礎參數。炮數不會新增船裝槽，接舷速度會同步兩個同源欄位。"),
            Column(Section("近戰與士氣", 29,30,46), Section("耐久變化",37,50),
                "耐久恢復與老化速度係數以 100 表示 1 倍。表內數值為存檔原值，遊戲中的最終效果仍受裝備與其他加成影響。"),50);
        var normal = new Button { Content = "船體與航行" };
        var advanced = new Button { Content = "戰鬥與恢復" };
        normal.Click += (_,_) => Select(false);
        advanced.Click += (_,_) => Select(true);
        void Select(bool showExtra)
        {
            basics.Visibility = showExtra ? Visibility.Collapsed : Visibility.Visible;
            extra.Visibility = showExtra ? Visibility.Visible : Visibility.Collapsed;
            normal.Background = Ink(showExtra ? "#FFFFFF" : Teal);
            normal.Foreground = Ink(showExtra ? Dark : "#FFFFFF");
            advanced.Background = Ink(showExtra ? Teal : "#FFFFFF");
            advanced.Foreground = Ink(showExtra ? "#FFFFFF" : Dark);
        }
        Select(false);
        var reset = ActionButton("重設所有輸入", () =>
        {
            foreach (var (id, box) in inputs) box.Text = Digits(ship.Stats[id].Base);
        }, true);
        var standard = ActionButton("套用換型基準", () =>
        {
            foreach (var (id, value) in defaults) inputs[id].Text = Digits(value);
        }, true);
        standard.ToolTip = "將換型需要核對的欄位填回目前船型的標準值，確認前仍可取消。";
        var toolbar = Split(Split(normal,advanced,50,6), Split(standard,reset,gap:8));
        toolbar.Margin = new Thickness(0,0,0,10);
        SavePlan Prepare()
        {
            var edits = new Dictionary<int,int>();
            foreach (var (id, box) in inputs)
            {
                var stat = ship.Stats[id];
                int value = ReadNumber(box, stat.Name);
                if (value != stat.Base) edits.Add(id, value);
            }
            var plan = ship.PlanStats(edits);
            var summary = new StringBuilder($"{ShipName(ship,index)}　·　{ship.Type.Name}\n只改所選船隻，保留船裝、艙室、水手人數和其他船隻。\n");
            foreach (var next in plan.Changes)
            {
                if (next.Id == 38) continue;
                var old = ship.Stats[next.Id];
                summary.Append($"\n{next.Name}　{Number(old.Base)} → {Number(next.Base)}");
                if (old.Origin != old.Base) summary.Append($"　原始值 {Number(old.Origin)} → {Number(next.Origin)}");
                if (next.Current != old.Current) summary.Append($"　目前值 {Number(old.Current!.Value)} → {Number(next.Current!.Value)}");
                if (next.Id == 2) summary.Append("　不改裝甲防護機率");
                if (next.Id == 20) summary.Append("　兩個速度欄位同步");
            }
            var space = plan.Space;
            if (space != ship.Space)
            {
                summary.Append($"\n\n艦隊基礎載量　{ship.Space.Base} → {space.Base}　·　現有貨品 {space.Used} 件");
                summary.Append($"\n貨艙　{ship.Space.Goods} → {space.Goods} 格　·　補給預留 {space.Reserved} 格");
                if (ship.Space.Ratio != space.Ratio) summary.Append($"\n貨艙分配比例　{ship.Space.Ratio:P2} → {space.Ratio:P2}");
            }
            summary.Append("\n\n變更的基礎值會同步更新存檔原始值。自訂值若與換型基準不符，須先還原基準才能換型。");
            return new(summary.ToString(), () => row.File!.WithShipStats(ship.Guid,edits),
                data => row.File!.VerifyShipStats(data,ship.Guid,edits));
        }
        var editor = new SaveEditor(this, row, $"基礎數值　·　{ShipName(ship,index)}", "只設定所選船艦的裸值。更改的欄位會同步原始值，換型前可套用換型基準。",
            Stack(toolbar,basics,extra),Prepare,1060,805);
        foreach (var input in inputs.Values) input.TextChanged += (_,_) => editor.DraftChanged();
        return editor;
    }
}
