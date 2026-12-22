using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace SailingEra;

// 名稱鍵與 ID 不一定相同，例如線索 #10003 的鍵為 Clue_Name_2407011。
// 只使用 ReadTextAssets 已驗證版本和雜湊的本機文字，不將遊戲內容存入工具。
internal sealed partial class DiscoveryCatalog
{
    private static readonly Lazy<DiscoveryCatalog> Catalog = new(() => new());
    internal static DiscoveryCatalog Current => Catalog.Value;
    internal WorldAtlas Atlas { get; } = new();
    internal WorldLocations Locations { get; } = new();
    internal WorldStories Stories { get; } = new();
    internal sealed record Caption(string Name, string Detail);
    internal sealed record TavernProfile(int[] Preferences, int Reward);
    private readonly Dictionary<int,Caption> clues = new(), discoveries = new(), objectives = new();
    private readonly Dictionary<int,string> ways = new();
    private readonly Dictionary<int,TavernProfile> tavern = new();
    private readonly Dictionary<int,string> itemDescriptions = new();
    internal string ItemDescription(int id) => itemDescriptions.GetValueOrDefault(id,"");
    internal Caption Clue(int id) => clues.GetValueOrDefault(id) ?? new("線索名稱未核對","");
    internal bool HasClue(int id) => clues.ContainsKey(id);
    internal Caption Discovery(int id) => discoveries.GetValueOrDefault(id) ?? new("發現物名稱未核對","");
    internal Caption Objective(int id) => objectives.GetValueOrDefault(id) ?? new("目標名稱未核對","");
    internal string Investigation(int id) => ways.GetValueOrDefault(id) ?? "未找到本機調查說明。";
    internal TavernProfile? Profile(int role) => tavern.GetValueOrDefault(role);
    internal IReadOnlyList<int> TavernThresholds { get; } = [];

    private DiscoveryCatalog()
    {
        byte[] data;
        try { data = ShipImages.ReadTextAssets(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { return; }
        int Read(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p,4));
        int Follow(int p) => p + Read(p);
        int Short(int p) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p,2));
        int Field(int row, int index)
        {
            int table = row-Read(row);
            int offset = Short(table) > 4+2*index ? Short(table+4+2*index) : 0;
            return offset == 0 ? 0 : row+offset;
        }
        IEnumerable<int> Rows(int root)
        {
            int list = Follow(Field(Follow(root),0));
            for (int i=0; i<Read(list); i++) yield return Follow(list+4+4*i);
        }
        string Text(int field)
        {
            if (field == 0) return "";
            int start = Follow(field);
            return Encoding.UTF8.GetString(data,start+4,Read(start));
        }
        var names = new Dictionary<string,string>(StringComparer.Ordinal);
        var sectionNames=Rows(6899456).Select(row=>Text(Field(row,11)))
            .Where(key=>key.Length>0 && key!="0").ToHashSet(StringComparer.Ordinal);
        foreach (int row in Rows(27696832))
        {
            string key = Text(Field(row,0));
            // 繁中物品說明使用物品 ID。優先保留長說明，缺少時才使用短說明。
            bool longText = key.StartsWith("Item_LongDes_",StringComparison.Ordinal);
            if ((longText || key.StartsWith("Item_Des_",StringComparison.Ordinal)) &&
                int.TryParse(key.AsSpan(key.LastIndexOf('_')+1),out int itemId))
            {
                var description=Text(Field(row,1)).Replace("\\n","\n").Trim();
                if (description.Length>0 && (longText || !itemDescriptions.ContainsKey(itemId)))
                    itemDescriptions[itemId]=description;
            }
            if (key.StartsWith("Role_",StringComparison.Ordinal) || key.StartsWith("Hero_",StringComparison.Ordinal) ||
                key.StartsWith("SeaArea_",StringComparison.Ordinal) || sectionNames.Contains(key) ||
                key is "NorthSea_Name" or "BalticSea_Name" or "NorthAtlantic_Name" ||
                key.StartsWith("Book_",StringComparison.Ordinal) || key.StartsWith("College_Name_",StringComparison.Ordinal) ||
                key.StartsWith("parliament_name_",StringComparison.Ordinal) ||
                key.StartsWith("Clue_",StringComparison.Ordinal) || key.StartsWith("Discovery_",StringComparison.Ordinal) ||
                longText || key.StartsWith("Item_Des_",StringComparison.Ordinal) ||
                key.StartsWith("Item_Name_",StringComparison.Ordinal) || key.StartsWith("ItemType_Name_",StringComparison.Ordinal) ||
                key.StartsWith("Shipteam_Name_",StringComparison.Ordinal) || key.StartsWith("Deal_Name_",StringComparison.Ordinal) ||
                key.StartsWith("GameEvent_Sailing_",StringComparison.Ordinal) || key.StartsWith("LandExplore_TargetDes_",StringComparison.Ordinal) ||
                key.StartsWith("Landexplore_Map",StringComparison.Ordinal) || key.StartsWith("FishPond_Name_",StringComparison.Ordinal) ||
                key.StartsWith("Task_",StringComparison.Ordinal) || key.StartsWith("Ship_Name_",StringComparison.Ordinal) ||
                key.StartsWith("TaskType_Name_",StringComparison.Ordinal) || key.StartsWith("DLC_Name_",StringComparison.Ordinal) ||
                key.StartsWith("Guild_Task_",StringComparison.Ordinal) || key.StartsWith("guild_taskObject_",StringComparison.Ordinal) ||
                key.StartsWith("TaskObjective_",StringComparison.Ordinal))
                names[key] = Text(Field(row,1)).Replace("\\n","\n").Trim();
        }
        void Load(int root, Dictionary<int,Caption> results)
        {
            foreach (int row in Rows(root))
            {
                int id = Read(Field(row,0));
                if (names.TryGetValue(Text(Field(row,1)),out var title))
                    results[id] = new(title,names.GetValueOrDefault(Text(Field(row,2))) ?? "");
            }
        }
        Load(158012,clues);
        Load(252452,discoveries);
        Load(25035560,objectives);
        int[] Vector(int row,int index,int width=4)
        {
            int field=Field(row,index);
            if (field==0) return [];
            int start=Follow(field);
            return Enumerable.Range(0,Read(start)).Select(i=>start+4+i*width).ToArray();
        }
        int[] Values(int row,int index)=>Vector(row,index).Select(Read).ToArray();
        long[] Longs(int row,int index)=>Vector(row,index,8).Select(at=>BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(at,8))).ToArray();
        string[] Strings(int row,int index)=>Vector(row,index).Select(Text).ToArray();
        int Number(int row,int index)
        {
            int at=Field(row,index);
            return at==0 ? 0 : Read(at);
        }
        // GameConst 的三顆愛心各有增量。累計值與同版 PortFacility_Topic_Condition 的 BarmaidFav 門檻一致。
        var heartKeys = new[] { "BARMAID_FIRST_HEART", "BARMAID_SECOND_HEART", "BARMAID_THIRD_HEART" };
        var heartSteps = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (int row in Rows(1467044))
        {
            string key = Text(Field(row, 0));
            if (heartKeys.Contains(key) &&
                int.TryParse(Text(Field(row, 1)), NumberStyles.None, CultureInfo.InvariantCulture, out int step) && step > 0)
                heartSteps.TryAdd(key, step);
        }
        if (heartKeys.All(heartSteps.ContainsKey) && heartSteps.Values.Sum(step => (long)step) <= int.MaxValue)
        {
            int total = 0;
            TavernThresholds = heartKeys.Select(key => total += heartSteps[key]).ToArray();
        }
        // Discovery.activeCondition 對應 GameConditionTpl 的字串鍵，並非發現物編號。
        var conditions=Rows(633136).ToDictionary(t=>Text(Field(t,0)));
        var discoveryRows=Rows(252452).ToDictionary(t=>Number(t,0));
        foreach (var (id,row) in discoveryRows)
        {
            if (names.TryGetValue(Text(Field(row,21)),out var way)) ways[id]=way.Trim('*',' ','\n','\r');
            if (Strings(row,15) is not [var key] || !conditions.TryGetValue(key,out int target)) continue;
            int[] types=Values(target,2);
            long[] param=Longs(target,3), amount=Longs(target,4), param2=Longs(target,5);
            if (types.Length==param.Length && types.Length==amount.Length && types.Length==param2.Length)
                activation[id]=types.Select((type,i)=>new Condition(type,param[i],amount[i],param2[i])).ToArray();
        }
        // Book.reward → Reward.type=10（線索）→ Clue.discoveryId → Discovery.clues。
        // 《翁法洛斯的寬容》與《來世的寶藏》共用 #62003，書、線索和發現物分別核對。
        var rewardRows=Rows(5017592).ToDictionary(t=>Text(Field(t,0)));
        var clueRows=Rows(158012).ToDictionary(t=>Number(t,0));
        var keywords=Rows(64424).ToDictionary(t=>Number(t,0));
        var books=new List<ReadingBook>();
        foreach (int row in Rows(36308))
        {
            int id=Number(row,0), clue=0, discovery=0, dlc=0;
            if (Strings(row,6) is [var reward] && rewardRows.TryGetValue(reward,out int link) &&
                Values(link,3) is [10] && Values(link,4) is [var item] && Values(link,6) is [1] &&
                clueRows.TryGetValue(item,out int clueRow))
            {
                clue=item;
                int next=Number(clueRow,9);
                if (discoveryRows.TryGetValue(next,out int target) && Values(target,14).Contains(clue))
                {
                    discovery=next;
                    dlc=Number(target,20);
                }
            }
            var terms=new List<ReadingTerm>();
            int[] ids=Values(row,9);
            string[] keys=Strings(row,7);
            for (int j=0;j<ids.Length && j<keys.Length;j++)
            {
                if (!keywords.TryGetValue(ids[j],out int keyword)) continue;
                int[] types=Values(keyword,1), kinds=Values(keyword,2), amounts=Values(keyword,3);
                if (types.Length!=kinds.Length || types.Length!=amounts.Length) continue;
                var requirements=types.Select((type,i)=>new ReadingRequirement(type,kinds[i],amounts[i])).ToArray();
                terms.Add(new(names.GetValueOrDefault(keys[j]) ?? $"關鍵詞 {j+1}",requirements));
            }
            if (ids.Length!=keys.Length || terms.Count!=ids.Length)
                terms.Add(new("部分關鍵詞未核對",[]));
            string school=string.Join("、",Strings(row,10).Select(s=>names.GetValueOrDefault(s) ?? "館藏未核對"));
            books.Add(new(id,names.GetValueOrDefault(Text(Field(row,1))) ?? $"書籍 #{id}",school,Values(row,5),
                terms.ToArray(),clue,discovery,dlc));
        }
        Books=books.ToArray();
        // Barmaid.RoleId、LikeGiftItem、Reward。人物與獎勵依 ID 配對，不能靠地名或圖名對應。
        foreach (int row in Rows(30488))
        {
            int role = Read(Field(row,6));
            int likes = Follow(Field(row,3)), rewards = Follow(Field(row,11));
            var items = new int[Read(likes)];
            for (int i=0; i<items.Length; i++) items[i] = Read(likes+4+4*i);
            if (Read(rewards) == 1) tavern.Add(role,new(items,Read(rewards+4)));
        }
        byte Flag(int row,int index) => Field(row,index) is >0 and var at ? data[at] : (byte)0;
        long Long(int row,int index)=>Field(row,index) is >0 and var at ?
            BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(at,8)):0;
        var tables=new AtlasTables(Rows,Number,(row,index)=>Text(Field(row,index)),Values,Strings,names,Flag,Long);
        Atlas.Load(tables);
        Locations.Load(tables);
        Stories.LoadTasks(tables,Locations);
        Stories.LoadEvents(tables,Longs,(row,index)=>Field(row,index) is var at && at!=0?Read(at):null);
        Stories.LoadLinks(tables,Atlas,Locations,Books);
        Stories.LoadReferences(tables,Books);
    }
}
