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
            if (dialog.Staged) { LoadSelected(); return; }
            if (!dialog.RefreshNeeded) return;
            if (dialog.Result!=null && DraftApplies(row)) ClearDraft();
            await ScanAsync(row.Snapshot.GameDataPath, row.Slot);
            if (dialog.Result != null && selected?.Snapshot?.Fingerprint != dialog.Result.Fingerprint)
                Source.Text = "重新掃描時存檔已變動，請重新核對所選槽位與備份。";
            else if (dialog.Result != null)
                Source.Text = $"存檔 {row.Slot} 已寫回並核對。請在遊戲中重新讀取此槽。";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, ex.Message, "無法開啟編輯器", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal sealed record SavePlan(string Summary, Func<byte[]> Build, Action<byte[]> Verify, bool SyncIndex = false,
        Action? CheckSource = null, bool ConfirmBeforeApply = false, Action? CheckSelection = null);

    // 修改與加入草稿共用同一份已驗證資料。只在正式寫入時備份，單項連動核對也在加入草稿前重查磁碟。
    internal sealed class SaveEditor : Window
    {
        private readonly SlotRow row;
        private readonly SlotSnapshot source, baseline;
        private readonly bool review, hasDraft;
        private readonly string? hold;
        private readonly Button stage, inspect;
        private readonly bool canStage, showDetails;
        private enum Operation { Write, Stage, Inspect, Confirm }
        private string stepSummary="";
        private Action? checkSource,checkSelection;
        internal bool Staged { get; private set; }
        private readonly string backupRoot;
        private readonly ScrollViewer scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        private readonly FrameworkElement form;
        private readonly Func<SavePlan>? prepare;
        private readonly Button restore, back, apply;
        private readonly TextBlock status = Note("");
        private bool busy, interrupted;
        private bool confirmBeforeApply;
        private byte[]? candidate;
        private byte[]? candidateIndex;
        private string? restoring;
        private string summary = "";
        private readonly bool compactConfirmation;
        internal bool RefreshNeeded { get; private set; }
        internal SlotSnapshot? Result { get; private set; }

        internal SaveEditor(BridgeWindow parent, SlotRow row, string title, string hint, FrameworkElement form,
            Func<SavePlan>? prepare, double width = 940, double height = 750, bool review=false, bool compactConfirmation=false,
            bool canStage=true, bool showDetails=true)
        {
            Owner = parent;
            this.row = row;
            this.form = form;
            this.prepare = prepare;
            source = row.Snapshot!;
            this.review=review;
            this.compactConfirmation=compactConfirmation;
            this.canStage=canStage && prepare!=null && !review;
            this.showDetails=showDetails && prepare!=null && !review && !compactConfirmation;
            hasDraft=parent.DraftApplies(row);
            hold=hasDraft ? parent.draftHold : null;
            baseline=hasDraft ? parent.draftBase! : source;
            backupRoot = source.BackupRoot;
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
            back = ActionButton("取消", () => { if (interrupted || candidate == null || prepare==null) Close(); else ShowForm(); });
            apply = Primary("修改",async () =>
            {
                if (Result!=null) { Close(); return; }
                await SubmitAsync(candidate==null && compactConfirmation ? Operation.Confirm : Operation.Write);
            });
            stage=ActionButton("加入草稿",async ()=>await SubmitAsync(Operation.Stage));
            inspect=ActionButton("核對明細",async ()=>await SubmitAsync(Operation.Inspect),true);
            inspect.ToolTip="在本頁查看連動項目，不寫入存檔。可直接按「修改」寫回。";
            var actions=new StackPanel { Orientation=Orientation.Horizontal };
            actions.Children.Add(restore);
            actions.Children.Add(inspect);
            stage.Margin=new Thickness(8,0,0,0);
            actions.Children.Add(stage);
            var footer = Stack(status, Split(actions, Split(back, apply, gap: 10)));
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
            candidateIndex = null;
            checkSource=checkSelection=null;
            confirmBeforeApply=false;
            restoring = null;
            if (form.Parent is Panel panel) { panel.Children.Remove(form); form.IsEnabled=true; }
            scroll.Content = form;
            apply.Content = review ? "整批寫回" : hasDraft && !compactConfirmation ? "修改並寫回草稿" : "修改";
            apply.Visibility=prepare==null ? Visibility.Collapsed : Visibility.Visible;
            back.Content = "取消";
            restore.Visibility = hasDraft ? Visibility.Collapsed : Visibility.Visible;
            stage.Visibility=canStage && !compactConfirmation ? Visibility.Visible : Visibility.Collapsed;
            inspect.Visibility=showDetails ? Visibility.Visible : Visibility.Collapsed;
            Report(row.Index == null ? row.Error ?? "存檔索引不符，無法寫入。" :
                Game.ReadOnlyReason(source.GameDataPath) ?? (hasDraft ? "寫回時會一併套用本槽全部草稿。" :
                "遊戲可保持開啟。寫回前自動備份，完成後請在遊戲讀取此槽。"));
            bool writable=Game.ReadOnlyReason(source.GameDataPath)==null;
            if (hold!=null) Report("此草稿交易中斷，禁止重送。請回總表核對。",true);
            bool editable=writable && row.Index!=null && hold==null;
            bool allowDraft=editable && (hasDraft || ((BridgeWindow)Owner).draft.Count==0);
            restore.IsEnabled=writable;
            inspect.IsEnabled=apply.IsEnabled=editable;
            stage.IsEnabled=allowDraft;
            stage.ToolTip=allowDraft ? "保留這次變更，繼續編輯同槽其他項目。尚未寫入磁碟。" : "請先核對存檔及其他槽的草稿。";
            apply.ToolTip=form.ToolTip;
            ToolTipService.SetShowDuration(apply,20000);
        }

        private void Report(string text, bool error = false)
        {
            status.Text = text;
            status.Foreground = Ink(error ? "#A1411F" : Muted);
        }

        internal void DraftChanged()
        {
            if (!busy && candidate == null && apply.IsEnabled)
                Report(hasDraft ? "寫回時會一併套用本槽全部草稿。" : "尚未寫入。按「修改」自動備份並寫回，完成後請在遊戲讀取此槽。");
        }

        internal void StageBatch(Action append)
        {
            if (hold!=null || !review || busy || Staged || Result!=null) return;
            CheckTarget();
            append();
            Staged=true;
            Close();
        }

        private void CheckTarget(bool restoreBackup=false)
        {
            if (Game.Build() != Game.Supported) throw new IOException($"未核對到 Steam Build {Game.Supported}，已停止寫入。");
            if (Game.ReadOnlyReason(source.GameDataPath) is string cause) throw new IOException(cause);
            if ((!restoreBackup && row.Index == null) || baseline.Fingerprint != SlotSnapshot.Open(source.GameDataPath, source.Slot).Fingerprint)
                throw new IOException("存檔或共用索引已有更新。未覆寫檔案，草稿已保留。請記下變更，關閉此視窗後重新核對。");
        }

        private async void PickBackup()
        {
            var picker = new OpenFolderDialog { Title = "選擇要還原的備份資料夾（含 manifest.json）" };
            if (Directory.Exists(backupRoot)) picker.InitialDirectory = backupRoot;
            if (picker.ShowDialog(this) == true) await PreviewAsync(picker.FolderName);
        }

        internal Task PreviewAsync(string backup) => SubmitAsync(Operation.Confirm,backup);

        private async Task SubmitAsync(Operation operation,string? backup=null)
        {
            if (hold!=null || busy || interrupted || Result!=null) return;
            if (operation==Operation.Stage && (!canStage || restoring!=null || !stage.IsEnabled)) return;
            bool prepared=candidate!=null;
            try
            {
                busy = true;
                IsEnabled = false;
                if (candidate!=null)
                {
                    if (operation==Operation.Stage) Stage();
                    else if (operation==Operation.Write) await CommitAsync(candidate);
                    return;
                }
                Report("正在核對存檔與變更…");
                if (backup==null && prepare==null) { Report("請先選取要還原的備份。"); return; }
                var plan = backup == null ? prepare!() : null;
                confirmBeforeApply=plan?.ConfirmBeforeApply==true;
                if (confirmBeforeApply) operation=Operation.Confirm;
                if (hasDraft && plan?.CheckSource!=null)
                    throw new InvalidDataException("請先寫回或撤回同槽草稿，再套用其他槽的船艦數值或回復原船型。");
                var (bytes,history) = await Task.Run(() =>
                {
                    CheckTarget(backup!=null);
                    if (plan != null)
                    {
                        var edited = plan.Build();
                        plan.Verify(edited);
                        return (edited,plan.SyncIndex ? source.UpdatedIndex(edited) : source.History);
                    }
                    var original=source.PreviewRestore(backup!);
                    return (original.Data,original.History);
                });
                if (!review && bytes.AsSpan().SequenceEqual(source.Data) && history.AsSpan().SequenceEqual(source.History))
                { Report("與目前存檔相同，不需寫入或備份。"); return; }
                var updated=new SaveFile(bytes, source.Slot);
                SlotIndex.Read(history,updated);
                if (hasDraft) history=baseline.UpdatedIndex(bytes);
                bool indexed=!history.AsSpan().SequenceEqual(baseline.History);
                if (indexed && !hasDraft && ((BridgeWindow)Owner) is { draft.Count: >0, draftBase: { } pending } &&
                    Game.Same(source.GameDataPath,pending.GameDataPath))
                    throw new InvalidDataException($"本次會更動共用索引。請先寫回或撤回存檔 {pending.Slot} 的草稿。");
                if (!indexed && bytes.AsSpan().SequenceEqual(baseline.Data))
                { Report("草稿合計與原存檔相同，不需寫入或備份。"); return; }
                summary = plan?.Summary ?? $"將還原這個槽位的完整主檔，包含金幣、角色、物品與船艦。未寫入的草稿會捨棄。\n\n來源備份\n{backup}";
                stepSummary=summary;
                checkSource=plan?.CheckSource;
                checkSelection=plan?.CheckSelection;
                if (hasDraft && !review)
                {
                    var parent=(BridgeWindow)Owner;
                    summary=parent.DraftSummary()+$"\n\n第 {parent.draft.Count+1} 項　{summary}";
                }
                restoring = backup;
                candidate = bytes;
                candidateIndex = indexed ? history : null;
                apply.IsEnabled=true;
                apply.Visibility=Visibility.Visible;
                if (operation==Operation.Write)
                {
                    await CommitAsync(bytes);
                    return;
                }
                if (operation==Operation.Stage)
                {
                    Stage();
                    return;
                }
                string path = Path.Combine(source.GameDataPath, "PlayerData", source.Slot.ToString());
                string scope="只替換所選槽位的主檔。";
                if (indexed)
                {
                    path+="\n"+Path.Combine(source.GameDataPath,"PlayerDataHistory","0");
                    var prior=new SaveFile(baseline.Data,baseline.Slot);
                    if (prior.Level!=updated.Level)
                        summary+=$"\n\n共用索引　存檔 {source.Slot} 主角等級 {prior.Level} → {updated.Level}";
                    if (prior.SeaArea!=updated.SeaArea)
                        summary+=$"\n\n共用索引　存檔 {source.Slot} 海域 #{prior.SeaArea} → #{updated.SeaArea}";
                    scope="替換本槽主檔並同步讀檔選單。保留其他槽及兩份舊檔。";
                }
                var changes = Note(summary, Dark);
                System.Windows.Automation.AutomationProperties.SetName(changes,"變更明細");
                changes.FontSize = 15;
                changes.LineHeight = 25;
                if (operation==Operation.Inspect)
                {
                    scroll.Content=null;
                    form.IsEnabled=false;
                    scroll.Content=Stack(Card(changes),form);
                    scroll.ScrollToTop();
                    restore.Visibility=inspect.Visibility=Visibility.Collapsed;
                    back.Content="返回編輯";
                    Report("核對明細中。按「修改」直接寫回，或返回編輯調整數值。");
                    return;
                }
                inspect.Visibility=Visibility.Collapsed;
                apply.ToolTip=null;
                string destination = compactConfirmation && backup==null ?
                    $"將自動備份後寫回「{row.Title}」。{scope}下次在遊戲讀取此槽時生效。" :
                    $"寫入位置\n{path}\n\n備份位置\n{backupRoot}\n\n{scope}下次在遊戲讀取此槽時生效，實際效果仍需在遊戲確認。可用「從備份還原整槽」復原。";
                scroll.Content = Stack(Card(changes), Card(Note(destination)));
                scroll.ScrollToTop();
                restore.Visibility = Visibility.Collapsed;
                stage.Visibility=backup==null && canStage && checkSource==null ? Visibility.Visible : Visibility.Collapsed;
                back.Content = prepare==null ? "取消" : "返回編輯";
                apply.Content = backup == null ? "確認修改" : "確認還原整槽";
                Report((hasDraft ? "確認後會套用全部草稿。" : "請核對對象與變更。") +
                    "寫回後請先在遊戲讀取此槽，以免原進度覆蓋修改。");
            }
            catch (SlotWriteException ex) when ((hasDraft || checkSelection!=null) && candidate!=null && restoring==null)
            {
                InspectTransaction(ex,candidate);
            }
            catch (Exception ex)
            {
                if (!prepared || confirmBeforeApply && operation==Operation.Stage) ShowForm();
                Report(ex.Message, true);
            }
            finally
            {
                busy=false;
                IsEnabled=true;
                if (!interrupted && (Staged || Result!=null && restoring==null)) Close();
            }
        }

        private void Stage()
        {
            if (candidate==null || checkSource!=null) throw new InvalidDataException("這項操作不能加入草稿。");
            if (confirmBeforeApply) CheckTarget();
            ((BridgeWindow)Owner).AddDraft(source,candidate,candidateIndex??baseline.History,stepSummary,confirmBeforeApply);
            Staged=true;
        }

        private void InspectTransaction(SlotWriteException error,byte[] expected)
        {
            interrupted=true;
            back.Content="關閉";
            apply.Visibility=stage.Visibility=inspect.Visibility=restore.Visibility=Visibility.Collapsed;
            var details=$"交易核對　·　存檔 {source.Slot}　·　禁止重送\n{error.Message}\n";
            try
            {
                var preview=baseline.Stage(expected,candidateIndex??baseline.History);
                var disk=SlotSnapshot.Open(source.GameDataPath,source.Slot);
                details+="\n主檔"+(disk.Data.AsSpan().SequenceEqual(expected) ? "符合預覽" : "與預覽不同")+
                    "　索引"+(disk.History.AsSpan().SequenceEqual(preview.History) ? "符合預覽" : "與預覽不同");
                var receipt=disk.BackupRecords().SingleOrDefault(r=>Game.Same(r.Path,error.Backup));
                if (receipt?.Before!=baseline.Fingerprint || receipt.After!=preview.Fingerprint ||
                    disk.PreviewRestore(error.Backup).Fingerprint!=baseline.Fingerprint)
                    throw new InvalidDataException("本次收據或原狀備份不符。");
                if (checkSelection!=null) disk.ResolveSingle(error.Backup);
                if (disk.Fingerprint==preview.Fingerprint)
                {
                    Result=disk;
                    details+="\n本次收據、備份與四檔回讀一致。已寫回。"+(hasDraft?"關閉後清除草稿。":"")+"請在遊戲重新讀取此槽。";
                }
                else details+=disk.Fingerprint==baseline.Fingerprint ?
                    "\n回讀符合整組原狀。"+(hasDraft?"保留草稿。":"")+"請先重新核對。" :
                    "\n僅部分完成。"+(hasDraft?"記下草稿後捨棄草稿，":"")+"從本次備份還原整槽。還原前會備份現況。";
            }
            catch (Exception ex) { details+="\n未查明。"+(hasDraft?"保留草稿及備份":"保留備份")+"，請核對四檔與本次交易。"+ex.Message; }
            if (hasDraft && Result==null) ((BridgeWindow)Owner).draftHold=details;
            scroll.Content=Card(Note(details,Dark));
            scroll.ScrollToTop();
            Report("寫回曾中斷，請查看上方回讀結果。",true);
        }

        private async Task CommitAsync(byte[] expected)
        {
            checkSelection?.Invoke();
            RefreshNeeded=true;
            Report("正在備份、寫入並重新讀取…");
            Result = await Task.Run(() =>
            {
                CheckTarget(restoring!=null);
                checkSource?.Invoke();
                void Validate(byte[] actual)
                {
                    checkSource?.Invoke();
                    if (!actual.AsSpan().SequenceEqual(expected))
                        throw new IOException("主檔與預覽內容不同，請重新核對存檔。");
                }
                if (restoring!=null) return source.Restore(restoring,backupRoot,Validate);
                return candidateIndex==null ? baseline.Commit(expected,backupRoot,Validate,single:checkSelection!=null)
                    : baseline.CommitIndexed(expected,candidateIndex,backupRoot,Validate);
            });
            if (restoring==null) return;
            var backupPath = Result.BackupPath;
            var path = new TextBox { Text = backupPath ?? "磁碟已是預期內容，未另建備份。", IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8), BorderBrush = Ink("#C9D9DE") };
            var success = LabelText("已還原並讀回核對", 18, Teal, true);
            scroll.Content = Stack(Card(Stack(success, Note("請在遊戲重新讀取這個槽位。下方為寫入前的備份位置。"), path)), Card(Note(summary, Dark)));
            scroll.ScrollToTop();
            back.Visibility = Visibility.Collapsed;
            stage.Visibility=Visibility.Collapsed;
            apply.Content = "完成";
            Report($"存檔 {row.Slot} 的主檔與預覽內容逐位元組相同。");
        }
    }
}
