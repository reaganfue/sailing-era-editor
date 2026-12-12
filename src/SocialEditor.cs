using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace SailingEra;

public partial class BridgeWindow
{
    // 只在雜湊相符的本機繁中表讀 Role_Name，查無對照時保留編號。
    private static readonly Lazy<Dictionary<int,string>> SocialNames = new(LoadSocialNames);

    private static Dictionary<int,string> LoadSocialNames()
    {
        byte[] data;
        try { data = ShipImages.ReadTextAssets(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new();
        }
        var names = new Dictionary<int,string>();
        int Length(int offset) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(offset, 4));
        for (int at = 27859872; at <= 29362036 && at <= data.Length - 16; at += 4)
        {
            int length = Length(at - 4);
            if (length is not (13 or 14) || !data.AsSpan(at, 10).SequenceEqual("Role_Name_"u8) ||
                !int.TryParse(Encoding.ASCII.GetString(data, at + 10, length - 10), out int id) ||
                id is not (>= 301 and <= 321 or >= 6001 and <= 6314)) continue;
            for (int start = at - 12; start >= at - 164; start -= 4)
            {
                int n = Length(start), space = at - start - 8;
                if (n <= 0 || n < space - 4 || n >= space || data[start + 4 + n] != 0) continue;
                string name = Encoding.UTF8.GetString(data, start + 4, n).Trim();
                if (name.Length == 0 || name.Any(char.IsControl)) continue;
                names.TryAdd(id, name);
                break;
            }
        }
        return names;
    }

    private static string SocialName(int id) => SocialNames.Value.GetValueOrDefault(id) ?? $"人物 #{id}";
    private static string PubTitle(int id) => WorldPorts.Locations.TryGetValue(id, out var place) && place.Pub != "-"
        ? $"{place.Name}・{place.Pub}" : PortName(id);
    private sealed record SocialItem(int Id, int PortId, string Group, string Status,
        TavernContact? Contact = null, PortSeaman? Seaman = null)
    {
        public string Name => SocialName(Id);
        public string Port => PortId == 0 ? "尚未核對" : PubTitle(PortId);
    }

    private (string Folder, int Slot, int Id, int Port, int Group, string Search)? socialSelection;

    private void SocialPage(SaveFile file, int? portId = null)
    {
        Heading("依港口查看酒館人物與船員。固定同伴請前往角色與技能。", ActionButton("角色與技能", () => Navigate(1), true));
        var items = new List<SocialItem>();
        try
        {
            foreach (var c in file.ReadContacts())
                items.Add(new(c.Id, c.Port, c.Port == 0 ? "其他社交人物" : "酒館人物",
                    $"好感 {Number(c.Favor)} / {Number(c.Limit)}", c));
        }
        catch (InvalidDataException ex) { Add(Card(Note("無法讀取酒館人物。" + ex.Message))); }
        try
        {
            foreach (var s in file.ReadSeamen().OrderByDescending(s => s.Employed).ThenBy(s => s.Port))
                items.Add(new(s.Id, s.Port, s.Employed ? "已雇用船員" : "招募名冊", $"等級 {s.Level}", Seaman: s));
        }
        catch (InvalidDataException ex) { Add(Card(Note("無法讀取招募名冊。" + ex.Message))); }
        if (items.Count == 0) { Add(Card(Note("此槽沒有可辨識的酒館人物與船員。"))); return; }

        var keep = socialSelection;
        if (portId.HasValue || keep?.Folder != folder || keep?.Slot != file.Slot) keep = null;
        var groups = new[] { "全部人物", "酒館人物", "已雇用船員", "招募名冊" };
        var group = Menu("人物分類", groups);
        group.SelectedIndex = keep?.Group ?? 0;
        group.Width = 134;
        int[] ports = items.Select(i => i.PortId).Append(portId ?? 0).Where(p => p > 0).Distinct().Order().Prepend(0).ToArray();
        var port = Menu("人物所屬港口", ports.Select(p => p == 0 ? "全部港口" : PubTitle(p)).ToArray());
        port.SelectedIndex = Math.Max(0, Array.IndexOf(ports, portId ?? keep?.Port ?? 0));
        port.Width = 185;
        var search = SearchBox("搜尋姓名、人物編號或港口", keep?.Search ?? "");
        var box = Filter!;
        Add(Split(search, Split(port,group,gap:8)));
        var grid = ListGrid(("編號","Id",11,false),("人物","Name",29,false),("港口","Port",21,false),
            ("分類","Group",18,false),("存檔紀錄","Status",21,false));
        var hint = Note("");
        var count = LabelText("", 13, Teal, true);
        var button = Primary("編輯數值", Open);
        Add(Card(Stack(grid, Line(Split(count, button)), hint), 14));
        int target = keep?.Id ?? 0;
        void Open()
        {
            if (grid.SelectedItem is not SocialItem item || selected?.File != file) return;
            if (item.Contact is { } contact) Edit(row => FavorEditor(row, contact));
            else if (item.Seaman is { } person) Edit(row => SeamanEditor(row, person));
        }
        void Select()
        {
            var item = grid.SelectedItem as SocialItem;
            if (item != null) target = item.Id;
            if (port.SelectedIndex >= 0 && group.SelectedIndex >= 0)
                socialSelection = (folder, file.Slot, target, ports[port.SelectedIndex], group.SelectedIndex, box.Text);
            count.Text = $"共 {grid.Items.Count} 筆" + (item == null ? "" : $"　·　{item.Name}  #{item.Id}");
            button.IsEnabled = false;
            button.Content = "編輯數值";
            if (item?.Contact is { } c)
            {
                button.IsEnabled = c.Port > 0 && c.Limit > 0 && c.Favor >= 0;
                button.Content = "編輯好感度";
                hint.Text = !button.IsEnabled ? "此人物身分或好感範圍尚未核對，僅供查閱。" :
                    "只改好感度，保留線索、對話與贈禮紀錄。劇情與獎勵須在遊戲中確認。";
            }
            else if (item?.Seaman is { } person)
            {
                button.IsEnabled = person.Id is >= 6001 and <= 6314;
                button.Content = "編輯船員數值";
                hint.Text = !button.IsEnabled ? "此船員身分尚未核對，僅供查閱。" : person.Employed ?
                    "已雇用船員可改五維及技能。保留雇用狀態、裝備與派任，船上的水手人數不變。" :
                    "招募名冊包含未雇用的船員。實際可招募名單由遊戲決定，刷新後數值可能改變。";
            }
            else hint.Text = grid.Items.Count==0 ? "沒有符合的人物，請切換港口、分類或清除搜尋。" : "請選擇要編輯的人物。";
        }
        void Refresh()
        {
            if (port.SelectedIndex < 0 || group.SelectedIndex < 0) return;
            int key = ports[port.SelectedIndex];
            string query = box.Text.Normalize(NormalizationForm.FormKC).Trim().TrimStart('#');
            var found = items.Where(i => (key == 0 || i.PortId == key) &&
                (group.SelectedIndex == 0 || i.Group == groups[group.SelectedIndex]) &&
                (i.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || i.Port.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || i.Id.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal))).ToArray();
            var choice = found.FirstOrDefault(i => i.Id == target) ?? (found.Length==1 ? found[0] : null);
            grid.ItemsSource = found;
            grid.SelectedItem = choice;
            if (choice != null) grid.ScrollIntoView(choice);
            Select();
        }
        grid.SelectionChanged += (_,_) => Select();
        box.TextChanged += (_,_) => Refresh();
        group.SelectionChanged += (_,_) => Refresh();
        port.SelectionChanged += (_,_) => Refresh();
        Refresh();
    }

    internal SaveEditor FavorEditor(SlotRow row, TavernContact c)
    {
        string name = $"{PubTitle(c.Port)}　·　{SocialName(c.Id)}  #{c.Id}";
        var input = NumberInput("目標好感度", c.Favor);
        var reset = ActionButton("恢復原值", () => input.Text = c.Favor.ToString(CultureInfo.InvariantCulture), true);
        var panel = Stack(LabelText(name, 18, Dark, true),
            Line(Split(LabelText("目前好感度 / 此槽上限"), Badge($"{Number(c.Favor)} / {Number(c.Limit)}"))),
            Line(Split(LabelText("目標好感度"), Split(input, reset), 42)),
            Line(Note(c.ClueMonth > 0 ? $"線索紀錄　{c.ClueYear} 年 {c.ClueMonth} 月" : "此槽未記錄線索月份。")),
            Note("本次保留互動日期、劇情進度、贈禮與獎勵紀錄。直接跨過門檻可能略過互動，請先備妥遊戲內的手動存檔。"));
        SavePlan Prepare()
        {
            int value = ReadNumber(input, "好感度");
            if (value > c.Limit && value != c.Favor) throw new InvalidDataException($"此槽好感上限為 {c.Limit}。");
            return new($"{name}\n好感度　{Number(c.Favor)} → {Number(value)}\n\n只改這名人物的好感度。讀檔後請前往該港口確認，劇情、線索和獎勵仍由遊戲判定。",
                () => row.File!.WithFavor(c, value), bytes => row.File!.VerifyFavor(bytes, c, value));
        }
        return new(this, row, "編輯酒館好感度", "依所選存檔的好感上限輸入整數。", Card(panel), Prepare, 820, 530);
    }

    internal SaveEditor SeamanEditor(SlotRow row, PortSeaman person)
    {
        string name = $"{SocialName(person.Id)}  #{person.Id}　·　{PortName(person.Port)}";
        string status = person.Employed ? "已雇用" : "未雇用";
        var stats = Stack(LabelText("五維", 17, Dark, true));
        var skills = new UniformGrid { Columns = 2 };
        var fields = new List<(RoleChange Original, string Name, TextBox Box)>();
        foreach (var value in row.File!.ReadSeamanValues(person))
        {
            bool stat = value.Kind == RoleValue.Stat;
            string label = stat ? RoleNames.Stat(value.Id) : RoleNames.Skill(value.Id);
            var box = NumberInput(label, value.Value);
            var line = Split(LabelText(label), box, 45, 6);
            line.Margin = new Thickness(8,4,8,4);
            (stat ? stats.Children : skills.Children).Add(line);
            fields.Add((value, label, box));
        }
        stats.Children.Add(Line(Note($"{status}　·　等級 {person.Level}\n保留雇用狀態、職務、裝備與派任。名冊刷新後，未雇用船員的數值可能改變。")));
        stats.Children.Add(ActionButton("重設所有輸入", () =>
        {
            foreach (var f in fields) f.Box.Text = f.Original.Value.ToString(CultureInfo.InvariantCulture);
        }, true));
        SavePlan Prepare()
        {
            var changes = new List<RoleChange>();
            var summary = new StringBuilder($"{name}　·　{status}\n只改所選船員的存檔值，保留雇用、裝備與派任，水手人數不變。\n");
            foreach (var (original, label, box) in fields)
            {
                int value = ReadNumber(box, label);
                if (value == original.Value) continue;
                changes.Add(original with { Value = value });
                summary.Append($"\n{label}　{Number(original.Value)} → {Number(value)}");
            }
            return new(summary.ToString(), () => row.File.WithSeamanChanges(person, changes),
                bytes => row.File.VerifySeamanChanges(bytes, person, changes));
        }
        return new(this, row, $"編輯船員　·　{name}", "修改五維與個人技能。遊戲內加成與上限尚待確認。",
            Split(Card(stats), Card(Stack(LabelText("個人技能",17,Dark,true), skills)), 34), Prepare, 955, 700);
    }
}
