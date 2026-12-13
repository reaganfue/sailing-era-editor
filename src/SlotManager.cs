using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private sealed record ManagedSlot(Choice Choice,string Hero,string Location,string? Issue)
    {
        public string Label=>Choice.Row.Title;
        public string State=>Issue??"可預覽";
        public string When=>Choice.Row.Index?.Saved ?? "無法核對";
        public override string ToString()=>$"{Label} {Hero} {Location} {When} {State}";
    }

    private void SlotManager()
    {
        PageBody.Children.Clear();
        Viewport.ScrollToTop();
        bool supported=Game.Build()==Game.Supported;
        bool running=Game.Same(folder,Game.Local) && Game.IsRunning();
        var readOnly=Game.ReadOnlyReason(folder);
        var rows=SlotChoice.Items.Cast<Choice>().Select(c=>
        {
            var row=c.Row;
            string? state=row.Error??readOnly??
                (row.Index==null ? "唯讀" : !supported ? "版本未核對" : running ?
                    "請先退出遊戲" : null);
            return new ManagedSlot(c,row.Name,row.File==null ? "無法讀取" : PortName(row.File.Port),state);
        }).ToArray();
        Add(Split(Stack(LabelText("存檔管理",23,Dark,true),Note("可搜尋槽號、角色、港口或存檔時間。選定後再切換。")),
            ActionButton("返回總覽",()=>Navigate(0))));
        var type=Menu("存檔類型",new[]{"全部存檔","手動","自動","唯讀"});
        type.SelectedIndex=0;
        var search=SearchBox("搜尋槽號、角色、港口或時間","");
        var filter=Filter!;
        var list=ListGrid(("存檔","Label",20,false),("角色","Hero",20,false),("地點","Location",19,false),
            ("儲存時間","When",26,false),("狀態","State",15,false));
        list.Height=224;
        var message=Note("");
        var open=Primary("切換到所選存檔",()=>
        {
            if (list.SelectedItem is not ManagedSlot pick) return;
            SlotChoice.SelectedItem=pick.Choice;
            Navigate(0);
        });
        void Select()
        {
            var pick=list.SelectedItem as ManagedSlot;
            open.IsEnabled=pick!=null;
            message.Text=pick==null ? $"符合 {list.Items.Count} 個存檔，請選擇一列。" : $"{pick.Label}　·　{pick.State}";
        }
        void Refresh()
        {
            string text=Query(filter.Text);
            var old=list.SelectedItem as ManagedSlot;
            var filtered=rows.Where(s=>(type.SelectedIndex==0 || (type.SelectedIndex==3 ?
                s.Issue!=null : s.Choice.Row.Type==type.SelectedItem as string))
                && s.ToString().Contains(text,StringComparison.OrdinalIgnoreCase)).ToArray();
            list.ItemsSource=filtered;
            list.SelectedItem=filtered.FirstOrDefault(r=>r==old);
            Select();
        }
        list.SelectionChanged+=(_,_)=>Select();
        filter.TextChanged+=(_,_)=>Refresh();
        type.SelectionChanged+=(_,_)=>Refresh();
        Refresh();
        list.SelectedItem=rows.FirstOrDefault(r=>r.Choice.Row.Slot==SelectedSlot);
        Add(Split(search,type,70));
        Add(Card(Stack(list,Line(Split(message,open))),12));
        if (selected?.Snapshot is not SlotSnapshot snapshot || selected.File==null) return;
        var notes=Note("");
        var backups=Menu("本槽備份紀錄",Array.Empty<string>());
        var restore=ActionButton("核對並預覽還原",()=>
        {
            if (backups.SelectedItem is not SlotSnapshot.BackupRecord backup || draft.Count>0) return;
            Edit(row=>
            {
                var dialog=new SaveEditor(this,row,"整槽還原",$"核對存檔 {row.Slot} 的備份和目前檔案。",
                    Card(Note(backup.Path)),null);
                dialog.Loaded+=async (_,_)=>await dialog.PreviewAsync(backup.Path);
                return dialog;
            });
        });
        restore.IsEnabled=false;
        backups.SelectionChanged+=(_,_)=>
        {
            var entry=backups.SelectedItem as SlotSnapshot.BackupRecord;
            restore.IsEnabled=draft.Count==0 && entry?.Status is "可核對還原" or "待核對同步狀態";
            notes.Text=entry?.Path??snapshot.BackupRoot;
            if (draft.Count>0) notes.Text+="\n請先寫回或撤回草稿。";
        };
        try
        {
            var records=snapshot.BackupRecords().ToArray();
            backups.ItemsSource=records;
            notes.Text=records.Length==0 ? "這個槽位尚無備份紀錄。" : "選擇備份後可核對版本與還原內容。";
            backups.SelectedItem=records.FirstOrDefault(r=>r.Status=="可核對還原");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { notes.Text=ex.Message; }
        Add(Card(Stack(LabelText($"目前存檔 {snapshot.Slot} 的備份紀錄",17,Dark,true),
            Line(Split(backups,restore)),notes)));
    }
}
