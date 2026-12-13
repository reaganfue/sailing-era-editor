using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed partial class SaveFile
{
    internal static string MaterialCategory(int id) => id switch
    {
        >=100000 and <=100004 => "龍骨",
        >=100005 and <=100009 => "桅桿",
        >=100010 and <=100014 => "帆布",
        >=100015 and <=100019 => "板材",
        >=100020 and <=100038 => "輔助材料",
        >=100039 and <=100041 => "非交易船材",
        _ => ""
    };

    // Build 12609440 的 Item.type 10。僅開放可交易、非唯一、可丟棄且背包有逐件實例的 31 種。
    // 取得紀錄可能是消耗後的歷史，單有該紀錄不足以證明可安全建立背包實例。
    private string MaterialLock(int id)
    {
        if (id is >=100039 and <=100041) return "這是不可交易的特殊船材，僅供查閱。";
        if (id is not (>=100000 and <=100008 or 100010 or 100012 or >=100014 and <=100022 or
            >=100024 and <=100029 or 100033 or >=100035 and <=100038))
            return "尚未核對這種船材的背包實例，僅供查閱。";

        var root=Table(Pointer(12),54);
        var tasks=Table(Pointer(root[11]),8,9);
        if (Int(Pointer(tasks[6]))!=0 || Int(Pointer(tasks[7]))!=0)
            return "此存檔有未核對的任務物品紀錄，暫停調整船材。";
        // 動態目標的 Param1 可直接指向物品，與 DicTaskItem 分開儲存。
        foreach (int row in TableVector(tasks[4],4096))
        {
            var objective=Table(row,9);
            if (OptionalInt(row,objective,7)==id || OptionalInt(row,objective,8)==id)
                return "動態任務目標引用這種船材，僅供查閱。";
        }
        // FBGuild.ListDoingTask 的獎勵、交換、分類及額外條件各有鍵值配對。
        var guild=Table(Pointer(root[37]),5);
        foreach (int row in TableVector(guild[3],4096))
        {
            var task=Table(row,22);
            foreach (int index in new[]{6,8,10,20})
            {
                int keys=Pointer(task[index]), values=Pointer(task[index+1]);
                int count=Int(keys);
                Require(count is >=0 and <=4096 && count==Int(values) &&
                    values>=row+Size(row) && values+4+4*count<=keys && keys+4+4*count<=Pointer(root[36]),
                    "行會委託物品清單不符。");
                for (int i=0;i<count;i++)
                    if (Int(keys+4+4*i)==id) return "已接行會委託引用這種船材，僅供查閱。";
            }
        }

        // 無訂單的造船廠仍可有自然造船線、待售船和上次速度。另查訂單及三個材料向量。
        var yards=new HashSet<int>();
        foreach (var place in PortRows())
        {
            var port=Table(place.Row,18);
            if (port[5]==0) continue;
            int build=Pointer(port[5]), end=Pointer(port[4]), portId=place.Port.Id;
            var fields=Table(build,15);
            Require(yards.Add(portId) && WorldPorts.Locations.TryGetValue(portId,out var location) &&
                location.Kind==1 && location.Facilities.Contains(6) && build>=place.Row+Size(place.Row) &&
                build<=end-Size(build) && end<place.End && Scalar(build,fields[0])==portId,
                "造船廠與港口紀錄不符。");
            if (OptionalInt(build,fields,2) is not (null or -1) || fields[1]!=0 || fields[3]!=0 ||
                fields[4]!=0 || fields[5]!=0 || fields[6]!=0 || fields[8]!=0 ||
                Int(Pointer(fields[9]))!=0 || Int(Pointer(fields[10]))!=0 || Int(Pointer(fields[14]))!=0)
                return $"{WorldPorts.Name(portId)}有造船訂單或材料紀錄，暫停調整船材。";
            int cargo=Pointer(fields[9]), aux=Pointer(fields[10]), items=Pointer(fields[14]);
            Require(items==build+Size(build) && items+4==Pointer(fields[13]) && Pointer(fields[12])>items &&
                Pointer(fields[12])<aux && aux+4==cargo && cargo+4==Pointer(fields[7]) && cargo+4<end,
                "造船廠材料清單位置不符。");
        }
        // 15 份同版存檔皆為 42 處。設施表另含 #267，本局未見其造船紀錄。
        return yards.Count==42 ? "" : "此存檔的造船廠清單未核對，暫停調整船材。";
    }
}
