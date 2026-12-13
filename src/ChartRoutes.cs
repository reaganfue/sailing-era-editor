using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

// Build 12609440。PrefabLane.isPlayer、lineMap → Item.type 13，allPort 是涵蓋地點，不是航行順序。
// 圖鑑與實物使用不同的編號，#56–61 的對應不可用固定差值推算。
internal sealed record ChartRoute(int Id,int Item,string Name,int[] Ports);

internal static class ChartRoutes
{
    internal static readonly ChartRoute[] All =
    [
        new(1,130001,"波羅的海航線圖",[110,119,120,121,117]),
        new(2,130002,"北海貿易航線圖",[103,101,113,116,104,105,114,111,115]),
        new(3,130003,"英吉利海峽航線圖",[109,108,102,112,154,107,101]),
        new(4,130004,"漢薩同盟航線圖",[117,118,115,111,114]),
        new(5,130005,"葡萄牙近海航線圖",[109,122,129,130,132,141,126]),
        new(6,130006,"西班牙近海航線圖",[126,141,123,124,125,135,127]),
        new(7,130007,"利古里亞海航線圖",[134,127,133,136]),
        new(8,130008,"第勒尼安海航線圖",[137,244,135,139,136]),
        new(9,130009,"愛奧尼亞海航線圖",[147,139,140,153]),
        new(10,130010,"亞得里亞海航線圖",[142,144,143,147,146]),
        new(11,130011,"東地中海航線圖",[153,146,190,151,150,251,148,149,145]),
        new(12,130012,"黑海航線圖",[145,253]),
        new(13,130013,"鳶尾新月航線圖",[145,148,251,146,153,140,139,133]),
        new(14,130014,"北非貿易航線圖",[152,146,153,148,140,139,138,141,132]),
        new(15,130015,"非洲西北部航線圖",[157,155,156,159,158]),
        new(16,130016,"幾內亞灣航線圖",[158,161,160,162,163]),
        new(17,130017,"迪亞士開拓航線圖",[129,130,131,128,158,164]),
        new(18,130018,"新大陸開拓航線圖",[129,131,223]),
        new(19,130019,"新大陸開拓航線圖",[126,225,236,235]),
        new(20,130020,"新大陸開拓航線圖",[126,237,225,224]),
        new(21,130021,"北大西洋貿易航線圖",[158,156,225,102,129,126,128,157]),
        new(22,130022,"非洲東部航線圖",[169,168,166,165,167,170,172,171,183]),
        new(23,130023,"達伽馬開拓航線圖",[164,166,165,167,172,171,176,183,182]),
        new(24,130024,"阿拉伯海航線圖",[180,174,173,181,176]),
        new(25,130025,"紅海航線圖",[175,179,177,178]),
        new(26,130026,"印度近海航線圖",[181,182,183,184,185,186,187]),
        new(27,130027,"印度洋走私航線圖",[175,176,183,181,173]),
        new(28,130028,"孟加拉灣航線圖",[186,187,188,189,191,192,185]),
        new(29,130029,"爪哇海貿易航線圖",[195,193,194,210,209,201,202]),
        new(30,130030,"蘇拉威西海貿易航線圖",[208,206,205]),
        new(31,130031,"班達海貿易航線圖",[202,204,207,203,205]),
        new(32,130032,"暹羅灣貿易航線圖",[196,197,198,195]),
        new(33,130033,"南海貿易航線圖",[213,208,200,199,196,198]),
        new(34,130034,"東印度貿易航線圖",[189,192,195,210,204,203,205,208]),
        new(35,130035,"大明近海航線圖",[213,252,222,221,212,211,214]),
        new(36,130036,"日本近海航線圖",[217,215,216,214,220,218]),
        new(37,130037,"東亞貿易航線圖",[211,219,216,212,214,221,252]),
        new(38,130038,"安地列斯航線圖",[236,231,237,225,226,224,223]),
        new(39,130039,"墨西哥灣航線圖",[227,228,237,229]),
        new(40,130040,"加勒比海航線圖",[233,232,235,230,229,236]),
        new(41,130041,"美洲東岸航線圖",[233,234,245,246,247,248]),
        new(42,130042,"美洲西岸航線圖",[249,250,238,239,240,241,242,243]),
        new(43,130043,"白銀航線圖",[238,241,243,208]),
        new(44,130044,"殘缺的金鹿航線圖",[248,266,249,250,238]),
        new(45,130045,"編織航海圖",[207,256,258,259,239]),
        new(46,130046,"葡萄牙近海測繪圖",[129,141,130]),
        new(47,130047,"非洲測繪航線圖",[139,141,155,164,167,176]),
        new(48,130048,"新歐印航線",[129,155,164,166,167,172,182]),
        new(49,130049,"朱印船航線圖",[217,215,214,208]),
        new(50,130050,"馬尼拉航線",[252,208,198]),
        new(51,130051,"鄭和航線圖之一",[252,198,197,194,195]),
        new(52,130052,"鄭和航線圖之二",[195,192,189,185,183]),
        new(53,130053,"鄭和航線圖之三",[175,183,181,173,174]),
        new(54,130054,"鄭和航線圖之四",[177,175,171,172]),
        new(55,130055,"琉球古海道圖",[252,214]),
        new(56,12007,"近海航線圖",[117,104]),
        new(57,12039,"商人的航線圖",[267,103]),
        new(58,12040,"喬伊絲的航線圖",[267,116]),
        new(59,12041,"喬伊絲的航線圖",[267,130]),
        new(60,12042,"喬伊絲的航線圖",[267,226]),
        new(61,130056,"古那霸航線圖",[212,214]),
    ];

    internal static ChartRoute Find(int id) => All.SingleOrDefault(r=>r.Id==id)
        ?? throw new InvalidDataException("此航線沒有已核對的航路圖。");
}

internal sealed record ChartStock(HashSet<int> Held,HashSet<int> Gained,int Free)
{
    internal string Restriction(int item) =>
        Held.Contains(item) ? "背包已持有這張唯一航路圖。" :
        Gained.Contains(item) ? "已取得過這張圖，無法判定是否已使用或交付。" :
        Free==0 ? "背包已滿。" : "";
}

internal sealed partial class SaveFile
{
    internal ChartStock ReadChartStock()
    {
        var stock=EquipmentInventory();
        var ids=ChartRoutes.All.Select(r=>r.Item).ToHashSet();
        var held=new HashSet<int>();
        foreach (var entry in stock.Bag.Where(e=>ids.Contains(e.Id)))
            Require(entry.Count==1 && held.Add(entry.Id),"背包內的航路圖數量或唯一性異常。");
        Require(stock.Items.All(e=>!ids.Contains(e.Item.Id)),"航路圖出現在船員裝備欄。");
        return new(held,ReadGainedItems().Where(ids.Contains).ToHashSet(),stock.Capacity-stock.Bag.Length);
    }

    // #3.old → #3 取得東亞貿易航線圖時，新增背包項目和取得紀錄，兩邊的圖鑑與航線均已齊全。
    // 僅加入尚未取得的唯一實物。由遊戲處理使用時的消耗、航線與圖鑑邏輯。
    private void WriteChartItem(InventoryWriter writer,int routeId)
    {
        int item=ChartRoutes.Find(routeId).Item;
        string reason=ReadChartStock().Restriction(item);
        Require(reason.Length==0,reason);
        var bag=EquipmentInventory();
        Require(bag.Bag.Length>0,"缺少可核對的物品識別碼。");
        long guid=NextItemGuid(bag.Bag.Max(b=>b.Guid),1);
        var rows=TableVector(bag.BagField,bag.Capacity).ToArray();
        int pointer=writer.Vector(bag.BagField,rows.Length+1);
        foreach (int row in rows)
        {
            writer.Point(pointer,writer.CopyItem(raw,row));
            pointer+=4;
        }
        writer.Point(pointer,writer.Item(item,1,guid));
        MarkGainedItem(writer,item);
    }

    private void VerifyChartItem(SaveFile after,int routeId)
    {
        int item=ChartRoutes.Find(routeId).Item;
        var before=EquipmentInventory();
        var stock=after.EquipmentInventory();
        Require(stock.Capacity==before.Capacity && stock.Items.SequenceEqual(before.Items) &&
            stock.Bag.Length==before.Bag.Length+1 && stock.Bag.Take(before.Bag.Length).SequenceEqual(before.Bag) &&
            stock.Bag[^1].Id==item && after.ReadChartStock().Held.Contains(item) &&
            after.ReadGainedItems().SequenceEqual(ReadGainedItems().Append(item)),
            "航路圖實物、其他物品或取得紀錄回讀不符。");
    }
}
