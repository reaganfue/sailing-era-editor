using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;

namespace SailingEra;

public partial class BridgeWindow
{
    private static readonly Dictionary<int,string> PortNames = Lines("PortNames.tsv")
        .Select(s=>s.Split('\t')).ToDictionary(s=>int.Parse(s[0]),s=>s[1]);
    private static string PortName(int id) => PortNames.GetValueOrDefault(id) ?? WorldPorts.Name(id);
    private sealed record Item(string Category, int Id, string Name)
    {
        internal ToolTip Tip(string info)
        {
            string type = Subgroup.Length == 0 ? Group : $"{Group}　／　{Subgroup}";
            var text = Note("",Dark);
            text.MaxWidth=370;
            text.Inlines.Add(new Run($"{Name}　#{Id}　·　{type}") { FontWeight=FontWeights.Bold });
            if (Category != "圖鑑外")
            {
                if (SaveFile.HiddenCargo(Id)) text.Inlines.Add("\n原版圖鑑隱藏貨品");
                string description=DiscoveryCatalog.Current.ItemDescription(Id);
                text.Inlines.Add("\n"+(description.Length==0 ? "未取得對應版本的本機物品說明。" : description));
                if (Category=="裝備") text.Inlines.Add(new Run("\n裝備效果　"+GearEffects(Id)) { Foreground=Ink(Teal) });
            }
            if (info.Length>0) text.Inlines.Add(new Run("\n\n"+info) { Foreground=Ink(Muted) });
            return new ToolTip { Content=text, Padding=new Thickness(12,8,12,8),
                Background=Brushes.White, BorderBrush=Ink("#C9D9DE") };
        }
        public string Group => Category switch { "裝備" => "船員裝備", "貨物" => "交易貨品", _ => Category };
        public string Subgroup => Category switch
        {
            "裝備" => SaveFile.EquipmentCategory(Id),
            "貨物" => SaveFile.CargoCategory(Id),
            "船材" => SaveFile.MaterialCategory(Id),
            _ => ""
        };
    }
    private static readonly Item[] Items = Lines("ItemCatalog.tsv").Select(s=>s.Split('\t'))
        .Select(s=>new Item(s[0],int.Parse(s[1]),s[2])).ToArray();
    internal TextBox? Filter { get; private set; }
    internal ComboBox? Category { get; private set; }
    internal ComboBox? Subcategory { get; private set; }
    internal string InventoryPipeName { get; init; } = InventoryPipe.Name;
    internal Button? BagButton { get; private set; }
    internal TextBlock? BagInfo { get; private set; }
    private CancellationTokenSource? readingBag;
    internal DataGrid? Rows { get; private set; }
    private string itemQuery="", subgroup="";
    private int category, section, itemId;
    private static string Query(string s) => s.Trim().Normalize(NormalizationForm.FormKC).TrimStart('#');
    private Border SearchBox(string name, string query)
    {
        Filter = new TextBox { Text=query, BorderThickness=new Thickness(0), Background=Brushes.Transparent, VerticalContentAlignment=VerticalAlignment.Center, Foreground=Ink(Dark) };
        System.Windows.Automation.AutomationProperties.SetName(Filter,name);
        var help = LabelText(name,14,Muted);
        help.IsHitTestVisible=false;
        void Update()=> help.Visibility=string.IsNullOrEmpty(Filter.Text)?Visibility.Visible:Visibility.Collapsed;
        Filter.TextChanged += (_,_)=> Update();
        Update();
        var overlay=new Grid();
        overlay.Children.Add(help);
        overlay.Children.Add(Filter);
        var panel = new DockPanel();
        var icon=Symbol("M8 1 A7 7 0 1 1 7.9 1 M13 13L20 20",Muted,16);
        icon.Margin = new Thickness(0,0,9,0);
        panel.Children.Add(icon);
        panel.Children.Add(overlay);
        return new Border { Height=40, Padding=new Thickness(12,0,8,0), Background=Brushes.White, BorderBrush=Ink("#C9D9DE"),
            CornerRadius=new CornerRadius(7),BorderThickness=new Thickness(1),Child=panel };
    }
    private DataGrid ListGrid(params (string Title,string Member,int Ratio,bool Format)[] columns)
    {
        var rows=Rows=new DataGrid();
        // 留出各頁的操作列、地點用途及限制說明。小視窗至少顯示表頭與三列。
        int reserved = tab switch { 3 => 323, 7 => 348, 8 => 284, 9 => 356, _ => 274 };
        rows.SetBinding(HeightProperty,new Binding("ActualHeight"){Source=Viewport,
            Converter=new AvailableHeight(reserved),Mode=BindingMode.OneWay});
        foreach (var (title,member,ratio,format) in columns)
            rows.Columns.Add(new DataGridTextColumn { Header=title, Width=new DataGridLength(ratio,DataGridLengthUnitType.Star),
                Binding=new Binding(member){StringFormat=format?"{0:N0}":null}, SortMemberPath=member });
        return rows;
    }
    private sealed class AvailableHeight(int reserved) : IValueConverter
    {
        public object Convert(object value,Type type,object parameter,System.Globalization.CultureInfo culture) =>
            Math.Max(162, (double)value - reserved);
        public object ConvertBack(object value,Type type,object parameter,System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }
    private void StopBag(string message = "已停止讀取當局背包。")
    {
        var active = readingBag;
        if (active == null) return;
        readingBag = null;
        active.Cancel();
        UpdateLiveBag(null);
        BagButton!.Content = "讀取當局背包";
        BagInfo!.Text = message;
        BagInfo.Foreground = Ink(Muted);
        LiveStatus.Text = "未連接遊戲";
        LiveStatus.Foreground = Ink("#7D632F");
        LiveDot.Fill = Ink("#D19943");
    }

    private async Task ReadBagAsync(int itemTid)
    {
        using var current = new CancellationTokenSource();
        readingBag = current;
        liveReceipt!.Visibility = Visibility.Collapsed;
        BagButton!.Content = "停止讀取";
        BagInfo!.Text = "正在連接遊戲端模組…";
        LiveStatus.Text = "連接中";
        string message = "背包連線中斷，請重新讀取。";
        try
        {
            await foreach (var reply in InventoryPipe.WatchAsync(InventoryPipeName, itemTid, current.Token))
            {
                // 換頁或重選同一物品時，舊回覆仍可能在介面佇列中。
                if (readingBag != current) return;
                var bag = reply.Bag;
                string context = LiveBagContext(reply);
                string counts = $"持有 {Number(bag.Count)} 件，" +
                    (bag.Room is int room ? $"可再加入 {Number(room)} 件" : "可加入件數未知");
                if (bag.VisibleCount is int shown && shown != bag.Count)
                    counts += $"（遊戲畫面顯示 {Number(shown)} 件，尚未同步）";
                BagInfo.Text = $"當局　{context}　{counts}";
                UpdateLiveBag(reply);
                BagInfo.Foreground = LiveStatus.Foreground = LiveDot.Fill = Ink(Teal);
            }
        }
        catch (OperationCanceledException) when (current.IsCancellationRequested) { return; }
        catch (TimeoutException ex) { message = ex.Message; }
        catch (InvalidDataException ex) { message = ex.Message; }
        catch (UnauthorizedAccessException) { message = "無法存取背包，請確認遊戲與修改器使用同一個 Windows 帳戶。"; }
        catch (IOException) { message = "背包連線中斷，請確認遊戲端模組後重新讀取。"; }
        finally
        {
            if (readingBag == current) StopBag(message);
        }
    }

    private void CatalogPage()
    {
        var total = Badge("");
        var view = new InventoryView(selected?.File);
        var source = Menu("存檔容器",new[] {"背包與貨艙","背包","艦隊貨艙","港口倉庫"});
        source.Width = 142;
        source.SelectedIndex = inventoryContainer;
        var stores = Menu("倉庫港口",view.Stores);
        stores.SelectedIndex = warehousePort==0 && view.Stores.Length>0 ? 0 :
            Array.FindIndex(view.Stores,s=>s.Store.PortId==warehousePort);
        var owned = new CheckBox { Content="只看持有",IsChecked=heldOnly,VerticalAlignment=VerticalAlignment.Center };
        var capacity = LabelText("",13,Muted);
        var groupNames = Items.Select(i=>i.Group).Distinct().Prepend("全部分類").Append("圖鑑外").ToArray();
        var groups = Category = Menu("物品分類",Array.Empty<string>());
        groups.Width = 146;
        var types = Subcategory = new ComboBox { Width=145 };
        bool Warehouse() => source.SelectedIndex==3;
        CargoStore? Store() => (stores.SelectedItem as WarehouseOption)?.Store;
        void SelectGroup(string name)
        {
            if (name=="船員裝備" && source.SelectedIndex>=2) source.SelectedIndex=1;
            if (name=="交易貨品" && source.SelectedIndex==1) source.SelectedIndex=2;
            Filter!.Clear();
            groups.SelectedItem = name;
            types.SelectedIndex = 0;
        }
        var shortcuts = Split(ActionButton("船員裝備",()=>SelectGroup("船員裝備")),
            ActionButton("交易貨品",()=>SelectGroup("交易貨品")),gap:8);
        Heading("表格顯示存檔持有量，含穿戴中的裝備。當局讀值列在下方。",Split(total,shortcuts,gap:8));
        System.Windows.Automation.AutomationProperties.SetName(types,"物品細類");
        var status = new Grid();
        status.Children.Add(capacity);
        status.Children.Add(stores);
        var line = new DockPanel();
        DockPanel.SetDock(source,Dock.Left);
        DockPanel.SetDock(owned,Dock.Right);
        status.Margin=new Thickness(12,0,12,0);
        line.Children.Add(source);
        line.Children.Add(owned);
        line.Children.Add(status);
        Add(line,10);
        Add(Split(SearchBox("輸入名稱、編號或細類",itemQuery),Split(groups,types,gap:8)),8);
        var grid=ListGrid(("編號","Id",13,false),("物品名稱","Name",24,false),("分類","Group",16,false),
            ("細類","Subgroup",14,false),("持有","Quantity",10,true),("穿戴","Worn",10,true),("未穿戴","Free",12,true));
        var rowStyle=new Style(typeof(DataGridRow));
        rowStyle.Setters.Add(new Setter(ToolTipProperty,new Binding(nameof(InventoryLine.Tip))));
        rowStyle.Setters.Add(new Setter(ToolTipService.InitialShowDelayProperty,250));
        rowStyle.Setters.Add(new Setter(ToolTipService.ShowDurationProperty,20000));
        grid.RowStyle=rowStyle;
        grid.SetBinding(HeightProperty,new Binding("ActualHeight"){Source=Viewport,
            Converter=new AvailableHeight(312),Mode=BindingMode.OneWay});
        foreach (var col in grid.Columns.Cast<DataGridTextColumn>().Skip(4))
            ((Binding)col.Binding).TargetNullValue="—";
        Item? Current() => (grid.SelectedItem as InventoryLine)?.Item;
        Item? Target() => Warehouse() ? null : Current();
        var itemText=LabelText("",14,Dark,true);
        var info = BagInfo = LabelText("",13,Muted,false,new Thickness(0,6,0,0));
        info.TextWrapping = TextWrapping.Wrap;
        var read = BagButton = ActionButton("讀取當局背包", async () =>
        {
            if (readingBag != null) StopBag();
            else if (Target() is { Category: "一般物品" } item) await ReadBagAsync(item.Id);
        });
        read.Background = read.BorderBrush = Ink(Teal);
        read.Foreground = Brushes.White;
        read.MinWidth = 117;
        read.ToolTip = "讀取遊戲當局的主角、所在地與持有量。在港內或海上可加入已持有的一般物品，請先結束批次丟棄。";
        var give = liveGive = Primary("加入當局", () =>
        {
            if (Target() is { Category: "一般物品" } item && liveBag is { } preview &&
                preview.Bag.Target.ItemTid == item.Id && LiveGiveIssue(preview) == null)
                EditLiveItem(item, preview);
        });
        give.Margin = new Thickness(10,0,0,0);
        give.Visibility = Visibility.Collapsed;
        var receipt = liveReceipt = Note("");
        receipt.Visibility = Visibility.Collapsed;
        var add = Primary("加入背包", () =>
        {
            if (Current() is not { Category: "裝備" or "貨物" or "船材" or "書籍" or "藏寶圖" } item) return;
            var store=Warehouse() ? Store() : null;
            if (Warehouse() && (store==null || item.Category!="貨物" || view.Hold==null)) return;
            Edit(row => ItemEditor(row,item,store));
        });
        add.Margin = new Thickness(10,0,0,0);
        var quantity = ActionButton("存檔數量", () =>
        {
            if (Current() is not { Category: "一般物品" or "貨物" or "船材" } item) return;
            var store=Warehouse() ? Store() : null;
            if (Warehouse() && (store==null || item.Category!="貨物" || view.Hold==null)) return;
            Edit(row => StockEditor(row,item,store));
        });
        quantity.Margin = new Thickness(10,0,0,0);
        foreach (var button in new[]{add,quantity,give})
        {
            ToolTipService.SetShowOnDisabled(button,true);
            ToolTipService.SetInitialShowDelay(button,250);
            ToolTipService.SetShowDuration(button,20000);
        }
        var batch = ActionButton("品質與成本", () =>
        {
            if (Current() is not { Category: "貨物" } item) return;
            var store=Warehouse() ? Store() : null;
            if (Warehouse() && (store==null || view.Hold==null)) return;
            Edit(row => CargoBatchEditor(row,item,store));
        });
        batch.Margin = new Thickness(10,0,0,0);
        var copy=ActionButton("複製物品編號",()=>
        {
            if (Current() is not Item current) return;
            try { Clipboard.SetText(current.Id.ToString()); itemText.Text=$"已複製  #{current.Id}   {current.Name}"; }
            catch (System.Runtime.InteropServices.ExternalException) { itemText.Text="剪貼簿忙碌，請稍後重試。"; }
        });
        void Detail()
        {
            RefreshStock();
            var entry=grid.SelectedItem as InventoryLine;
            itemText.ToolTip=entry?.Tip;
            add.ToolTip=add.Visibility==Visibility.Visible ? entry?.Item.Tip(info.Text.Trim()) : null;
            quantity.ToolTip=quantity.Visibility==Visibility.Visible ? entry?.Item.Tip("設定所選存檔的最終件數。\n"+info.Text.Trim()) : null;
        }
        void RefreshStock()
        {
            StopBag();
            receipt.Visibility = Visibility.Collapsed;
            if (Current() is Item selectedItem) itemId = selectedItem.Id;
            copy.IsEnabled=grid.SelectedItem!=null;
            bool hidden=Current() is Item chosenCargo && SaveFile.HiddenCargo(chosenCargo.Id);
            quantity.Content=Warehouse() ? "倉庫數量" : "存檔數量";
            batch.Content=Warehouse() ? "倉庫品質與成本" : "品質與成本";
            batch.ToolTip=Warehouse() ? "調整所選商港普通貨品的品質或買入成本。" : "調整艦隊貨品的品質或買入成本，查閱各商港倉庫持有量。";
            quantity.Visibility = !hidden && Current() is { Category: "一般物品" or "貨物" or "船材" }
                ? Visibility.Visible : Visibility.Collapsed;
            bool verified = grid.SelectedItem is InventoryLine { Quantity: not null };
            quantity.IsEnabled = verified && quantity.Visibility==Visibility.Visible && selected?.Index != null;
            batch.Visibility = !hidden && Current() is { Category: "貨物" } ? Visibility.Visible : Visibility.Collapsed;
            batch.IsEnabled = verified && batch.Visibility==Visibility.Visible;
            if (Warehouse())
            {
                quantity.IsEnabled &= Store()!=null && view.Hold!=null;
                batch.IsEnabled &= Store()!=null && view.Hold!=null && grid.SelectedItem is InventoryLine { Quantity: >0 };
            }
            itemText.Text=Current() is Item current ? $"{current.Name}     #{current.Id}" : "查無符合的物品";
            read.IsEnabled = Target() is { Category: "一般物品" };
            bool canAdd = Current() is { Category: "裝備" or "貨物" or "船材" or "書籍" or "藏寶圖" };
            add.Content=Warehouse() ? "加入港口倉庫" : Current()?.Category switch
            {
                "裝備"=>"加入船員背包", "船材" or "書籍" or "藏寶圖"=>"加入背包", _=>"加入艦隊貨艙"
            };
            read.Visibility = read.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            add.Visibility = canAdd ? Visibility.Visible : Visibility.Collapsed;
            add.IsEnabled = false;
            if (Warehouse() && !canAdd)
            {
                info.Text=Store() is not CargoStore store ? view.StoreIssue :
                    $"{PortName(store.PortId)}  #{store.PortId}　·　" +
                    (grid.SelectedItem is InventoryLine entry ? $"倉庫持有 {entry.Quantity} 件" :
                        store.Units.Length==0 ? "此倉庫為空" : "請調整搜尋條件") +
                    (heldOnly && grid.SelectedItem==null ? "。取消「只看持有」即可選擇新貨品。" : "");
                return;
            }
            if (grid.SelectedItem is InventoryLine { Item.Category: "圖鑑外" } unknown)
            {
                info.Text=$"{unknown.Container}持有 {unknown.Quantity} 件。未核對物品定義，僅供查閱。";
                return;
            }
            if (!verified && selected?.File!=null && Current() is Item unavailable)
            {
                info.Text=unavailable.Category=="貨物" ? view.HoldIssue : view.BagIssue;
                return;
            }
            if (canAdd && Current() is Item chosen)
            {
                if (selected?.File == null) { info.Text = "請先選擇存檔，再加入物品。"; return; }
                try
                {
                    var stock = Stock(selected.File,chosen,Warehouse() ? Store() : null);
                    string issue=selected.Index==null ? selected.Error ?? "無法核對存檔索引。" :
                        Warehouse() && view.Hold==null ? "無法核對艦隊貨品識別碼，僅供查閱。" : stock.Reason;
                    info.Text=stock.Description+(hidden ? "　·　原版圖鑑隱藏" : "")+"　"+issue;
                    add.IsEnabled=stock.Room>0 && issue.Length==0;
                    if (quantity.IsEnabled && stock.Reason.Length!=0)
                        quantity.IsEnabled=Warehouse() ? SaveFile.WarehouseStock(Store()!,chosen.Id).Reason.Length==0 :
                            selected.File.ReadInventoryStock(chosen.Id).Reason.Length==0;
                }
                catch (InvalidDataException ex) { info.Text=ex.Message; quantity.IsEnabled=false; }
                return;
            }
            info.Text = read.IsEnabled ? "讀取當局背包需另備模組，與所選存檔無關。"
                : grid.SelectedItem == null ? "請調整搜尋條件。" : "此類物品僅供查閱。";
            if (read.IsEnabled && selected?.File is SaveFile save && Target() is Item normal)
            {
                try
                {
                    var stock=save.ReadInventoryStock(normal.Id);
                    info.Text=$"存檔數量 {stock.Quantity} 件　" + (stock.Reason.Length==0 ? info.Text : stock.Reason);
                    quantity.IsEnabled = selected.Index != null && stock.Reason.Length==0;
                }
                catch(InvalidDataException ex) { info.Text=ex.Message; quantity.IsEnabled=false; }
            }
        }
        bool changing=false;
        InventoryLine[] listings=[];
        void Update()
        {
            if (changing) return;
            itemQuery=Filter!.Text;
            category=Math.Max(0,Array.IndexOf(groupNames,groups.SelectedItem as string));
            heldOnly=owned.IsChecked==true;
            string q=Query(itemQuery);
            subgroup = types.SelectedIndex > 0 ? (string)types.SelectedItem : "";
            var found=listings.Where(i=>(category<=0 || i.Group==groupNames[category])
                && (heldOnly ? i.Quantity>0 : inventoryContainer!=0 || category>0 || i.Group!="圖鑑外")
                && (subgroup=="" || i.Subgroup==subgroup)
                && (i.Name.Contains(q,StringComparison.OrdinalIgnoreCase) || i.Id.ToString().Contains(q)
                    || i.Subgroup.Contains(q,StringComparison.OrdinalIgnoreCase))).ToArray();
            int keep = Array.FindIndex(found, i => i.Id == itemId);
            grid.ItemsSource=found;
            grid.SelectedIndex=found.Length==0 ? -1 : Math.Max(0,keep);
            if (keep > 0) grid.ScrollIntoView(found[keep]);
            ((TextBlock)total.Child).Text=$"{found.Length} 項";
            Detail();
        }
        void Subgroups(string keep)
        {
            var group=groups.SelectedIndex==0 && inventoryContainer>=2 ? "交易貨品" : (string)groups.SelectedItem;
            var list = Items.Where(i => i.Group == group && i.Subgroup != "")
                .Select(i=>i.Subgroup).Distinct().Prepend("全部細類").ToArray();
            types.ItemsSource = list;
            types.SelectedIndex = Math.Max(0,Array.IndexOf(list,keep));
            types.Visibility = list.Length>1 ? Visibility.Visible : Visibility.Collapsed;
        }
        void RefreshContainer()
        {
            changing=true;
            inventoryContainer=source.SelectedIndex;
            stores.Visibility=Warehouse() && view.Stores.Length>0 ? Visibility.Visible : Visibility.Collapsed;
            capacity.Visibility=stores.Visibility==Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
            var store=Store();
            if (Warehouse() && store!=null) warehousePort=store.PortId;
            string bag=view.Bag is { } b ? $"背包 {b.Used} / {b.Capacity} 格" : view.BagIssue;
            string hold=view.Hold is { } h ? $"貨艙 {h.Used} / {h.Capacity} 格（含常駐加成）" : view.HoldIssue;
            capacity.Text=inventoryContainer switch
            {
                1 => bag, 2 => hold, 3 => view.StoreIssue,
                _ => selected?.File==null ? "選擇存檔後顯示持有量。" : $"{bag}　·　{hold}"
            };
            capacity.ToolTip=capacity.Text;
            var rows = new List<InventoryLine>();
            if (inventoryContainer<=1) rows.AddRange(InventoryView.Rows(view.Bag,false,"背包"));
            if (inventoryContainer is 0 or 2) rows.AddRange(InventoryView.Rows(view.Hold,true,"艦隊貨艙"));
            if (Warehouse() && store!=null)
                rows.AddRange(InventoryView.Rows(InventoryTotals.Cargo(store.Units,store.Capacity),true,"倉庫"));
            listings=rows.ToArray();
            grid.Columns[5].Visibility=grid.Columns[6].Visibility=inventoryContainer>=2 ? Visibility.Collapsed : Visibility.Visible;
            var names=groupNames.Where(g=>g=="全部分類" || listings.Any(i=>i.Group==g)).ToArray();
            groups.ItemsSource=names;
            groups.SelectedIndex=Math.Max(0,Array.IndexOf(names,groupNames[category]));
            Subgroups(subgroup);
            changing=false;
            Update();
        }
        RefreshContainer();
        Filter!.TextChanged += (_,_)=>Update();
        groups.SelectionChanged += (_,_)=> { if (!changing) { Subgroups(""); Update(); } };
        types.SelectionChanged += (_,_)=>Update();
        source.SelectionChanged += (_,_)=>RefreshContainer();
        stores.SelectionChanged += (_,_)=>RefreshContainer();
        owned.Checked += (_,_)=>Update();
        owned.Unchecked += (_,_)=>Update();
        grid.SelectionChanged += (_,_)=>Detail();
        Add(Card(grid,8),8);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(copy);
        actions.Children.Add(quantity);
        actions.Children.Add(batch);
        read.Margin = new Thickness(10,0,0,0);
        actions.Children.Add(read);
        actions.Children.Add(give);
        actions.Children.Add(add);
        Add(Stack(Split(Stack(itemText,info),actions),receipt),8);
    }

    private void ProgressPage()
    {
        var lines=Lines("Features.md");
        string[] sections=lines.Where(s=>Regex.IsMatch(s,@"^## [1-7]\. ")).Select(s=>s[3..]).ToArray();
        var menu=Category=new ComboBox { ItemsSource=sections,SelectedIndex=section,Width=248 };
        System.Windows.Automation.AutomationProperties.SetName(menu,"規格分類");
        Heading("7 類 32 項　·　離線功能已驗副本，即時功能仍待實機驗收",Split(VersionGuideButton(),menu));
        var content=new StackPanel();
        Add(content,18);
        void Draw()
        {
            content.Children.Clear();
            section=menu.SelectedIndex;
            foreach(string line in lines.Where(l=>l.StartsWith($"| {section+1}.",StringComparison.Ordinal)))
            {
                string[] parts=line.Split('|');
                string title=parts[1].Trim();
                string number=title.Split(' ')[0];
                string status=number switch
                {
                    "1.1"=>"可離線改金幣", "1.2"=>"可離線改歷練", "1.3"=>"可離線補部分商港庫存", "2.1"=>"離線補給與分艙 · 水糧開關模擬通過",
                    "2.2"=>"可離線改單船或補滿全隊士氣", "2.4"=>"可離線修復耐久、重設航行日", "2.5"=>"可離線調整或分配水手",
                    "4.2"=>"可離線改五維", "4.3"=>"可離線改技能",
                    "4.4"=>"可離線新增與分配語言", "4.5"=>"可離線解鎖一般特性",
                    "4.1"=>"可離線改等級與技能點", "4.6"=>"可離線改好感度",
                    "5.1"=>"可離線改探險體力", "5.2"=>"可離線改隊員生命",
                    "6.1"=>"離線商港發展 · 當港修改待實測", "6.2"=>"離線商港貢獻 · 當港修改待實測", "7.2"=>"離線庫存 · 當局入庫模擬通過",
                    "7.4"=>"航行倍率模擬通過",
                    "2.6"=>"可離線換型、換裝及改船",
                    "7.1"=>"可離線改探索與海圖", "7.5"=>"可離線跳日及修正上次跳日",
                    _=>"規劃中"
                };
                var badge=status=="規劃中"? Badge(status,Muted,"#EEF2F4"):Badge(status);
                var heading=LabelText(title,15,Dark,true);
                heading.TextWrapping=TextWrapping.Wrap;
                string plan = Regex.Replace(parts[3].Trim(), @"\[([^\]]+)\](?:\([^)]+\)|\[[^\]]+\])", "$1");
                var text=LabelText(Regex.Replace(plan,@"\*\*([^*]+)\*\*","〔$1〕"),13,Muted,false,new Thickness(0,10,0,0));
                text.TextWrapping=TextWrapping.Wrap;
                text.LineHeight=22;
                var card=Card(Stack(Split(heading,badge),text));
                card.Margin=new Thickness(0,0,0,11);
                content.Children.Add(card);
            }
        }
        menu.SelectionChanged += (_,_)=>Draw();
        Draw();
    }
}
