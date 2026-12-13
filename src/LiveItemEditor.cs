using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private InventoryPipe.Reply? liveBag;
    private Button? liveGive;
    private TextBlock? liveReceipt;
    private Action? invalidateLivePreview;

    private static string LiveBagContext(InventoryPipe.Reply reply) =>
        $"{Game.Hero(reply.HeroId)}  ·  {(reply.PortId == 0 ? "海上" : PortName(reply.PortId))}  ·  {reply.Bag.Target.ContainerId}";

    private static string? LiveGiveIssue(InventoryPipe.Reply reply)
    {
        if (reply.Bag.Target.ContainerId != "背包") return "此容器只供查閱。";
        if (!LiveInventory.Supports(reply.Bag.Target.ItemTid)) return "這項物品目前只供查閱。";
        if (reply.Bag.Count == 0) return "當局尚未持有此物品，請先在遊戲內取得一件。";
        if (reply.Bag.Room == null) return "無法核對容量或物品設定。請在港內或海上結束戰鬥、陸地探險與批次丟棄後再試。";
        if (reply.Bag.Room == 0) return "當局背包已無空間可加入此物品。";
        if (reply.WriteSession == Guid.Empty) return "遊戲端模組目前只允許讀取。";
        if (reply.Bag.VisibleCount is int shown && shown != reply.Bag.Count)
            return "背包數量與遊戲畫面尚未同步，請先在遊戲內核對。";
        return null;
    }

    private void UpdateLiveBag(InventoryPipe.Reply? reply)
    {
        if (liveBag != reply) invalidateLivePreview?.Invoke();
        liveBag = reply;
        liveGive!.Visibility = reply == null ? Visibility.Collapsed : Visibility.Visible;
        if (reply == null) return;
        var issue = LiveGiveIssue(reply);
        liveGive.IsEnabled = issue == null;
        string help = issue ?? "輸入要增加的件數。確認後只發放一次，存檔由遊戲另行儲存。";
        liveGive.ToolTip = Items.FirstOrDefault(i=>i.Id==reply.Bag.Target.ItemTid) is Item item
            ? item.Tip($"當局持有 {reply.Bag.Count:N0} 件。{help}") : help;
        LiveStatus.Text = issue == null ? "當局背包已連線" : "當局背包唯讀";
    }

    private void EditLiveItem(Item item, InventoryPipe.Reply preview)
    {
        if (invalidateLivePreview != null || preview.Bag.Room is not int room) return;
        var dialog = new Window
        {
            Owner = this, Icon = Icon, Title = "加入當局背包", Background = Background,
            Foreground = Foreground, FontFamily = FontFamily, FontSize = 14,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, UseLayoutRounding = true,
            Width = Math.Min(640, SystemParameters.WorkArea.Width), SizeToContent = SizeToContent.Height,
            MaxHeight = SystemParameters.WorkArea.Height, ResizeMode = ResizeMode.NoResize
        };
        dialog.Resources[typeof(Button)] = FindResource(typeof(Button));
        int before = preview.Bag.Count;
        var amount = NumberInput("加入件數",1);
        amount.Width = 110;
        amount.ToolTip = item.Tip($"當局持有 {before:N0} 件　·　可再加入 {room:N0} 件");
        var summary = Note("",Teal);
        var status = Note("");
        status.Margin = new Thickness(0,10,0,10);
        bool busy = false, expired = false, finished = false;
        GiveItem? request = null;
        Button apply = null!, back = null!;
        apply = Primary("修改", Submit);
        back = ActionButton("取消", () =>
        {
            if (busy) return;
            if (request == null || finished || expired) { dialog.Close(); return; }
            request = null;
            Refresh();
        });
        var title=LabelText($"{item.Name}　#{item.Id}",18,Dark,true);
        title.ToolTip=amount.ToolTip;
        var body = Stack(
            Split(LabelText("加入當局背包",21,Dark,true),Badge("遊戲中　·　一次加入")),
            Line(Note(LiveBagContext(preview),Dark)),
            Card(Stack(
                title,
                Line(Note($"目前持有 {Number(before)} 件　·　可再加入 {Number(room)} 件")),
                Line(Split(LabelText("加入件數"),amount)), Line(summary),
                Note("只影響正在遊玩的當局，確認後立即送出。請讓遊戲背包顯示此物品的所有格位，以便核對畫面。"),
                Note("請在遊戲內另存以保留變更。要復原請讀取修改前的存檔，未儲存的進度會一併失去。"))),
            status, Split(new Border(),Split(back,apply,gap:10)));
        body.Margin = new Thickness(20);
        dialog.Content = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        dialog.Closing += (_,e) => e.Cancel = busy;

        void Refresh()
        {
            if (busy || finished || expired) return;
            bool valid = TryReadNumber(amount,out int n) && n > 0 && n <= room;
            amount.IsReadOnly = request != null;
            apply.IsEnabled = valid;
            apply.Content = request == null ? "修改" : "確認修改";
            back.Content = request == null ? "取消" : "返回編輯";
            summary.Text = valid ? $"持有 {Number(before)} → {Number(before+n)} 件　·　增加 {Number(n)} 件"
                : $"請輸入 1 至 {Number(room)} 的整數。";
            summary.Foreground = Ink(valid ? Teal : "#A1411F");
            status.Text = request == null ? "按「修改」核對這次加入的物品與件數。"
                : "尚未送出。確認後會加入當局背包，不會寫入上方所選存檔。";
        }

        void Invalidate()
        {
            if (busy || finished || expired) return;
            expired = true;
            amount.IsEnabled = apply.IsEnabled = false;
            back.Content = "關閉";
            status.Foreground = Ink("#A1411F");
            status.Text = "當局、數量、容量或連線已改變。預覽已失效，未送出修改，請重新核對。";
        }

        async void Submit()
        {
            if (busy || finished || expired || !apply.IsEnabled) return;
            if (liveBag != preview || readingBag == null) { Invalidate(); return; }
            if (request == null)
            {
                if (!TryReadNumber(amount,out int n) || n <= 0 || n > room) return;
                request = new(Guid.NewGuid(),preview.Bag.Target,n,before,room);
                Refresh();
                return;
            }
            var command = request;
            busy = true;
            back.IsEnabled = apply.IsEnabled = false;
            status.Text = "正在送出並核對當局背包與遊戲畫面…";
            GiveResult result;
            try
            {
                // 監看中斷後仍需等待原操作的收據。禁止用新操作編號重送。
                result = await InventoryPipe.GiveAsync(InventoryPipeName, preview, command, CancellationToken.None);
            }
            catch (Exception e) when (e is TimeoutException or IOException or InvalidDataException or
                UnauthorizedAccessException or OperationCanceledException)
            {
                result = new(GiveStatus.Unconfirmed, e.Message);
            }
            finished = true;
            busy = false;
            bool verified = result.Status == GiveStatus.Verified && result.Count == before + command.Quantity;
            string outcome = verified ? "已核對入庫與遊戲畫面" :
                result.Status == GiveStatus.Rejected ? "未加入" : "結果未確認，請核對遊戲背包，勿重複發放";
            string count = result.Count is int actual ? $"　·　回讀 {Number(actual)} 件" : "";
            string detail = verified ? "尚未核對遊戲存檔" : result.Message;
            string receipt = $"{item.Name} #{item.Id}　·　{outcome}{count}\n{detail}　·　操作編號 {command.OperationId}";
            status.Text = receipt;
            status.Foreground = Ink(verified ? Teal : "#A1411F");
            back.IsEnabled = true;
            back.Content = "關閉";
            apply.Visibility = Visibility.Collapsed;
            if (liveBag == null || liveBag.Bag.Target != preview.Bag.Target || liveBag.InstanceId != preview.InstanceId) return;
            liveReceipt!.Text = receipt;
            liveReceipt.Foreground = status.Foreground;
            liveReceipt.Visibility = Visibility.Visible;
            if (liveBag == preview)
            {
                // 舊原值仍在畫面上時，必須等下一次監看讀回才可開啟新預覽。
                liveBag = null;
                liveGive!.IsEnabled = false;
                liveGive.ToolTip = "等待重新讀取當局背包。";
                BagInfo!.Text = $"當局　{LiveBagContext(preview)}　正在重新讀取數量…";
            }
            if (verified)
            {
                dialog.Close();
                liveReceipt.BringIntoView();
            }
        }

        amount.TextChanged += (_,_) => Refresh();
        Refresh();
        invalidateLivePreview = Invalidate;
        try { dialog.ShowDialog(); }
        finally { invalidateLivePreview = null; }
    }
}
