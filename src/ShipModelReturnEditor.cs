using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace SailingEra;

public partial class BridgeWindow
{
    private SaveEditor ShipModelReturnEditor(SlotRow row,long guid)
    {
        const string notice="從同槽備份回復最近一次換型前的船型與船名。會保留目前金幣。若出廠配置換型後另有改動，請先核對是否可回復。";
        var status=Note("正在比對換型前後的存檔與備份紀錄…",Dark);
        ShipModelReturn? plan=null;
        SavePlan Prepare()
        {
            if (plan==null) throw new InvalidDataException(status.Text);
            return new(status.Text,plan.Build,plan.Verify,CheckSource:plan.CheckSource);
        }
        var editor=new SaveEditor(this,row,"回復原船型",notice,Card(status),Prepare,canStage:false);
        editor.Loaded+=async (_,_)=>
        {
            editor.IsEnabled=false;
            try
            {
                if (DraftApplies(row)) throw new InvalidDataException("請先寫回或撤回本槽草稿。");
                var change=await Task.Run(()=>ShipModelReturn.Latest(row.Snapshot!,guid));
                status.Text=ReturnSummary(change);
                plan=change;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                status.Text=ex.Message;
            }
            finally { editor.IsEnabled=true; }
        };
        return editor;
    }

    private static string ReturnSummary(ShipModelReturn change)
    {
        var ship=change.From;
        var old=change.To;
        var plan=change.Layout;
        var text=new StringBuilder($"換型前備份　{change.BackupTime}\n船型　{ship.Type} → {old.Type}\n船名　{ship.Name} → {old.Name}\n");
        text.Append(change.FreshLayout ?
            $"\n回復原船的水手 {ship.Crew} → {old.Crew} 人、派任、艙室和裝備，保留目前金幣。" :
            $"\n保留水手 {ship.Crew} 人、原艙任職、船隻詞條與目前金幣。");
        text.Append($"\n艦隊總載量　{ship.Space.Total} → {old.Space.Total}　·　貨艙 {ship.Space.Goods} → {old.Space.Goods}　·　補給艙 {ship.Space.Total-ship.Space.Goods} → {old.Space.Total-old.Space.Goods}");
        if (ship.Space.Ratio!=old.Space.Ratio) text.Append($"\n貨艙分配比例　{ship.Space.Ratio:P2} → {old.Space.Ratio:P2}");
        AppendModelStats(text,ship,old);
        if (change.FreshLayout)
            return text.Append($"\n\n艙室　{ship.Cabins.Length} → {old.Cabins.Length}\n船裝槽　{ship.Gear.Length} → {old.Gear.Length}").ToString();
        text.Append("\n\n艙位調整");
        for (int i=0;i<plan.Rooms.Length;i++)
        {
            int source=plan.Rooms[i];
            var room=ship.Cabins[i];
            if (source<0) text.Append($"\n移除新增的第 {i+1} 艙　{room.Name}");
            else text.Append($"\n保留 {room.Name}　第 {i+1} 艙 → 第 {source+1} 艙");
        }
        text.Append("\n\n船裝調整");
        for (int i=0;i<plan.Gear.Length;i++)
        {
            int source=plan.Gear[i];
            var slot=ship.Gear[i];
            string label=$"{slot.Name}　{slot.Current.Name} #{slot.Id}";
            if (source<0) text.Append($"\n移除新增槽及原廠配置　{label}");
            else text.Append($"\n保留 {label}　第 {i+1} 格 → 第 {source+1} 格");
        }
        return text.ToString();
    }
}
