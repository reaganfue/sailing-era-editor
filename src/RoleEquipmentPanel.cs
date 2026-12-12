using System;
using System.IO;
using System.Linq;
using System.Windows;

namespace SailingEra;

public partial class BridgeWindow
{
    internal static FrameworkElement RoleEquipmentPanel(SaveFile file, RoleInfo role)
    {
        RoleEquipment[] inventory;
        try { inventory = file.ReadRoleEquipment(); }
        catch (InvalidDataException ex) { return Card(Note("無法核對角色裝備。" + ex.Message)); }

        static string Title(int id)
        {
            string? name = Items.FirstOrDefault(i => i.Category == "裝備" && i.Id == id)?.Name;
            string type = SaveFile.EquipmentCategory(id);
            if (name == null) name = RoleEquipmentDefinition.Find(id)?.Name;
            return $"{(type == "" ? "裝備" : type)}　{name}  #{id}";
        }
        static string Effects(int id)
        {
            var settings = RoleEquipmentDefinition.Find(id);
            if (settings == null) return "無相符的本機資料表，效果未確認。";
            string special = settings.Special;
            if (id == 10215 && special.Split('、') is { Length: 20 } skills && skills.All(s => s.EndsWith(" +1")))
                special = "全部 20 項技能 +1";
            return string.Join("　·　", new[]
            {
                settings.Normal, special == "" ? "" : $"特殊　{special}",
                settings.Exclusive == "" ? "" : $"{RoleNames.Hero(settings.ExclusiveHero)}專屬　{settings.Exclusive}"
            }.Where(s => s.Length != 0));
        }

        var slots = inventory.Where(g => g.Owner == role.Id).ToDictionary(g => g.Slot);
        var panel = Stack(Split(LabelText($"{role.Name}的裝備", 17, Dark, true), Badge($"已穿戴 {slots.Count} / 4")),
            Note("顯示裝備的設定效果。存檔無法確認換裝後的加成與專屬效果是否生效，請在遊戲內換裝。"));
        for (int i = 0; i < 4; i++)
        {
            slots.TryGetValue(i, out var slot);
            string title = slot == null ? "空欄" : Title(slot.Id);
            panel.Children.Add(Line(Split(Note($"{i + 1}　{title}", slot == null ? Muted : Dark),
                Note(slot == null ? "" : Effects(slot.Id), Teal), 39)));
        }
        if (inventory.Length != 0)
        {
            var groups = inventory.GroupBy(g => g.Id).OrderBy(g => g.Key).ToArray();
            var choice = Menu("查詢裝備歸屬", groups.Select(g => $"{Title(g.Key)}　× {g.Count()}").ToArray());
            var owners = Note("");
            var effects = Note("", Teal);
            panel.Children.Add(LabelText("全隊裝備歸屬", 14, Dark, true, new Thickness(0, 14, 0, 8)));
            panel.Children.Add(Split(choice, Stack(owners, effects), 39));
            choice.SelectionChanged += (_, _) =>
            {
                if (choice.SelectedIndex < 0) return;
                var group = groups[choice.SelectedIndex];
                var worn = group.Where(g => g.Owner != 0).OrderBy(g => g.Owner).ThenBy(g => g.Slot)
                    .Select(g => $"{RoleNames.Hero(g.Owner)}（第 {g.Slot + 1} 欄）");
                owners.Text = string.Join("、", worn.Prepend($"未穿戴 {group.Count(g => g.Owner == 0)} 件"));
                effects.Text = Effects(group.Key);
            };
            choice.SelectedIndex = Math.Max(0, Array.FindIndex(groups, g => g.Any(item => item.Owner == role.Id)));
        }
        var card = Card(panel, 20);
        card.Margin = new Thickness(0, 15, 0, 0);
        return card;
    }
}
