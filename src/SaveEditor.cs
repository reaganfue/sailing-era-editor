using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace SailingEra;

public partial class BridgeWindow
{
    private static Button Primary(string title, Action click)
    {
        var button = ActionButton(title, click);
        button.Background = button.BorderBrush = Ink(Teal);
        button.Foreground = Brushes.White;
        button.FontWeight = FontWeights.SemiBold;
        return button;
    }

    private static TextBlock Note(string text, string color = Muted)
    {
        var note = LabelText(text, 13, color);
        note.TextWrapping = TextWrapping.Wrap;
        note.LineHeight = 21;
        return note;
    }

    private async void Edit(Func<SlotRow,SaveEditor> create)
    {
        if (loading || selected is not { File: not null, Snapshot: not null } row) return;
        try
        {
            var dialog = create(row);
            dialog.ShowDialog();
            if (!dialog.RefreshNeeded) return;
            await ScanAsync(row.Snapshot.GameDataPath, row.Slot);
            if (dialog.Result != null && selected?.Snapshot?.Fingerprint != dialog.Result.Fingerprint)
                Source.Text = "重新掃描時存檔已變動，請重新核對所選槽位與備份。";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "無法開啟編輯器", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal sealed record SavePlan(string Summary, Func<byte[]> Build, Action<byte[]> Verify);

    // 預覽固定對象與整份候選主檔。確認期間不再從下拉選單或輸入框取得值。
    internal sealed class SaveEditor : Window
    {
        private readonly SlotRow row;
        private readonly SlotSnapshot source;
        private readonly string backupRoot;
        private readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly FrameworkElement form;
        private readonly Func<SavePlan> prepare;
        private readonly Button restore, back, apply;
        private readonly TextBlock status = Note("");
        private bool busy;
        private byte[]? candidate;
        private string? restoring;
        private string summary = "";
        internal bool RefreshNeeded { get; private set; }
        internal SlotSnapshot? Result { get; private set; }

        internal SaveEditor(BridgeWindow parent, SlotRow row, string title, string hint, FrameworkElement form,
            Func<SavePlan> prepare, double width = 940, double height = 750)
        {
            Owner = parent;
            this.row = row;
            this.form = form;
            this.prepare = prepare;
            source = row.Snapshot!;
            backupRoot = Game.Same(source.GameDataPath, Game.Local) ? Game.Backups :
                Path.Combine(Path.GetDirectoryName(source.GameDataPath) ?? Game.Backups, "Backups");
            Title = title;
            Icon = parent.Icon;
            Background = parent.Background;
            Foreground = parent.Foreground;
            FontFamily = parent.FontFamily;
            FontSize = 14;
            UseLayoutRounding = true;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Width = Math.Min(width, SystemParameters.WorkArea.Width);
            Height = Math.Min(height, SystemParameters.WorkArea.Height);
            MinWidth = Math.Min(Width, 810);
            MinHeight = Math.Min(Height, 490);
            foreach (var type in new[] { typeof(Button), typeof(ComboBox), typeof(ComboBoxItem) })
                Resources[type] = parent.FindResource(type);
            var layout = new DockPanel { Margin = new Thickness(22,18,22,17) };
            var header = Stack(Split(LabelText(title, 21, Dark, true), Badge($"{row.Title}   ·   {row.Name}")),
                LabelText(hint, 13, Muted, false, new Thickness(0,6,0,0)));
            header.Margin = new Thickness(0,0,0,15);
            DockPanel.SetDock(header, Dock.Top);
            layout.Children.Add(header);
            restore = ActionButton("從備份還原整槽", PickBackup, true);
            restore.ToolTip = backupRoot;
            back = ActionButton("取消", () => { if (candidate == null) Close(); else ShowForm(); });
            apply = Primary("預覽變更", async () =>
            {
                if (Result != null) Close();
                else if (candidate != null) await WriteAsync();
                else await PreviewAsync();
            });
            var footer = Stack(status, Split(restore, Split(back, apply, gap: 10)));
            status.Margin = new Thickness(0,9,0,9);
            restore.HorizontalAlignment = HorizontalAlignment.Left;
            DockPanel.SetDock(footer, Dock.Bottom);
            layout.Children.Add(footer);
            layout.Children.Add(scroll);
            Content = new Border { Background = Background, Child = layout };
            Closing += (_, e) => e.Cancel = busy;
            ShowForm();
        }

        private void ShowForm()
        {
            candidate = null;
            restoring = null;
            scroll.Content = form;
            apply.Content = "預覽變更";
            back.Content = "取消";
            restore.Visibility = Visibility.Visible;
            Report(row.Index == null ? row.Error ?? "存檔索引不符，無法寫入。" :
                Game.ReadOnlyReason(source.GameDataPath) ?? "離線編輯　·　確認後先備份再寫回，請先退出遊戲並等候 Steam 同步完成。");
            apply.IsEnabled = restore.IsEnabled = row.Index != null && Game.ReadOnlyReason(source.GameDataPath) == null;
        }

        private void Report(string text, bool error = false)
        {
            status.Text = text;
            status.Foreground = Ink(error ? "#A1411F" : Muted);
        }

        internal void DraftChanged()
        {
            if (!busy && candidate == null && apply.IsEnabled)
                Report("草稿尚未寫入。請預覽數值與連動變更，確認前先退出遊戲並等候 Steam 同步完成。");
        }

        private void CheckTarget()
        {
            if (Game.Build() != Game.Supported) throw new IOException($"未核對到 Steam Build {Game.Supported}，已停止寫入。");
            if (Game.ReadOnlyReason(source.GameDataPath) is string cause) throw new IOException(cause);
            if (Game.Same(source.GameDataPath, Game.Local) && Game.IsRunning())
                throw new IOException("請先離開《風帆紀元》並等候 Steam 同步完成。草稿已保留。");
            if (row.Index == null || source.Fingerprint != SlotSnapshot.Open(source.GameDataPath, source.Slot).Fingerprint)
                throw new IOException("存檔或共用索引已有更新。未覆寫檔案，草稿已保留。請記下變更，關閉此視窗後重新核對。");
        }

        private async void PickBackup()
        {
            var picker = new OpenFolderDialog { Title = "選擇要還原的備份資料夾（含 manifest.json）" };
            if (Directory.Exists(backupRoot)) picker.InitialDirectory = backupRoot;
            if (picker.ShowDialog(this) == true) await PreviewAsync(picker.FolderName);
        }

        internal async Task PreviewAsync(string? backup = null)
        {
            if (busy || candidate != null || Result != null) return;
            try
            {
                busy = true;
                IsEnabled = false;
                Report("正在核對存檔與預覽…");
                var plan = backup == null ? prepare() : null;
                byte[] bytes = await Task.Run(() =>
                {
                    CheckTarget();
                    if (plan != null)
                    {
                        var edited = plan.Build();
                        plan.Verify(edited);
                        return edited;
                    }
                    return source.PreviewRestore(backup!).Data;
                });
                if (bytes.AsSpan().SequenceEqual(source.Data)) { Report("與目前存檔相同，不需寫入或備份。"); return; }
                SlotIndex.Read(source.History, new SaveFile(bytes, source.Slot));
                summary = plan?.Summary ?? $"將還原這個槽位的完整主檔，包含金幣、角色、物品與船艦。未寫入的草稿會捨棄。\n\n來源備份\n{backup}";
                restoring = backup;
                candidate = bytes;
                string path = Path.Combine(source.GameDataPath, "PlayerData", source.Slot.ToString());
                var changes = Note(summary, Dark);
                changes.FontSize = 15;
                changes.LineHeight = 25;
                scroll.Content = Stack(Card(changes), Card(Note($"寫入位置\n{path}\n\n備份位置\n{backupRoot}\n\n只替換所選槽位的主檔。下次在遊戲讀取此槽時生效，實際效果仍需在遊戲確認。可用「從備份還原整槽」復原。")));
                scroll.ScrollToTop();
                restore.Visibility = Visibility.Collapsed;
                back.Content = "返回編輯";
                apply.Content = backup == null ? "確認寫回" : "確認還原整槽";
                Report("請核對對象與變更。確認前不會寫入任何檔案。");
            }
            catch (Exception ex) { Report(ex.Message, true); }
            finally { busy = false; IsEnabled = true; }
        }

        private async Task WriteAsync()
        {
            if (busy || candidate is not byte[] expected || Result != null) return;
            try
            {
                RefreshNeeded = busy = true;
                IsEnabled = false;
                Report("正在備份、寫入並重新讀取…");
                Result = await Task.Run(() =>
                {
                    CheckTarget();
                    void Validate(byte[] actual)
                    {
                        if (!actual.AsSpan().SequenceEqual(expected))
                            throw new IOException("主檔與預覽內容不同，請重新核對存檔。");
                    }
                    return restoring == null ? source.Commit(expected, backupRoot, Validate)
                        : source.Restore(restoring, backupRoot, Validate);
                });
                var backupPath = Result.BackupPath;
                var path = new TextBox { Text = backupPath ?? "磁碟已是預期內容，未另建備份。", IsReadOnly = true,
                    TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8), BorderBrush = Ink("#C9D9DE") };
                var success = LabelText(restoring == null ? "已寫回並讀回核對" : "已還原並讀回核對", 18, Teal, true);
                scroll.Content = Stack(Card(Stack(success, Note("請在遊戲重新讀取這個槽位。下方為寫入前的備份位置。"), path)), Card(Note(summary, Dark)));
                scroll.ScrollToTop();
                back.Visibility = Visibility.Collapsed;
                apply.Content = "完成";
                Report($"存檔 {row.Slot} 的主檔與預覽內容逐位元組相同。");
            }
            catch (Exception ex) { Report(ex.Message, true); }
            finally { busy = false; IsEnabled = true; }
        }
    }
}
