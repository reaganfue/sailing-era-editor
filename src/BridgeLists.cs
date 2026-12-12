using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace SailingEra;

public partial class BridgeWindow
{
    private static readonly Dictionary<int,string> PortNames = Lines("PortNames.tsv")
        .Select(s=>s.Split('\t')).ToDictionary(s=>int.Parse(s[0]),s=>s[1]);
    private static string PortName(int id) => PortNames.GetValueOrDefault(id) ?? Game.Port(id);
    private sealed record Item(string Category, int Id, string Name);
    private sealed record City(int Id, string Name, int Population, int Technology, int Trade);
    private static readonly Item[] Items = Lines("ItemCatalog.tsv").Select(s=>s.Split('\t'))
        .Select(s=>new Item(s[0],int.Parse(s[1]),s[2])).ToArray();
    internal TextBox? Filter { get; private set; }
    internal ComboBox? Category { get; private set; }
    internal DataGrid? Rows { get; private set; }
    private string itemQuery="", portQuery="";
    private int category, section;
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
        rows.SetBinding(HeightProperty,new Binding("ActualHeight"){Source=Viewport,
            Converter=new AvailableHeight(),Mode=BindingMode.OneWay});
        foreach (var (title,member,ratio,format) in columns)
            rows.Columns.Add(new DataGridTextColumn { Header=title, Width=new DataGridLength(ratio,DataGridLengthUnitType.Star),
                Binding=new Binding(member){StringFormat=format?"{0:N0}":null}, SortMemberPath=member });
        return rows;
    }
    private sealed class AvailableHeight : IValueConverter
    {
        public object Convert(object value,Type type,object parameter,System.Globalization.CultureInfo culture) =>
            Math.Max(260, (double)value - 274);
        public object ConvertBack(object value,Type type,object parameter,System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }
    private void CatalogPage()
    {
        var total = Badge("");
        Heading("依遊戲繁中資料表查詢，包含部分 DLC 項目",total);
        var groups = Category = new ComboBox { ItemsSource=Items.Select(i=>i.Category).Distinct().Prepend("全部分類").ToArray(),SelectedIndex=category,Width=175 };
        System.Windows.Automation.AutomationProperties.SetName(groups,"物品分類");
        Add(Split(SearchBox("輸入物品名稱或編號",itemQuery),groups));
        var grid=ListGrid(("物品編號","Id",23,false),("物品名稱","Name",50,false),("分類","Category",27,false));
        var itemText=LabelText("",14,Dark,true);
        var copy=ActionButton("複製物品編號",()=>
        {
            if (grid.SelectedItem is not Item current) return;
            try { Clipboard.SetText(current.Id.ToString()); itemText.Text=$"已複製  #{current.Id}   {current.Name}"; }
            catch (System.Runtime.InteropServices.ExternalException) { itemText.Text="剪貼簿忙碌，請稍後重試。"; }
        });
        void Detail()
        {
            copy.IsEnabled=grid.SelectedItem!=null;
            itemText.Text=grid.SelectedItem is Item current ? $"{current.Name}     #{current.Id}" : "查無符合的物品";
        }
        void Update()
        {
            itemQuery=Filter!.Text;
            category=groups.SelectedIndex;
            string q=Query(itemQuery);
            var found=Items.Where(i=>(category<=0 || i.Category==(string)groups.SelectedItem)
                && (i.Name.Contains(q,StringComparison.OrdinalIgnoreCase) || i.Id.ToString().Contains(q))).ToArray();
            grid.ItemsSource=found;
            grid.SelectedIndex=found.Length==0?-1:0;
            ((TextBlock)total.Child).Text=$"{found.Length} / {Items.Length} 項";
            Detail();
        }
        Filter!.TextChanged += (_,_)=>Update();
        groups.SelectionChanged += (_,_)=>Update();
        grid.SelectionChanged += (_,_)=>Detail();
        Add(Card(grid,10));
        Add(Split(Stack(itemText,LabelText("目前僅供查詢。即時入庫需連接遊戲，存檔不會變更。",13,Muted,false,new Thickness(0,6,0,0))),copy));
        Update();
    }

    private void PortPage(SaveFile file)
    {
        if(portIssue!=null){ Add(Card(LabelText(portIssue))); return; }
        var total=Badge("");
        Heading("選中存檔的港口現值，點欄名可排序",total);
        var jump=ActionButton("目前港口  ·  "+PortName(file.Port),()=> Filter!.Text=file.Port.ToString());
        jump.IsEnabled=ports.Any(x=>x.Id==file.Port);
        Add(Split(SearchBox("輸入港口名稱或編號",portQuery),jump));
        var grid=ListGrid(("編號","Id",13,false),("港口","Name",33,false),("人口","Population",20,true),("技術","Technology",17,true),("貿易","Trade",17,true));
        var cities=ports.Select(p=>new City(p.Id,PortName(p.Id),p.Population,p.Technology,p.Trade))
            .OrderByDescending(p=>p.Id==file.Port).ThenBy(p=>p.Id).ToArray();
        var note=LabelText("",13,Muted);
        void Update()
        {
            portQuery=Filter!.Text;
            string q=Query(portQuery);
            var list=cities.Where(p=>p.Name.Contains(q,StringComparison.OrdinalIgnoreCase) || p.Id.ToString().Contains(q)).ToArray();
            grid.ItemsSource=list;
            grid.SelectedIndex=list.Length==0?-1:0;
            ((TextBlock)total.Child).Text=$"{list.Length} / {cities.Length} 個港口";
            note.Text=list.Length==0 ? "查無符合的港口。" : "航行時所在海域與港口分開記錄。各欄顯示本槽內的數值。";
        }
        Filter!.TextChanged += (_,_)=>Update();
        Add(Card(grid,10));
        Add(Split(note,ActionButton("顯示全部港口",()=>Filter!.Clear(),true)));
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
                    "1.1"=>"可離線改金幣", "1.2" or "2.1" or "4.2" or "4.3"=>"可查存檔值",
                    "4.1"=>"可查角色等級", "6.1"=>"可查人口、技術、貿易", "7.2"=>"可查圖鑑",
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
