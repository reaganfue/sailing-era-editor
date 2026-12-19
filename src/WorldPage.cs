using System;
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
    private sealed record WorldItem(int Id, string Title, string Keywords, Func<FrameworkElement> Show)
    {
        public override string ToString() => $"{Title}　#{Id}";

        internal bool Matches(string query)
        {
            if (query.StartsWith('#')) return Id.ToString(CultureInfo.InvariantCulture) == query[1..];
            return $"{this} {Keywords}".Contains(query,StringComparison.OrdinalIgnoreCase);
        }
    }

    private void WorldPage(SaveFile file)
    {
        var disk = ((Choice)SlotChoice.SelectedItem).Row;
        bool staged = DraftApplies(disk);
        string location = file.Port == 0 ? "海上" : WorldPorts.Name(file.Port);
        Heading($"存檔 {file.Slot}　·　{disk.Name}　·　{file.Date}　·　{location}",
            Badge(staged ? "草稿 · 尚未寫回" : "已存進度"));
        if (Game.Build() != Game.Supported)
        {
            Add(Card(Note("未核對到支援的遊戲版本，暫停此頁的資料關聯與預覽。")));
            return;
        }
        try
        {
            var people = file.ReadSocialStates().Where(s => s.Person.Port != 0).Select(s =>
                new WorldItem(s.Person.Id, $"{SocialName(s.Person.Id)}　·　{WorldPorts.Name(s.Person.Port)}",
                    "酒館人物 好感度 任務 階段 V01 V02", () => WorldContact(s))).ToArray();
            Add(Card(Stack(LabelText("遊戲變數",18,Dark,true),
                Note($"酒館人物 {people.Length} 人　·　好感與人物任務分開核對。"))));
            var search = new TextBox { Height=40, Padding=new Thickness(10,0,10,0),
                VerticalContentAlignment=VerticalAlignment.Center };
            AutomationProperties.SetName(search,"搜尋世界狀態");
            var results = Menu("世界狀態對象",people);
            var detail = new StackPanel();
            void Show()
            {
                detail.Children.Clear();
                if (results.SelectedItem is WorldItem item) detail.Children.Add(item.Show());
                else detail.Children.Add(Card(Note(results.Items.Count==0 ? "沒有符合的紀錄，請更換搜尋條件。" : "請選擇要查閱的對象。")));
            }
            void FilterWorld()
            {
                string query = search.Text.Trim().Normalize(NormalizationForm.FormKC);
                var found = people.Where(p => p.Matches(query)).ToArray();
                results.ItemsSource = found;
                if (found.Length == 1 || query.Length == 0 && found.Length > 0) results.SelectedIndex=0;
                Show();
            }
            results.SelectionChanged += (_,_) => Show();
            search.TextChanged += (_,_) => FilterWorld();
            Add(Split(Stack(Note("搜尋名稱、#編號或關鍵字"),search),Stack(Note("酒館人物"),results),40));
            Add(detail);
            FilterWorld();
        }
        catch (InvalidDataException ex) { Add(Card(Note("無法核對人物紀錄。" + ex.Message))); }
    }

    private static FrameworkElement WorldContact(SaveFile.SocialState state)
    {
        var person = state.Person;
        string favor = state.HasFavor ? $"{person.Favor}" : "0（省略）";
        string limit = state.HasLimit ? $"{person.Limit}" : "未記錄";
        return Card(Stack(
            Split(LabelText($"{SocialName(person.Id)}  #{person.Id}",19,Dark,true),
                Badge($"{WorldPorts.Name(person.Port)}  #{person.Port}")),
            Line(Split(LabelText("好感度　·　V01"),LabelText($"{favor} / {limit}",17,Teal,true))),
            Line(Split(LabelText("人物任務　·　V02　唯讀"),LabelText(TavernStageSummary(person) +
                (state.HasStage ? $"（原值 {person.CompletedStages}）" : "（省略，預設 0）"),14,Dark,true))),
            Note("好感達標後仍須親自交談。線索、送禮及獎勵資格須另行確認。"),
            Note("來源　社交紀錄 30　／　欄 1 好感、欄 2 上限、欄 17 已完成階段")));
    }
}
