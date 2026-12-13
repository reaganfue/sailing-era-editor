using System;
using System.Linq;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private void DiscoveryPage(SaveFile file)
    {
        PageBody.Children.Clear();
        Viewport.ScrollToTop();
        Add(Split(Stack(LabelText("發現與任務",23,Dark,true),Note($"{file.Date}　·　追蹤任務和線索已讀標記可分開調整。")),
            Split(ActionButton("圖鑑新提示",()=>Edit(JournalFlagEditor)),
                ActionButton("返回日期與任務",() => Navigate(9)),gap:6)));
        var entries = file.ReadDiscoveryJournal().Concat(TavernEntries(file)).Concat(ReadingEntries(file)).ToArray();
        var search = SearchBox("搜尋名稱、編號或目標內容","");
        var filter = Filter!;
        var categories = Menu("發現與任務類別",new[] { "全部紀錄","進行中任務","已完成任務","現有線索","未讀線索",
            "完成線索","待調查","發現物","藏寶線索","酒館互動","月份提示",
            "閱讀找線索","缺少線索","缺語言","技能不足","屬性不足" });
        categories.SelectedIndex = 0;
        var detail = Note("",Dark);
        AutomationProperties.SetName(detail,"所選紀錄內容");
        var grid = ListGrid(("類別","Category",18,false),("編號","Id",16,false),("名稱","Name",34,false),("狀態","State",32,false));
        var change = Primary("切換追蹤",() =>
        {
            if (grid.SelectedItem is DiscoveryEntry { Edit: not JournalEdit.None } item)
                Edit(row => JournalEditor(row,item));
            else if (grid.SelectedItem is DiscoveryEntry { Contact: { } contact })
                Edit(row => FavorEditor(row,contact));
        });
        var schedule=ActionButton("安排日期",()=>
        {
            if (grid.SelectedItem is DiscoveryEntry item)
                Edit(row=>CalendarEditor(row,row.File!.ReadCalendar(),item));
        });
        var prepare=Primary("準備閱讀",()=>
        {
            if (grid.SelectedItem is DiscoveryEntry { Category:"閱讀找線索",Id:>0 } item)
                Edit(row=>ReadingEditor(row,item));
        });
        var gifts=ActionButton("準備送禮",()=>
        {
            if (grid.SelectedItem is DiscoveryEntry { Contact: { } person })
                Edit(row=>GiftEditor(row,person));
        });
        var count = Note("");
        void Select()
        {
            var selected = grid.SelectedItem as DiscoveryEntry;
            gifts.Visibility=selected?.Contact is { } person && DiscoveryCatalog.Current.Profile(person.Id)!=null ?
                System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            prepare.Visibility=selected is { Category:"閱讀找線索",Id:>0 } ?
                System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            schedule.Visibility=selected!=null && CalendarSeason.Read(selected).Any() ?
                System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            change.Content = selected?.Category switch { "現有線索" => "標為已讀", "酒館互動" => "編輯好感度", _ => "切換追蹤" };
            change.IsEnabled = selected is { Edit: not JournalEdit.None } or { Contact: { Limit: > 0, Favor: >= 0 } };
            change.Visibility = selected?.Category is "現有線索" or "進行中任務" or "酒館互動" ?
                System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
            if (selected == null) { detail.Text = "請選擇紀錄或調整篩選。"; return; }
            detail.Text = $"{selected.Name}  #{selected.Id}　·　{selected.State}\n{selected.Detail}";
        }
        void Update()
        {
            string query = Query(filter.Text);
            var view = entries.Where(r => ((categories.SelectedItem as string) switch
            {
                "全部紀錄" => true,
                "未讀線索" => r.Edit == JournalEdit.ReadClue,
                "月份提示" => r.HasMonth,
                "缺少線索" => r.ReadingGaps.HasFlag(ReadingGap.Clue),
                "缺語言" => r.ReadingGaps.HasFlag(ReadingGap.Language),
                "技能不足" => r.ReadingGaps.HasFlag(ReadingGap.Skill),
                "屬性不足" => r.ReadingGaps.HasFlag(ReadingGap.Property),
                var category => r.Category == category
            }) && (r.Id.ToString().Contains(query) || r.Name.Contains(query,StringComparison.OrdinalIgnoreCase) ||
                r.Detail.Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
            var previous=grid.SelectedItem as DiscoveryEntry;
            grid.ItemsSource = view;
            grid.SelectedItem=view.Length==1 ? view[0] : view.FirstOrDefault(e=>ReferenceEquals(e,previous));
            if (grid.SelectedItem!=null) grid.ScrollIntoView(grid.SelectedItem);
            string help=categories.SelectedItem is "閱讀找線索" or "缺少線索" or "缺語言" or "技能不足" or "屬性不足"
                ? "比較同行固定隊員各項最高存檔值。請在遊戲內確認書籍取得、閱讀資格和獲獎。"
                : "月份提示取自本機文字及條件，請在遊戲內確認地點、同伴與其他前置。";
            count.Text = $"符合 {view.Length} 筆　·　{help}";
            Select();
        }
        categories.SelectionChanged += (_,_) => Update();
        filter.TextChanged += (_,_) => Update();
        grid.SelectionChanged += (_,_) => Select();
        Add(Split(search,categories,65));
        Add(count,8);
        Add(Card(grid,9),8);
        Add(Card(Split(detail,Stack(change,gifts,schedule,prepare)),14),8);
        Add(Note("閱讀清單另列本機書籍設定。完成目標、發現、報告與領獎各有條件，請在遊戲中互動確認。"),8);
        Update();
    }

    private SaveEditor JournalEditor(SlotRow row, DiscoveryEntry target)
    {
        string label = $"{target.Name}  #{target.Id}";
        string title = target.Edit == JournalEdit.Track ? "切換追蹤" : "標為已讀";
        string delta = target.Edit == JournalEdit.Track ?
            $"追蹤任務　#{target.TrackedId} → {label}" : $"線索　{label}　·　未讀 → 已讀";
        string effect = target.Edit == JournalEdit.Track ?
            "只更改追蹤編號，保留原任務、目標組、期限與完成進度。" :
            "只清除所選線索的新訊息標記，保留線索內容、發現物與藏寶資料。";
        var body = Card(Stack(LabelText(delta,16,Dark,true),Line(Note(target.Detail)),Line(Note(effect))));
        return new(this,row,title,"保留目前日期與劇情條件，不會發放或重置獎勵。",body,
            () => new($"{delta}\n\n{effect}\n保留日期、劇情與獎勵紀錄。",
                () => row.File!.WithDiscoveryJournal(target),bytes => row.File!.VerifyDiscoveryJournal(bytes,target)),830,520);
    }
}
