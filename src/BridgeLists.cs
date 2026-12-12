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
using System.Windows.Media;

namespace SailingEra;

public partial class BridgeWindow
{
    private static readonly Dictionary<int,string> PortNames = Lines("PortNames.tsv")
        .Select(s=>s.Split('\t')).ToDictionary(s=>int.Parse(s[0]),s=>s[1]);
    private static string PortName(int id) => PortNames.GetValueOrDefault(id) ?? WorldPorts.Name(id);
    private sealed record Item(string Category, int Id, string Name)
    {
        public string Group => Category switch { "裝備" => "船員裝備", "貨物" => "交易貨品", _ => Category };
        public string Subgroup => Category switch
        {
            "裝備" => SaveFile.EquipmentCategory(Id),
            "貨物" => SaveFile.CargoCategory(Id),
            _ => ""
        };
    }
    private sealed record City(int Id, string Name, int? Population, int? Technology, int? Trade)
    {
        public string Kind => WorldPorts.Category(WorldPorts.Kind(Id));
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
    private string itemQuery="", portQuery="", subgroup="";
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
                string context = $"{Game.Hero(reply.HeroId)}  ·  {PortName(reply.PortId)}  ·  {bag.Target.ContainerId}";
                string counts = $"持有 {Number(bag.Count)} 件，" +
                    (bag.Room is int room ? $"可再加入 {Number(room)} 件" : "可加入件數未知");
                if (bag.VisibleCount is int shown && shown != bag.Count)
                    counts += $"（遊戲畫面顯示 {Number(shown)} 件，尚未同步）";
                BagInfo.Text = $"{context}　{counts}";
                LiveStatus.Text = "當局背包唯讀";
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
        var groups = Category = new ComboBox { ItemsSource=Items.Select(i=>i.Group).Distinct().Prepend("全部分類").ToArray(),SelectedIndex=category,Width=146 };
        var types = Subcategory = new ComboBox { Width=145 };
        void SelectGroup(string name)
        {
            Filter!.Clear();
            groups.SelectedItem = name;
            types.SelectedIndex = 0;
        }
        var shortcuts = Split(ActionButton("船員裝備",()=>SelectGroup("船員裝備")),
            ActionButton("交易貨品",()=>SelectGroup("交易貨品")),gap:8);
        Heading("調整存檔數量或加入船員裝備",Split(total,shortcuts));
        System.Windows.Automation.AutomationProperties.SetName(groups,"物品分類");
        System.Windows.Automation.AutomationProperties.SetName(types,"物品細類");
        Add(Split(SearchBox("輸入名稱、編號或細類",itemQuery),Split(groups,types,gap:8)));
        var grid=ListGrid(("物品編號","Id",18,false),("物品名稱","Name",40,false),("分類","Group",22,false),("細類","Subgroup",20,false));
        var itemText=LabelText("",14,Dark,true);
        var info = BagInfo = LabelText("",13,Muted,false,new Thickness(0,6,0,0));
        info.TextWrapping = TextWrapping.Wrap;
        var read = BagButton = ActionButton("讀取當局背包", async () =>
        {
            if (readingBag != null) StopBag();
            else if (grid.SelectedItem is Item { Category: "一般物品" } item) await ReadBagAsync(item.Id);
        });
        read.Background = read.BorderBrush = Ink(Teal);
        read.Foreground = Brushes.White;
        read.MinWidth = 117;
        var add = Primary("加入背包", () =>
        {
            if (grid.SelectedItem is Item item)
                Edit(row => ItemEditor(row, item));
        });
        add.Margin = new Thickness(10,0,0,0);
        var quantity = ActionButton("存檔數量", () =>
        {
            if (grid.SelectedItem is Item { Category: "一般物品" or "貨物" } item)
                Edit(row => StockEditor(row,item));
        });
        quantity.Margin = new Thickness(10,0,0,0);
        var copy=ActionButton("複製物品編號",()=>
        {
            if (grid.SelectedItem is not Item current) return;
            try { Clipboard.SetText(current.Id.ToString()); itemText.Text=$"已複製  #{current.Id}   {current.Name}"; }
            catch (System.Runtime.InteropServices.ExternalException) { itemText.Text="剪貼簿忙碌，請稍後重試。"; }
        });
        void Detail()
        {
            StopBag();
            if (grid.SelectedItem is Item selectedItem) itemId = selectedItem.Id;
            copy.IsEnabled=grid.SelectedItem!=null;
            quantity.Visibility = grid.SelectedItem is Item { Category: "一般物品" or "貨物" }
                ? Visibility.Visible : Visibility.Collapsed;
            quantity.IsEnabled = selected?.Index != null;
            itemText.Text=grid.SelectedItem is Item current ? $"{current.Name}     #{current.Id}" : "查無符合的物品";
            read.IsEnabled = grid.SelectedItem is Item { Category: "一般物品" };
            bool canAdd = grid.SelectedItem is Item { Category: "裝備" or "貨物" };
            read.Visibility = canAdd ? Visibility.Collapsed : Visibility.Visible;
            add.Visibility = canAdd ? Visibility.Visible : Visibility.Collapsed;
            if (canAdd && grid.SelectedItem is Item chosen)
            {
                add.Content = chosen.Category == "裝備" ? "加入船員背包" : "加入艦隊貨艙";
                add.IsEnabled = false;
                if (selected?.File == null) { info.Text = "請先選擇存檔，再加入物品。"; return; }
                try
                {
                    var stock = Stock(selected.File, chosen);
                    info.Text = stock.Description + "　" + stock.Reason;
                    add.IsEnabled = stock.Room > 0 && stock.Reason.Length == 0 && selected.Index != null;
                    if (selected.Index == null) info.Text = selected.Error ?? "無法核對存檔索引。";
                }
                catch (InvalidDataException ex) { info.Text = ex.Message; }
                return;
            }
            info.Text = read.IsEnabled ? "讀取當局背包需另備模組，與所選存檔無關。"
                : grid.SelectedItem == null ? "請調整搜尋條件。" : "此類物品僅供查閱。";
            if (read.IsEnabled && selected?.File is SaveFile save && grid.SelectedItem is Item normal)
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
        void Update()
        {
            itemQuery=Filter!.Text;
            category=groups.SelectedIndex;
            string q=Query(itemQuery);
            subgroup = types.SelectedIndex > 0 ? (string)types.SelectedItem : "";
            var found=Items.Where(i=>(category<=0 || i.Group==(string)groups.SelectedItem)
                && (subgroup=="" || i.Subgroup==subgroup)
                && (i.Name.Contains(q,StringComparison.OrdinalIgnoreCase) || i.Id.ToString().Contains(q)
                    || i.Subgroup.Contains(q,StringComparison.OrdinalIgnoreCase))).ToArray();
            int keep = Array.FindIndex(found, i => i.Id == itemId);
            grid.ItemsSource=found;
            grid.SelectedIndex=found.Length==0 ? -1 : Math.Max(0,keep);
            if (keep > 0) grid.ScrollIntoView(found[keep]);
            ((TextBlock)total.Child).Text=$"{found.Length} / {Items.Length} 項";
            Detail();
        }
        void Subgroups(string keep)
        {
            var list = Items.Where(i => i.Group == (string)groups.SelectedItem && i.Subgroup != "")
                .Select(i=>i.Subgroup).Distinct().Prepend("全部細類").ToArray();
            types.ItemsSource = list;
            types.SelectedIndex = Math.Max(0,Array.IndexOf(list,keep));
            types.Visibility = list.Length>1 ? Visibility.Visible : Visibility.Collapsed;
        }
        Subgroups(subgroup);
        Filter!.TextChanged += (_,_)=>Update();
        groups.SelectionChanged += (_,_)=> { Subgroups(""); Update(); };
        types.SelectionChanged += (_,_)=>Update();
        grid.SelectionChanged += (_,_)=>Detail();
        Add(Card(grid,10));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        actions.Children.Add(copy);
        actions.Children.Add(quantity);
        read.Margin = new Thickness(10,0,0,0);
        actions.Children.Add(read);
        actions.Children.Add(add);
        Add(Split(Stack(itemText,info),actions));
        Update();
    }

    private void PortPage(SaveFile file)
    {
        if(portIssue!=null){ Add(Card(LabelText(portIssue))); return; }
        var total=Badge("");
        Heading("點選一列查看地點類型、設施及可用操作",total);
        var jump=ActionButton("目前港口  ·  "+PortName(file.Port),()=> Filter!.Text=file.Port.ToString());
        jump.IsEnabled=ports.Any(x=>x.Id==file.Port);
        Add(Split(SearchBox("輸入港口名稱、類型或編號",portQuery),jump));
        var grid=ListGrid(("編號","Id",11,false),("港口","Name",24,false),("類型","Kind",14,false),
            ("人口","Population",19,true),("技術","Technology",16,true),("貿易","Trade",16,true));
        var cities=ports.Select(p=>WorldPorts.Kind(p.Id)==1
                ? new City(p.Id,PortName(p.Id),p.Population,p.Technology,p.Trade)
                : new City(p.Id,PortName(p.Id),null,null,null))
            .OrderByDescending(p=>p.Id==file.Port).ThenBy(p=>p.Id).ToArray();
        var note=Note("");
        void Go(int page)
        {
            if (grid.SelectedItem is City city) Navigate(page,city.Id);
        }
        var explore = ActionButton("探索與海圖",()=>Go(7));
        var pub = ActionButton("酒館與船員",()=>Go(8));
        var market = Primary("發展與商情",()=>Go(9));
        var anchor = ActionButton("港外下錨",()=>
        {
            if (grid.SelectedItem is City city) OpenAnchorage(city.Id);
        });
        void ShowPort()
        {
            var city = grid.SelectedItem as City;
            explore.IsEnabled = city != null && WorldPorts.Kind(city.Id)!=0;
            anchor.IsEnabled = explore.IsEnabled && file.Port==0;
            pub.IsEnabled = market.IsEnabled = city != null && WorldPorts.Kind(city.Id) == 1;
            note.Text = city == null ? "請選擇地點。「探索與海圖」還能查到本表以外的補給港和登陸點。" :
                $"{city.Name}　#{city.Id}　·　{WorldPorts.Purpose(city.Id)}\n設施　{WorldPorts.Facilities(city.Id)}" +
                (file.Port==0 ? "" : "\n港外下錨需要在海上另存的槽位。");
        }
        grid.SelectionChanged += (_,_)=>ShowPort();
        void Update()
        {
            portQuery=Filter!.Text;
            string q=Query(portQuery);
            var list=cities.Where(p=>p.Name.Contains(q,StringComparison.OrdinalIgnoreCase) || p.Id.ToString().Contains(q) ||
                p.Kind.Contains(q,StringComparison.Ordinal)).ToArray();
            int? previous = (grid.SelectedItem as City)?.Id;
            grid.ItemsSource=list;
            grid.SelectedItem=list.FirstOrDefault(c=>c.Id==previous) ?? (list.Length==1 ? list[0] :
                list.FirstOrDefault(c=>c.Id==file.Port && previous==null));
            ((TextBlock)total.Child).Text=$"{list.Length} / {cities.Length} 個港口";
            ShowPort();
        }
        Filter!.TextChanged += (_,_)=>Update();
        Add(Card(grid,10));
        Add(Split(note,ActionButton("顯示全部港口",()=>Filter!.Clear(),true)));
        Add(Split(Split(explore,anchor,50,8),Split(pub,market,50,8),50,8));
        Update();
    }

    private void ProgressPage()
    {
        var lines=Lines("Features.md");
        string[] sections=lines.Where(s=>Regex.IsMatch(s,@"^## [1-7]\. ")).Select(s=>s[3..]).ToArray();
        var menu=Category=new ComboBox { ItemsSource=sections,SelectedIndex=section,Width=248 };
        System.Windows.Automation.AutomationProperties.SetName(menu,"規格分類");
        Heading("7 類共 32 項，依實際完成的操作列出",menu);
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
                    "1.1"=>"可離線改金幣", "1.2"=>"可離線改歷練", "2.1"=>"可離線改補給與分艙",
                    "2.2"=>"可離線改單船士氣", "2.4"=>"可離線修復單船耐久", "2.5"=>"可離線調整單船水手",
                    "4.2"=>"可離線改五維", "4.3"=>"可離線改技能",
                    "4.1"=>"可離線改同伴等級", "4.6"=>"可離線改好感度",
                    "5.1"=>"可離線改探險體力", "5.2"=>"可離線改隊員生命",
                    "6.1"=>"可離線改商港發展", "7.2"=>"可離線改部分庫存",
                    "2.6"=>"可離線換型、換裝及改船",
                    "7.1"=>"可離線改探索與海圖", "7.5"=>"可離線向前調整日期",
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
