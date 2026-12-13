using System;
using System.Collections.Generic;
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
        public string Kind => WorldPorts.Category(WorldPorts.Kind(Id));
        public string State => Port.CanDevelop ? Port.StateName : WorldPorts.Kind(Id) == 2 ? "補給港" : "未核對";
        public int? Duration => Port.CanExtend ? Port.Remaining : null;
        public int? Population => Port.CanDevelop ? Port.Values.Population : null;
        public int? Technology => Port.CanDevelop ? Port.Values.Technology : null;
        public int? Trade => Port.CanDevelop ? Port.Values.Trade : null;
    }

    private void CalendarPage(SaveFile file)
    {
        Heading("調整遊戲日期，查看任務期限與劇情事件。",NotorietyButton(file));
        try
        {
            var time = file.ReadCalendar(out var activities);
            var date = Primary("調整日期", () => Edit(row => CalendarEditor(row, time)));
            string warning = time.TimedTask ? "進行中任務有期限資料，日期僅供試算。" : "跳日不會補算劇情或結算任務。";
            Add(Card(Stack(Split(Stack(LabelText(file.Date, 18, Dark, true),
                Note($"累計 {Number(time.Total)} 日　·　{warning}")),
                Split(ActionButton("發現與任務",()=>DiscoveryPage(file)),date,gap:8)),
                CalendarActivityPanel(file, activities)), 14));
        }
        catch (InvalidDataException ex) { Add(Card(Note($"{file.Date}　·　{ex.Message}"))); }
        Add(ActionButton("港口管理",()=>Navigate(3),true),8);
    }

    private void PortManagementPage(SaveFile file, int? portId = null)
    {
        Heading("選擇港口，調整發展、地方狀態、商會或交易所。");
        CalendarPort[] entries;
        try { entries = file.ReadCalendarPorts(); }
        catch (InvalidDataException ex) { Add(Card(Note(ex.Message))); return; }
        PortInvestment[] accounts;
        try { accounts = file.ReadPortInvestments(); }
        catch (InvalidDataException ex) { accounts = []; Add(Note($"貢獻與投資停用　·　{ex.Message}")); }
        var investments = accounts.ToDictionary(p => p.Id);
        MarketStock[] stock;
        try { stock = file.ReadMarketStock(); }
        catch (InvalidDataException ex) { stock = []; Add(Note($"交易所補貨停用　·　{ex.Message}")); }
        var markets = stock.ToLookup(s => s.Port);
        var refillable = stock.Where(s => s.Protection == null).Select(s => s.Port).ToHashSet();
        MarketFunds[] amounts;
        try { amounts=file.ReadMarketFunds(); }
        catch (InvalidDataException ex) { amounts=[]; Add(Note($"交易所資金回補停用　·　{ex.Message}")); }
        var balances=amounts.ToDictionary(f=>f.Port);
        var rows = entries.Select(p => new CalendarRow(p, PortName(p.Id)))
            .OrderByDescending(p => p.Id == file.Port).ThenBy(p => p.Id).ToArray();
        var box = SearchBox("港名、類型、商會或編號", "");
        var filter = Filter!;
        var state = Menu("港口狀態", new[] { "全部狀態", "一般", "通貨膨脹", "通貨緊縮", "瘟疫", "大流行", "特殊狀態", "商港", "補給港", "已有商會", "可補貨", "可回補資金" });
        const string unknownStatus = "列表顯示存檔的原始數字代碼。\n此狀態的遊戲效果尚未核對。";
        DescribeOptions<string>(state,label=>label switch
        {
            "全部狀態" => "顯示所有類型與狀態的港口。",
            "一般" => CalendarPort.StateEffect(1),
            "通貨膨脹" => CalendarPort.StateEffect(2),
            "通貨緊縮" => CalendarPort.StateEffect(3),
            "瘟疫" => CalendarPort.StateEffect(4),
            "大流行" => CalendarPort.StateEffect(5),
            "特殊狀態" => unknownStatus,
            "商港" => "可在交易所買賣貨品、到碼頭補給及拜訪酒館。\n設施是否開放依遊戲進度而定。",
            "補給港" => "可停靠、補充航程物資。只有碼頭。",
            "已有商會" => "顯示本槽已設立玩家商會的港口。",
            "可補貨" => "顯示至少有一項在售商品低於基礎儲量的商港。",
            "可回補資金" => "顯示有已驗證資金缺口可補回的交易所。",
            _ => null
        });
        state.SelectedIndex = 0;
        state.Width = 148;
        var grid = ListGrid(("編號","Id",9,false), ("港口","Name",19,false), ("類型","Kind",12,false),
            ("狀態","State",15,false), ("剩餘期","Duration",10,false), ("人口","Population",13,true),
            ("技術","Technology",11,true), ("貿易","Trade",11,true));
        var details = Note("");
        var total = Note("");
        CalendarRow? Current() => grid.SelectedItem as CalendarRow;
        var edit = Primary("編輯港口", () =>
        {
            if (Current() is { Port.CanDevelop:true } r)
                Edit(row => CalendarPortEditor(row, r.Port));
        });
        edit.ToolTip = "修改所選商港的人口、技術、貿易及可編輯的地方狀態。";
        ToolTipService.SetShowOnDisabled(edit,true);
        var invest = ActionButton("貢獻與投資", () =>
        {
            if (Current() is { } r && investments.TryGetValue(r.Id,out var account))
                Edit(row => PortInvestmentEditor(row,account));
        });
        invest.ToolTip = "編輯所選港口的貢獻值、商會與投資。";
        ToolTipService.SetShowOnDisabled(invest,true);
        var refill = ActionButton("交易所補貨", () =>
        {
            if (Current() is { } r && refillable.Contains(r.Id))
                Edit(row => MarketEditor(row,markets[r.Id].ToArray()));
        });
        ToolTipService.SetShowOnDisabled(refill,true);
        bool CanFund(CalendarRow r)=>WorldPorts.Kind(r.Id)==1 && balances.TryGetValue(r.Id,out var amount) && amount.Protection==null;
        var fund=ActionButton("資金回補",()=>
        {
            if (Current() is { } r && CanFund(r))
                Edit(row=>MarketFundsEditor(row,balances[r.Id]));
        });
        ToolTipService.SetShowOnDisabled(fund,true);
        var explore = ActionButton("探索與海圖",()=> { if (Current() is { } r) Navigate(7,r.Id); },true);
        var tavern = ActionButton("酒館與船員",()=> { if (Current() is { } r) Navigate(8,r.Id); },true);
        var anchor = ActionButton("港外下錨",()=> { if (Current() is { } r) OpenAnchorage(r.Id); },true);
        ToolTipService.SetShowOnDisabled(anchor,true);
        anchor.ToolTip = file.Port==0 ? "選取港口，移動到港外下錨。" : "請在遊戲出港後另存手動槽，再設定港外下錨。";
        void Select()
        {
            var r = Current();
            edit.IsEnabled = r?.Port.CanDevelop == true;
            invest.IsEnabled = r!=null && investments.ContainsKey(r.Id);
            refill.IsEnabled = r!=null && refillable.Contains(r.Id);
            refill.ToolTip = "僅限已核對的商港在售商品。";
            fund.IsEnabled=r!=null && CanFund(r);
            fund.ToolTip="僅限已核對的商港交易所。";
            explore.IsEnabled=r!=null && WorldPorts.Kind(r.Id)!=0;
            tavern.IsEnabled=edit.IsEnabled;
            anchor.IsEnabled=explore.IsEnabled && file.Port==0;
            if (r==null)
            {
                details.Text = state.SelectedItem switch
                {
                    "特殊狀態" when grid.Items.Count==0=>"本槽沒有已記錄的特殊狀態。",
                    "可補貨" when refillable.Count==0=>"本槽沒有可安全補至基礎儲量的在售商品。",
                    "可回補資金" when !rows.Any(CanFund)=>"本槽沒有可回補資金的交易所。",
                    _=>grid.Items.Count==0 ? "沒有符合篩選的港口。" : "從下方列表選擇港口以查看可用操作。"
                };
                return;
            }
            if (markets.Contains(r.Id))
                refill.ToolTip = string.Join("\n",markets[r.Id].Select(MarketInfo)) + "\n遊戲顯示的可買量另受港口與其他效果影響。";
            calendarPortId = r.Id;
            string detail = r.Port.Issue ?? (r.Port.Status == 5 ? $"大流行　·　{r.Port.CultureName}" :
                r.Port.TrendLock == null ? "一般　·　可指定大流行文化" : r.State);
            details.Text = $"{r.Name}  #{r.Id}　·　" + (r.Port.CanDevelop ? detail : WorldPorts.Purpose(r.Id));
            if (r.Port.CanDevelop && r.Port.Status>0)
                details.Text += $"\n{r.Port.CurrentEffect}" + (r.Port.Remaining is >0 ? $"　剩餘 {Number(r.Port.Remaining)} 期。" : "");
            if (WorldPorts.Kind(r.Id)==2 && r.Id!=2671)
            {
                // Port.status 只有一般，權重 100。烏蘇懷亞另列的 storyEvents 不屬於商情。
                details.Text += $"\n存檔狀態　{r.Port.StateName}　·　只設定一般狀態，沒有大流行抽選。";
                if (r.Id==266) details.Text += "　另有劇情事件 #52302。";
            }
            if (investments.TryGetValue(r.Id,out var account))
                details.Text += $"　·　貢獻值 {Number(account.Contribution)}　·　{account.Commerce ?? account.InvestmentIssue}";
            if (balances.TryGetValue(r.Id,out var funds))
            {
                fund.ToolTip=funds.Description;
                details.Text+=$"　·　交易所資金 {Number(funds.Money)}";
            }
            if (r.Port.CanDevelop) details.Text += $"\n設施　{WorldPorts.Facilities(r.Id)}";
        }
        void Update(int? selectedId, bool exact = false)
        {
            string query = Query(filter.Text);
            bool Matches(CalendarRow r) => (state.SelectedItem as string) switch
            {
                null or "全部狀態" => true,
                "已有商會" => investments.TryGetValue(r.Id,out var a) && a.Commerce != null,
                "可補貨" => refillable.Contains(r.Id),
                "可回補資金" => CanFund(r),
                "商港" => r.Port.CanDevelop,
                "補給港" => WorldPorts.Kind(r.Id)==2,
                "特殊狀態" => r.Port.CanDevelop && r.Port.Status>5,
                var label => r.State.StartsWith(label,StringComparison.Ordinal)
            };
            var view = rows.Where(r => (r.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                r.Id.ToString().Contains(query) || r.Kind.Contains(query,StringComparison.Ordinal) ||
                investments.GetValueOrDefault(r.Id)?.Commerce?.Normalize(NormalizationForm.FormKC)
                    .Contains(query,StringComparison.OrdinalIgnoreCase)==true) && Matches(r)).ToArray();
            grid.ItemsSource = view;
            grid.SelectedItem = view.FirstOrDefault(r => r.Id == selectedId) ??
                (!exact && view.Length == 1 ? view[0] : null);
            if (grid.SelectedItem != null) grid.ScrollIntoView(grid.SelectedItem);
            total.Text=$"{view.Length} / {rows.Length} 個港口";
            Select();
        }
        void ClearFilter()
        {
            state.SelectedIndex=0;
            filter.Clear();
        }
        var clear = ActionButton("清除篩選",ClearFilter,true);
        var home = ActionButton("目前所在港",()=>
        {
            ClearFilter();
            Update(file.Port,true);
        },true);
        home.IsEnabled = rows.Any(r=>r.Id==file.Port);
        home.ToolTip = home.IsEnabled ? $"選擇 {PortName(file.Port)} #{file.Port}。" : "本槽目前未停靠已辨識的港口。";
        ToolTipService.SetShowOnDisabled(home,true);
        grid.SelectionChanged += (_,_) => Select();
        state.SelectionChanged += (_,_) => Update(calendarPortId);
        filter.TextChanged += (_,_) => Update(calendarPortId);
        Add(Split(box,Split(state,Split(clear,home,gap:4),gap:5),gap:8));
        Add(Split(total,Split(Split(refill,fund,gap:6),Split(invest,edit,gap:6),gap:6)),8);
        Add(Card(Stack(details,Split(explore,Split(tavern,anchor,gap:8),gap:8)),9),8);
        Add(Card(grid, 9), 8);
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
        var events = file.ReadCalendarEventTitles();
        var rows = activities.Select(a =>
        {
            if (!a.IsTask) return new CalendarActivityRow("事件",a.Id,events.GetValueOrDefault(a.Id)?.Name ?? "未核對",a.State,"未記錄",false);
            titles.TryGetValue(a.Id,out var title);
            string deadline = a.Remaining switch
            {
                null => "剩餘未記錄",
                < 0 => $"儲存值 {a.Remaining}",
                _ => $"剩餘 {a.Remaining} 日"
            };
            if (title?.Duration > 0) deadline += $" · 設定 {title.Duration} 日";
            if (a.Limit>0 && title?.Duration!=a.Limit) deadline += $" · 期限欄值 {a.Limit} 日";
            return new CalendarActivityRow("任務",a.Id,title?.Name ?? "未核對",a.State,deadline,
                a.Remaining.HasValue || a.Limit>0 || title?.Duration > 0);
        }).OrderByDescending(a => a.Timed).ToArray();
        var search = new TextBox { Height = 36, Padding = new Thickness(8,0,8,0), VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(search,"搜尋任務、事件內容或編號");
        var kind = Menu("任務與事件篩選",new[] { "全部進行中", "任務", "有期限資料的任務", "事件" });
        kind.SelectedIndex = 0;
        kind.Width = 180;
        var grid = new DataGrid { Height = 210, IsReadOnly = true };
        AutomationProperties.SetName(grid,"進行中任務與事件");
        foreach (var (label,member,width) in new[] {
            ("類別","Kind",10), ("編號","Id",12), ("名稱／用途","Name",34), ("狀態","State",22), ("期限","Deadline",22) })
            grid.Columns.Add(new DataGridTextColumn { Header = label, Binding = new Binding(member),
                Width = new DataGridLength(width,DataGridLengthUnitType.Star) });
        var detail = Note("");
        void Update()
        {
            string query = Query(search.Text);
            var view = rows.Where(a => (a.Id.ToString().Contains(query) ||
                a.Name.Contains(query,StringComparison.OrdinalIgnoreCase) ||
                a.Kind=="事件" && events.GetValueOrDefault(a.Id)?.Detail.Contains(query,StringComparison.OrdinalIgnoreCase)==true) && (kind.SelectedIndex switch
                {
                    1 => a.Kind == "任務", 2 => a.Timed, 3 => a.Kind == "事件", _ => true
                })).ToArray();
            grid.ItemsSource = view;
            detail.Text = view.Length == 0 ? "沒有符合篩選的進行中資料。" : $"符合 {view.Length} 筆，選擇一列可看完整內容。";
        }
        grid.SelectionChanged += (_,_) =>
        {
            if (grid.SelectedItem is not CalendarActivityRow a) return;
            detail.Text = $"{a.Kind} #{a.Id}　{a.Name}　·　{a.State}　·　{a.Deadline}";
            if (a.Kind=="事件" && events.TryGetValue(a.Id,out var item)) detail.Text+="\n"+item.Detail;
        };
        kind.SelectionChanged += (_,_) => Update();
        search.TextChanged += (_,_) => Update();
        Update();
        return Stack(Line(Split(Split(LabelText("名稱、內容或編號"),search,32),kind)),grid,Line(detail),
            Note("設定天數是任務原始期限，未記錄剩餘日數仍可能限時。事件用途依本機動作與對話列示，條件標記無法推算觸發日期或完成進度。"));
    }

    internal SaveEditor CalendarEditor(SlotRow row, CalendarDate current,DiscoveryEntry? selectedHint=null)
    {
        var journal=row.File!.ReadDiscoveryJournal();
        DateOnly Order(CalendarSeason s)=>s.Includes(current.Day) ? current.Day : s.Eve(current.Day)??DateOnly.MaxValue;
        var seasons=journal.SelectMany(CalendarSeason.Read).Distinct().OrderBy(Order).ThenBy(s=>s.Id).ToArray();
        var references=CalendarEventCatalog.Seasons.OrderBy(Order).ThenBy(s=>s.Id).ToArray();
        CalendarSeason? reference=null;
        var year = NumberInput("年", current.Day.Year);
        var month = NumberInput("月", current.Day.Month);
        var day = NumberInput("日", current.Day.Day);
        var message = Note("", Teal);
        CalendarJump? correction=null;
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
                $"累計日數　{Number(current.Total)} → {Number((long)current.Total + delta)}"+
                CalendarSeason.Preview(current.Day,target,reference==null ? seasons : [..seasons,reference])+
                (reference==null ? "" : "\n資料表月份只供查閱，尚未核對本槽是否具備觸發條件。");
        }
        void Update()
        {
            accept.IsChecked = false;
            try
            {
                var target = Read();
                message.Text = Summary(target);
                if (correction!=null)
                    message.Text += $"\n修正上次跳日　·　可改回 {correction.Start:yyyy-MM-dd} 到 {correction.End.AddDays(-1):yyyy-MM-dd}。重設日期可退出修正。";
                else if (target < current.Day) message.Text += "\n倒退日期僅供試算。若只想更正上次跳日，請先核對跳日前備份。";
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
        void SetDate(DateOnly value)
        {
            year.Text=value.Year.ToString();
            month.Text=value.Month.ToString();
            day.Text=value.Day.ToString();
            Update();
        }
        var reset = ActionButton("重設日期", () =>
        {
            correction=null;
            SetDate(current.Day);
        }, true);
        var revise=ActionButton("修正上次跳日",()=>
        {
            correction=null;
            accept.IsChecked=false;
            try
            {
                correction=CalendarJump.Latest(row.Snapshot!);
                SetDate(correction.Start);
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                message.Text="無法修正上次跳日。"+ex.Message;
            }
        });
        revise.ToolTip="只有本槽最近一筆備份至今僅跳過日期，才能重選該段日期。遊戲另存或其他編輯後不適用。";
        Update();
        SavePlan Prepare()
        {
            DateOnly target = Read();
            var jump=correction;
            if (jump==null) current.Advance(target);
            else jump.Check(target);
            if (target != current.Day && accept.IsChecked != true)
                throw new InvalidDataException("請先確認跳日風險。");
            if (jump!=null)
                return new($"修正上次跳日　·　跳日前備份日期 {jump.Start:yyyy-MM-dd}\n{Summary(target)}\n\n"+
                    $"只改日期和累計日，保留事件與領獎紀錄。\n{warning}",
                    ()=>jump.Build(target),bytes=>jump.Verify(bytes,target));
            return new(Summary(target) + $"\n\n保留 {current.Events} 筆進行中的事件與現有獎勵紀錄。\n{warning}",
                () => row.File!.WithCalendar(target), bytes => row.File!.VerifyCalendar(bytes, target));
        }
        var body=Stack(Line(Split(inputs,Split(revise,reset,gap:8))));
        if (seasons.Length>0 || references.Length>0)
        {
            var source=Menu("月份來源",new[]{"本槽月份提示","資料表備查"});
            source.SelectedIndex=0;
            var selection=Menu("本槽月份提示",seasons);
            var explanation=Note("");
            var apply=ActionButton("帶入前一天",()=>
            {
                if (selection.SelectedItem is not CalendarSeason hint || hint.Eve(current.Day) is not DateOnly eve) return;
                correction=null;
                SetDate(eve);
            });
            void RefreshHint()
            {
                var hint=selection.SelectedItem as CalendarSeason;
                reference=source.SelectedIndex==1 ? hint : null;
                Update();
                if (hint==null)
                {
                    apply.IsEnabled=false;
                    selection.ToolTip=null;
                    explanation.Text="本槽目前沒有可帶入的月份提示。";
                    return;
                }
                var eve=hint.Eve(current.Day);
                apply.IsEnabled=eve>current.Day;
                selection.ToolTip=hint.ToString();
                explanation.Text=(reference==null ? "" : $"資料表事件 #{hint.Id}　{hint.Name}，本槽是否啟用待核對。\n")+
                    (hint.Includes(current.Day) ? "已在提示月份，請先於遊戲核對地點和前置。" :
                    eve==current.Day ? "目前已是提示月份前一天。" :
                    eve==null ? "下一次提示已超出日期範圍。" :
                    $"可帶入 {eve:yyyy-MM-dd}。請在遊戲內自然跨日，是否觸發仍須核對前置。");
            }
            var initial=seasons.FirstOrDefault(s=>s.Id==selectedHint?.Id && s.Category==selectedHint.Category)??seasons.FirstOrDefault();
            selection.SelectionChanged+=(_,_)=>RefreshHint();
            source.SelectionChanged+=(_,_)=>
            {
                bool local=source.SelectedIndex==0;
                selection.ItemsSource=local ? seasons : references;
                AutomationProperties.SetName(selection,local ? "本槽月份提示" : "資料表事件月份");
                selection.SelectedItem=local ? initial : references.FirstOrDefault();
                RefreshHint();
            };
            selection.SelectedItem=initial;
            RefreshHint();
            var pick=references.Length>0 ? Split(source,selection,23,8) : (FrameworkElement)selection;
            body.Children.Add(Line(Split(pick,apply,gap:10)));
            body.Children.Add(explanation);
        }
        if (journal.Any(e=>e.Category=="未核對" && e.Name is "任務" or "線索" or "待調查"))
            body.Children.Add(Line(Note("部分任務或線索無法核對，月份提示可能不完整。","#924B21")));
        body.Children.Add(Line(message));
        body.Children.Add(Line(Note(warning,"#924B21")));
        body.Children.Add(accept);
        return new(this,row,"調整日期","只修改遊戲年月日與本槽累計日。實際存檔時間保持不變。",Card(body),Prepare,880,620);
    }

    internal SaveEditor CalendarPortEditor(SlotRow row, CalendarPort port)
    {
        if (!port.CanDevelop) throw new InvalidDataException("僅開放商港編輯。");
        string name = $"{PortName(port.Id)}  #{port.Id}";
        var values = port.Values;
        var develop = Stack(LabelText("港口發展",17,Dark,true));
        var status = Stack(Split(LabelText("地方狀態",17,Dark,true),Badge(port.StateName)));
        develop.Children.Add(Line(Split(LabelText("數值",13,Muted),
            Split(LabelText("目前值",13,Muted),LabelText("目標值",13,Muted),42),36)));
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
        var stateLabels = Enumerable.Range(1,5).Select(CalendarPort.StateLabel).Prepend("維持目前狀態").ToArray();
        var state = Menu("目標地方狀態",stateLabels);
        DescribeOptions<string>(state,label=>
        {
            int id = Array.IndexOf(stateLabels,label);
            if (id <= 0) return port.CurrentEffect;
            string effect = CalendarPort.StateEffect(id);
            return port.StateEditIssue(id) is string issue ? $"{effect}\n{issue}" : effect;
        });
        state.SelectedIndex = 0;
        status.Children.Add(Line(state));
        var options = CalendarPort.TradeCultures.Where(p => p.Key != port.ExcludedCulture).ToArray();
        var trendOptions = options.Select(p => $"{p.Value}  #{p.Key}").ToArray();
        var cultureByOption = trendOptions.Select((label,index)=>(label,culture:options[index].Value))
            .ToDictionary(option=>option.label,option=>option.culture);
        const string chooseCulture = "選擇流行文化";
        var trend = Menu("指定大流行文化", trendOptions.Prepend(chooseCulture).ToArray());
        DescribeOptions<string>(trend,choice=>choice==chooseCulture ? CalendarPort.StateEffect(5) :
            CalendarPort.StateEffect(5,cultureByOption[choice]));
        trend.SelectedIndex = port.Status == 5 ? Array.FindIndex(options,option=>option.Key==port.Culture)+1 : 0;
        var cultureLine = Line(trend);
        status.Children.Add(cultureLine);
        var length = NumberInput("狀態期數",port.CanExtend ? port.Remaining!.Value : 1);
        var durationLine = Line(Split(LabelText("狀態期數"),length,55));
        status.Children.Add(durationLine);
        var selectedEffect = Note("");
        status.Children.Add(Line(selectedEffect));
        void ReadState()
        {
            int next = state.SelectedIndex;
            cultureLine.Visibility = next==5 ? Visibility.Visible : Visibility.Collapsed;
            durationLine.Visibility = (next==0 ? port.CanExtend : next>1) ? Visibility.Visible : Visibility.Collapsed;
            string effect = next <= 0 ? port.CurrentEffect :
                CalendarPort.StateEffect(next,next==5 && trend.SelectedIndex>0 ? options[trend.SelectedIndex-1].Value : null);
            selectedEffect.Text = next>0 && port.StateEditIssue(next) is string issue ? $"{effect}\n{issue}" : effect;
        }
        state.SelectionChanged += (_,_)=>ReadState();
        trend.SelectionChanged += (_,_)=>ReadState();
        ReadState();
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
            int? target = state.SelectedIndex>0 ? state.SelectedIndex : null;
            if (target is int selected && port.StateEditIssue(selected) is string issue)
                throw new InvalidDataException(issue);
            int? left = target switch
            {
                1 => port.Remaining.HasValue ? -1 : null,
                >1 => ReadNumber(length,"狀態期數"),
                _ => port.CanExtend ? Value(length,"狀態期數",port.Remaining!.Value) : port.Remaining
            };
            if (target is >1 && !(left > 0)) throw new InvalidDataException("狀態期數請輸入正整數。");
            int? chance = weight == null ? port.PopularWeight : Value(weight, "大流行權重（現有與原始）",port.PopularWeight!.Value);
            int? culture = null;
            if (target==5)
            {
                if (trend.SelectedIndex<=0) throw new InvalidDataException("請選擇流行文化。");
                culture = options[trend.SelectedIndex-1].Key;
            }
            if (target is int newStatus)
            {
                string previous = port.Status == 5 ? $"大流行（{port.CultureName}）" : port.StateName;
                string? cultureName = culture.HasValue ? CalendarPort.TradeCultures[culture.Value] : null;
                string result = cultureName is null ? CalendarPort.StateLabel(newStatus) : $"大流行（{cultureName}）";
                summary.Append($"\n地方狀態　{previous} → {result}");
                if (newStatus>1) summary.Append($"　·　{left} 期");
                summary.Append($"\n{CalendarPort.StateEffect(newStatus,cultureName)}");
                if (port.CanClearCultureEffects && (newStatus!=port.Status || culture!=port.Culture))
                    summary.Append("\n移除原有文化加成，由遊戲讀檔後按新狀態套用交易效果。");
            }
            if (chance != port.PopularWeight) summary.Append("\n遊戲抽選前可能依人口重算權重，無法保證結果。");
            return new(summary.ToString(), () => row.File!.WithCalendarPort(next,left,chance,culture,target),
                bytes => row.File!.VerifyCalendarPort(bytes,next,left,chance,culture,target));
        }
        return new(this,row,$"編輯港口　·　{name}","輸入目標值。地方狀態與單項貨品的價格波動分開處理。",
            Split(Card(develop),Card(status),48),Prepare,920,670);
    }
}
