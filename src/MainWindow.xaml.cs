using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;

namespace SailingEra;

public partial class MainWindow : Window
{
    private readonly string localFolder;
    private readonly string localBackupRoot;
    private readonly Func<string, string, MessageBoxButton, MessageBoxImage, MessageBoxResult>? dialog;
    private string folder;
    private string? build;
    private SlotRow? current;
    private bool busy, switching;
    private string? lastBackup;
    private string? reason;
    private bool Local => Game.Same(folder, localFolder);
    private bool Dirty => current?.File is SaveFile file &&
        (!Game.TryTarget(Amount.Text, out long value) || value != file.Coins) && Amount.IsEnabled;
    private string BackupRoot => Local ? localBackupRoot :
        Path.Combine(Path.GetDirectoryName(folder) ?? Game.Backups, "Backups");
    private static readonly Brush Warning = new SolidColorBrush(Color.FromRgb(161, 65, 31));

    public MainWindow() : this(true) { }

    internal MainWindow(bool autoLoad, string? localFolder = null, string? localBackupRoot = null,
        Func<string, string, MessageBoxButton, MessageBoxImage, MessageBoxResult>? dialog = null)
    {
        this.localFolder = localFolder ?? Game.Local;
        this.localBackupRoot = localBackupRoot ?? Game.Backups;
        this.dialog = dialog;
        folder = this.localFolder;
        InitializeComponent();
        Icon = (ImageSource)FindResource("Sail");
        if (autoLoad)
        {
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Loaded += async (_, _) =>
            {
                string[] args = Environment.GetCommandLineArgs();
                try
                {
                    await LoadFolder(args.Length > 1 ? Game.Resolve(args[1]) : this.localFolder);
                }
                catch (Exception ex)
                {
                    await LoadFolder(this.localFolder);
                    Error(ex);
                }
            };
        }
        Closing += (_, e) => e.Cancel = busy || !MayDiscard();
    }

    private MessageBoxResult ShowMessage(string text, string title, MessageBoxButton buttons, MessageBoxImage image)
    {
        if (dialog != null) return dialog(text, title, buttons, image);
        var defaultChoice = buttons == MessageBoxButton.YesNo ? MessageBoxResult.No : MessageBoxResult.OK;
        return MessageBox.Show(this, text, title, buttons, image, defaultChoice);
    }

    private bool Confirm(string text, string title) =>
        ShowMessage(text, title, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private bool MayDiscard() => !Dirty || Confirm($"{current!.Title} 的目標金額尚未寫入。要捨棄這份草稿嗎？", "捨棄未儲存的修改");

    private void Report(string text, bool warning = false)
    {
        Status.Text = text;
        Status.Foreground = warning ? Warning : (Brush)FindResource("Muted");
        FolderButton.IsEnabled = Directory.Exists(BackupRoot);
        FolderButton.ToolTip = BackupRoot;
    }

    private void Error(Exception ex)
    {
        Report(ex.Message, true);
        ShowMessage(ex.Message, "操作未能完成", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void SetBusy(bool value)
    {
        busy = value;
        Shell.IsEnabled = !value;
        Mouse.OverrideCursor = value ? Cursors.Wait : null;
    }

    internal async Task LoadFolder(string path, int? slot = null)
    {
        SetBusy(true);
        try
        {
            Report("正在讀取存檔與核對索引…");
            var rows = await Task.Run(() => SlotRow.Scan(path));
            build = Game.Build();
            VersionText.Text = build == Game.Supported ? $"Steam  ·  1.3.0  ·  Build {build}" :
                build == null ? "未確認安裝版本  ·  唯讀" : $"Build {build}  ·  唯讀";
            if (!Game.Same(path, folder)) lastBackup = null;
            folder = path;
            SourceText.Text = Local ? "本機存檔  /  Steam" : "自選資料夾  /  GameData";
            PathText.Text = folder;
            CountText.Text = $"{rows.Count} 個存檔";
            var preferred = rows.FirstOrDefault(r => r.Slot == slot) ??
                rows.FirstOrDefault(r => r.Error == null && r.Index?.Automatic == false) ??
                rows.FirstOrDefault(r => r.Error == null) ?? rows.FirstOrDefault();
            switching = true;
            Slots.ItemsSource = rows;
            Slots.SelectedItem = preferred;
            switching = false;
            if (preferred != null) Slots.ScrollIntoView(preferred);
            Display(preferred);
        }
        catch (Exception ex) { Error(ex); }
        finally { switching = false; SetBusy(false); }
    }

    private void SelectSlot(object sender, SelectionChangedEventArgs e)
    {
        if (switching || busy) return;
        if (!MayDiscard())
        {
            switching = true;
            Slots.SelectedItem = current;
            switching = false;
            return;
        }
        lastBackup = null;
        Display(Slots.SelectedItem as SlotRow);
    }

    private void Display(SlotRow? row)
    {
        current = row;
        if (row?.File is not SaveFile file)
        {
            Editor.Visibility = Visibility.Collapsed;
            EmptyPanel.Visibility = Visibility.Visible;
            EmptyTitle.Text = row == null ? "找不到存檔" : $"存檔 {row.Slot} 無法讀取";
            EmptyHint.Text = row == null ? "選擇「選擇資料夾」，開啟 GameData 或 PlayerData。也可以先在遊戲內建立一個手動存檔。" : row.Error;
            Report("尚未寫入任何資料。", row != null);
            return;
        }
        Editor.Visibility = Visibility.Visible;
        EmptyPanel.Visibility = Visibility.Collapsed;
        SlotTitle.Text = $"{row.Title}    /    PlayerData\\{row.Slot}";
        HeroName.Text = row.Name;
        Journey.Text = $"等級 {file.Level}    ·    {Game.Port(file.Port)}    ·    {file.Date}";
        SavedAt.Text = row.Index?.Saved ?? "索引無法核對";
        PlayTime.Text = row.Index == null ? "" : $"遊玩 {row.Index.Minutes / 60} 小時 {row.Index.Minutes % 60} 分鐘";
        Before.Text = Game.Number(file.Coins);
        reason = row.Error ?? Game.ReadOnlyReason(folder) ?? (build == Game.Supported ? null :
            $"無法確認支援的 Steam Build {Game.Supported}。");
        CommitButton.Content = Local ? "儲存到遊戲存檔" : "儲存到這份存檔";
        Scope.Text = Local
            ? $"儲存目標為遊戲的{row.Title}。修改器會先備份，儲存後請在遊戲重新讀取此槽。"
            : $"儲存目標為目前資料夾的{row.Title}。要修改遊戲進度，請在上方切換「本機存檔」。";
        if (row.Index?.Automatic == true) Scope.Text += " 自動存檔可能被遊戲覆蓋。";
        Amount.IsEnabled = RestoreButton.IsEnabled = reason == null;
        Amount.Text = Game.Number(file.Coins);
        Preview();
        Report(reason != null ? "唯讀。" + reason : "輸入金額後，用右下角的儲存按鈕寫入所選槽位。", reason != null);
    }

    private void UpdatePreview(object sender, TextChangedEventArgs e) => Preview();
    private void Preview()
    {
        if (current?.File is not SaveFile file) return;
        bool valid = Game.TryTarget(Amount.Text, out long value);
        bool changed = valid && value != file.Coins;
        CommitButton.IsEnabled = ExportButton.IsEnabled = reason == null && changed;
        After.Text = valid ? Game.Number(value) : "—";
        Difference.Text = "預覽金額";
        if (reason == null && changed)
        {
            long delta = value - file.Coins;
            Difference.Text += $"    {(delta > 0 ? "+" : "−")}{Game.Number(Math.Abs(delta))}";
        }
        DraftState.Text = reason != null ? "唯讀" : !valid ? "請修正輸入" : changed ? "草稿 · 尚未儲存" : "尚無變更";
        Help.Text = reason ?? (!valid ? "請輸入 1 至 999,999,999 的整數，例如 1,000,000。" :
            "這項操作調整所選槽位的持有金幣。");
        Help.Foreground = valid && reason == null ? (Brush)FindResource("Muted") : Warning;
    }

    private void Add(object sender, RoutedEventArgs e)
    {
        if (reason != null || !Game.TryTarget(Amount.Text, out long value)) return;
        long next = value + int.Parse((string)((Button)sender).Tag, CultureInfo.InvariantCulture);
        if (next > SaveFile.Maximum)
        {
            Help.Text = "加總超過 999,999,999，已保留原輸入。";
            Help.Foreground = Warning;
            return;
        }
        Amount.Text = Game.Number(next);
    }

    private void ResetDraft(object sender, RoutedEventArgs e)
    {
        if (current?.File is SaveFile file) Amount.Text = Game.Number(file.Coins);
        Preview();
    }

    private async void GoLocal(object sender, RoutedEventArgs e)
    {
        if (MayDiscard()) await LoadFolder(localFolder, Local ? current?.Slot : null);
    }

    private async void Refresh(object sender, RoutedEventArgs e)
    {
        if (!Dirty)
        {
            await LoadFolder(folder, current?.Slot);
            return;
        }

        int slot = current!.Slot;
        string draft = Amount.Text;
        long previous = current.File!.Coins;
        await LoadFolder(folder, slot);
        if (current?.Slot != slot || reason != null || current.File == null)
        {
            Report($"目前無法編輯存檔 {slot}。原草稿金額為「{draft}」。", true);
            return;
        }

        Amount.Text = draft;
        Report(current.File.Coins == previous
            ? $"已重新核對存檔 {slot}，目標金額已保留。"
            : $"存檔 {slot} 的目前金額已變更。請核對進度及預覽金額，再確認是否儲存。",
            current.File.Coins != previous);
    }

    private string? ChooseFolder(string title, string initial)
    {
        var dialog = new OpenFolderDialog { Title = title, Multiselect = false };
        if (Directory.Exists(initial)) dialog.InitialDirectory = initial;
        return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
    }

    private async void Browse(object sender, RoutedEventArgs e)
    {
        string? chosen = ChooseFolder("選擇 GameData 或 PlayerData 資料夾", folder);
        if (chosen == null) return;
        try
        {
            string next = Game.Resolve(chosen);
            if (MayDiscard()) await LoadFolder(next, Game.Same(folder, next) ? current?.Slot : null);
        }
        catch (Exception ex) { Error(ex); }
    }

    private void OpenBackupFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            if (Directory.Exists(BackupRoot))
                Process.Start(new ProcessStartInfo(BackupRoot) { UseShellExecute = true });
        }
        catch (Exception ex) { Error(ex); }
    }

    private async void Commit(object sender, RoutedEventArgs e) => await Save(false);
    private async void Export(object sender, RoutedEventArgs e) => await Save(true);

    private static void CheckWrite(string path, bool writingGameSave)
    {
        if (Game.Build() != Game.Supported) throw new IOException("遊戲版本未通過核對，已停止寫入。");
        if (Game.ReadOnlyReason(path) is string cause) throw new IOException(cause);
        if (writingGameSave && Game.Same(path, Game.Local) && Game.IsRunning())
            throw new IOException("目前遊戲仍在執行。請離開《風帆紀元》並等候 Steam 同步完成，再按「儲存到遊戲存檔」。畫面上的目標金額已保留。");
    }

    private async Task Save(bool export)
    {
        if (busy || reason != null || current?.Snapshot is not SlotSnapshot source ||
            current.File is not SaveFile file || !Game.TryTarget(Amount.Text, out var target) || target == file.Coins) return;
        try
        {
            bool writingGameSave = Local && !export;
            CheckWrite(source.GameDataPath, writingGameSave);
            string backupRoot = BackupRoot;
            string? destination = null;
            if (export)
            {
                string? parent = ChooseFolder("選擇放置副本的位置，將自動建立新資料夾", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
                if (parent == null) return;
                destination = Path.Combine(parent, $"風帆紀元_存檔{file.Slot}_{DateTime.Now:yyyyMMdd_HHmmss_fff}", "GameData");
            }
            else
            {
                string title = writingGameSave ? "儲存到遊戲存檔" : "儲存到這份存檔";
                string path = Path.Combine(source.GameDataPath, "PlayerData", file.Slot.ToString(CultureInfo.InvariantCulture));
                string reminder = writingGameSave ? "請等候 Steam 雲端同步完成。儲存後請在遊戲重新讀取此槽。\n\n" : "";
                if (!Confirm($"{current.Title}　{current.Name}　{file.Date}\n持有金幣　{Game.Number(file.Coins)} → {Game.Number(target)}\n\n" +
                    $"將寫入\n{path}\n\n備份位置\n{backupRoot}\n\n{reminder}要儲存嗎？", title))
                    return;
            }
            SetBusy(true);
            Report(export ? "正在建立副本並讀回核對…" : "正在備份、寫入並讀回核對…");
            var result = await Task.Run(() =>
            {
                CheckWrite(source.GameDataPath, writingGameSave);
                var candidate = file.WithCoins(target);
                void Validate(byte[] bytes) => file.Verify(bytes, target);
                return destination != null ? source.Export(destination, candidate, Validate)
                    : source.Commit(candidate, backupRoot, Validate);
            });
            if (export)
            {
                string message = $"已建立副本並讀回金幣 {Game.Number(target)}。目前仍選擇{current.Title}，可繼續儲存草稿。";
                Report(message);
                ShowMessage($"{message}\n\n副本位置\n{result.GameDataPath}\n\n備份位置\n{result.BackupPath}",
                    "已另存副本", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                await Finish(result, writingGameSave ? "已儲存到遊戲存檔" : "已儲存到所選存檔", target);
            }
        }
        catch (Exception ex) { Error(ex); }
        finally { SetBusy(false); }
    }

    private async void Restore(object sender, RoutedEventArgs e)
    {
        if (busy || reason != null || current?.Snapshot is not SlotSnapshot source || current.File is not SaveFile file) return;
        string? backup = ChooseFolder("選擇含 manifest.json 的備份資料夾", lastBackup ?? BackupRoot);
        if (backup == null) return;
        try
        {
            var snapshot = SlotSnapshot.ReadBackup(backup);
            if (snapshot.Slot != source.Slot) throw new IOException($"這是存檔 {snapshot.Slot} 的備份，請先選擇相同槽位。");
            var prior = new SaveFile(snapshot.Data, snapshot.Slot);
            file.Verify(snapshot.Data, prior.Coins);
            if (!Confirm($"{current.Title}　{current.Name}\n持有金幣　{Game.Number(file.Coins)} → {Game.Number(prior.Coins)}\n\n" +
                $"還原至\n{folder}\\PlayerData\\{file.Slot}\n\n" +
                (Dirty ? "目前的草稿將會捨棄。\n" : "") + "若進度相符，將先備份現況，再還原原始主檔。要繼續嗎？", "確認還原存檔")) return;
            string root = BackupRoot;
            bool restoringLocal = Local;
            SetBusy(true);
            Report("正在檢查備份與目前進度…");
            var result = await Task.Run(() =>
            {
                CheckWrite(source.GameDataPath, restoringLocal);
                return source.Restore(backup, root, bytes => file.Verify(bytes, prior.Coins));
            });
            await Finish(result, "已還原存檔", prior.Coins);
        }
        catch (Exception ex) { Error(ex); }
        finally { SetBusy(false); }
    }

    private async Task Finish(SlotSnapshot result, string action, long expected)
    {
        await LoadFolder(result.GameDataPath, result.Slot);
        lastBackup = result.BackupPath;
        if (current?.Snapshot?.Fingerprint != result.Fingerprint || current?.File?.Coins != expected)
            throw new IOException("已完成寫入，但再次掃描時檔案出現變動。請先核對目前進度與備份，勿重複寫入。");
        string message = lastBackup == null ? $"存檔 {result.Slot} 已是金幣 {Game.Number(expected)}，無須再次儲存。" :
            $"{action} {result.Slot}，已讀回金幣 {Game.Number(expected)}。";
        if (Local) message += "請在遊戲重新讀取此槽。";
        Report(message);
        ShowMessage(message + "\n\n存檔位置\n" + result.GameDataPath +
            (lastBackup == null ? "" : "\n\n備份位置\n" + lastBackup), "已重新讀取並核對", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
