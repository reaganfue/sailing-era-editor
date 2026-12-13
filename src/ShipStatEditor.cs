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
                "未指定現值時，滿耐久隨上限調整，受損時保留現值至新上限。水手與士氣請到「水手與船況」調整。護甲值與裝甲防護機率分開計算，實戰效果待確認。"),
            Column(Section("帆力與航行", 16,17,13,15,12), Section("船體特性", 5,6,7,35,36),
                "帆力不含船裝、艙室或派任加成。轉向、航速與自動航行係數以 100 表示 1 倍。將滑鼠移到欄位上可查看存檔原始值。"),50);

        var extra = Split(
            Column(Section("船艦配置", 9,10,11,19,20), Section("海上作戰",25,26,27,28),
                "只修改這艘船的基礎參數。炮數不會新增船裝槽，接舷速度會同步兩個同源欄位。"),
            Column(Section("近戰與士氣", 29,30,46), Section("耐久變化",37,50),
                "耐久恢復與老化速度係數以 100 表示 1 倍。表內數值為存檔原值，遊戲中的最終效果仍受裝備與其他加成影響。"),50);
        var currentInputs = new Dictionary<int,TextBox>();
        var manual = new HashSet<int>();
        bool autoUpdate = false;
        var now = Stack(LabelText("水手與船況",17,Dark,true),
            Line(Split(LabelText("項目",13,Muted), Split(LabelText("現值 / 原上限",13,Muted),
                LabelText("目標現值",13,Muted),55),38)));
        foreach (var (id, label) in ShipStat.CurrentNames)
        {
            if (!ship.Stats.TryGetValue(id,out var stat) || stat.Current is not int old) continue;
            var box = NumberInput(label,old);
            currentInputs.Add(id,box);
            box.TextChanged += (_,_) =>
            {
                if (!autoUpdate) manual.Add(id);
                box.Background = Ink(box.Text != Digits(old) ? "#E3F5F0" : "#FFFFFF");
            };
            inputs[id].TextChanged += (_,_) =>
            {
                if (manual.Contains(id) || id is 8 or 18) return;
                if (!int.TryParse(inputs[id].Text.Normalize(NormalizationForm.FormKC),out int limit) || limit <= 0) return;
                autoUpdate = true;
                try { box.Text = Digits(stat.WithBase(limit).Current!.Value); }
                finally { autoUpdate = false; }
            };
            now.Children.Add(Line(Split(LabelText(label),Split(
                LabelText($"{Number(old)} / {Number(stat.Base)}",14,Muted),box,55),38)));
        }
        void Fill(params int[] ids)
        {
            foreach (int id in ids)
            {
                if (!currentInputs.TryGetValue(id,out var box)) continue;
                manual.Add(id);
                box.Text = inputs[id].Text;
            }
        }
        var shortcuts = Stack(LabelText("依本次設定的上限補滿",16,Dark,true),
            Line(ActionButton("修復船體、船舵與船帆",()=>Fill(1,3,4))),
            Line(Split(ActionButton("補滿水手",()=>Fill(8)),ActionButton("補滿士氣",()=>Fill(18)),50,8)),
            Line(Primary("全部補滿",()=>Fill(1,3,4,8,18))),
            Line(Note($"本船原最低水手數為 {Number(ship.Stats[45].Base)}。修改人數時須符合本次最低水手數與上限。")),
            Line(Note("只改所選船隻。一般水手人數與酒館雇用的具名船員分開，未改動船員名冊、健康或補給。工資及消耗由遊戲結算。")));
        var condition = Split(Card(now,15),Card(shortcuts,15),56);
        var normal = new Button { Content = "船體與航行" };
        var advanced = new Button { Content = "戰鬥與恢復" };
        var current = new Button { Content = "水手與船況" };
        void Select(Button selectedTab)
        {
            foreach (var (button, panel) in new[] { (normal,basics), (advanced,extra), (current,condition) })
            {
                bool active = button == selectedTab;
                panel.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
                button.Background = Ink(active ? Teal : "#FFFFFF");
                button.Foreground = Ink(active ? "#FFFFFF" : Dark);
            }
        }
        normal.Click += (_,_) => Select(normal);
        advanced.Click += (_,_) => Select(advanced);
        current.Click += (_,_) => Select(current);
        Select(normal);
        var reset = ActionButton("重設所有輸入", () =>
        {
            foreach (var (id, box) in inputs) box.Text = Digits(ship.Stats[id].Base);
            foreach (var (id, box) in currentInputs) box.Text = Digits(ship.Stats[id].Current!.Value);
            manual.Clear();
        }, true);
        var standard = ActionButton("套用換型基準", () =>
        {
            foreach (var (id, value) in defaults) inputs[id].Text = Digits(value);
        }, true);
        standard.ToolTip = "將換型需要核對的欄位填回目前船型的標準值，確認前仍可取消。";
        var toolbar = Split(Split(Split(normal,advanced,50,6),current,66,6), Split(standard,reset,gap:8));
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
            var currents = manual.ToDictionary(id=>id, id=>ReadNumber(currentInputs[id], ShipStat.CurrentNames[id]));
            var plan = ship.PlanStats(edits, currents);
            var summary = new StringBuilder($"{ShipName(ship,index)}　·　{ship.Type.Name}\n只改所選船隻，保留船裝、艙室、具名船員與其他船隻。\n");
            foreach (var next in plan.Changes)
            {
                if (next.Id == 38) continue;
                var old = ship.Stats[next.Id];
                if (next.Base != old.Base)
                {
                    summary.Append($"\n{next.Name}　{Number(old.Base)} → {Number(next.Base)}");
                    if (old.Origin != old.Base) summary.Append($"　原始值 {Number(old.Origin)} → {Number(next.Origin)}");
                }
                if (next.Current != old.Current)
                {
                    string caption = next.Base == old.Base ? "\n" + ShipStat.CurrentNames[next.Id] : "　目前值";
                    summary.Append($"{caption} {Number(old.Current!.Value)} → {Number(next.Current!.Value)}");
                }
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
            if (edits.Count > 0) summary.Append("\n\n變更的基礎值會同步更新存檔原始值。換型會依新船型更新耐久、帆力、水手上限等已核對的規格。");
            else summary.Append("\n\n只調整現值，基礎值與原始值不變。");
            if (currents.ContainsKey(8)) summary.Append("\n一般水手人數可能影響後續工資及補給消耗，實際效果待遊戲結算。");
            return new(summary.ToString(), () => row.File!.WithShipStats(ship.Guid,edits,currents),
                data => row.File!.VerifyShipStats(data,ship.Guid,edits,currents));
        }
        var editor = new SaveEditor(this, row, $"基礎數值　·　{ShipName(ship,index)}", "可分開設定船體基礎值與目前船況。可按「套用換型基準」回填現用船型的基本規格。",
            Stack(toolbar,basics,extra,condition),Prepare,1060,805);
        foreach (var input in inputs.Values.Concat(currentInputs.Values)) input.TextChanged += (_,_) => editor.DraftChanged();
        return editor;
    }
}
