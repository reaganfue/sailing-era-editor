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
    private SaveEditor RoleEquipmentEditor(SlotRow row, RoleInfo role, int? initialSlot = null)
    {
        var file = row.File!;
        var inventory = file.ReadRoleEquipment();
        var worn = inventory.Where(g => g.Owner == role.Id).ToDictionary(g => g.Slot);
        var available = inventory.Where(g => g.Owner == 0).OrderBy(g => g.Id).ThenBy(g => g.Guid).ToArray();
        string? Lock(int id) => SaveFile.EquipmentLock(role.Id, id);
        string? Conflict(int id) => worn.Values.Any(g => g.Id == id) ? "此人已穿戴同款" : Lock(id);
        static string Describe(RoleEquipment? gear) => gear == null ? "空欄" :
            $"{GearTitle(gear.Id)}　·　實例 {gear.Guid}\n{GearEffects(gear.Id)}";

        int slot = initialSlot ?? Enumerable.Range(0,4).FirstOrDefault(i => !worn.ContainsKey(i),
            worn.Values.Where(g => Lock(g.Id) == null).Select(g => g.Slot).Order().FirstOrDefault());
        var positions = Stack(Split(LabelText("穿戴位置", 16, Dark, true), Badge($"已穿戴 {worn.Count} / 4")));
        var remove = new Button { Content = "卸下此欄" };
        var category = Menu("換裝分類", new[] { "全部分類", "武器", "防具", "服飾", "工具" });
        category.SelectedIndex = 0;
        var query = new TextBox { Padding = new Thickness(6,4,6,4), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(query,"搜尋換裝");
        var list = new ListBox
        {
            Height = 226, Margin = new Thickness(0,10,0,6), BorderBrush = Ink("#DFE8EB"),
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        AutomationProperties.SetName(list, "未穿戴裝備");
        ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
        var info = Note("");
        var draft = Note("", Teal);
        bool takeOff = false;
        RoleEquipment? Selected() => (list.SelectedItem as ListBoxItem)?.Tag as RoleEquipment;
        void Update()
        {
            var current = worn.GetValueOrDefault(slot);
            var next = Selected();
            string? reason = current == null ? null : Lock(current.Id);
            remove.IsEnabled = current != null && reason == null;
            list.IsEnabled = reason == null;
            draft.Text = reason != null ? $"第 {slot+1} 欄受保護。{reason}" :
                takeOff ? $"第 {slot+1} 欄　卸下 {GearTitle(current!.Id)}，留在背包。" :
                next != null ? $"第 {slot+1} 欄　{(current == null ? "穿戴" : "換上")} {Describe(next)}" :
                "先選左側位置，再選背包中的裝備或按「卸下此欄」。";
        }
        remove.Click += (_,_) =>
        {
            list.SelectedItem = null;
            takeOff = true;
            Update();
        };
        for (int i = 0; i < 4; i++)
        {
            int position = i;
            var item = worn.GetValueOrDefault(i);
            var reason = item == null ? null : Lock(item.Id);
            string label = $"第 {i+1} 欄　{(item == null ? "空欄" : GearTitle(item.Id))}";
            var option = new RadioButton
            {
                GroupName = "GearPosition", IsChecked = slot == i, VerticalContentAlignment = VerticalAlignment.Center,
                Content = Stack(Note(label, Dark), Note(reason ?? (item == null ? "可穿戴" : GearEffects(item.Id)),
                    reason == null ? Teal : Muted)), ToolTip = item == null ? label : Describe(item)
            };
            AutomationProperties.SetName(option,$"裝備欄 {i+1}");
            option.Checked += (_,_) =>
            {
                slot = position;
                takeOff = false;
                list.SelectedItem = null;
                Update();
            };
            positions.Children.Add(Line(option));
        }
        remove.Margin = new Thickness(0,12,0,0);
        positions.Children.Add(remove);

        void Refresh()
        {
            takeOff = false;
            list.Items.Clear();
            string search = query.Text.Trim().Normalize(System.Text.NormalizationForm.FormKC);
            int count = 0;
            foreach (var item in available)
            {
                if (category.SelectedIndex > 0 && SaveFile.EquipmentCategory(item.Id) != category.SelectedItem as string) continue;
                string title = GearTitle(item.Id);
                string effects = GearEffects(item.Id);
                if (!string.Concat(title, " ", effects, " ", item.Guid).Contains(search, StringComparison.OrdinalIgnoreCase)) continue;
                string? reason = Conflict(item.Id);
                if (reason == null) count++;
                var entry = new ListBoxItem
                {
                    Content = Stack(Split(LabelText(title,14,Dark,true),LabelText($"…{item.Guid % 1000000:000000}",12,Muted)),
                        Note(reason ?? effects, reason == null ? Teal : Muted)),
                    Padding = new Thickness(7,5,7,5), IsEnabled = reason == null, Tag = item,
                    ToolTip = Describe(item) + (reason == null ? "" : "\n" + reason)
                };
                AutomationProperties.SetName(entry,$"裝備實例 {item.Guid}");
                ToolTipService.SetShowOnDisabled(entry,true);
                list.Items.Add(entry);
            }
            info.Text = available.Length == 0 ? "沒有未穿戴的裝備。可從「物品圖鑑 → 船員裝備」加入。" :
                $"符合 {list.Items.Count} 件　·　可選 {count} 件　·　末六碼為實例編號";
            Update();
        }
        list.SelectionChanged += (_,_) => { takeOff = false; Update(); };
        category.SelectionChanged += (_,_) => Refresh();
        query.TextChanged += (_,_) => Refresh();
        Refresh();
        var bag = Stack(LabelText("背包中未穿戴的裝備",16,Dark,true),
            Note("搜尋名稱、編號或效果。灰色項目會列出無法穿戴的原因。"),
            Split(category,query,33,8),list,info);
        const string note = "只變更穿戴歸屬。原裝備留在背包，保留物品總數、其他隊員與角色基礎數值。讀檔後請在遊戲內核對加成。";
        SavePlan Prepare()
        {
            int target = slot;
            var current = worn.GetValueOrDefault(target);
            var next = Selected();
            if (current != null && Lock(current.Id) is string reason) throw new InvalidDataException(reason);
            if (!takeOff && next == null) throw new InvalidDataException("請選擇要穿戴的裝備或卸下目前裝備。");
            long guid = next?.Guid ?? 0;
            string action = next == null ? "卸下" : current == null ? "穿戴" : "更換";
            string summary = $"{role.Name}  #{role.Id}　·　第 {target+1} 欄　·　{action}\n\n{Describe(current)}\n→ {Describe(next)}\n\n{note}";
            return new(summary, () => file.WithRoleEquipment(role.Id,target,guid),
                data => file.VerifyRoleEquipment(data,role.Id,target,guid));
        }
        return new(this,row,$"換裝　·　{role.Name}  #{role.Id}","每次修改一欄。同款裝備每人限一件，隊友身上的裝備需先卸下。",
            Stack(Split(Card(positions,15),Card(bag,15),43,12),Line(draft),Note(note)),Prepare,930,712);
    }
}
