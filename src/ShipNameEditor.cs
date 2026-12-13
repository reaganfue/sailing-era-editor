using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private static string ShipNameAction(ShipType type,bool flagship) =>
        type.HasFixedName ? "同步船型名稱" : flagship ? "修改旗艦名稱" : "修改船名";

    private static void ConfigureShipName(Button button,ShipType type,string original,bool flagship)
    {
        button.Content=ShipNameAction(type,flagship);
        button.IsEnabled=!type.HasFixedName || original!=type.Name;
        button.ToolTip=type.HasFixedName
            ? $"{type.Category}不可手動改名。" + (button.IsEnabled ? $"僅可同步為「{type.Name}」。" : "目前已是船型名稱。")
            : "只修改選定船隻的名稱，保留船型。";
        ToolTipService.SetShowOnDisabled(button,true);
    }

    private SaveEditor ShipNameEditor(SlotRow row,long guid,string original,ShipType type,string location,bool flagship=false)
    {
        var file=row.File!;
        string target=$"{location}　·　原船型 {type.Name}　#{type.Id}　·　識別碼 {guid}";
        var model=Note(target,Dark);
        model.ToolTip=type.Tip;
        const string scope="只修改此船的名稱，保留船型、船裝、艙室和所在位置。請在讀檔後確認船名，需要復原時可從備份還原整槽。";
        string title=ShipNameAction(type,flagship);
        if (type.HasFixedName)
        {
            string change=$"船名　{original} → {type.Name}";
            return new(this,row,title,$"{type.Category}的名稱固定，只能同步為本船型名稱。",
                Card(Stack(model,Line(LabelText(change,16,Teal,true)),Note(scope))),
                ()=>new($"{target}\n\n{change}\n\n{scope}",()=>file.WithShipModelName(guid),
                    bytes=>file.VerifyShipModelName(bytes,guid)),810,490);
        }
        var name=new TextBox { Text=original,Height=34,Padding=new Thickness(6,0,6,0),
            VerticalContentAlignment=VerticalAlignment.Center };
        AutomationProperties.SetName(name,"船名");
        var length=Note("");
        void UpdateLength()=>length.Text=$"船名 {Encoding.UTF8.GetByteCount(name.Text)} / {SaveFile.ShipNameByteLimit} 個 UTF-8 位元組（工具支援範圍）";
        name.TextChanged+=(_,_)=>UpdateLength();
        UpdateLength();
        var form=Card(Stack(model,Line(Note($"原船名　{original}",Dark)),
            Line(Split(LabelText("新船名"),name,18)),Line(length),Note(scope)));
        SavePlan Prepare()
        {
            string value=name.Text;
            file.ValidateShipName(guid,value);
            return new($"{target}\n\n船名　{original} → {value}\n\n{scope}",
                ()=>file.WithShipName(guid,value),bytes=>file.VerifyShipName(bytes,guid,value));
        }
        return new(this,row,title,"依識別碼區分同名船。改名前請核對船型及所屬位置。",form,Prepare,810,510);
    }
}
