using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private SaveEditor VoyagePreparationEditor(SlotRow row)
    {
        var file = row.File!;
        var fleet = file.ReadFleet();
        var resources = file.ReadVoyageResources();
        var boxes = new Dictionary<Preparation, CheckBox>();
        var choices = Stack();
        var preview = Note("", Dark);
        var heading = LabelText("", 16, Dark, true);
        // SaveEditor 送出時會暫停整個視窗，不能用繼承的 IsEnabled 判斷已勾選項目。
        Preparation Selected() => boxes.Where(p => p.Value.IsChecked == true)
            .Aggregate(Preparation.None, (all, p) => all | p.Key);

        void Refresh()
        {
            var selected = Selected();
            var lines = new StringBuilder();
            int count = 0;
            for (int i = 0; i < fleet.Length; i++)
            {
                var ship = fleet[i];
                var changes = ship.PlanPreparation(selected);
                if (changes.Length == 0) continue;
                count++;
                lines.AppendLine(ShipName(ship, i));
                foreach (var stat in changes)
                    lines.AppendLine($"　{ShipStat.CurrentNames[stat.Id]}　{Number(ship.Stats[stat.Id].Current)} → {Number(stat.Current)}");
            }
            if (selected.HasFlag(Preparation.Supply))
                lines.AppendLine($"全隊水糧　{Number(resources.Supply)} → {Number(resources.Capacity)}" +
                    $"　·　占用 {resources.Space!.Value.Reserved} → {resources.SupplySlots} 格");
            heading.Text = $"本次整備　·　{count} / {fleet.Length} 艘" +
                (selected.HasFlag(Preparation.Supply) ? "　+　全隊水糧" : "");
            preview.Text = lines.Length > 0 ? lines.ToString().TrimEnd() :
                boxes.Values.Any(box => box.IsEnabled) ? "請勾選要整備的項目。" : "沒有需要整備且可核對的項目。";
        }

        void AddChoice(Preparation option, string title, string hint)
        {
            string detail;
            bool enabled;
            try
            {
                if (option == Preparation.Supply)
                {
                    if (resources.SupplyIssue != null) throw new InvalidDataException(resources.SupplyIssue);
                    enabled = resources.Supply < resources.Capacity;
                    if (enabled) resources.Plan(resources.Experience, resources.Capacity, resources.SupplySlots);
                    detail = resources.Supply > resources.Capacity ? "現有水糧高於可核對上限，保留原值。" :
                        $"現有 {Number(resources.Supply)} / {Number(resources.Capacity)}　·　分配 {resources.SupplySlots} 格";
                }
                else
                {
                    int count = fleet.Count(ship => ship.PlanPreparation(option).Length > 0);
                    enabled = count > 0;
                    detail = enabled ? $"可整備 {count} / {fleet.Length} 艘" : "全隊已達上限";
                }
            }
            catch (InvalidDataException ex) { enabled = false; detail = ex.Message; }
            var box = new CheckBox { Content = title, IsEnabled = enabled, ToolTip = enabled ? hint : detail,
                Foreground = Ink(Dark), FontWeight = FontWeights.SemiBold };
            ToolTipService.SetShowOnDisabled(box, true);
            boxes.Add(option, box);
            box.Checked += (_, _) => Refresh();
            box.Unchecked += (_, _) => Refresh();
            choices.Children.Add(Line(Stack(box, Note(detail))));
        }
        AddChoice(Preparation.Hull, "修復船體", "補到目前的船體 HP 上限。恢復老化上限請前往「修復全艦隊」。");
        AddChoice(Preparation.Rudder, "修復船舵", "按每艘船的舵耐久上限修復。");
        AddChoice(Preparation.Sail, "修復船帆", "按每艘船的帆耐久上限修復。");
        AddChoice(Preparation.Morale, "補滿士氣", "按各船士氣上限補滿，不調配水手。");
        AddChoice(Preparation.Supply, "補滿水糧", "按原有分艙比例補滿水糧，保留貨品和艦隊歷練，不預借臨時加成。");
        void Select(bool all)
        {
            foreach (var box in boxes.Values) box.IsChecked = all && box.IsEnabled;
        }
        var all = ActionButton("全選可用項目", () => Select(true), true);
        var clear = ActionButton("取消全選", () => Select(false), true);
        all.ToolTip = "勾選目前可以整備的部位、士氣和水糧。";
        clear.ToolTip = "取消這次整備的所有勾選。";
        choices.Children.Insert(0, Split(all, clear));
        Refresh();
        SavePlan Prepare()
        {
            var selected = Selected();
            if (selected == Preparation.None) throw new InvalidDataException(preview.Text);
            return new(heading.Text + Environment.NewLine + preview.Text,
                () => file.WithPreparation(selected), bytes => file.VerifyPreparation(bytes, selected));
        }
        var summary = Stack(heading, Line(preview),
            Note("只調整所選存檔的現役艦隊。保留老化上限、航行日、水手、裝備與分艙比例。請在遊戲讀取此槽，必要時從備份還原。"));
        return new(this, row, "出航整備", "勾選要補滿的項目，核對右側變更後按「修改」。不會代替艦隊出港。",
            Split(Card(choices), Card(summary), 37), Prepare, 930, 675);
    }
}
