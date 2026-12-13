using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SailingEra;

public partial class BridgeWindow
{
    internal SaveEditor RoleLanguageEditor(SlotRow row, RoleInfo role)
    {
        var file = row.File!;
        var roster = file.ReadRoleLanguages();
        var person = roster.SingleOrDefault(p => p.RoleId == role.Id)
            ?? throw new InvalidDataException("所選角色已不在此槽名冊。");
        var missing = RoleLanguages.Missing(roster);
        int capacity = roster.Sum(r => r.Free);
        int total = RoleLanguages.All.Count();
        static string List(IEnumerable<int> values) =>
            string.Join("、", values.Select(RoleLanguages.Name).DefaultIfEmpty("無"));
        string Describe(LanguageAddition addition)
        {
            var before = roster.Single(r => r.RoleId == addition.RoleId).Known;
            return $"{RoleNames.Hero(addition.RoleId)}  #{addition.RoleId}　·　{before.Length} → {before.Length + addition.Ids.Length} 種" +
                $"\n{List(before)} → {List(before.Concat(addition.Ids))}";
        }

        var personal = new RadioButton { Content = $"只加給 {role.Name}  #{person.RoleId}", IsChecked = true };
        var team = new RadioButton { Content = "全隊補齊缺少語言", IsEnabled = missing.Length > 0 && capacity >= missing.Length };
        var automatic = team.IsEnabled ? RoleLanguages.CompleteTeam(roster) : Array.Empty<LanguageAddition>();
        string coverage = $"固定隊員共掌握 {total-missing.Length} / {total} 種　·　缺 {missing.Length} 種　·　可用空位 {capacity}";
        string scope = missing.Length == 0 ? "固定隊員已涵蓋全部語言。" :
            !team.IsEnabled ? $"全隊尚差 {missing.Length-capacity} 個空位，請改用單人新增。" :
            "全隊補齊會優先分配給空位最多的同行隊員，保留每人已學的語言。";
        var head = Card(Stack(Split(LabelText(coverage,16,Dark,true),Badge($"每人上限 {RoleLanguages.Limit} 種")),
            Line(Split(personal,team,52)), Note(scope)),14);

        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(0,8,0,6) };
        var boxes = new Dictionary<int,CheckBox>();
        int[] Selected() => boxes.Where(p => p.Value.IsChecked == true && !person.Known.Contains(p.Key))
            .Select(p => p.Key).ToArray();
        var draft = Note("",Teal);
        void Refresh()
        {
            var chosen = Selected();
            foreach (var (id,box) in boxes)
                box.IsEnabled = !person.Known.Contains(id) && (box.IsChecked == true || chosen.Length < person.Free);
            draft.Text = !person.InTeam ? "此人目前不在隊中。" :
                person.Known.Any(id => !RoleLanguages.Recognized(id)) ? "含未核對的語言，保留原值。" :
                person.Free == 0 ? "這位角色已滿，保留所有語言。可查看上方全隊分配條件。" :
                $"已選 {chosen.Length} 種　·　還可新增 {person.Free-chosen.Length} 種　·　{List(chosen)}";
        }
        foreach (int id in RoleLanguages.All)
        {
            var speakers = roster.Where(r => r.InTeam && r.Known.Contains(id)).Select(r => RoleNames.Hero(r.RoleId));
            string name = RoleLanguages.Name(id);
            var box = new CheckBox
            {
                Content = name, IsChecked = person.Known.Contains(id), Margin = new Thickness(0,5,4,5),
                Foreground = Ink(missing.Contains(id) ? Teal : Dark),
                ToolTip = $"#{id}　" + (missing.Contains(id) ? "固定隊員尚未習得" : string.Join("、",speakers))
            };
            AutomationProperties.SetName(box, name);
            ToolTipService.SetShowOnDisabled(box,true);
            boxes.Add(id,box);
            grid.Children.Add(box);
            box.Checked += (_,_) => Refresh();
            box.Unchecked += (_,_) => Refresh();
        }
        Refresh();
        var single = Card(Stack(Note($"已學 {person.Known.Length} 種　·　{List(person.Known)}",Dark),
            Note("綠字代表固定隊員尚未習得。滑鼠移到語言名稱可查看已學的隊員。"), grid, draft),14);
        var batch = Card(Stack(LabelText($"全隊補齊　·　新增 {missing.Length} 種",16,Dark,true),
            Note(List(missing),Teal), Line(Note(string.Join("\n\n",automatic.Select(Describe)),Dark))),14);
        var view = new ContentControl { Content = single };
        team.Checked += (_,_) => view.Content = batch;
        personal.Checked += (_,_) => view.Content = single;
        const string note = "僅新增到固定隊員的語言清單，保留招募名冊、技能書、特性與劇情紀錄。含盧恩文在內的閱讀效果及其他前置條件仍須在遊戲中確認。";
        SavePlan Prepare()
        {
            bool all = team.IsChecked == true;
            var chosen = Selected();
            if (!all && chosen.Length == 0) throw new InvalidDataException("請勾選要新增的語言。");
            var changes = all ? automatic : new[] { new LanguageAddition(person.RoleId,chosen) };
            if (changes.Length == 0) throw new InvalidDataException(scope);
            string title = all ? $"全隊補齊　·　{total-missing.Length} → {total} 種" : "單人新增語言";
            string summary = title + "\n\n" + string.Join("\n\n",changes.Select(Describe)) + "\n\n" + note;
            return new(summary, () => file.WithRoleLanguages(changes), data => file.VerifyRoleLanguages(data,changes));
        }
        return new(this,row,"角色語言","選擇一人新增，或分配缺少的語言給固定隊員。原有語言不能取消。",
            Stack(head,view,Line(Note(note))), Prepare,900,738);
    }
}
