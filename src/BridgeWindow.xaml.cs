using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using ShapePath = System.Windows.Shapes.Path;

namespace SailingEra;

public partial class BridgeWindow : Window
{
    private sealed record Choice(SlotRow Row, string Label)
    {
        public override string ToString() => Label;
    }
    private static readonly string[] Titles = { "航行總覽", "角色與技能", "物品圖鑑", "港口管理", "開發進度", "金幣與備份",
        "船艦與艙室", "探索與海圖", "酒館與船員", "日期與任務", "即時修改", "世界狀態與攻略" };
    private static readonly (string Label, int[] Pages)[] NavigationGroups =
    {
        ("遊戲中", new[] { 10 }),
        ("存檔", new[] { 0 }),
        ("艦隊與物資", new[] { 6, 1, 2 }),
        ("世界與進度", new[] { 3, 7, 8, 9, 11 }),
        ("工具", new[] { 5, 4 })
    };
    private static readonly string[] PageDescriptions =
    {
        "查看所選存檔，管理或複製槽位，調整艦隊補給與歷練。",
        "編輯本局角色的能力、技能、語言、裝備與職務。",
        "查找船員裝備、交易貨品與船材，編輯所選容器。",
        "編輯所選商港的人口、技術、貿易、地方狀態、投資與交易所。",
        "查閱開發規格與功能驗證進度。",
        "編輯金幣與還原備份。",
        "管理旗艦與僚艦、船型、船名、船裝、艙室與港口存船。",
        "勾選地點的探索與停靠紀錄，管理海圖迷霧和航線。",
        "查閱酒館侍女、編輯好感度與管理招募船員。",
        "調整日期並查閱發現物、任務和線索。",
        "港內可調金幣、艦隊歷練和補滿水糧。商港可改人口、技術、貿易與貢獻。調速需即時模組。",
        "查閱所選進度的遊戲變數、人物與任務紀錄。"
    };
    private static readonly string[] Icons = {
        "M2 2H10V10H2Z M14 2H22V10H14Z M2 14H10V22H2Z M14 14H22V22H14Z",
        "M8 12 A5 5 0 1 1 8.1 12 M0 22 Q0 15 8 15 Q16 15 16 22 M15 3 Q23 7 16 12 M18 15 Q23 16 23 22",
        "M2 5L12 0 22 5 22 18 12 23 2 18Z M2 5L12 10 22 5 M12 10V23 M7 3L17 8",
        "M12 5 A2.5 2.5 0 1 1 12.1 5 M12 5V22 M5 9H19 M1 14 Q3 21 12 22 Q21 21 23 14 M1 19V14H6 M18 14H23V19",
        "M5 0H19V4H5Z M5 2H1V23H23V2H19 M5 10L7 12 10 8 M13 10H19 M5 17L7 19 10 15 M13 17H19",
        "M1 1H17L22 6V23H1Z M6 1V8H16V1 M6 23V14H17V23",
        "M12 1V16 M10 4L3 13H10Z M14 2L21 13H14Z M1 16H23L19 21H5Z",
        "M2 5L9 2L15 5L22 2V19L15 22L9 19L2 22Z M9 2V19 M15 5V22",
        "M4 3H17V18Q17 21 14 21H7Q4 21 4 18Z M17 7H21V14H17 M8 8V16 M13 8V16",
        "M3 5H21V21H3Z M3 10H21 M8 2V7 M16 2V7 M8 15H10 M14 15H16",
        "M14 2L4 14H11L10 22L20 10H13Z",
        "M12 1A11 11 0 1 0 12.1 1 M17 7L14 14 7 17 10 10Z"
    };
    private readonly Button[] navigation = new Button[Titles.Length];
    private readonly string local;
    private string folder;
    private bool loading;
    private SlotRow? selected;
    private int tab, roleId;
    private RoleInfo[] roles = Array.Empty<RoleInfo>();
    private PortValues[] ports = Array.Empty<PortValues>();
    private string? roleIssue, portIssue;
    internal int ActiveTab => tab;
    internal int? SelectedSlot => selected?.Slot;

    public BridgeWindow() : this(true, Game.Local) { }

    internal BridgeWindow(bool auto, string home)
    {
        ApplyBalance = reader.Apply;
        ApplyPort = reader.ApplyPort;
        local = folder = home;
        InitializeComponent();
        Closed += (_, _) =>
        {
            gameMonitor?.Cancel();
            StopGuide();
            onGameChanged = null;
            StopBag();
            StopControls();
            if (reader.LandTimeHeld)
                MessageBox.Show("無法確認探險時間已解除，請重新啟動遊戲再繼續探險。", "探險時間解除未確認",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
        };
        Closing += (_, e) =>
        {
            if (draft.Count>0 && MessageBox.Show(this,$"存檔 {draftBase!.Slot} 有 {draft.Count} 項草稿尚未寫入。確定要捨棄並離開？",
                "尚有未寫入的草稿",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes)
                e.Cancel=true;
        };
        Icon = (ImageSource)FindResource("Logo");
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        var build = Game.Build();
        BuildInfo.Text = build == null ? "未辨識 Steam 版本" : $"Steam   ·   {build}";
        foreach (var (label, pages) in NavigationGroups)
        {
            Navigation.Children.Add(LabelText(label, 12, "#98B4C0", false,
                new Thickness(14, pages[0] == 10 ? 0 : 12, 0, 5)));
            foreach (int page in pages)
            {
                var content = new StackPanel { Orientation = Orientation.Horizontal };
                var button = ActionButton("", () => Navigate(page));
                content.Children.Add(Symbol(Icons[page], "#C7DAE0", 17));
                content.Children.Add(new TextBlock { Text = Titles[page], VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(13,0,0,0) });
                button.Content = content;
                button.HorizontalContentAlignment = HorizontalAlignment.Left;
                button.Padding = new Thickness(14,8,0,8);
                button.Margin = new Thickness(0,1,0,2);
                button.BorderBrush = Brushes.Transparent;
                button.ToolTip = PageDescriptions[page];
                ToolTipService.SetShowOnDisabled(button, true);
                System.Windows.Automation.AutomationProperties.SetName(button, Titles[page]);
                navigation[page] = button;
                Navigation.Children.Add(button);
            }
        }
        DescribeOptions<Choice>(SlotChoice, choice => choice.Label);
        if (auto) Loaded += async (_, _) =>
        {
            MonitorGame();
            var args = Environment.GetCommandLineArgs();
            await ScanAsync(args.Length > 1 ? args[1] : home);
        };
    }

    internal async Task ScanAsync(string path, int? keep = null)
    {
        if (loading) return;
        loading = true;
        SlotChoice.IsEnabled = ReloadButton.IsEnabled = FolderButton.IsEnabled = AutoButton.IsEnabled = false;
        PageBody.IsEnabled = Navigation.IsEnabled = false;
        Source.Text = "正在辨識存檔與讀取角色…";
        try
        {
            string destination = Game.Resolve(path);
            var rows = await Task.Run(() => SlotRow.Scan(destination)
                .OrderByDescending(r => r.Index?.Saved, StringComparer.Ordinal).ThenBy(r => r.Slot)
                .Select(r => new Choice(r, r.File == null ? $"存檔 {r.Slot}  ·  無法讀取" :
                    $"{r.Title}   ·   {r.Name}   ·   {r.Index?.Saved ?? "未核對索引"}")).ToArray());
            if (!Game.Same(folder,destination)) ResetWorldSelection();
            folder = destination;
            SlotChoice.ItemsSource = rows;
            SlotChoice.SelectedItem = rows.FirstOrDefault(c => c.Row.Slot == keep)
                ?? rows.FirstOrDefault(c => c.Row.File != null) ?? rows.FirstOrDefault();
            LoadSelected();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            if (SlotChoice.Items.Count == 0) { folder = path; LoadSelected(); }
            Source.Text = ex.Message + (selected != null ? "  ·  仍顯示原資料夾" : "");
            Source.ToolTip = ex.Message;
        }
        finally
        {
            loading = false;
            SlotChoice.IsEnabled = SlotChoice.Items.Count != 0;
            ReloadButton.IsEnabled = FolderButton.IsEnabled = AutoButton.IsEnabled = true;
            PageBody.IsEnabled = Navigation.IsEnabled = true;
        }
    }

    private void SelectSlot(object sender, SelectionChangedEventArgs e)
    {
        if (!loading) LoadSelected();
    }

    private void ResetWorldSelection()
    {
        chartSelection = calendarPortId = null;
        socialSelection = null;
    }

    private void LoadSelected()
    {
        worldSelections.Clear();
        worldSubpages.Clear();
        worldGroup=ActiveTasks;
        worldSpoilers=0;
        worldSaved=false;
        var next = (SlotChoice.SelectedItem as Choice)?.Row;
        if (next?.Slot != selected?.Slot) ResetWorldSelection();
        selected = SelectDraft(next);
        roles = Array.Empty<RoleInfo>();
        ports = Array.Empty<PortValues>();
        roleIssue = portIssue = null;
        if (selected?.File is SaveFile file)
        {
            try { roles = file.ReadRoles(); }
            catch (InvalidDataException ex) { roleIssue = ex.Message; }
            try { ports = file.ReadPortValues().ToArray(); }
            catch (InvalidDataException ex) { portIssue = ex.Message; }
            if (!roles.Any(r => r.Id == roleId)) roleId = file.Hero;
        }
        bool home = Game.Same(folder, local);
        string source = $"{(home ? "本機" : "自選")}  ·  {SlotChoice.Items.Count} 個存檔    {folder}";
        Source.Text = selected?.Error ?? (home ? $"本機存檔   ·   {SlotChoice.Items.Count} 個槽位   ·   GameData\\PlayerData" : source);
        Source.ToolTip = source;
        if (DraftApplies(next))
        {
            Source.Text = next!.Snapshot?.Fingerprint==draftBase!.Fingerprint ?
                $"正在預覽存檔 {next.Slot} 的草稿，尚未寫入。" : "磁碟內容已變動。已保留草稿，停止寫入。";
        }
        Navigate(tab);
    }

    private async void Reload(object sender, RoutedEventArgs e) => await ScanAsync(folder, SelectedSlot);
    private async void AutoFind(object sender, RoutedEventArgs e) => await ScanAsync(local, Game.Same(folder, local) ? SelectedSlot : null);
    private async void ChooseFolder(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = "選擇 GameData 或 PlayerData 存檔資料夾" };
        if (Directory.Exists(folder)) picker.InitialDirectory = folder;
        if (picker.ShowDialog(this) == true) await ScanAsync(picker.FolderName);
    }

    private async void DropFolder(object sender, DragEventArgs e)
    {
        if (tab == 10) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths && paths.Length == 1)
            await ScanAsync(Directory.Exists(paths[0]) ? paths[0] : Path.GetDirectoryName(paths[0]) ?? local);
    }

    private async void Editor()
    {
        if (selected?.File == null || loading || DraftApplies(selected)) return;
        var editor = new MainWindow(false, local) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        editor.Width = Math.Min(editor.Width, SystemParameters.WorkArea.Width);
        editor.Height = Math.Min(editor.Height, SystemParameters.WorkArea.Height);
        int? slot = SelectedSlot;
        IsEnabled = false;
        try { await editor.LoadFolder(folder, slot); }
        finally { IsEnabled = true; }
        if (!IsVisible) { editor.Close(); return; }
        editor.ShowDialog();
        await ScanAsync(folder, slot);
    }

    internal void Navigate(int page, int? portId = null)
    {
        StopGuide();
        if (page == 10 && tab == 10 && onGameChanged != null) return;
        if (page == 5 && tab == 10) Navigate(0);
        onGameChanged = null;
        StopBag();
        StopControls(keepFleet: true);
        if (page == 5) { Editor(); return; }
        tab = page;
        AllowDrop = page != 10;
        SaveLabel.Visibility = SlotChoice.Visibility = ReloadButton.Visibility = FolderButton.Visibility =
            SaveFooter.Visibility = page == 10 ? Visibility.Collapsed : Visibility.Visible;
        LiveHeading.Visibility = page == 10 ? Visibility.Visible : Visibility.Collapsed;
        for (int i = 0; i < navigation.Length; i++)
        {
            var btn = navigation[i];
            btn.IsEnabled = i != 5 || selected?.File != null && !DraftApplies(selected);
            if (i==5) btn.ToolTip=DraftApplies(selected) ? "請先寫回或撤回本槽草稿，再開啟金幣與備份。" : PageDescriptions[i];
            btn.Background = i == tab ? Ink("#175863") : Brushes.Transparent;
            btn.Foreground = i == tab ? Brushes.White : Ink("#C4D7DE");
            ((ShapePath)((StackPanel)btn.Content).Children[0]).Stroke = i == tab ? Ink("#8DE5D1") : btn.Foreground;
            btn.FontWeight = i == tab ? FontWeights.Bold : FontWeights.Normal;
        }
        PageBody.Children.Clear();
        Viewport.VerticalScrollBarVisibility = page == 10 ? ScrollBarVisibility.Visible : ScrollBarVisibility.Auto;
        Viewport.ScrollToTop();
        if (page == 10) { RealtimePage(); return; }
        if (page == 2) { CatalogPage(); return; }
        if (page == 4) { ProgressPage(); return; }
        if (selected?.File is not SaveFile file)
        {
            PageBody.Children.Add(Card(Stack(
                LabelText(selected == null ? "尚未找到存檔" : "無法讀取這個存檔",22,bold:true),
                LabelText(selected?.Error ?? "請開啟 GameData 或 PlayerData 資料夾，也可將資料夾拖到這裡。",14,Muted,false,new Thickness(0,14,0,16)),
                LabelText("物品圖鑑與開發進度可直接使用。",14,Muted))));
            if (page==11)
            {
                Add(VersionGuideButton());
                if (Game.Build()==Game.Supported) Add(ActionButton("遊戲當局",OpenLiveGuide));
            }
            if (SlotChoice.Items.Count>0) Add(ActionButton("存檔管理",SlotManager));
            return;
        }
        if (page == 0) Overview(file);
        if (page == 1) RolePage();
        if (page == 3) PortManagementPage(file,portId);
        if (page == 6) FleetPage(file);
        if (page == 7) ExplorationPage(file,portId);
        if (page == 8) SocialPage(file,portId);
        if (page == 9) CalendarPage(file);
        if (page == 11) WorldPage(file);
    }

    private sealed class OptionDescription<T>(Func<T,string?> describe) : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is T option ? describe(option) : null;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }

    private void DescribeOptions<T>(ComboBox menu, Func<T,string?> description)
    {
        var converter = new OptionDescription<T>(description);
        var itemStyle = new Style(typeof(ComboBoxItem), (Style)FindResource(typeof(ComboBoxItem)));
        itemStyle.Setters.Add(new Setter(ToolTipProperty, new Binding { Converter = converter }));
        menu.ItemContainerStyle = itemStyle;
        menu.SetBinding(ToolTipProperty, new Binding(nameof(ComboBox.SelectedItem)) { Source = menu, Converter = converter });
    }

    private const string Muted = "#607987", Teal = "#08756F", Dark = "#17394A";
    private static readonly Dictionary<string,Brush> BrushesByColor = new();
    private static Brush Ink(string color)
    {
        if (BrushesByColor.TryGetValue(color, out var found)) return found;
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!;
        b.Freeze();
        return BrushesByColor[color] = b;
    }

    private static TextBlock LabelText(string value, double size=14, string color=Dark, bool bold=false, Thickness margin=default) =>
        new() { Text=value, FontSize=size, Foreground=Ink(color), FontWeight=bold ? FontWeights.Bold : FontWeights.Normal,
            Margin=margin, VerticalAlignment=VerticalAlignment.Center, TextTrimming=TextTrimming.CharacterEllipsis };
    private static ShapePath Symbol(string path, string color, double size) =>
        new() { Data=Geometry.Parse(path), Stroke=Ink(color), StrokeThickness=1.5, Width=size, Height=size,
            StrokeLineJoin=PenLineJoin.Round, StrokeStartLineCap=PenLineCap.Round, StrokeEndLineCap=PenLineCap.Round,
            Stretch=Stretch.Uniform, VerticalAlignment=VerticalAlignment.Center };
    private static Button ActionButton(string caption, Action click, bool link=false)
    {
        var b = new Button { Content=caption };
        if (link)
        {
            b.Background = b.BorderBrush = Brushes.Transparent;
            b.Foreground = Ink(Teal);
            b.Padding = new Thickness(5,5,5,5);
            b.FontWeight = FontWeights.SemiBold;
        }
        b.Click += (_,_) => click();
        return b;
    }
    private static StackPanel Stack(params UIElement[] children)
    {
        var p = new StackPanel();
        foreach (var child in children) p.Children.Add(child);
        return p;
    }
    private static Grid Split(FrameworkElement left, FrameworkElement right, double percent=0, int gap=15)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(percent == 0 ? 1 : percent,GridUnitType.Star)});
        g.ColumnDefinitions.Add(new ColumnDefinition {Width=percent==0 ? GridLength.Auto : new GridLength(100-percent,GridUnitType.Star)});
        right.Margin = new Thickness(gap+right.Margin.Left,right.Margin.Top,right.Margin.Right,right.Margin.Bottom);
        Grid.SetColumn(right,1);
        g.Children.Add(left); g.Children.Add(right);
        return g;
    }
    private static Border Card(UIElement body, int padding=18) =>
        new() { Background=Brushes.White, BorderBrush=Ink("#DFE8EB"), BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(11), Padding=new Thickness(padding), Child=body };
    private static Border Badge(string value, string color=Teal, string fill="#E0F2EE") =>
        new() { Background=Ink(fill), CornerRadius=new CornerRadius(5), Padding=new Thickness(9,4,9,4),
            VerticalAlignment=VerticalAlignment.Center, HorizontalAlignment=HorizontalAlignment.Left,
            Child=LabelText(value,12,color,true) };
    private static Border Line(UIElement element) =>
        new() { BorderThickness=new Thickness(0,0,0,1), BorderBrush=Ink("#EDF1F2"), Padding=new Thickness(1,9,1,9), Child=element };
    private void Add(FrameworkElement element, double top=15)
    {
        element.Margin = new Thickness(0,PageBody.Children.Count==0?0:top,0,0);
        PageBody.Children.Add(element);
    }
    private void Heading(string sub, FrameworkElement? action=null) =>
        Add(Split(Stack(LabelText(Titles[tab],23,Dark,true),LabelText(sub,13,Muted,false,new Thickness(0,6,0,0))),
            action ?? new Border()));
    private static string[] Lines(string resource)
    {
        using var reader = new StreamReader(typeof(BridgeWindow).Assembly.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
    }
}
