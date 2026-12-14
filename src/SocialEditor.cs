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
    private static string TavernStageName(int index) => index switch
    {
        0 => "階段一", 1 => "階段二", _ => "階段三"
    };
    private static string TavernStageSummary(TavernContact contact) => contact.CompletedStages switch
    {
        0 => "尚未完成階段任務",
        >= 1 and <= 3 => $"已完成{TavernStageName(contact.CompletedStages - 1)}任務",
        _ => $"階段任務紀錄未核對（{contact.CompletedStages}）"
    };
    private sealed record SocialItem(int Id, int PortId, string Group, string Record,
        TavernContact? Contact = null, PortSeaman? Seaman = null, string? Duty = null)
    {
        public string Name => SocialName(Id);
        public string Port => PortId == 0 ? "尚未核對" : PubTitle(PortId);
        public string Status => Duty == null ? Record : $"{Record} · {Duty}";
        public bool Matches(string query) => Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            Port.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            Id.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal) ||
            Duty?.Contains(query, StringComparison.Ordinal) == true;
    }

    private (string Folder, int Slot, int Id, int Port, int Group, string Search)? socialSelection;

    private void SocialPage(SaveFile file, int? portId = null)
    {
        Heading("依港口查看酒館侍女的好感與階段任務，或管理招募船員。", ActionButton("角色與技能", () => Navigate(1), true));
        var duties = ShipDuties(file, out string? dutyIssue);
        var items = new List<SocialItem>();
        try
        {
            foreach (var c in file.ReadContacts())
                items.Add(new(c.Id, c.Port, c.Port == 0 ? "其他社交人物" : "酒館侍女",
                    $"好感 {Number(c.Favor)} / {Number(c.Limit)}", c));
        }
        catch (InvalidDataException ex) { Add(Card(Note("無法讀取酒館侍女。" + ex.Message))); }
        try
        {
            foreach (var s in file.ReadSeamen().OrderByDescending(s => s.Employed).ThenBy(s => s.Port))
            {
                string? title = !s.Employed ? null : dutyIssue != null ? "未核對" : duties.GetValueOrDefault(s.Id)?.Title ?? "待命";
                items.Add(new(s.Id, s.Port, s.Employed ? "已雇用船員" : "招募名冊", $"等級 {s.Level}", Seaman: s, Duty: title));
            }
        }
        catch (InvalidDataException ex) { Add(Card(Note("無法讀取招募名冊。" + ex.Message))); }
        if (items.Count == 0) { Add(Card(Note("此槽沒有可辨識的酒館侍女與船員。"))); return; }

        var keep = socialSelection;
        if (portId.HasValue || keep?.Folder != folder || keep?.Slot != file.Slot) keep = null;
        var groups = new[] { "全部人物", "酒館侍女", "已雇用船員", "招募名冊" };
        var group = Menu("人物分類", groups);
        group.SelectedIndex = keep?.Group ?? 0;
        // 雇用、解僱或整槽還原後跟隨原船員。避免刷新時選到篩選後唯一的另一個人。
        if (keep is { Group: 2 or 3 } last &&
            items.FirstOrDefault(i => i.Id == last.Id && (last.Port == 0 || i.PortId == last.Port))?.Seaman is { } previous)
            group.SelectedIndex = previous.Employed ? 2 : 3;
        group.Width = 134;
        int[] ports = items.Select(i => i.PortId).Append(portId ?? 0).Where(p => p > 0).Distinct().Order().Prepend(0).ToArray();
        var port = Menu("人物所屬港口", ports.Select(p => p == 0 ? "全部港口" : PubTitle(p)).ToArray());
        port.SelectedIndex = Math.Max(0, Array.IndexOf(ports, portId ?? keep?.Port ?? 0));
        port.Width = 185;
        static string Query(string text) => text.Normalize(NormalizationForm.FormKC).Trim().TrimStart('#');
        string filter = keep?.Search ?? "";
        // 調職後原職稱會改為匹配另一人，重掃時改以原船員編號接續。
        if (keep is { Id: > 0 } saved && items.FirstOrDefault(i => i.Id == saved.Id) is { Seaman: not null } prior &&
            !prior.Matches(Query(filter))) filter = $"#{prior.Id}";
        var search = SearchBox("搜尋姓名、編號、港口或職務", filter);
        var box = Filter!;
        Add(Split(search, Split(port,group,gap:8)));
        var grid = ListGrid(("編號","Id",10,false),("人物","Name",26,false),("港口","Port",21,false),
            ("分類","Group",17,false),("存檔紀錄／職務","Status",26,false));
        var duty = Note("", Dark);
        var hint = Note("");
        var count = LabelText("", 13, Teal, true);
        var button = Primary("編輯數值", Open);
        var gifts = ActionButton("準備送禮", () =>
        {
            if (grid.SelectedItem is SocialItem { Contact: { Port: > 0 } contact } && selected?.File == file)
                Edit(row => GiftEditor(row, contact));
        });
        gifts.ToolTip = "查看這名侍女的偏好及贈禮紀錄，並選擇要補入背包的禮物。";
        CrewAssignment? assignment = null;
        var assign = ActionButton("艙室派任", () =>
        {
            if (grid.SelectedItem is SocialItem { Seaman: { } member } && selected?.File == file &&
                assignment is { } current && current.Member == member)
                Edit(row => CrewAssignmentEditor(row, current));
        });
        CrewEmployment? employment = null;
        var employ = ActionButton("雇用船員", () =>
        {
            if (grid.SelectedItem is SocialItem { Seaman: { } member } && selected?.File == file &&
                employment is { LockReason: null } current && current.Member == member)
                Edit(row => CrewEmploymentEditor(row, current));
        });
        ToolTipService.SetShowOnDisabled(employ,true);
        Add(Card(Stack(grid, Line(Split(count, Split(gifts, Split(employ, Split(assign, button, gap: 8), gap: 8), gap: 8))), duty, hint), 14));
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
                socialSelection = (folder, file.Slot, item?.Id ?? 0, ports[port.SelectedIndex], group.SelectedIndex, box.Text);
            count.Text = $"共 {grid.Items.Count} 筆" + (item == null ? "" : $"　·　{item.Name}  #{item.Id}");
            button.IsEnabled = false;
            button.Content = "編輯數值";
            button.ToolTip = null;
            duty.Text = "";
            duty.Visibility = Visibility.Collapsed;
            gifts.Visibility = Visibility.Collapsed;
            assign.Visibility = Visibility.Collapsed;
            assign.IsEnabled = false;
            employ.Visibility = Visibility.Collapsed;
            employ.IsEnabled = false;
            if (item?.Contact is { } c)
            {
                button.IsEnabled = c.Port > 0 && c.Limit > 0 && c.Favor >= 0;
                button.Content = "編輯好感度";
                if (c.Port > 0 && DiscoveryCatalog.Current.Profile(c.Id) != null)
                    gifts.Visibility = Visibility.Visible;
                hint.Text = !button.IsEnabled ? "此人物身分或好感範圍尚未核對，僅供查閱。" :
                    $"{TavernStageSummary(c)}。可設定目標好感度，線索、對話與贈禮紀錄會保留。";
            }
            else if (item?.Seaman is { } person)
            {
                // 重掃時外層頁面暫停操作，不能用繼承的 IsEnabled 判斷這個人能否派任。
                bool known = person.Id is >= 6001 and <= 6314;
                button.IsEnabled = known;
                button.Content = "編輯船員數值";
                if (known && person.Employed) button.ToolTip = "修改已雇用船員的生命、攻擊力、五維與技能。";
                if (!known) hint.Text = "此船員身分尚未核對，僅供查閱。";
                else if (!person.Employed)
                    hint.Text = "招募名冊包含未雇用的船員。實際可招募名單由遊戲決定，刷新後數值可能改變。";
                else if (dutyIssue != null) hint.Text = dutyIssue;
                else
                {
                    var post = duties.GetValueOrDefault(person.Id);
                    duty.Text = DutyDetails(post, compact: true);
                    duty.ToolTip = post == null ? null : DutyDetails(post);
                    duty.Visibility = Visibility.Visible;
                    assign.Visibility = Visibility.Visible;
                    try
                    {
                        if (assignment == null || assignment.Member != person) assignment = file.ReadCrewAssignment(person);
                        bool canAssign = assignment.LockReason == null && (assignment.Targets.Length > 0 || assignment.CanRemove);
                        assign.IsEnabled = canAssign;
                        hint.Text = assignment.LockReason ?? "";
                    }
                    catch (InvalidDataException ex) { hint.Text = "無法核對派任。" + ex.Message; }
                }
                if (known)
                {
                    employ.Visibility = Visibility.Visible;
                    employ.Content = person.Employed ? "解僱船員" : "雇用船員";
                    try
                    {
                        if (employment == null || employment.Member != person) employment = file.ReadCrewEmployment(person);
                        employ.IsEnabled = employment.LockReason == null;
                        employ.ToolTip = employment.LockReason ?? "查看雇用人數及月薪變化";
                        string pay = $"月薪 {Number(employment.Salary)}　·　已雇用 {employment.Count}/{CrewEmployment.Limit}";
                        hint.Text = string.Join("　", new[] { pay, hint.Text, employment.LockReason }.Where(s => !string.IsNullOrEmpty(s)));
                    }
                    catch (InvalidDataException ex)
                    {
                        employ.ToolTip = ex.Message;
                        hint.Text += " " + ex.Message;
                    }
                }
            }
            else hint.Text = grid.Items.Count==0 ? "沒有符合的人物，請切換港口、分類或清除搜尋。" : "請選擇要編輯的人物。";
        }
        void Refresh()
        {
            if (port.SelectedIndex < 0 || group.SelectedIndex < 0) return;
            int key = ports[port.SelectedIndex];
            string query = Query(box.Text);
            var found = items.Where(i => (key == 0 || i.PortId == key) &&
                (group.SelectedIndex == 0 || i.Group == groups[group.SelectedIndex]) && i.Matches(query)).ToArray();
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

    private static string PostTitle(CrewPost? post) =>
        post == null ? "待命" : $"{ShipDuty.JobName(post.JobId)}　·　{PositionName(post.Position)} {post.Name}";

    private SaveEditor CrewEmploymentEditor(SlotRow row, CrewEmployment plan)
    {
        var member = plan.Member;
        var file = row.File!;
        string title = member.Employed ? "解僱船員" : "雇用船員";
        string who = $"{SocialName(member.Id)}  #{member.Id}　·　{PubTitle(member.Port)}";
        string status = member.Employed ? "已雇用（待命） → 招募名冊" : "招募名冊 → 已雇用（待命）";
        string count = $"{plan.Count} → {plan.NextCount} 人　·　上限 {CrewEmployment.Limit} 人";
        string payroll = $"{Number(plan.Total)} → {Number(plan.NextTotal)}";
        const string note = "只改存檔雇用狀態，保留名冊、能力與原屬港口，不扣款或退款。月薪為酒館雇員的資料表合計，實際扣薪和名冊刷新需在遊戲內確認。";
        var form = Stack(Split(LabelText(who,17,Dark,true),Badge($"個人月薪 {Number(plan.Salary)}")),
            Line(Split(LabelText("雇用狀態"),Note(status,Teal),34)),
            Line(Split(LabelText("酒館雇員人數"),Note(count,Teal),34)),
            Line(Split(LabelText("每月薪資合計"),Note(payroll,Teal),34)), Note(note));
        string summary = $"{title}　·　{who}\n{status}\n個人月薪　{Number(plan.Salary)}\n" +
            $"酒館雇員人數　{count}\n每月薪資合計　{payroll}\n\n{note}";
        return new(this,row,title,"固定同伴與船上水手人數保持原狀。已派任的船員須先撤任才能解僱。",
            Card(form), () => new(summary, () => file.WithCrewEmployment(plan),
                bytes => file.VerifyCrewEmployment(bytes,plan)), 830,510);
    }

    private SaveEditor CrewAssignmentEditor(SlotRow row, CrewAssignment assignment)
    {
        var file = row.File!;
        var member = assignment.Member;
        var from = assignment.Current;
        static string Person(int id) => $"{SocialName(id)}  #{id}";
        var targets = assignment.Targets.OrderBy(t => t.Position).ToArray();
        var choices = targets.Select(t => t.PersonId == 0 ? $"派任　{PostTitle(t)}　·　空位" :
            $"交換　{PostTitle(t)}　·　{Person(t.PersonId)}").ToList();
        choices.Insert(0, "請選擇操作");
        if (assignment.CanRemove) choices.Add("撤任　回到待命，保留雇用");
        var menu = Menu("派任操作", choices);
        menu.SelectedIndex = 0;
        var preview = Note("", Teal);
        CrewPost? Target()
        {
            int index = menu.SelectedIndex - 1;
            if (index >= 0 && index < targets.Length) return targets[index];
            if (index == targets.Length && assignment.CanRemove) return null;
            throw new InvalidDataException("請先選擇派任操作。");
        }
        string Changes(CrewPost? to)
        {
            string changes = $"{Person(member.Id)}　{PostTitle(from)} → {PostTitle(to)}";
            if (to is { PersonId: > 0 })
                changes += $"\n{Person(to.PersonId)}　{PostTitle(to)} → {PostTitle(from)}";
            else if (from != null)
                changes += $"\n{PostTitle(from)} 將空出。";
            return changes;
        }
        void Refresh() => preview.Text = menu.SelectedIndex > 0 ? Changes(Target()) :
            "僅列出可核對的空位及能交換的已雇用船員。船長與固定同伴保持原職。";
        menu.SelectionChanged += (_,_) => Refresh();
        Refresh();
        string ship = $"旗艦　{assignment.ShipName}";
        const string note = "同步修改船員職務和艙室派任。保留艙室種類、雇用、能力、裝備及水手人數。讀檔後請核對職務與加成。";
        var form = Stack(Split(LabelText(Person(member.Id),18,Dark,true), Badge(PostTitle(from))),
            Line(Note(ship,Dark)), Line(Split(LabelText("派任操作"),menu,20)), Line(preview), Note(note));
        SavePlan Prepare()
        {
            var target = Target();
            string summary = $"{ship}　·　船隻識別碼 {assignment.ShipGuid}\n\n{Changes(target)}\n\n{note}";
            return new(summary, () => file.WithCrewAssignment(assignment, target),
                bytes => file.VerifyCrewAssignment(bytes, assignment, target));
        }
        return new(this, row, "艙室派任", "選擇旗艦上的空位、與另一名船員交換，或撤任回到待命。", Card(form), Prepare, 835, 535);
    }

    internal SaveEditor FavorEditor(SlotRow row, TavernContact c)
    {
        string name = $"{PubTitle(c.Port)}　·　{SocialName(c.Id)}  #{c.Id}";
        var input = NumberInput("目標好感度", c.Favor);
        var reset = ActionButton("恢復原值", () => input.Text = c.Favor.ToString(CultureInfo.InvariantCulture), true);
        var stages = Stack(LabelText("好感階段與任務", 15, Dark, true));
        stages.Children.Add(Note(TavernStageSummary(c), Teal));
        var thresholds = DiscoveryCatalog.Current.TavernThresholds;
        for (int index = 0; index < thresholds.Count; index++)
        {
            string stage = TavernStageName(index);
            int value = thresholds[index];
            string status = c.CompletedStages is < 0 or > 3 ? "任務狀態未核對" :
                c.CompletedStages > index ? "任務已完成" : "任務尚未完成";
            var set = ActionButton($"設為{stage}", () => input.Text = value.ToString(CultureInfo.InvariantCulture));
            set.IsEnabled = value <= c.Limit;
            set.ToolTip = set.IsEnabled
                ? $"將目標好感度填為 {Number(value)}。任務狀態維持「{status}」。"
                : $"此階段需要 {Number(value)}，超過此槽上限 {Number(c.Limit)}。";
            ToolTipService.SetShowOnDisabled(set, true);
            stages.Children.Add(Line(Split(LabelText($"{stage}　{Number(value)} 點　·　{status}"), set)));
        }
        if (thresholds.Count == 0)
            stages.Children.Add(Note("未讀到相符版本的階段門檻，可自行輸入好感度。"));
        var panel = Stack(LabelText(name, 18, Dark, true),
            Line(Split(LabelText("目前好感度 / 此槽上限"), Badge($"{Number(c.Favor)} / {Number(c.Limit)}"))),
            stages,
            Line(Split(LabelText("目標好感度"), Split(input, reset), 42)),
            Line(Note(c.ClueMonth > 0 ? $"線索紀錄　{c.ClueYear} 年 {c.ClueMonth} 月" : "此槽未記錄線索月份。")),
            Note("本次保留互動日期、劇情進度、贈禮與獎勵紀錄。直接跨過門檻可能略過互動，請先備妥遊戲內的手動存檔。"));
        SavePlan Prepare()
        {
            int value = ReadNumber(input, "好感度");
            if (value > c.Limit && value != c.Favor) throw new InvalidDataException($"此槽好感上限為 {c.Limit}。");
            return new($"{name}\n好感度　{Number(c.Favor)} → {Number(value)}\n階段任務　{TavernStageSummary(c)}（保留）\n\n只改這名侍女的好感度。讀檔後請前往該港口確認，劇情、線索和獎勵仍由遊戲判定。",
                () => row.File!.WithFavor(c, value), bytes => row.File!.VerifyFavor(bytes, c, value));
        }
        return new(this, row, "編輯酒館好感度", "選擇好感階段，或依此槽上限輸入整數。", Card(panel), Prepare, 820, 660);
    }

    internal SaveEditor SeamanEditor(SlotRow row, PortSeaman person)
    {
        string name = $"{SocialName(person.Id)}  #{person.Id}　·　{PortName(person.Port)}";
        string status = person.Employed ? "已雇用" : "未雇用";
        var stats = Stack();
        var skills = new UniformGrid { Columns = 2 };
        var fields = new List<(RoleChange Original, string Name, TextBox Box)>();
        var values = row.File!.ReadSeamanValues(person);
        void AddField(RoleChange value, string label)
        {
            var box = NumberInput(label, value.Value);
            var line = Split(LabelText(label), box, 45, 6);
            line.Margin = new Thickness(8,4,8,4);
            (value.Kind == RoleValue.Skill ? skills.Children : stats.Children).Add(line);
            fields.Add((value, label, box));
        }
        if (person.Employed)
        {
            stats.Children.Add(LabelText("生命與攻擊", 17, Dark, true));
            AddField(values.Single(v => v.Kind == RoleValue.HpCurrent), "生命目前值");
            AddField(values.Single(v => v.Kind == RoleValue.HpBase), "生命基礎值");
            AddField(values.Single(v => v.Kind == RoleValue.Combat), "攻擊力");
            stats.Children.Add(Note("目前生命至少為 1，且不可超過生命基礎值。攻擊力可設為 0。"));
        }
        stats.Children.Add(LabelText("五維", 17, Dark, true));
        foreach (var value in values.Where(v => v.Kind == RoleValue.Stat))
            AddField(value, RoleNames.Stat(value.Id));
        foreach (var value in values.Where(v => v.Kind == RoleValue.Skill))
            AddField(value, RoleNames.Skill(value.Id));
        string reminder = person.Employed ? "保留雇用狀態、職務與裝備。" : "招募名冊刷新後，數值可能改變。";
        stats.Children.Add(Line(Note($"{status}　·　等級 {person.Level}\n{reminder}")));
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
        string scope = person.Employed ? "修改生命、攻擊力、五維與個人技能。" : "修改五維與個人技能。雇用後可調整生命與攻擊力。";
        return new(this, row, $"編輯船員　·　{name}", scope + "讀取此槽後生效，遊戲內加成與上限尚待確認。",
            Split(Card(stats), Card(Stack(LabelText("個人技能",17,Dark,true), skills)), 34), Prepare, 955, 700);
    }
}
