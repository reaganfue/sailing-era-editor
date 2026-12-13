using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private async void OpenSlotCopy()
    {
        if (loading || selected is not { Snapshot:not null, File:not null } row) return;
        if (draft.Count>0)
        {
            Source.Text="請先寫回或撤回草稿，再複製存檔。";
            return;
        }
        var dialog=new SlotCopyDialog(this,row);
        dialog.ShowDialog();
        if (!dialog.RefreshNeeded) return;
        await ScanAsync(row.Snapshot.GameDataPath,dialog.Result?.Slot ?? row.Slot);
        if (dialog.Result is SlotSnapshot result && selected?.Snapshot?.Fingerprint!=result.Fingerprint)
            Source.Text="重掃時存檔又有變動，請核對所選槽位與備份。";
    }

    internal sealed class SlotCopyDialog : Window
    {
        private readonly BridgeWindow parent;
        private readonly SlotSnapshot source;
        private readonly ComboBox options=Menu("複製存檔操作",Array.Empty<SlotCopyPlan>());
        private readonly TextBlock description=Note("",Dark), status=Note("");
        private readonly Button back, apply;
        private SlotCopyPlan? reviewed;
        private bool busy;
        internal SlotSnapshot? Result { get; private set; }
        internal bool RefreshNeeded { get; private set; }

        internal SlotCopyDialog(BridgeWindow owner,SlotRow row)
        {
            Owner=parent=owner;
            source=row.Snapshot!;
            Title="複製存檔";
            Icon=owner.Icon;
            FontFamily=owner.FontFamily;
            FontSize=14;
            Background=owner.Background;
            Foreground=owner.Foreground;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            Width=Math.Min(SystemParameters.WorkArea.Width,820);
            Height=Math.Min(SystemParameters.WorkArea.Height,565);
            foreach (var type in new[] { typeof(Button),typeof(ComboBox),typeof(ComboBoxItem) })
                Resources[type]=owner.FindResource(type);
            var panel=new DockPanel { Margin=new Thickness(22,18,22,17) };
            var header=Split(LabelText(Title,21,Dark,true),Badge($"{row.Title}　·　{row.Name}"));
            DockPanel.SetDock(header,Dock.Top);
            panel.Children.Add(header);
            back=ActionButton("取消",()=>
            {
                if (reviewed==null || Result!=null) Close();
                else ShowForm();
            });
            apply=Primary("預覽變更",async ()=>await SubmitAsync());
            back.HorizontalAlignment=HorizontalAlignment.Right;
            var footer=Stack(status,Split(back,apply));
            status.Margin=new Thickness(0,8,0,8);
            DockPanel.SetDock(footer,Dock.Bottom);
            panel.Children.Add(footer);
            var form=Card(Stack(Line(options),Line(description),
                Note("撤回只適用於原封未動的複製槽。會先備份副本，再將它移到備份資料夾並還原共用索引。")));
            panel.Children.Add(new ScrollViewer { Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
                Margin=new Thickness(0,14,0,0) });
            Content=new Border { Background=Background,Child=panel };
            options.SelectionChanged+=(_,_)=>ShowForm();
            Closing+=(_,e)=>e.Cancel=busy;
            Loaded+=async (_,_)=>await InitializeAsync();
        }

        private void ShowForm()
        {
            reviewed=null;
            options.IsEnabled=true;
            back.Content="取消";
            apply.Content="預覽變更";
            apply.IsEnabled=options.SelectedItem!=null;
            description.Text=options.SelectedItem switch
            {
                SlotCopyPlan { Undo:true } p => $"來源存檔 {p.Source}　·　收回手動存檔 {p.Destination}\n" +
                    (p.Interrupted ? "偵測到已建立主檔、索引仍為空的中斷狀態。" : "已找到與本次複製相符的主檔與索引。"),
                SlotCopyPlan p => $"來源存檔 {p.Source}　→　空白手動存檔 {p.Destination}\n" +
                    "保留角色、金幣、船艦、遊戲時間及原存檔時間。來源主檔與所有舊檔不變。",
                _ => "沒有可用的手動空槽或能安全撤回的複製紀錄。"
            };
            status.Text="遊戲可保持開啟。請避開存檔與 Steam 同步，預覽與取消不會寫檔。";
            status.Foreground=Ink(Muted);
        }

        private async Task InitializeAsync()
        {
            busy=true;
            options.IsEnabled=apply.IsEnabled=false;
            status.Text="正在核對空白手動槽與複製紀錄…";
            try
            {
                var plans=await Task.Run(source.SlotCopyOptions);
                options.ItemsSource=plans;
                options.SelectedIndex=plans.Length==0 ? -1 : 0;
                ShowForm();
            }
            catch (Exception ex)
            {
                description.Text="未建立任何副本。";
                status.Text=ex.Message;
                status.Foreground=Ink("#A1411F");
            }
            finally { busy=false; }
        }

        private async Task SubmitAsync()
        {
            if (busy) return;
            if (Result!=null) { Close(); return; }
            if (options.SelectedItem is not SlotCopyPlan plan) return;
            busy=true;
            IsEnabled=false;
            try
            {
                if (parent.draft.Count>0) throw new IOException("已有草稿，請先寫回或撤回。");
                if (reviewed==null)
                {
                    var candidate=await Task.Run(()=>source.PreviewSlotCopy(plan));
                    var file=new SaveFile(candidate.Data,candidate.Slot);
                    var index=SlotIndex.Read(candidate.History,file);
                    string change=plan.Undo ? $"手動存檔 {plan.Destination}　複製主檔 → 移至備份並恢復空槽" :
                        $"存檔 {plan.Source} → 手動存檔 {plan.Destination}　空白 → 已登記";
                    description.Text=$"{change}\n{Game.Hero(file.Hero)}　等級 {file.Level}　·　{file.Date}　·　{PortName(file.Port)}\n" +
                        $"金幣 {file.Coins:N0}　·　存檔時間 {index.Saved}\n\n" +
                        $"只變更手動存檔 {plan.Destination} 的主檔及對應索引。來源與其餘槽位保留。\n" +
                        $"完成後請在遊戲的讀檔選單核對槽位。備份位置\n{source.CopyBackups}";
                    reviewed=plan;
                    options.IsEnabled=false;
                    back.Content="返回編輯";
                    apply.Content=plan.Undo ? "確認撤回" : "確認複製";
                    status.Text="請核對槽號與方向。確認後會重新檢查磁碟並先建立備份。";
                    return;
                }
                if (plan!=reviewed) throw new IOException("槽位選擇已變更，請重新預覽。");
                RefreshNeeded=true;
                Result=await Task.Run(()=>source.ApplySlotCopy(plan));
                description.Text=(plan.Undo ? $"已撤回複製，手動存檔 {plan.Destination} 已恢復空白。" :
                    $"已建立手動存檔 {plan.Destination}。可由「複製存檔」撤回未變更的副本。") +
                    $"\n\n已核對主檔與共用索引。\n備份位置\n{Result.BackupPath}";
                status.Text=$"按「完成」後會重新掃描並選取存檔 {Result.Slot}。";
                back.Visibility=Visibility.Collapsed;
                apply.Content="完成";
            }
            catch (Exception ex)
            {
                status.Text=ex.Message;
                status.Foreground=Ink("#A1411F");
                reviewed=null;
                apply.IsEnabled=false;
                back.Content="關閉";
            }
            finally { busy=false; IsEnabled=true; }
        }
    }
}
