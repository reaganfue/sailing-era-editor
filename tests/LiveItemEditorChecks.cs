using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SailingEra;

internal static class LiveItemEditorChecks
{
    private sealed class TestBag : ILiveInventoryGame
    {
        internal Guid Session = Guid.NewGuid();
        internal int Count = 2, Calls;
        internal int? Room = 5;
        private bool staleDisplay;
        internal int Shown => staleDisplay ? Count - 1 : Count;
        internal GiveItem? Last;
        internal InventoryReading? Poll(int id) =>
            id == 40001 ? new(Session,153,175,"背包",Count,Room,Shown) : null;

        public BagView Read(ItemTarget target) => new(new(Session,"背包",40001),Count,Room,Shown);
        public BagView RefreshAndRead(ItemTarget target) => Read(target);
        public bool TryGive(GiveItem request)
        {
            Calls++;
            staleDisplay = Calls == 2;
            Last = request;
            Count += request.Quantity;
            Room -= request.Quantity;
            return true;
        }
    }

    private static IEnumerable<T> Find<T>(DependencyObject node) where T : FrameworkElement
    {
        for (int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
        {
            var child = VisualTreeHelper.GetChild(node,i);
            if (child is T target && target.IsVisible) yield return target;
            foreach (var match in Find<T>(child)) yield return match;
        }
    }

    internal static async Task Run(BridgeWindow win, Func<string,Task> shot)
    {
        static void Check(bool pass,string reason)
        {
            if (!pass) throw new InvalidOperationException("加入當局背包介面驗收失敗，" + reason);
        }
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(35));
        var token = stop.Token;
        async Task WaitFor(Func<bool> ready, string reason)
        {
            while (!ready())
            {
                if (token.IsCancellationRequested) throw new TimeoutException(reason + "　" + win.BagInfo?.Text);
                await Task.Delay(25);
            }
        }
        static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        static Button ButtonOf(Window window,string title) =>
            Find<Button>(window).Single(b => Equals(b.Content,title));
        static bool Shows(Window window,string text) => Find<TextBlock>(window).Any(t=>t.Text.Contains(text));
        Window? Current() => win.OwnedWindows.OfType<Window>().FirstOrDefault(w=>w.IsVisible && w.Title=="加入當局背包");
        async Task<Window> Open()
        {
            var give = ButtonOf(win,"加入當局");
            Check(give.IsEnabled,"可用項目無法開啟");
            var operation = win.Dispatcher.InvokeAsync(()=>Click(give));
            await WaitFor(()=>Current()!=null || operation.Task.IsCompleted,"等候當局編輯視窗");
            if (operation.Task.IsCompleted) await operation.Task;
            return Current() ?? throw new InvalidOperationException("未開啟當局編輯視窗");
        }

        win.Filter!.Text = "40001";
        var bag = new TestBag();
        var requests = new InventoryRequests();
        var live = new LiveInventory(bag);
        var frames = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        frames.Tick += (_,_)=>requests.Update(bag.Poll,live);
        frames.Start();
        using var readOnly = CancellationTokenSource.CreateLinkedTokenSource(token);
        var server = InventoryServer.RunAsync(win.InventoryPipeName,requests.ReadAsync,Console.WriteLine,readOnly.Token);
        try
        {
            Click(win.BagButton!);
            await WaitFor(()=>win.LiveStatus.Text=="當局背包唯讀","等待唯讀連線");
            Check(!ButtonOf(win,"加入當局").IsEnabled,"唯讀模組不得發放物品");
            Click(win.BagButton!);
            readOnly.Cancel();
            await server.WaitAsync(token);

            bag.Room = 0;
            server = InventoryServer.RunAsync(win.InventoryPipeName,requests.ReadAsync,Console.WriteLine,token,requests.ExecuteAsync);
            Click(win.BagButton!);
            await WaitFor(()=>win.BagInfo!.Text.Contains("可再加入 0 件"),"等待容量");
            Check(!ButtonOf(win,"加入當局").IsEnabled,"背包已滿");
            bag.Room = 5;
            await WaitFor(()=>win.LiveStatus.Text=="當局背包已連線","等待開放發放");
            var editor = await Open();
            var amount = Find<TextBox>(editor).Single();
            var apply = ButtonOf(editor,"修改");
            foreach (string value in new[]{"0","-1","6","2147483648",""})
            {
                amount.Text = value;
                Check(!apply.IsEnabled,"非法數量 "+value);
            }
            amount.Text = "３";
            Click(apply);
            Check(amount.IsReadOnly && Equals(apply.Content,"確認修改") && Shows(editor,"持有 2 → 5 件") &&
                Shows(editor,"犢皮紙") && Shows(editor,"阿布杜拉") && Shows(editor,"亞丁") && bag.Calls==0,
                "預覽需核對當局主角、地點、物品及數量");
            bag.Room = 4;
            await WaitFor(()=>!apply.IsEnabled,"容量改變後舊預覽仍可使用");
            Click(apply);
            Check(bag.Calls==0 && Shows(editor,"預覽已失效"),"舊預覽重送");
            editor.Close();

            editor = await Open();
            apply = ButtonOf(editor,"修改");
            Click(apply);
            bag.Session = Guid.NewGuid();
            await WaitFor(()=>!apply.IsEnabled && win.LiveStatus.Text=="未連接遊戲","換局作廢");
            Check(bag.Calls==0,"換局仍送件");
            editor.Close();
            Click(win.BagButton!);
            await WaitFor(()=>win.LiveStatus.Text=="當局背包已連線","換局後重新連接");
            editor = await Open();
            Find<TextBox>(editor).Single().Text = "3";
            apply = ButtonOf(editor,"修改");
            Click(apply);
            Click(ButtonOf(editor,"返回編輯"));
            Check(bag.Calls==0 && Equals(apply.Content,"修改"),"返回編輯誤觸發放");
            Click(apply);
            Click(apply);
            Click(apply);
            await WaitFor(()=>!editor.IsVisible && win.BagInfo!.Text.Contains("持有 5 件"),"等候入庫及重讀");
            Check(bag.Calls==1 && bag.Count==5 && bag.Last is { Quantity:3, Before:2, Room:4 } request &&
                Shows(win,request.OperationId.ToString()) && Shows(win,"已核對入庫與遊戲畫面"),"發放次數或收據");
            await shot("inventory-give");

            editor = await Open();
            apply = ButtonOf(editor,"修改");
            Click(apply);
            Click(apply);
            await WaitFor(()=>Shows(editor,"結果未確認"),"遊戲畫面未更新的結果");
            Check(bag.Calls==2 && bag.Count==6 && Shows(editor,bag.Last!.OperationId.ToString()) &&
                !Shows(editor,"已核對入庫與遊戲畫面"),"未確認結果誤報成功或重複發放");
            editor.Close();
            Check(Shows(win,"結果未確認"),"關閉後遺失未確認結果");
            win.Filter.Text = "42003";
            Check(!Shows(win,"結果未確認") && !Shows(win,"操作編號"),"換品項沿用上一筆結果");
            Console.WriteLine("通過模擬當局物品介面、容量及換局攔截、兩步確認、重複點擊與未確認收據保留。");
        }
        finally
        {
            frames.Stop();
            stop.Cancel();
            Current()?.Close();
            await server.WaitAsync(TimeSpan.FromSeconds(3));
        }
    }
}
