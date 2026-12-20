using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;

namespace SailingEra;

public partial class BridgeWindow
{
    private void ComparePage(SaveFile file,SlotRow disk,bool staged)
    {
        PageBody.Children.Clear();
        Viewport.ScrollToTop();
        Add(Split(LabelText("存檔差異比較",23,Dark,true),ActionButton("返回世界總覽",()=>Navigate(11),true)));
        var source=staged ? selected!.Snapshot! : disk.Snapshot!;
        string mode=staged ? "草稿" : "已存進度";
        string Details(SaveFile f,string description,string hash)
        {
            string date;
            try { _=f.WorldClock(); date=f.Date; }
            catch (InvalidDataException) { date="日期未核對"; }
            return $"存檔 {f.Slot} · {Game.Hero(f.Hero)} #{f.Hero} · {date} · {description} · {hash[..12]}";
        }
        Add(Card(Stack(LabelText("基準",14,Teal,true),Note(Details(file,mode+
            (disk.Index==null ? " · 索引未核對，有限查閱" : ""),source.Fingerprint),Dark),
            Note(Path.Combine(source.GameDataPath,"PlayerData",file.Slot.ToString())))));
        var path=new TextBox { Height=38, VerticalContentAlignment=VerticalAlignment.Center, Padding=new Thickness(8,0,8,0) };
        AutomationProperties.SetName(path,"對照檔路徑");
        var output=new StackPanel();
        (string Hash,string Kind)? compared=null;
        var state=Note("","#97501B");
        void ResetComparison()
        {
            compared=null;
            output.Children.Clear();
            state.Text="";
        }
        path.TextChanged+=(_,_)=>ResetComparison();
        void Browse()
        {
            var picker=new OpenFileDialog { Title="選擇另一份主檔或 .old 舊檔",CheckFileExists=true,
                InitialDirectory=Path.Combine(source.GameDataPath,"PlayerData"),Filter="存檔與舊檔|*.*" };
            if (picker.ShowDialog(this)==true)
            {
                ResetComparison();
                path.Text=picker.FileName;
            }
        }
        void Compare()
        {
            if (state.Text.Length>0) return;
            if (compared==null) output.Children.Clear();
            try
            {
                void CheckBase()
                {
                    if (loading || Game.Build()!=Game.Supported || (staged && draftBase?.Fingerprint!=disk.Snapshot!.Fingerprint) ||
                        SlotSnapshot.Open(source.GameDataPath,file.Slot).Fingerprint!=disk.Snapshot!.Fingerprint)
                        throw new InvalidDataException("基準來源已變動，請重新整理後再比對。");
                }
                CheckBase();
                var right=WorldInput.Read(path.Text.Trim());
                var identity=(right.Fingerprint,right.Description);
                if (compared!=null)
                {
                    if (compared!=identity) throw new InvalidDataException("對照檔已變動，請重新選取。");
                    return;
                }
                var diff=WorldDiff.Compare(file,right.File,SocialName,worldSpoilers);
                CheckBase();
                var current=WorldInput.Read(right.PathName);
                if ((current.Fingerprint,current.Description)!=identity)
                    throw new InvalidDataException("對照檔已變動，請重選後再比對。");
                output.Children.Add(Note("對照　"+Details(right.File,right.Description,right.Fingerprint),Dark));
                if (file.Hero!=right.File.Hero)
                    output.Children.Add(Note("不同主角，只比較共通欄位。個人路線及進度不可互推。","#97501B"));
                string summary=diff.Regions.Length==0 ? "同一份主檔內容（解壓後）" : $"已辨識差異 {diff.Changes.Length} 項";
                var rows=Stack(LabelText(summary,17,Dark,true));
                foreach (var problem in diff.Unavailable) rows.Children.Add(Note(problem,"#97501B"));
                if (diff.Changes.Length>0) rows.Children.Add(Note(string.Join("\n",diff.Changes),Dark));
                if (diff.Regions.Length>0)
                {
                    rows.Children.Add(Note("以下為解壓後不同的區段，包含上列欄位及未解析資料。數量不代表事件數。"));
                    rows.Children.Add(Note(string.Join("\n",diff.Regions)));
                }
                output.Children.Add(Card(rows));
                compared=identity;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or ArgumentException or NotSupportedException or OverflowException)
            {
                if (compared!=null)
                {
                    state.Text=$"上次結果已過期，僅供查看。{ex.Message} 請重選對照檔或重新整理基準。";
                    return;
                }
                output.Children.Clear();
                output.Children.Add(Card(Note("無法比較。"+ex.Message,"#97501B")));
            }
        }
        Add(Stack(Note("對照檔　·　選擇 PlayerData 下的槽號檔或 .old 舊檔"),
            Split(path,Split(ActionButton("選擇檔案",Browse),Primary("開始比較",Compare))),
            Note($"本機 Build {Game.Supported}　·　比較人物、任務與目標、追蹤、線索、日期、港口、物品與探索紀錄。存檔原版本、DLC 與模組未確認。"),
            Note("差異不能推斷因果。此頁唯讀，對照檔不會接管所選槽位。再次按「開始比較」可核對來源是否變動。"),state));
        Add(output);
    }
}
