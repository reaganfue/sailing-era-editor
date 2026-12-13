using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    internal SaveEditor RoleTalentEditor(SlotRow row, RoleInfo role)
    {
        var file = row.File!;
        var talents = file.ReadRoleTalents(role.Id);
        var choices = new List<(RoleTalent Talent, CheckBox Box)>();
        var list = Stack();
        var count = Note("", Teal);
        void Update() => count.Text = $"已解鎖 {talents.Count(t => t.Unlocked)} / {talents.Length}　·　" +
            $"可解鎖 {choices.Count} 項　·　已選 {choices.Count(p => p.Box.IsChecked == true)} 項";
        void Select(bool value)
        {
            foreach (var item in choices) item.Box.IsChecked = value;
        }
        var all = ActionButton("選取可解鎖特性", () => Select(true));
        var clear = ActionButton("清除選取", () => Select(false));
        foreach (var talent in talents)
        {
            string status = talent.Kind switch
            {
                TalentKind.Initial => "初始特性",
                TalentKind.Story => "任務或事件",
                TalentKind.Conditional => "一般條件",
                _ => "未核對"
            };
            var box = new CheckBox
            {
                Content = LabelText($"{talent.Name}　#{talent.Id}",16,Dark,true),
                IsEnabled = talent.CanUnlock, IsChecked = talent.Unlocked,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(box,$"解鎖特性 {talent.Id}");
            if (talent.CanUnlock)
            {
                choices.Add((talent,box));
                box.Checked += (_,_) => Update();
                box.Unchecked += (_,_) => Update();
            }
            var label = Badge(status + "　·　" + (talent.Unlocked ? "已解鎖" : "未解鎖"));
            var panel = Stack(Split(box,label), Note(talent.Description,Dark));
            if (talent.Kind != TalentKind.Initial) panel.Children.Add(Note("原解鎖條件　" + talent.Condition));
            var card = Card(panel,14);
            card.Margin = new Thickness(0,10,0,0);
            list.Children.Add(card);
        }
        all.IsEnabled = clear.IsEnabled = choices.Count != 0;
        Update();
        const string warning = "只改此人的解鎖紀錄，不改等級、技能、任務、獎勵或其他角色。實際效果須讀檔後確認，復原請還原整槽備份。";
        var form = Stack(Split(count,Split(all,clear,gap:8)),list,Line(Note(warning)));
        if (choices.Count == 0)
            form.Children.Add(Note("目前沒有可解鎖的一般條件特性。初始、劇情、已解鎖及未核對的項目受保護。"));
        SavePlan Prepare()
        {
            var selected = choices.Where(p => p.Box.IsChecked==true).Select(p=>p.Talent).ToArray();
            if (selected.Length==0) throw new InvalidDataException("請勾選要解鎖的一般條件特性。");
            var ids = selected.Select(t=>t.Id).ToArray();
            string summary = $"{role.Name}　#{role.Id}　·　解鎖 {ids.Length} 項\n" +
                string.Join("\n",selected.Select(t=>$"{t.Name}　#{t.Id}　未解鎖 → 已解鎖（{t.Condition}）")) +
                $"\n\n{warning}";
            return new(summary, () => file.UnlockRoleTalents(role.Id,ids),
                bytes => file.VerifyRoleTalents(bytes,role.Id,ids));
        }
        return new(this,row,$"角色特性　·　{role.Name}  #{role.Id}",
            "勾選要提前解鎖的項目。各項效果與原條件取自本機遊戲表。",form,Prepare,850,710);
    }
}
