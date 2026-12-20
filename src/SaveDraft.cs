using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;

namespace SailingEra;

public partial class BridgeWindow
{
    // 只保留一個槽位的壓縮快照。每個步驟都以上一步驗過的結果當輸入，寫回時不重播命令。
    private sealed record DraftItem(SlotSnapshot Snapshot,string Summary,bool CheckOnRedo);
    private readonly List<DraftItem> draft=new();
    private readonly Stack<DraftItem> redo=new();
    private SlotSnapshot? draftBase;
    private bool DraftApplies(SlotRow? row) => draft.Count>0 && draftBase!=null && row?.Slot==draftBase.Slot &&
        Game.Same(folder,draftBase.GameDataPath);

    private SlotRow? SelectDraft(SlotRow? disk)
    {
        if (draft.Count==0 && draftBase!=null && (disk?.Slot!=draftBase.Slot ||
            !Game.Same(folder,draftBase.GameDataPath) || disk.Snapshot?.Fingerprint!=draftBase.Fingerprint))
            ClearDraft();
        bool here=DraftApplies(disk);
        DraftBar.Visibility=draftBase!=null ? Visibility.Visible : Visibility.Collapsed;
        DraftReview.Visibility=DraftUndo.Visibility=draft.Count>0 ? Visibility.Visible : Visibility.Collapsed;
        DraftUndo.IsEnabled=here;
        DraftRedo.Visibility=redo.Count>0 && (here || draft.Count==0) ? Visibility.Visible : Visibility.Collapsed;
        DraftDiscard.Visibility=draft.Count==0 || here && draft.Count==1 ? Visibility.Collapsed : Visibility.Visible;
        DraftReview.Content=here ? $"草稿總表（{draft.Count}）" : $"返回存檔 {draftBase?.Slot} 草稿";
        DraftReview.ToolTip=draftBase?.GameDataPath;
        return here ? new SlotRow(draft[^1].Snapshot) : disk;
    }

    private string DraftSummary() => string.Join("\n\n",draft.Select((s,i)=>$"第 {i+1} 項　{s.Summary}"));

    private void AddDraft(SlotSnapshot source,byte[] data,byte[]? history,string summary,bool checkOnRedo)
    {
        if (draft.Count>0 && !ReferenceEquals(source,draft[^1].Snapshot))
            throw new InvalidDataException("請先寫回或撤回另一個槽位的草稿。");
        var snapshot=source.Stage(data,history);
        _=new SlotRow(snapshot);
        draftBase??=source;
        redo.Clear();
        draft.Add(new(snapshot,summary,checkOnRedo));
    }

    internal void ClearDraft()
    {
        draft.Clear();
        redo.Clear();
        draftBase=null;
    }

    private async void DiscardDraft(object sender,RoutedEventArgs e)
    {
        if (loading || draftBase==null) return;
        if (MessageBox.Show(this,$"捨棄存檔 {draftBase.Slot} 的全部 {draft.Count} 項草稿？磁碟上的存檔保持不變。\n{draftBase.GameDataPath}",
            "捨棄草稿",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
        ClearDraft();
        DraftBar.Visibility=Visibility.Collapsed;
        await ScanAsync(folder,SelectedSlot);
    }

    private async void UndoDraft(object sender,RoutedEventArgs e)
    {
        if (loading || !DraftApplies(selected)) return;
        redo.Push(draft[^1]);
        draft.RemoveAt(draft.Count-1);
        if (draft.Count==0)
            await ScanAsync(folder,SelectedSlot);
        else LoadSelected();
    }

    private void RedoDraft(object sender,RoutedEventArgs e)
    {
        if (loading || draftBase==null || redo.Count==0 || selected?.Slot!=draftBase.Slot ||
            !Game.Same(folder,draftBase.GameDataPath)) return;
        if (redo.Peek().CheckOnRedo)
        {
            try
            {
                if (Game.Build()!=Game.Supported || Game.ReadOnlyReason(folder)!=null ||
                    draftBase.Fingerprint!=SlotSnapshot.Open(folder,draftBase.Slot).Fingerprint)
                    throw new IOException("版本、存檔或共用索引已變動，請重新核對。");
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Source.Text="停止重做，已保留草稿。"+ex.Message;
                return;
            }
        }
        draft.Add(redo.Pop());
        LoadSelected();
    }

    private async void ReviewDraft(object sender,RoutedEventArgs e)
    {
        if (loading || draftBase==null) return;
        if (!DraftApplies(selected))
        {
            await ScanAsync(draftBase.GameDataPath,draftBase.Slot);
            if (!DraftApplies(selected))
            {
                Source.Text="原存檔已不在此目錄。已保留草稿，停止寫入。";
                return;
            }
        }
        Edit(row=>
        {
            var current=draft[^1].Snapshot;
            string text=DraftSummary();
            SavePlan Prepare()=>new(text,()=>current.Data,bytes=>
            {
                if (!bytes.AsSpan().SequenceEqual(current.Data)) throw new InvalidDataException("草稿內容已變動。");
            });
            return new SaveEditor(this,row,"同槽草稿總表","按編輯順序列出原值與新值。確認後整批寫入，只建立一次備份。",
                Card(Note(text,Dark)),Prepare,review:true);
        });
    }
}
