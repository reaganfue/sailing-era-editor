using System.IO;
using System.Linq;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private Button NotorietyButton(SaveFile file)
    {
        RegionalNotoriety[] records;
        string? issue = null;
        try { records = file.ReadNotoriety(); }
        catch (InvalidDataException ex) { records = []; issue = ex.Message; }
        string caption = issue != null ? "地區警戒未核對" : records.Length == 0 ? "無地區警戒紀錄" : "地區警戒";
        var button = ActionButton(caption, () =>
        {
            if (records.Length > 0) Edit(row => NotorietyEditor(row,records));
        });
        button.IsEnabled = records.Length > 0;
        button.ToolTip = issue ?? "僅移除所選地區的惡名紀錄，保留通緝任務、港口勢力和其他地區。";
        ToolTipService.SetShowOnDisabled(button,true);
        return button;
    }

    private SaveEditor NotorietyEditor(SlotRow row, RegionalNotoriety[] records)
    {
        var list = Menu("選擇警戒地區",records);
        var delta = Note("",Dark);
        string Description(RegionalNotoriety target)
        {
            string other = string.Join("、",records.Where(n => n != target));
            return $"{target.Label}　·　警戒值 {Number(target.Value)} → 移除紀錄\n" +
                (other.Length == 0 ? "移除後此槽沒有其他地區警戒紀錄。" : $"保留　{other}");
        }
        list.SelectionChanged += (_,_) => delta.Text = list.SelectedItem is RegionalNotoriety target ?
            Description(target) : "請選擇單一地區。";
        list.SelectedIndex = 0;
        const string note = "只移除這個地區的惡名紀錄，不扣罰金，保留通緝任務、港口勢力、商會與其他地區。交涉與警戒顯示仍須讀檔後確認。";
        SavePlan Prepare()
        {
            var target = list.SelectedItem as RegionalNotoriety ?? throw new InvalidDataException("請選擇要重設的地區。");
            return new($"{Description(target)}\n\n{note}",() => row.File!.WithNotorietyReset(target),
                bytes => row.File!.VerifyNotorietyReset(bytes,target));
        }
        return new(this,row,"重設地區警戒","依地區列出本槽已有的惡名。警戒值與航海圖上的星數分開計算。",
            Card(Stack(Line(list),Line(delta),Line(Note(note)))),Prepare,830,490);
    }
}
