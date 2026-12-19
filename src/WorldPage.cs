using System;
using System.Collections.Generic;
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
            var saved = staged ? disk.File?.ReadSocialStates().ToDictionary(s => s.Person.Id) : null;
            var people = file.ReadSocialStates().Where(s => s.Person.Port != 0).Select(s =>
                new WorldItem(s.Person.Id, $"{SocialName(s.Person.Id)}　·　{WorldPorts.Name(s.Person.Port)}",
                    "酒館人物 好感度 任務 階段 V01 V02", () => WorldContact(file,s,disk,
                        staged ? saved?.GetValueOrDefault(s.Person.Id) : s))).ToArray();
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

    private FrameworkElement WorldContact(SaveFile file, SaveFile.SocialState state,
        SlotRow disk, SaveFile.SocialState? saved)
    {
        var person = state.Person;
        string favor = state.HasFavor ? $"{person.Favor}" : "0（省略）";
        string limit = state.HasLimit ? $"{person.Limit}" : "未記錄";
        var body = Stack(
            Split(LabelText($"{SocialName(person.Id)}  #{person.Id}",19,Dark,true),
                Badge($"{WorldPorts.Name(person.Port)}  #{person.Port}")),
            Line(Split(LabelText("好感度　·　V01"),LabelText($"{favor} / {limit}",17,Teal,true))),
            Line(Split(LabelText("人物任務　·　V02　唯讀"),LabelText(TavernStageSummary(person) +
                (state.HasStage ? $"（原值 {person.CompletedStages}）" : "（省略，預設 0）"),14,Dark,true))),
            Note("好感達標後仍須親自交談。線索、送禮及獎勵資格須另行確認。"),
            Note("來源　社交紀錄 30　／　欄 1 好感、欄 2 上限、欄 17 已完成階段"));
        if (saved == null || saved.Person.Port != person.Port || disk.Index == null ||
            person.Limit <= 0 || person.Favor < 0 || person.Favor > person.Limit)
        {
            body.Children.Add(Note("人物、索引或好感範圍異常，僅供查閱。","#A05625"));
            return Card(body);
        }
        string source = $"已存 {saved.Person.Favor}　·　草稿 {(DraftApplies(disk) ? favor : "無")}";
        var input = NumberInput("試算好感度",person.Favor);
        var message = Note("",Teal);
        input.TextChanged += (_,_) => message.Text="";
        void Preview()
        {
            try
            {
                if (!TryReadNumber(input,out int value) || value > person.Limit)
                    throw new InvalidDataException($"請輸入 0 至 {person.Limit} 的整數。");
                if (loading || selected?.File != file || Game.Build()!=Game.Supported ||
                    disk.Snapshot?.Fingerprint != SlotSnapshot.Open(folder,file.Slot).Fingerprint ||
                    DraftApplies(disk) && draftBase!.Fingerprint != disk.Snapshot.Fingerprint)
                    throw new InvalidDataException("來源已變動，請重新整理並核對存檔。");
                // WithFavor 會先以 VerifyFavor 比對全部原始資料及未選人物。試算不送入草稿。
                byte[] bytes = file.WithFavor(person,value);
                var after = new SaveFile(bytes,file.Slot).ReadContacts().Single(p => p.Id==person.Id);
                message.Foreground=Ink(Teal);
                message.Text=value==person.Favor ? "與目前相同，無變更。" :
                    $"好感度 {person.Favor} → {after.Favor}　·　{TavernStageSummary(after)}（不變）　·　尚未寫入\n" +
                    "僅試算此人好感，保留線索、贈禮與獎勵。跨過門檻可能略過互動，實際效果待遊戲讀檔確認。";
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                message.Foreground=Ink("#A05625");
                message.Text=ex.Message;
            }
        }
        var cancel = ActionButton("取消預覽",() =>
        {
            input.Text=person.Favor.ToString(CultureInfo.InvariantCulture);
            message.Text="";
        },true);
        body.Children.Add(Line(Split(Stack(LabelText("試算好感度",14,Dark,true),Note(source)),
            Split(input,Split(Primary("預覽修改",Preview),cancel)))));
        body.Children.Add(message);
        return Card(body);
    }
}
