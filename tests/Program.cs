using System;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SailingEra;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--quest-audit", ..]) return QuestGuideChecks.Audit(args[1..],Console.Out,Console.Error);
        if (args is ["--quest-continuity"]) return QuestContinuityChecks.Audit(Console.Out);
        bool smoke = args is ["--smoke"];
        bool world = args is [_, "--world"];
        if (!smoke && (args.Length is < 1 or > 2 || args[0].StartsWith("--") ||
            (args.Length == 2 && args[1] != "--ui" && !world)))
        {
            Console.Error.WriteLine("使用 --smoke 執行免存檔測試，或指定隔離樣本 GameData 的路徑。加上 --ui 只檢查介面，--world 只驗世界狀態。");
            return 2;
        }
        var work = Directory.CreateTempSubdirectory("SailingEraCheck-").FullName;
        Console.WriteLine($"隔離測試資料夾 {work}");
        var source = smoke ? Path.Combine(work, "GameData") : Game.Resolve(args[0]);
        if (Game.Same(source, Game.Local)) throw new IOException("請選擇隔離的存檔副本。");
        if (smoke)
        {
            Directory.CreateDirectory(Path.Combine(source, "PlayerData"));
            AnchorageChecks.Catalog();
            LiveInventoryChecks.Run();
        }
        else if (args.Length == 1)
        {
            Checks.Run(source, work);
            IndexedStorageChecks.Run(source,work);
            SlotCopyChecks.Run(source,work);
            EquipmentChecks.Run(source);
            RoleEquipmentChecks.Run(source);
            RoleLanguageChecks.Run(source);
            RoleTalentChecks.Run(source);
            CargoChecks.Run(source);
            CargoBatchChecks.Run(source);
            CollectibleChecks.Run(source);
            InventoryViewChecks.Run(source);
            FleetChecks.Run(source);
            ShipGearChecks.Run(source);
            ShipStatChecks.Run(source);
            HullLimitChecks.Run(source);
            FleetOrderChecks.Run(source);
            FleetCrewChecks.Run(source);
            ShipEntryChecks.Run(source);
            ShipReserveChecks.Run(source);
            ShipNameChecks.Run(source);
            ExplorationChecks.Run(source);
            SocialChecks.Run(source);
            CrewAssignmentChecks.Run(source);
            OfficerChecks.Run(source);
            CrewEmploymentChecks.Run(source);
            CalendarChecks.Run(source);
            CalendarEventChecks.Run(source);
            PortInvestmentChecks.Run(source);
            CommerceNameChecks.Run(source);
            MarketChecks.Run(source);
            DiscoveryChecks.Run(source);
            JournalFlagChecks.Run(source);
            DiscoveryReadingChecks.Run(source);
            AnchorageChecks.Run(source);
            VoyageResourcesChecks.Run(source);
            VoyagePreparationChecks.Run(source);
            WeatherChecks.Run(source);
        }

        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                if (!smoke && (world || args.Length == 1))
                {
                    if (Game.Build() != Game.Supported)
                    {
                        Console.WriteLine("未執行世界狀態驗收，請核對 Steam Build。");
                        if (world) { app.Shutdown(2); return; }
                    }
                    else await WorldChecks.Run(source, work);
                    if (world) { app.Shutdown(0); return; }
                }
                if (smoke || args.Length == 1)
                {
                    await InventoryPipeChecks.Run();
                    await InventoryServerChecks.Run();
                    await InventoryCommandChecks.Run();
                    await RealtimeChecks.Run();
                }
                if (smoke)
                {
                    await CheckBridge(source, work, smoke: true);
                    Console.WriteLine("免存檔測試通過。已驗證空目錄、物品圖鑑、32 項開發規格及模擬背包。");
                    app.Shutdown(0);
                    return;
                }
                await CheckWindow(source, work);
                await CheckBridge(source, work);
                Console.WriteLine("通過介面載入、切換槽位、草稿預覽、取消與唯讀限制。");
                if (Game.Build() == Game.Supported)
                {
                    await SaveEditorChecks.Run(source, work);
                    await SlotCopyChecks.RunUiAsync(source,work);
                    await RoleLanguageChecks.RunUiAsync(source,work);
                    await RoleTalentChecks.RunUiAsync(source,work);
                    await FleetEditorChecks.Run(source, work);
                    await ShipStatChecks.RunUiAsync(source,work);
                    await HullLimitChecks.RunUiAsync(source,work);
                    await ShipReserveChecks.RunUiAsync(source,work);
                    await ShipNameChecks.RunUiAsync(source,work);
                    await ShipTransferChecks.RunUiAsync(source,work);
                    await ShipModelTransferChecks.RunUiAsync(source,work);
                    await ShipModelReturnChecks.RunUiAsync(source,work);
                    await ShipMaterialChecks.RunUiAsync(source,work);
                    await InventoryViewChecks.RunUiAsync(source,work);
                    await WeatherChecks.RunUiAsync(source,work);
                    await ExplorationChecks.RunUiAsync(source,work);
                    await SocialChecks.RunUiAsync(source,work);
                    await OfficerChecks.RunUiAsync(source,work);
                    await CrewEmploymentChecks.RunUiAsync(source,work);
                    await CalendarChecks.RunUiAsync(source,work);
                    await PortInvestmentChecks.RunUiAsync(source,work);
                    await MarketChecks.RunUiAsync(source,work);
                    await DiscoveryChecks.RunUiAsync(source,work);
                    await DiscoveryReadingChecks.RunUiAsync(source,work);
                    await ReadingPreparationChecks.RunUiAsync(source,work);
                    await TavernGiftChecks.RunUiAsync(source,work);
                    await CargoBatchChecks.RunUiAsync(source,work);
                    await CheckGameSaveButton(source, work);
                    Console.WriteLine("通過遊戲存檔按鈕、取消確認、最終寫入、金額重讀、備份及相鄰槽位核對。");
                }
                else Console.WriteLine("未執行需要相符遊戲版本的介面寫回測試，請核對 Steam Build。");
                app.Shutdown(0);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    private static void Require(bool ok, string why)
    {
        if (!ok) throw new Exception("介面檢查失敗，" + why);
    }

    private static async Task CheckBridge(string source, string work, bool smoke = false)
    {
        var win = new BridgeWindow(false, source) { InventoryPipeName = $"SailingEra.Tests.{Guid.NewGuid():N}",
            ApplyBalance = RealtimeChecks.SimulateBalance,
            ApplyPort = RealtimePortChecks.Simulate,
            ControlPipeName = $"SailingEra.Controls.UI.{Guid.NewGuid():N}",
            ShowInTaskbar=false, ShowActivated=false,
            WindowStartupLocation=WindowStartupLocation.Manual, Left=-12000, Top=-12000 };
        win.Show();
        async Task Shot(string name)
        {
            await win.Dispatcher.InvokeAsync(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Capture(win, Path.Combine(work, name + ".png"));
        }
        await win.ScanAsync(smoke ? source : Path.Combine(work, "none"));
        Require(win.SlotChoice.Items.Count==0, "空存檔畫面");
        var navigation = win.Navigation.Children.OfType<System.Windows.Controls.Button>().ToArray();
        Require(navigation.Select(System.Windows.Automation.AutomationProperties.GetName).SequenceEqual(new[]
        {
            "即時修改","航行總覽","船艦與艙室","角色與技能","物品圖鑑","港口管理","探索與海圖","酒館與船員","日期與任務","世界狀態與攻略","金幣與備份","開發進度"
        }) && navigation.All(button=>button.ToolTip is string { Length: >0 }), "側欄分組順序與操作提示");
        win.Navigate(11);
        win.UpdateLayout();
        Require(WorldChecks.Find<System.Windows.Controls.TextBlock>(win.PageBody).Any(t=>t.Text=="尚未找到存檔"),
            "世界狀態空目錄沒有重選提示");
        win.Navigate(0);
        if (!smoke) await CheckSlots(win, source, Shot);
        win.Navigate(2);
        Require(win.Rows!.Items.Count==591,"物品清單");
        await Shot("catalog");
        win.Filter!.Text="酸橙汁";
        Require(win.Rows.Items.Count==1,"中文物品");
        win.Filter.Text="＃４２００３";
        Require(win.Rows.Items.Count==1,"全形物品編號");
        await CheckInventoryPage(win, Shot);
        await LiveItemEditorChecks.Run(win, Shot);
        win.Filter.Clear();
        win.Category!.SelectedIndex=1;
        Require(win.Rows.Items.Count==57,"物品分類");
        if (!smoke)
        {
            var portButton = navigation[5];
            ((IInvokeProvider)new ButtonAutomationPeer(portButton).GetPattern(PatternInterface.Invoke)).Invoke();
            await win.Dispatcher.InvokeAsync(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            Require(win.ActiveTab==3, "從側欄開啟港口管理");
            Require(win.Rows!.Items.Count==168, "港口清單");
            await Shot("ports");
            win.Filter!.Text="杭州";
            Require(win.Rows.Items.Count==1,"港口搜尋");
        }
        win.Navigate(4);
        int[] expected={4,7,4,6,3,3,5};
        Require(win.Category!.Items.Count==7, "七大系統");
        for(int i=0;i<7;i++)
        {
            win.Category.SelectedIndex=i;
            Require(((System.Windows.Controls.StackPanel)win.PageBody.Children[1]).Children.Count==expected[i],"分項規格 "+i);
        }
        await Shot("roadmap");
        win.Width=960;
        win.Height=620;
        await RealtimeChecks.Page(win,Shot);
        win.Category!.SelectedIndex=0;
        win.Navigate(2);
        await Shot("catalog-compact");
        foreach (FrameworkElement detail in new FrameworkElement[] { win.BagButton!, win.BagInfo! })
        {
            double bottom = detail.TranslatePoint(new Point(0, detail.ActualHeight), win.Viewport).Y;
            Require(bottom <= win.Viewport.ActualHeight, "最小視窗須完整顯示背包按鈕與讀取狀態");
        }
        win.Navigate(0);
        await Shot("compact");
        win.Close();
        if (!smoke) Console.WriteLine("通過開發版選單切槽、角色切換、圖鑑、港口與 32 項規格驗收。");
    }

    private static async Task CheckInventoryPage(BridgeWindow win, Func<string, Task> shot)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        async Task WaitFor(Func<bool> ready)
        {
            while (!ready()) await Task.Delay(20, token);
        }
        void Click() => win.BagButton!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        NamedPipeServerStream Server() => new(win.InventoryPipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Message, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        async Task Accept(NamedPipeServerStream server)
        {
            await server.WaitForConnectionAsync(token);
            var bytes = new byte[512];
            int n = await server.ReadAsync(bytes, token);
            using var json = JsonDocument.Parse(bytes.AsMemory(0, n));
            Require(json.RootElement.GetProperty("ItemTid").GetInt32() == 42003, "只查選定的酸橙汁");
        }

        Require(win.BagButton!.IsEnabled, "一般物品可獨立查詢當局背包");
        Click();
        await WaitFor(() => win.BagInfo!.Text.Contains("未連上即時模組"));
        Require(win.LiveStatus.Text == "未連接遊戲" && !win.BagInfo!.Text.Contains("持有"), "未安裝模組時不假設持有量");
        using (var server = Server())
        {
            Click();
            await Accept(server);
            var bag = new BagView(new ItemTarget(Guid.NewGuid(), "背包", 42003), 2, 5, 2);
            var reply = new InventoryPipe.Reply(InventoryPipe.Protocol, Game.Supported, Guid.NewGuid(), 153, 175, bag);
            await server.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(reply), token);
            await WaitFor(() => win.BagInfo!.Text.Contains("持有 2 件"));
            Require(win.BagInfo!.Text.Contains("阿布杜拉") && win.BagInfo.Text.Contains("亞丁")
                && win.BagInfo.Text.Contains("背包") && win.BagInfo.Text.Contains("可再加入 5 件"), "當局主角、港口、容器與容量");
            await shot("inventory-read");
        }
        await WaitFor(() => win.BagInfo!.Text.Contains("中斷"));
        Require(!win.BagInfo!.Text.Contains("持有"), "斷線後清除數量");
        // 以隔離樣本第 3、7 槽的酸橙汁數量模擬換局。第二局必須重新查詢。
        using (var server = Server())
        {
            Click();
            await Accept(server);
            var bag = new BagView(new ItemTarget(Guid.NewGuid(), "背包", 42003), 2, null, null);
            var reply = new InventoryPipe.Reply(InventoryPipe.Protocol, Game.Supported, Guid.NewGuid(), 154, 212, bag);
            await server.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(reply), token);
            await WaitFor(() => win.BagInfo.Text.Contains("可加入件數未知"));
            Require(win.BagInfo.Text.Contains("持有 2 件") && win.BagInfo.Text.Contains("雲睦") &&
                win.BagInfo.Text.Contains("杭州"), "容量未知時仍顯示持有量");
            await shot("inventory-unknown-room");
            Require(await server.ReadAsync(new byte[512], token) > 0, "等待下一次當局查詢");
            var next = reply with { HeroId = 151, PortId = 0,
                Bag = bag with { Target = bag.Target with { SessionId = Guid.NewGuid() }, Count = 4 } };
            await server.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(next), token);
            await WaitFor(() => win.BagInfo.Text.Contains("已切換"));
            Require(!win.BagInfo.Text.Contains("持有") && win.LiveStatus.Text == "未連接遊戲", "換局後清除舊資料並停止讀取");
        }
        using (var server = Server())
        {
            Click();
            await Accept(server);
            var empty = new BagView(new ItemTarget(Guid.NewGuid(), "背包", 42003), 0, 0, 1);
            var reply = new InventoryPipe.Reply(InventoryPipe.Protocol, Game.Supported, Guid.NewGuid(), 154, 0, empty);
            await server.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(reply), token);
            await WaitFor(() => win.BagInfo.Text.Contains("持有 0 件"));
            Require(win.BagInfo.Text.Contains("可再加入 0 件") && win.BagInfo.Text.Contains("尚未同步"), "區分零、滿載及畫面差異");
            Click();
            Require(!win.BagInfo.Text.Contains("持有") && win.LiveStatus.Text == "未連接遊戲", "手動停止時清除讀值");
        }
        using (var slow = Server())
        {
            Click();
            await Accept(slow);
            win.Filter!.Text = "42001";
            win.Filter.Text = "42003";
            Require(await slow.ReadAsync(new byte[1], token) == 0, "換物品時關閉前一次查詢");
            Require(!win.BagInfo.Text.Contains("持有") && win.BagButton.IsEnabled, "切走再選回時作廢舊請求");
        }
        win.Filter!.Text = "查無此物品";
        Require(!win.BagButton.IsEnabled, "空清單不能查詢");
        win.Filter.Clear();
        win.Category!.SelectedIndex = 2;
        Require(!win.BagButton.IsEnabled, "其他品類不使用一般物品的背包");
        win.Category.SelectedIndex = 0;
        win.Filter.Text = "42003";
        using (var server = Server())
        {
            Click();
            await Accept(server);
            win.Navigate(4);
            Require(await server.ReadAsync(new byte[1], token) == 0, "換頁關閉背包連線");
            win.Navigate(2);
            Require(!win.BagInfo!.Text.Contains("持有"), "重開圖鑑沒有過期數量");
        }
        Console.WriteLine("通過圖鑑唯讀連線、斷線、切換目標及換頁。資料來自測試端，未連接遊戲。");
    }

    private static async Task CheckSlots(BridgeWindow win, string source, Func<string, Task> shot)
    {
        await win.ScanAsync(source,0);
        Require(win.SlotChoice.Items.Count==8 && win.SelectedSlot==0, "存檔選單");
        Require(win.SlotChoice.SelectedItem.ToString()!.StartsWith("自動存檔 0") &&
            win.SlotChoice.SelectedItem.ToString()!.Contains("阿布杜拉"), "存檔選單名稱");
        Require(Equals(win.SlotChoice.ToolTip,win.SlotChoice.SelectedItem.ToString()), "選擇存檔的收合提示");
        await shot("overview");
        var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var clock = new System.Windows.Threading.DispatcherTimer { Interval=TimeSpan.FromMilliseconds(60) };
        clock.Tick += (_, _) =>
        {
            var editor=Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(w=>w.Owner==win && w.IsVisible);
            if (editor==null) return;
            clock.Stop();
            bool same = editor.SlotTitle.Text.Contains("PlayerData\\0") && editor.Slots.Items.Count==8;
            editor.Close();
            opened.TrySetResult(same);
        };
        clock.Start();
        win.Navigate(5);
        Require(await opened.Task.WaitAsync(TimeSpan.FromSeconds(8)), "進入金幣工具時選取相同槽位");
        for (int n=0;n<160 && !win.SlotChoice.IsEnabled;n++) await Task.Delay(25);
        Require(win.SlotChoice.IsEnabled && win.SelectedSlot==0,"從金幣工具返回後重新讀取");
        win.SlotChoice.IsDropDownOpen=true;
        await win.Dispatcher.InvokeAsync(() => {}, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Require(win.SlotChoice.ItemContainerGenerator.ContainerFromIndex(2) is System.Windows.Controls.ComboBoxItem option &&
            Equals(option.ToolTip,win.SlotChoice.Items[2].ToString()), "選擇存檔的下拉項目提示");
        win.SlotChoice.SelectedIndex=2;
        win.SlotChoice.IsDropDownOpen=false;
        int? keep=win.SelectedSlot;
        Require(keep!=0, "選單切槽");
        await win.ScanAsync(source,keep);
        Require(win.SelectedSlot==keep,"重掃保留選取");
        await win.ScanAsync(source,0);
        win.Navigate(1);
        await shot("people");
        Require(win.People!.Items.Count==2, "兩位夥伴");
        win.People.SelectedIndex=1;
        await win.ScanAsync(source,7);
        Require(win.People.Items.Count==20, "角色頁切槽");
    }

    private static async Task CheckWindow(string source, string work)
    {
        string? build = Game.Build();
        Console.WriteLine($"Steam Build {build ?? "未安裝"}");
        var w = new MainWindow(false) { ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000 };
        w.Show();
        await w.LoadFolder(Path.Combine(work, "Missing"));
        Require(w.Slots.Items.Count == 0 && w.EmptyPanel.IsVisible, "空資料夾");
        var chosen = Game.Resolve(Path.Combine(source, "PlayerData"));
        Require(Game.Same(source, chosen), "手動指定 PlayerData");
        await w.LoadFolder(chosen, 2);
        Require(w.Slots.Items.Count == 8 && w.Slots.SelectedIndex == 2 && w.Editor.IsVisible, "載入槽位");
        w.Slots.SelectedIndex = 3;
        Require(w.SlotTitle.Text.Contains("PlayerData\\3"), "槽位切換");
        w.Slots.SelectedIndex = 2;
        var row = (SlotRow)w.Slots.SelectedItem;
        var file = row.File!;
        string original = w.Amount.Text;
        Require(!w.CommitButton.IsEnabled && !w.ExportButton.IsEnabled, "沒有變更時啟用寫入");
        if (build == Game.Supported)
        {
            Require(w.Amount.IsEnabled, "支援版本鎖定");
            foreach (string invalid in new[] { "0", "-1", "10,00", "", "9999999999", "1.5" })
            {
                w.Amount.Text = invalid;
                Require(!w.CommitButton.IsEnabled && !w.ExportButton.IsEnabled, "不合法輸入 " + invalid);
            }
            long target = file.Coins + 100000;
            w.Amount.Text = Game.Number(target);
            Require(w.CommitButton.IsEnabled && w.ExportButton.IsEnabled &&
                w.After.Text == Game.Number(target) && w.DraftState.Text.Contains("尚未儲存"), "金額差異");
        }
        else Require(!w.Amount.IsEnabled, "未確認版本可寫入");
        Capture(w, Path.Combine(work, "preview.png"));
        w.Width = 910;
        w.Height = 650;
        await w.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        Capture(w, Path.Combine(work, "small.png"));
        w.Amount.Text = original;
        Require(!w.CommitButton.IsEnabled && !w.ExportButton.IsEnabled, "取消草稿");
        await w.LoadFolder(chosen, row.Slot);
        Require(((SlotRow)w.Slots.SelectedItem).Snapshot!.Fingerprint == row.Snapshot!.Fingerprint, "重掃後選取");
        string incomplete = Path.Combine(work, "缺少索引");
        Directory.CreateDirectory(Path.Combine(incomplete, "PlayerData"));
        File.WriteAllBytes(Path.Combine(incomplete, "PlayerData", "2"), row.Snapshot.Data);
        await w.LoadFolder(incomplete);
        Require(!w.Amount.IsEnabled && !w.ExportButton.IsEnabled && !w.CommitButton.IsEnabled && !w.RestoreButton.IsEnabled, "缺索引仍可編輯");
        w.Close();
    }

    private static async Task CheckGameSaveButton(string source, string work)
    {
        string local = Path.Combine(work, "模擬本機存檔", "GameData");
        string backups = Path.Combine(work, "模擬本機備份");
        foreach (string sub in new[] { "PlayerData", "PlayerDataHistory" })
        {
            string dir = Directory.CreateDirectory(Path.Combine(local, sub)).FullName;
            foreach (string item in Directory.EnumerateFiles(Path.Combine(source, sub)))
                File.Copy(item, Path.Combine(dir, Path.GetFileName(item)));
        }

        const int slot = 0;
        string primary = Path.Combine(local, "PlayerData", "0");
        var initial = SlotSnapshot.Open(local, slot);
        var neighbor = SlotSnapshot.Open(local, 1);
        var original = new SaveFile(initial.Data, slot);
        long target = original.Coins == 200000 ? 300000 : 200000;
        MessageBoxResult response = MessageBoxResult.No;
        var confirmation = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var outcome = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        MessageBoxResult Dialog(string text, string title, MessageBoxButton buttons, MessageBoxImage image)
        {
            if (buttons == MessageBoxButton.YesNo)
            {
                confirmation.TrySetResult(text);
                return response;
            }
            if (image == MessageBoxImage.Warning) outcome.TrySetException(new IOException(text));
            else outcome.TrySetResult(text);
            return MessageBoxResult.OK;
        }
        var window = new MainWindow(false, local, backups, Dialog)
        {
            ShowInTaskbar = false, ShowActivated = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -12000, Top = -12000
        };
        window.Show();
        await window.LoadFolder(local, slot);
        Require((string)window.CommitButton.Content == "儲存到遊戲存檔", "本機存檔按鈕文字");
        string formatted = target.ToString("N0", CultureInfo.InvariantCulture);
        window.Amount.Text = string.Concat(formatted.Select(c => c == ',' ? '，' : (char)('０' + c - '0')));
        Require(window.CommitButton.IsEnabled && window.After.Text == formatted, "支援全形千分位金額");
        var peer = new ButtonAutomationPeer(window.CommitButton);
        var button = (IInvokeProvider)peer.GetPattern(PatternInterface.Invoke);
        button.Invoke();
        string proposed = await confirmation.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Require(proposed.Contains(primary) && proposed.Contains(backups) && proposed.Contains(formatted), "存檔確認需標示實際目標");
        Require(SlotSnapshot.Open(local, slot).Fingerprint == initial.Fingerprint &&
            !Directory.Exists(backups) && window.CommitButton.IsEnabled, "取消確認後保留草稿");

        // 遊戲只更新共用索引時，先攔截舊畫面的寫入，再確認重讀可沿用草稿。
        string indexBackup = Path.Combine(local, "PlayerDataHistory", "0.old");
        byte[] external = File.ReadAllBytes(indexBackup);
        external[^1] ^= 1;
        File.WriteAllBytes(indexBackup, external);
        string refreshedFingerprint = SlotSnapshot.Open(local, slot).Fingerprint;
        response = MessageBoxResult.Yes;
        button.Invoke();
        try
        {
            await outcome.Task.WaitAsync(TimeSpan.FromSeconds(20));
            throw new InvalidOperationException("過期的索引仍允許寫入");
        }
        catch (IOException ex) when (ex.Message.Contains("共用索引已有更新")) { }
        Require(File.ReadAllBytes(primary).AsSpan().SequenceEqual(initial.Data) &&
            !Directory.Exists(backups), "寫入衝突時保留原槽");
        var refresh = (IInvokeProvider)new ButtonAutomationPeer(window.RefreshButton).GetPattern(PatternInterface.Invoke);
        refresh.Invoke();
        for (int ticks = 0; ticks < 200 && !window.Status.Text.Contains("目標金額已保留"); ticks++)
            await Task.Delay(25);
        Require(window.Status.Text.Contains("目標金額已保留") &&
            window.After.Text == formatted && window.CommitButton.IsEnabled, "重新讀取後保留草稿");

        outcome = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        response = MessageBoxResult.Yes;
        button.Invoke();
        string saved = await outcome.Task.WaitAsync(TimeSpan.FromSeconds(20));
        Require(saved.Contains("已儲存到遊戲存檔 0") && saved.Contains(formatted) &&
            window.Before.Text == formatted && !window.CommitButton.IsEnabled, "讀回並回報金額");
        original.Verify(File.ReadAllBytes(primary), target);
        string backup = Directory.GetDirectories(backups).Single();
        Require(SlotSnapshot.ReadBackup(backup).Fingerprint == refreshedFingerprint &&
            SlotSnapshot.Open(local, 1).Data.AsSpan().SequenceEqual(neighbor.Data), "備份與相鄰槽位");
        window.Close();
    }

    internal static void Capture(Window w, string path)
    {
        w.UpdateLayout();
        var view = (FrameworkElement)w.Content;
        var bitmap = new RenderTargetBitmap((int)view.ActualWidth, (int)view.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var output = File.Create(path);
        png.Save(output);
    }
}
