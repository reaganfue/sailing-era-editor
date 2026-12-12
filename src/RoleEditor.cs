using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static TextBox NumberInput(string name, int initial)
    {
        var input = new TextBox
        {
            Text = initial.ToString(CultureInfo.InvariantCulture), VerticalContentAlignment = VerticalAlignment.Center,
            TextAlignment = TextAlignment.Right, Padding = new Thickness(4,3,4,3), Height = 31,
            BorderBrush = Ink("#BED2D9"), Foreground = Ink(Dark), MinWidth = 84
        };
        AutomationProperties.SetName(input, name);
        input.GotKeyboardFocus += (_,_) => input.SelectAll();
        return input;
    }

    private static int ReadNumber(TextBox input, string name)
    {
        string text = input.Text.Trim();
        if (text.Length is > 0 and <= 16 && text.All(c => char.IsAsciiDigit(c) || c is >= '０' and <= '９') &&
            int.TryParse(text.Normalize(NormalizationForm.FormKC), NumberStyles.None, CultureInfo.InvariantCulture, out int value))
            return value;
        input.BringIntoView();
        throw new InvalidDataException($"{name} 請輸入 0 至 2,147,483,647 的整數，不含逗號。此為檔案格式範圍。");
    }

    internal SaveEditor RoleEditor(SlotRow row, RoleInfo role)
    {
        var fields = new List<(RoleChange Original, string Name, TextBox Input)>();
        FrameworkElement Field(RoleValue kind, int id, string name, int value, bool editable = true, string? reason = null)
        {
            var input = NumberInput(name, value);
            input.IsEnabled = editable;
            if (editable) fields.Add((new(kind, id, value), name, input));
            else input.ToolTip = reason ?? "此技能的編號或等級欄位與已驗證的資料不同，僅供檢視。";
            var before = LabelText(Number(value), 13, Muted);
            before.HorizontalAlignment = HorizontalAlignment.Right;
            var field = Split(Split(LabelText(name), before, 51, 3), input, 57, 8);
            field.Margin = new Thickness(0,4,0,4);
            input.TextChanged += (_,_) =>
            {
                bool changed = input.Text != value.ToString(CultureInfo.InvariantCulture);
                input.Background = Ink(changed ? "#E3F5F0" : "#FFFFFF");
                input.BorderBrush = Ink(changed ? Teal : "#BED2D9");
            };
            return field;
        }

        void RaiseMinimum(RoleValue kind, int floor)
        {
            foreach (var (original, _, input) in fields.Where(f => f.Original.Kind == kind))
            {
                if (!int.TryParse(input.Text.Normalize(NormalizationForm.FormKC), out int draft)) continue;
                input.Text = Math.Max(Math.Max(draft, original.Value), floor).ToString(CultureInfo.InvariantCulture);
            }
        }

        FrameworkElement Section(string name, string shortcut, RoleValue kind, int floor)
        {
            var button = ActionButton(shortcut, () => RaiseMinimum(kind, floor), true);
            button.ToolTip = "只提高較低的數值，保留原有高值。";
            return Split(LabelText(name,17,Dark,true), button);
        }

        var stats = Stack(Section("五維", "五維至少 9999", RoleValue.Stat, 9999));
        foreach (var stat in role.Stats.Where(s => s.Id <= 5))
            stats.Children.Add(Field(RoleValue.Stat, stat.Id, stat.Name, stat.Value));
        var stamina = role.Bars.Single(b => b.Id == 21);
        stats.Children.Add(LabelText("探險體力", 17, Dark, true, new Thickness(0,19,0,6)));
        stats.Children.Add(Field(RoleValue.StaminaCurrent, 21, "目前值", stamina.Current));
        stats.Children.Add(Field(RoleValue.StaminaBase, 21, "基礎值", stamina.Base));
        stats.Children.Add(Line(Note("只改選取的存檔值，保留原始值與裝備。快捷設定會保留較高的數值。")));
        stats.Children.Add(ActionButton("重設所有輸入", () =>
        {
            foreach (var (original, _, input) in fields) input.Text = original.Value.ToString(CultureInfo.InvariantCulture);
        }, true));

        var skills = Stack(Section("個人技能", "技能至少 99", RoleValue.Skill, 99));
        var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-11,0,-11,0) };
        foreach (var s in role.Skills)
        {
            var field = Field(RoleValue.Skill, s.Id, s.Name, s.Value,
                s.Id is >= 101 and <= 122 and not (107 or 112) && s.DirectLevel == null);
            field.Margin = new Thickness(11,4,11,4);
            grid.Children.Add(field);
        }
        skills.Children.Add(grid);
        skills.Children.Add(Note("可同時改多項。表中數字是存檔值，遊戲內加成與上限尚待確認。"));
        var growth = row.File!.ReadGrowth(role.Id);
        bool main = row.File.Hero == role.Id;
        var levels = Stack(LabelText("角色成長", 17, Dark, true),
            Field(RoleValue.Level, 17, "角色等級", role.Level, !main, "主角等級必須與共用索引相符。"));
        levels.Children.Add(growth.Exp is int exp ? Field(RoleValue.Exp, 18, "經驗", exp) :
            Line(Note("經驗欄位已省略，無法單獨修改。")));
        levels.Children.Add(growth.SkillPoints is int points ? Field(RoleValue.SkillPoints, 20, "技能點", points) :
            Line(Note("此槽沒有可單獨修改的技能點欄位。")));
        levels.Children.Add(Note(main ? "主角等級須與共用存檔索引相符，僅供查閱。" :
            "同伴可設定此版等級表的 1 至 99 級。直接改等級不會補發技能點或觸發升級事件。"));
        var life = role.Bars.Single(b => b.Id == 8);
        var combat = Stack(LabelText("戰鬥與幸運", 17, Dark, true),
            Field(RoleValue.HpCurrent, 8, "生命目前值", life.Current),
            Field(RoleValue.HpBase, 8, "生命基礎值", life.Base));
        foreach (var stat in role.Stats.Where(s => s.Id is 6 or 7))
            combat.Children.Add(Field(RoleValue.Combat, stat.Id, stat.Name, stat.Value));
        combat.Children.Add(Note("生命目前值至少為 1，且不可超過基礎值。升級後的重算效果待遊戲確認。"));
        var advanced = new Expander
        {
            Header = LabelText("角色成長、生命、攻擊與幸運", 15, Teal, true),
            Content = Split(Card(levels, 16), Card(combat, 16), 50),
            Margin = new Thickness(0,0,0,12)
        };
        SavePlan Prepare()
        {
            var changes = new List<RoleChange>();
            var summary = new StringBuilder($"{role.Name}  #{role.Id}　·　只修改這名角色\n");
            foreach (var (original, name, input) in fields)
            {
                int value = ReadNumber(input, name);
                if (value == original.Value) continue;
                changes.Add(original with { Value = value });
                string prefix = original.Id == 21 ? "探險體力" : "";
                summary.Append($"\n{prefix}{name}　{Number(original.Value)} → {Number(value)}");
            }
            if (changes.Any(c => c.Kind == RoleValue.Level))
                summary.Append("\n\n僅設定同伴等級，不補發升級獎勵。未選取的經驗、技能點與生命保持原值。");
            return new(summary.ToString(), () => row.File!.WithRoleChanges(role.Id, changes),
                bytes => row.File!.VerifyRoleChanges(bytes, role.Id, changes));
        }
        return new(this, row, $"編輯角色數值　·　{role.Name}  #{role.Id}",
            "左側為存檔值，右側輸入目標值。修改過的欄位會標成綠色。",
            Stack(advanced, Split(Card(stats,16), Card(skills,16), 34)), Prepare, 955, 750);
    }
}
