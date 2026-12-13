using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record TavernJournal(TavernContact Person, int[] Gifts, int[] Rewards,
    int GiftYear, int GiftMonth, int RewardItem, bool Obtained, int Held, bool? ThisMonth)
{
    internal int CompleteTask => Person.CompletedStages;
}

internal sealed partial class SaveFile
{
    internal TavernJournal[] ReadTavernJournal()
    {
        var date = ReadCalendar().Day;
        var gained = ReadGainedItems().ToHashSet();
        var stock = EquipmentInventory().Bag;
        var results = new List<TavernJournal>();
        foreach (var row in ContactRows().Where(c => c.Contact.Port != 0))
        {
            int[] List(int index)
            {
                int at = Pointer(row.Fields[index]);
                int count = Int(at);
                Require(count is >= 0 and <= 4096,"酒館贈禮或獎勵清單筆數不符。");
                // Gifts 每次送禮各一筆，同一禮物可重複。
                return Enumerable.Range(0,count).Select(i => Int(at+4+4*i)).ToArray();
            }
            int Value(int index) => row.Fields[index] == 0 ? 0 : Int(row.Fields[index]);
            var person = row.Contact;
            int reward = DiscoveryCatalog.Current.Profile(person.Id)?.Reward ?? 0;
            bool? current = person.ClueYear > 0 && person.ClueMonth is >= 1 and <= 12 ?
                person.ClueYear == date.Year && person.ClueMonth == date.Month : null;
            results.Add(new(person,List(19),List(20),Value(11),Value(12),reward,gained.Contains(reward),
                stock.Where(t => t.Id == reward).Sum(t => t.Count),current));
        }
        return results.ToArray();
    }
}

public partial class BridgeWindow
{
    private static DiscoveryEntry[] TavernEntries(SaveFile file)
    {
        string Label(int id)
        {
            string? text = Items.FirstOrDefault(i => i.Id == id && i.Category is "一般物品" or "藏寶圖")?.Name;
            return text == null ? $"#{id}" : $"{text} #{id}";
        }
        string Month(int year, int month) => (year,month) switch
        {
            (0,0) => "未記錄",
            (> 0,>= 1 and <= 12) => $"{year} 年 {month} 月",
            (0,>= 1 and <= 12) => $"{month} 月（缺年份）",
            _ => "年月未核對"
        };
        DiscoveryEntry Entry(TavernJournal record)
        {
            var person = record.Person;
            var profile = DiscoveryCatalog.Current.Profile(person.Id);
            string title = $"{SocialName(person.Id)}　·　{PubTitle(person.Port)}";
            string gifts = record.Gifts.Length == 0 ? "未記錄" : string.Join("、",
                record.Gifts.GroupBy(id => id).Select(g => $"{Label(g.Key)} × {g.Count()}"));
            string rewardList = record.Rewards.Length == 0 ? "空白" : string.Join("、",record.Rewards.Select(Label));
            string state = record.ThisMonth switch { true => "本月已有線索紀錄", false => "線索紀錄在其他月份",
                _ => person.ClueMonth == 0 ? "無線索月份" : "線索年份未記錄" };
            string interaction = $"好感度 {person.Favor} / {person.Limit}　·　線索 {Month(person.ClueYear,person.ClueMonth)}　·　{TavernStageSummary(person)}";
            string preference = profile == null ? "未核對" : string.Join("、",profile.Preferences.Select(Label));
            string reward = profile == null ? "設定獎勵未核對" :
                $"設定獎勵 {Label(record.RewardItem)}　·　{(record.Obtained ? "有取得紀錄" : "無取得紀錄")}　·　背包 {record.Held} 件";
            return new("酒館互動",person.Id,title,state,
                $"{interaction}\n偏好禮物　{preference}\n送禮紀錄　{gifts}　·　贈禮年月 {Month(record.GiftYear,record.GiftMonth)}" +
                $"\n人物獎勵清單　{rewardList}\n{reward}\n藏寶圖來源、當月可否再取得線索與領獎資格仍須在遊戲中互動確認。",
                Contact:person);
        }
        try { return file.ReadTavernJournal().Select(Entry).ToArray(); }
        catch (InvalidDataException ex) { return [new("酒館互動",0,"酒館互動","未核對",ex.Message)]; }
    }
}
