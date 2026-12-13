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

    private static bool TryReadNumber(TextBox input,out int value)
    {
        string text = input.Text.Trim();
        value=0;
        return text.Length is > 0 and <= 16 && text.All(c => char.IsAsciiDigit(c) || c is >= '０' and <= '９') &&
            int.TryParse(text.Normalize(NormalizationForm.FormKC), NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static int ReadNumber(TextBox input, string name)
    {
        if (TryReadNumber(input,out int value)) return value;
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
            Field(RoleValue.Level, 17, "角色等級", role.Level));
        if (main)
        {
            var input=fields[^1].Input;
            input.IsEnabled=false;
            var sync=new CheckBox { Content="同步修改主角等級與讀檔選單", IsEnabled=row.Index!=null && role.Level<=99 };
            sync.Checked+=(_,_)=>input.IsEnabled=true;
            sync.Unchecked+=(_,_)=>{
                input.Text=role.Level.ToString(CultureInfo.InvariantCulture);
                input.IsEnabled=false;
            };
            levels.Children.Add(Line(sync));
            if (role.Level>99) levels.Children.Add(Note("原主角等級超出本版等級表，保留原值。"));
        }
        if (growth.SkillPoints is int points)
            levels.Children.Add(Field(RoleValue.SkillPoints, 20, "技能點", points));
        else if (row.File.MissingSkillPointsIssue(role.Id) is string issue)
            levels.Children.Add(Line(Note("無法補建技能點。" + issue)));
        else
        {
            levels.Children.Add(Field(RoleValue.SkillPoints, 20, "技能點", 0));
            levels.Children.Add(Note("存檔省略技能點。輸入正數才補建欄位，保留空技能書清單。"));
        }
        levels.Children.Add(Note("經驗值由全艦隊共用。請到「航行總覽 → 補給與歷練」調整艦隊歷練。"));
        levels.Children.Add(Note(main ? "勾選後可設定 1 至 99 級。改動時會同步更新共用索引中本槽的主角等級。" :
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
                string before = original.Kind == RoleValue.SkillPoints && growth.SkillPoints == null
                    ? "未記錄（補建欄位）" : Number(original.Value);
                summary.Append($"\n{prefix}{name}　{before} → {Number(value)}");
            }
            bool levelChanged=changes.Any(c => c.Kind == RoleValue.Level);
            bool sync=main && levelChanged;
            if (levelChanged)
                summary.Append("\n\n直接調整等級不消耗艦隊歷練，也不補發升級獎勵。未選取的技能點與生命保持原值。");
            return new(summary.ToString(), () => row.File!.WithRoleChanges(role.Id, changes, sync),
                bytes => row.File!.VerifyRoleChanges(bytes, role.Id, changes, sync), sync);
        }
        return new(this, row, $"編輯角色數值　·　{role.Name}  #{role.Id}",
            "左側為存檔值，右側輸入目標值。修改過的欄位會標成綠色。",
            Stack(advanced, Split(Card(stats,16), Card(skills,16), 34)), Prepare, 955, 750);
    }
}
