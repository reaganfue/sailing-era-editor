using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace SailingEra;

public partial class BridgeWindow
{
    private int? calendarPortId;
    private sealed record CalendarRow(CalendarPort Port, string Name)
    {
        public int Id => Port.Id;
        public string State => Port.CanDevelop ? Port.StateName : WorldPorts.Kind(Id) == 2 ? "補給港" : "未核對";
        public int? Duration => Port.CanExtend ? Port.Remaining : null;
        public int? Population => Port.CanDevelop ? Port.Values.Population : null;
        public int? Technology => Port.CanDevelop ? Port.Values.Technology : null;
        public int? Trade => Port.CanDevelop ? Port.Values.Trade : null;
    }

    private void CalendarPage(SaveFile file, int? portId = null)
    {
        Heading("調整所選存檔的遊戲日期，或選擇單一商港修改發展與狀態。");
        try
        {
            var time = file.ReadCalendar(out var activities);
            var date = Primary("調整日期", () => Edit(row => CalendarEditor(row, time)));
            string warning = time.TimedTask ? "任務有剩餘期限欄位，日期僅供試算。" : "跳日不會補算劇情或結算任務。";
            Add(Card(Stack(Split(Stack(LabelText(file.Date, 18, Dark, true),
                Note($"累計 {Number(time.Total)} 日　·　{warning}")), date),
                CalendarActivityPanel(file, activities)), 14));
        }
        catch (InvalidDataException ex) { Add(Card(Note($"{file.Date}　·　{ex.Message}"))); }

        CalendarPort[] entries;
        try { entries = file.ReadCalendarPorts(); }
        catch (InvalidDataException ex) { Add(Card(Note(ex.Message))); return; }
        var rows = entries.Select(p => new CalendarRow(p, PortName(p.Id)))
            .OrderByDescending(p => p.Id == file.Port).ThenBy(p => p.Id).ToArray();
        var box = SearchBox("輸入港名或編號", "");
        var filter = Filter!;
        var state = Menu("港口狀態", new[] { "全部狀態", "一般", "通貨膨脹", "通貨緊縮", "瘟疫", "大流行", "特殊狀態", "補給港" });
        state.SelectedIndex = 0;
        state.Width = 152;
        var grid = ListGrid(("編號","Id",10,false), ("港口","Name",22,false), ("狀態","State",16,false),
            ("剩餘期","Duration",12,false), ("人口","Population",16,true), ("技術","Technology",12,true), ("貿易","Trade",12,true));
        var details = Note("");
        var edit = Primary("編輯港口", () =>
        {
            if (grid.SelectedItem is CalendarRow r && r.Port.CanDevelop)
                Edit(row => CalendarPortEditor(row, r.Port));
        });
        void Select()
        {
            edit.IsEnabled = grid.SelectedItem is CalendarRow { Port.CanDevelop: true };
            if (grid.SelectedItem is not CalendarRow r) { details.Text = "請選擇港口或調整篩選。"; return; }
            calendarPortId = r.Id;
            string detail = r.Port.Issue ?? (r.Port.Status == 5 ? $"大流行　·　{r.Port.CultureName}" :
                r.Port.TrendLock == null ? "一般　·　可指定大流行文化" : r.State);
            details.Text = $"{r.Name}  #{r.Id}　·　" + (edit.IsEnabled ? detail : WorldPorts.Purpose(r.Id));
        }
        void Update(int? selectedId, bool exact = false)
        {
            string query = Query(filter.Text);
            var view = rows.Where(r => (r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Id.ToString().Contains(query)) && (state.SelectedIndex <= 0 ||
                r.State.StartsWith((string)state.SelectedItem, StringComparison.Ordinal))).ToArray();
            grid.ItemsSource = view;
            grid.SelectedItem = view.FirstOrDefault(r => r.Id == selectedId) ??
                (!exact && view.Length == 1 ? view[0] : null);
            if (grid.SelectedItem != null) grid.ScrollIntoView(grid.SelectedItem);
            Select();
        }
        grid.SelectionChanged += (_,_) => Select();
        state.SelectionChanged += (_,_) => Update(calendarPortId);
        filter.TextChanged += (_,_) => Update(calendarPortId);
        Add(Split(Split(box, state, gap: 10), edit, gap: 10));
        Add(details, 8);
        Add(Card(grid, 9), 8);
        Add(Note("可在符合條件的商港指定大流行文化與期數。遊戲每月更新剩餘期數，重新抽選前可能重算權重。補給港不開放商情編輯。"), 8);
        Update(portId ?? calendarPortId ?? file.Port, portId.HasValue);
    }

    private sealed record CalendarActivityRow(string Kind, int Id, string Name, string State, string Deadline, bool Timed);

    private static Expander CalendarActivityPanel(SaveFile file, CalendarActivity[] activities)
    {
        int tasks = activities.Count(a => a.IsTask);
        var panel = new Expander
        {
            Header = LabelText($"跳日前核對　·　{tasks} 筆進行中任務　·　{activities.Length - tasks} 筆進行中事件",14,Teal,true),
            Margin = new Thickness(0,10,0,0)
        };
        AutomationProperties.SetName(panel,"跳日前核對");
        panel.Expanded += (_,_) =>
        {
            if (panel.Content != null) return;
            try { panel.Content = CalendarActivityList(file,activities); }
            catch (InvalidDataException ex) { panel.Content = Note(ex.Message); }
        };
        return panel;
    }

    private static StackPanel CalendarActivityList(SaveFile file, CalendarActivity[] activities)
    {
        var titles = file.ReadCalendarTaskTitles();
        var rows = activities.Select(a =>
        {
            if (!a.IsTask) return new CalendarActivityRow("事件",a.Id,"未核對",a.State,"未記錄",false);
            titles.TryGetValue(a.Id,out var title);
            string deadline = a.Remaining switch
            {
                null => "剩餘未記錄",
                < 0 => $"儲存值 {a.Remaining}",
                _ => $"剩餘 {a.Remaining} 日"
            };
            if (title?.Duration > 0) deadline += $" · 設定 {title.Duration} 日";
            return new CalendarActivityRow("任務",a.Id,title?.Name ?? "未核對",a.State,deadline,
                a.Remaining.HasValue || title?.Duration > 0);
        }).OrderByDescending(a => a.Timed).ToArray();
        var search = new TextBox { Height = 36, Padding = new Thickness(8,0,8,0), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(search,"搜尋任務名稱或編號");
        var kind = Menu("任務與事件篩選",new[] { "全部進行中", "任務", "有期限資料的任務", "事件" });
        kind.SelectedIndex = 0;
        kind.Width = 180;
        var grid = new DataGrid { Height = 210, IsReadOnly = true };
        AutomationProperties.SetName(grid,"進行中任務與事件");
        foreach (var (label,member,width) in new[] {
            ("類別","Kind",10), ("編號","Id",14), ("名稱","Name",24), ("狀態","State",28), ("期限","Deadline",24) })
            grid.Columns.Add(new DataGridTextColumn { Header = label, Binding = new Binding(member),
                Width = new DataGridLength(width,DataGridLengthUnitType.Star) });
        var detail = Note("");
        void Update()
        {
            string query = Query(search.Text);
            var view = rows.Where(a => (a.Id.ToString().Contains(query) ||
                a.Name.Contains(query,StringComparison.OrdinalIgnoreCase)) && (kind.SelectedIndex switch
                {
                    1 => a.Kind == "任務", 2 => a.Timed, 3 => a.Kind == "事件", _ => true
                })).ToArray();
            grid.ItemsSource = view;
            detail.Text = view.Length == 0 ? "沒有符合篩選的進行中資料。" : $"符合 {view.Length} 筆，選擇一列可看完整內容。";
        }
        grid.SelectionChanged += (_,_) =>
        {
            if (grid.SelectedItem is CalendarActivityRow a)
                detail.Text = $"{a.Kind} #{a.Id}　{a.Name}　·　{a.State}　·　{a.Deadline}";
        };
        kind.SelectionChanged += (_,_) => Update();
        search.TextChanged += (_,_) => Update();
        Update();
        return Stack(Line(Split(Split(LabelText("名稱或編號"),search,24),kind)),grid,Line(detail),
            Note("僅供查閱。設定天數是任務原始期限，未記錄剩餘日數仍可能限時。事件只列已設標記數與總數，無法推算觸發日期或完成進度。"));
    }

    internal SaveEditor CalendarEditor(SlotRow row, CalendarDate current)
    {
        var year = NumberInput("年", current.Day.Year);
        var month = NumberInput("月", current.Day.Month);
        var day = NumberInput("日", current.Day.Day);
        var message = Note("", Teal);
        const string warning = "跳日不補算劇情、委託、薪資、商情或港口狀態。可能錯過季節事件。建議改到事件前一天，再由遊戲自然跨日。";
        var accept = new CheckBox { Content = "我了解跳過日期可能遺漏結算與劇情", Margin = new Thickness(0,14,0,5) };
        DateOnly Read()
        {
            int y = ReadNumber(year, "年"), m = ReadNumber(month, "月"), d = ReadNumber(day, "日");
            if (y is < 1 or > 9999 || m is < 1 or > 12 || d < 1 || d > DateTime.DaysInMonth(y, m))
                throw new InvalidDataException("請輸入有效的年月日，並檢查該月天數。");
            return new DateOnly(y,m,d);
        }
        string Summary(DateOnly target)
        {
            int delta = target.DayNumber - current.Day.DayNumber;
            return $"遊戲日期　{current.Day:yyyy-MM-dd} → {target:yyyy-MM-dd}　（{delta:+#;-#;0} 日）\n" +
                $"累計日數　{Number(current.Total)} → {Number((long)current.Total + delta)}";
        }
        void Update()
        {
            accept.IsChecked = false;
            try
            {
                var target = Read();
                message.Text = Summary(target);
                if (target < current.Day) message.Text += "\n倒退日期僅供試算，已領取的獎勵和事件無法同步倒退。";
                else if (current.TimedTask) message.Text += "\n目前有記錄期限的任務，僅供試算。";
            }
            catch (InvalidDataException ex) { message.Text = ex.Message; }
        }
        FrameworkElement Field(string unit, TextBox input)
        {
            input.TextChanged += (_,_) => Update();
            return Split(input, LabelText(unit), gap: 8);
        }
        var inputs = Split(Field("年",year),Split(Field("月",month),Field("日",day),50),40);
        var reset = ActionButton("重設日期", () =>
        {
            year.Text = current.Day.Year.ToString();
            month.Text = current.Day.Month.ToString();
            day.Text = current.Day.Day.ToString();
        }, true);
        Update();
        SavePlan Prepare()
        {
            DateOnly target = Read();
            current.Advance(target);
            if (target != current.Day && accept.IsChecked != true)
                throw new InvalidDataException("請先確認跳日風險。");
            return new(Summary(target) + $"\n\n保留 {current.Events} 筆進行中的事件與現有獎勵紀錄。\n{warning}",
                () => row.File!.WithCalendar(target), bytes => row.File!.VerifyCalendar(bytes, target));
        }
        var body = Card(Stack(Line(Split(inputs,reset)),Line(message),Line(Note(warning, "#924B21")),accept));
        return new(this,row,"調整日期","只修改遊戲年月日與本槽累計日。實際存檔時間保持不變。",body,Prepare,830,540);
    }

    internal SaveEditor CalendarPortEditor(SlotRow row, CalendarPort port)
    {
        if (!port.CanDevelop) throw new InvalidDataException("僅開放商港編輯。");
        string name = $"{PortName(port.Id)}  #{port.Id}";
        var values = port.Values;
        var develop = Stack(LabelText("港口發展",17,Dark,true));
        var status = Stack(Split(LabelText("地方狀態",17,Dark,true),Badge(port.StateName)));
        TextBox Field(StackPanel body, string title, int value)
        {
            var input = NumberInput(title,value);
            body.Children.Add(Line(Split(LabelText(title), Split(LabelText(Number(value),13,Muted),input,42),36)));
            return input;
        }
        var population = Field(develop, "人口", values.Population);
        var technology = Field(develop, "技術", values.Technology);
        var trade = Field(develop, "貿易", values.Trade);
        develop.Children.Add(Line(Note("只改目前值，保留基礎值、原始值與其他港口。遊戲內重算效果待確認。")));
        if (port.Issue != null) status.Children.Add(Line(Note(port.Issue)));
        if (port.Status == 5) status.Children.Add(Line(Note($"目前流行文化　{port.CultureName}")));
        var options = CalendarPort.TradeCultures.Where(p => p.Key != port.ExcludedCulture &&
            (port.Status != 5 || p.Key != port.Culture)).ToArray();
        var trend = Menu("指定大流行文化", options.Select(p => $"大流行　·　{p.Value}  #{p.Key}")
            .Prepend("維持目前狀態").ToArray());
        trend.SelectedIndex = 0;
        if (port.TrendLock == null)
        {
            status.Children.Add(Line(trend));
            status.Children.Add(Note("選擇外來文化，指定讀檔後的大流行。已排除本港文化和無對應貨品的文化。實際價格效果待確認。"));
        }
        else if (port.Issue == null) status.Children.Add(Line(Note(port.TrendLock)));
        var remaining = port.CanExtend ? Field(status, "剩餘期數", port.Remaining!.Value) : null;
        TextBox? newDuration = null;
        if (remaining == null && port.TrendLock == null)
        {
            newDuration = Field(status,"大流行期數",1);
            newDuration.IsEnabled = false;
            trend.SelectionChanged += (_,_) => newDuration.IsEnabled = trend.SelectedIndex > 0;
        }
        var weight = port.CanAdjustWeight ? Field(status, "大流行權重", port.PopularWeight!.Value) : null;
        status.Children.Add(Line(Note(weight != null ?
            "同步修改現有與原始權重。遊戲可能依人口等條件重算權重，無法保證下次抽選的機率。" :
            port.Disabled ? "此港目前停用大流行抽選。" : "此港沒有已核對的大流行權重。")));
        SavePlan Prepare()
        {
            var summary = new StringBuilder($"{name}　·　{port.StateName}　·　只修改這個港口\n");
            int Value(TextBox input, string title, int original)
            {
                int value = ReadNumber(input, title);
                if (value != original)
                {
                    if (value == 0) throw new InvalidDataException($"{title}請輸入正整數。");
                    summary.Append($"\n{title}　{Number(original)} → {Number(value)}");
                }
                return value;
            }
            var next = new PortValues(port.Id, Value(population,"人口",values.Population),
                Value(technology,"技術",values.Technology), Value(trade,"貿易",values.Trade));
            int? left = remaining == null ? port.Remaining : Value(remaining, "剩餘期數",port.Remaining!.Value);
            int? chance = weight == null ? port.PopularWeight : Value(weight, "大流行權重（現有與原始）",port.PopularWeight!.Value);
            int? culture = null;
            if (port.TrendLock == null && trend.SelectedIndex > 0)
            {
                var choice = options[trend.SelectedIndex-1];
                culture = choice.Key;
                if (newDuration != null) left = ReadNumber(newDuration,"大流行期數");
                if (!(left > 0)) throw new InvalidDataException("大流行期數請輸入正整數。");
                string previous = port.Status == 5 ? $"大流行（{port.CultureName}）" : port.StateName;
                summary.Append($"\n地方狀態　{previous} → 大流行（{choice.Value}）　·　{left} 期");
                if (newDuration != null) summary.Append($"\n狀態期限存檔值　{port.Remaining} → {left}，每月更新。");
                summary.Append("\n由遊戲讀檔時重建文化貨品效果，實際價格待核對。");
            }
            if (chance != port.PopularWeight) summary.Append("\n遊戲抽選前可能依人口重算權重，無法保證結果。");
            return new(summary.ToString(), () => row.File!.WithCalendarPort(next,left,chance,culture),
                bytes => row.File!.VerifyCalendarPort(bytes,next,left,chance,culture));
        }
        return new(this,row,$"編輯港口　·　{name}","輸入目標值。地方狀態與單項貨品的價格波動分開處理。",
            Split(Card(develop),Card(status),48),Prepare,920,670);
    }
}
