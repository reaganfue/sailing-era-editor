using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace SailingEra;

public partial class BridgeWindow
{
    private static readonly string[] VisitLabels = { "未探索、未停靠", "已探索、未停靠", "已探索、已停靠" };
    internal sealed record ChartPlace(int Id, PortVisit Visit, string? Protection)
    {
        public string Name => WorldPorts.Name(Id);
        public string Kind => WorldPorts.Category(WorldPorts.Kind(Id));
        public string Status => VisitLabels[(int)Visit];
        public string Restriction => Protection ?? "可編輯";
    }
    private int? chartSelection;

    private void ExplorationPage(SaveFile file, int? portId = null)
    {
        var chart = ActionButton("海圖迷霧",()=>Edit(row=>ChartEditor(row,file)));
        var lanes = ActionButton("航線",()=>Edit(row=>RouteEditor(row,file)));
        Heading("發現、停靠、海圖與航線分開管理",Split(chart,lanes,gap:8));
        PortHistory history;
        try { history = file.ReadExploration(); }
        catch (InvalidDataException ex) { Add(Card(Note(ex.Message))); return; }
        var portsById = history.Ports.ToDictionary(p=>p.Id);
        var list = WorldPorts.Ids.Select(id=>
        {
            if (portsById.TryGetValue(id,out var port)) return new ChartPlace(id,port.Visit,port.Lock);
            var state = history.Stayed.Contains(id) ? PortVisit.Stayed :
                history.Discovered.Contains(id) ? PortVisit.Discovered : PortVisit.Unseen;
            return new ChartPlace(id,state,"無對應港口圖鑑");
        }).ToArray();
        var search = SearchBox("搜尋地點名稱或編號","");
        var query = Filter!;
        var types = Menu("地點類型",new[] {"所有地點","商港","補給港","登陸點"});
        var states = Menu("探索狀態",VisitLabels.Prepend("全部狀態"));
        DescribeOptions<string>(states, status=>status switch
        {
            "未探索、未停靠" => "存檔的發現與停靠清單都沒有這個地點。",
            "已探索、未停靠" => "地點已列入發現清單，港口圖鑑沒有停靠紀錄。",
            "已探索、已停靠" => "地點已列入發現與停靠清單，並登錄港口圖鑑。",
            _ => "顯示所有探索與停靠狀態。"
        });
        types.SelectedIndex = states.SelectedIndex = 0;
        Add(Split(search,Split(types,states,46,8),50,10));
        var grid = ListGrid(("編號","Id",11,false),("地點","Name",27,false),("類型","Kind",14,false),
            ("探索紀錄","Status",23,false),("限制","Restriction",25,false));
        Add(Card(grid,10));
        var info = Note("");
        var facilities = Note("");
        ChartPlace[] results = Array.Empty<ChartPlace>();
        ChartPlace? Current() => grid.SelectedItem as ChartPlace;
        var anchor = ActionButton("港外下錨",()=> { if (Current() is { } p) OpenAnchorage(p.Id); });
        var one = Primary("編輯探索紀錄",()=> {
            if (Current() is { Protection:null } p) Edit(row=>VisitEditor(row,file,new[] {p},0));
        });
        var many = ActionButton("編輯篩選結果",()=> {
            var batch = results.Where(p=>p.Protection==null).ToArray();
            if (batch.Length>0) Edit(row=>VisitEditor(row,file,batch,results.Length-batch.Length));
        });
        var manage = ActionButton("港口管理",()=> { if (Current() is { } p) Navigate(3,p.Id); },true);
        manage.ToolTip = "查看此港口的發展值、地方狀態、商會與交易所。";
        void Show()
        {
            var port = Current();
            anchor.IsEnabled = port!=null && file.Port==0;
            one.IsEnabled = port is { Protection:null };
            many.IsEnabled = results.Any(p=>p.Protection==null);
            manage.IsEnabled = port!=null && portsById.ContainsKey(port.Id);
            if (port!=null) chartSelection=port.Id;
            info.Text = $"{results.Length} / {list.Length} 處　·　可編輯 {results.Count(p=>p.Protection==null)} 處";
            facilities.Text = port==null ? (results.Length==0 ? "找不到符合條件的地點。" : "請點選清單中的地點，再編輯單一港口或移動艦隊。") :
                $"{port.Name}  #{port.Id}　·　{WorldPorts.Purpose(port.Id)}" +
                (WorldPorts.Kind(port.Id)==1 ? $"\n設施　{WorldPorts.Facilities(port.Id)}" : "") +
                (file.Port==0 ? "" : "\n港外下錨需要在海上另存的槽位。");
        }
        void FilterPlaces()
        {
            string key = Query(query.Text);
            int? focus = chartSelection;
            results = list.Where(p=>(types.SelectedIndex==0 || WorldPorts.Kind(p.Id)==types.SelectedIndex) &&
                (states.SelectedIndex==0 || (int)p.Visit==states.SelectedIndex-1) &&
                (p.Name.Contains(key,StringComparison.OrdinalIgnoreCase) || p.Id.ToString().Contains(key))).ToArray();
            grid.ItemsSource=results;
            grid.SelectedItem = results.FirstOrDefault(p=>p.Id==focus);
            if (grid.SelectedItem!=null) grid.ScrollIntoView(grid.SelectedItem);
            Show();
        }
        query.TextChanged+=(_,_)=>FilterPlaces();
        types.SelectionChanged+=(_,_)=>FilterPlaces();
        states.SelectionChanged+=(_,_)=>FilterPlaces();
        grid.SelectionChanged+=(_,_)=>Show();
        Add(Split(info,Split(anchor,Split(many,one,gap:8),gap:8)),10);
        Add(Card(Split(facilities,manage,gap:8),9),8);
        chartSelection = portId ?? chartSelection ?? file.Port;
        FilterPlaces();
    }

    private static SavePlan ExplorationPlan(SaveFile file, ExplorationChange change, string summary) =>
        new(summary,()=>file.WithExploration(change),bytes=>file.VerifyExploration(bytes,change));

    private SaveEditor VisitEditor(SlotRow row, SaveFile file, ChartPlace[] ports, int skipped)
    {
        bool batch = ports.Length > 1 || skipped > 0;
        var explored = new CheckBox
        {
            Content = "已探索", IsThreeState = batch,
            IsChecked = batch ? null : ports[0].Visit != PortVisit.Unseen,
            ToolTip = "勾選後將港口列入發現清單。取消勾選會一併清除停靠。"
        };
        var stayed = new CheckBox
        {
            Content = "已停靠", IsThreeState = batch,
            IsChecked = batch ? null : ports[0].Visit == PortVisit.Stayed,
            ToolTip = "勾選後登錄港口圖鑑與停靠紀錄，並標記為已探索。"
        };
        AutomationProperties.SetName(explored,"已探索");
        AutomationProperties.SetName(stayed,"已停靠");
        string scope = batch ? $"篩選結果中的 {ports.Length} 個港口" : $"{ports[0].Name}　#{ports[0].Id}";
        var changes = Note("",Dark);
        PortVisit Target(ChartPlace port)
        {
            bool seen = explored.IsChecked ?? port.Visit != PortVisit.Unseen;
            bool visited = stayed.IsChecked ?? port.Visit == PortVisit.Stayed;
            if (explored.IsChecked == false) return PortVisit.Unseen;
            if (visited) return PortVisit.Stayed;
            return seen ? PortVisit.Discovered : PortVisit.Unseen;
        }
        (ChartPlace Port, PortVisit Visit)[] Changed() =>
            ports.Select(p=>(Port:p,Visit:Target(p))).Where(p=>p.Port.Visit!=p.Visit).ToArray();
        string Summary((ChartPlace Port, PortVisit Visit)[] diff) =>
            $"變更 {diff.Length} 處　·　保留 {ports.Length-diff.Length} 處　·　受保護略過 {skipped} 處\n"+
            string.Join("\n",diff.Select(p=>$"{p.Port.Name}  #{p.Port.Id}　{p.Port.Status} → {VisitLabels[(int)p.Visit]}"));
        void Refresh() => changes.Text=Summary(Changed());
        explored.Unchecked+=(_,_)=> { stayed.IsChecked=false; Refresh(); };
        stayed.Checked+=(_,_)=> { explored.IsChecked=true; Refresh(); };
        explored.Checked+=(_,_)=>Refresh();
        explored.Indeterminate+=(_,_)=>Refresh();
        stayed.Unchecked+=(_,_)=>Refresh();
        stayed.Indeterminate+=(_,_)=>Refresh();
        Refresh();
        const string note = "停靠紀錄與港口圖鑑同步。取消停靠會清除這個港口的圖鑑新提示。海圖迷霧和航路圖有各自的入口。";
        var form = Stack(Card(Stack(Line(LabelText(scope,17,Dark,true)),Line(Split(explored,stayed)),Note(note))),Card(changes));
        string hint = batch ? "勾選設定紀錄，空白清除紀錄，橫線保留各港口原值。" : "勾選或清除港口的探索與停靠紀錄。";
        return new(this,row,"港口探索紀錄",hint,form,()=>
        {
            var diff = Changed();
            if (diff.Length==0) throw new InvalidDataException("所選港口沒有需要寫回的變更。");
            return ExplorationPlan(file,new ExplorationChange.Ports(diff.Select(p=>(p.Port.Id,p.Visit)).ToArray()),
                $"{scope}\n{note}\n\n{Summary(diff)}");
        });
    }

    private SaveEditor ChartEditor(SlotRow row, SaveFile file)
    {
        var masks=file.ReadSeaChart();
        var menu=Menu("寫入範圍",new[] { "揭開兩張遮罩","只揭開遮罩一","只揭開遮罩二","局部揭霧" });
        menu.SelectedIndex=0;
        var preview=new CheckBox {Content="顯示變更後的遮罩",VerticalAlignment=VerticalAlignment.Center};
        var places=Menu("定位地點",WorldPorts.Ids.Select(id=>WorldPorts.Locations[id]));
        if (chartSelection is int id && WorldPorts.Locations.TryGetValue(id,out var selected))
            places.SelectedItem=selected;
        int[] sizes=[4,8,16,32,64];
        var radius=Menu("揭霧半徑",sizes.Select(n=>$"半徑 {n} 像素"));
        radius.SelectedIndex=1;
        var details=Note("",Dark);
        var local=Stack(Line(Split(places,radius,65)),details);
        var view=new ContentControl();
        (int X,int Y)? clicked=null;
        ChartArea? Area()
        {
            if (menu.SelectedIndex!=3 || radius.SelectedIndex<0) return null;
            int r=sizes[radius.SelectedIndex];
            if (places.SelectedItem is WorldPorts.Place p) return ChartArea.AtPort(p.Id,r);
            return clicked is { } pos ? new ChartArea(pos.X,pos.Y,r) : null;
        }

        const int side=ChartMask.Side, size=248;
        const double scale=(double)size/side;
        void Display()
        {
            var area=Area();
            bool partial=menu.SelectedIndex==3;
            local.Visibility=partial ? Visibility.Visible : Visibility.Collapsed;
            details.Text=area==null ? "請在圖上點選中心，或選擇定位地點。" :
                (places.SelectedItem is WorldPorts.Place p ? $"{p} 出海點估計位置" : "手動點選")+
                $"　·　中心 ({area.X}, {area.Y})　·　半徑 {area.Radius} 像素。西、東兩端相接。";
            Border Half(ChartMask mask,string title,int offset,bool reveal)
            {
                var result=area?.Reveal(mask,offset);
                int count=result?.Changed ?? (reveal && !partial ? side*side-mask.Lit : 0);
                var map=new Canvas {Width=size,Height=size,ClipToBounds=true,Background=Ink("#193446"),
                    Cursor=System.Windows.Input.Cursors.Cross,ToolTip="點選此處作為局部揭霧中心"};
                var image=new Image {Source=mask.Image,Width=size,Height=size,Stretch=Stretch.Fill};
                map.Children.Add(image);
                if (preview.IsChecked==true && count>0)
                {
                    if (result.HasValue) image.Source=result.Value.Image;
                    else map.Children.Add(new Border {Width=size,Height=size,Background=Brushes.White});
                }
                if (area!=null)
                {
                    double r=(area.Radius+0.5)*scale;
                    foreach (int x in new[]{area.X-2*side,area.X,area.X+2*side})
                    {
                        var ring=new System.Windows.Shapes.Ellipse {Width=2*r,Height=2*r,
                            Stroke=Ink("#F47C2D"),StrokeThickness=1.5};
                        Canvas.SetLeft(ring,(x-offset+0.5)*scale-r);
                        Canvas.SetTop(ring,(area.Y+0.5)*scale-r);
                        map.Children.Add(ring);
                    }
                }
                map.MouseLeftButtonDown+=(_,e)=>
                {
                    var hit=e.GetPosition(map);
                    clicked=(offset+Math.Clamp((int)(hit.X*side/map.ActualWidth),0,side-1),
                        Math.Clamp((int)(hit.Y*side/map.ActualHeight),0,side-1));
                    places.SelectedIndex=-1;
                    menu.SelectedIndex=3;
                    Display();
                };
                string change=count==0 ? "保持原狀" : $"新增 {count:N0} 像素";
                return Card(Stack(LabelText(title,16,Dark,true),Line(map),Note($"{mask.Caption}　·　{change}")),12);
            }
            view.Content=Split(Half(masks.First,"遮罩一　·　西側",0,menu.SelectedIndex!=2),
                Half(masks.Second,"遮罩二　·　東側",side,menu.SelectedIndex!=1),50);
        }
        preview.Click+=(_,_)=>Display();
        menu.SelectionChanged+=(_,_)=>Display();
        radius.SelectionChanged+=(_,_)=>Display();
        places.SelectionChanged+=(_,_)=>{ if (places.SelectedIndex>=0) clicked=null; Display(); };
        Display();
        const string note="白色代表全亮。只改海圖，不更動地區解鎖、港口發現、停靠、航線與劇情。寫回後要取回原有迷霧須還原整槽備份。";
        var form=Stack(view,Card(Stack(Line(Split(menu,preview)),local,Note(note)),12));
        return new(this,row,"海圖迷霧","點圖可局部揭霧。地點投影為估計值，請核對橘圈範圍。遊戲顯示仍待實機驗證。",form,()=>
        {
            if (menu.SelectedIndex==3)
            {
                var area=Area() ?? throw new InvalidDataException("請先點選揭霧中心或選擇定位地點。");
                int a=area.Reveal(masks.First,0).Changed,b=area.Reveal(masks.Second,side).Changed;
                if (a+b==0) throw new InvalidDataException("選取範圍已全亮。");
                string Lit(ChartMask mask,int delta) => $"{mask.Lit:N0} → {mask.Lit+delta:N0} 個全亮像素";
                return ExplorationPlan(file,new ExplorationChange.LocalChart(area),
                    $"海圖迷霧　·　局部揭霧\n{details.Text}\n遮罩一　{Lit(masks.First,a)}\n遮罩二　{Lit(masks.Second,b)}\n\n{note}");
            }
            if (menu.SelectedIndex<0) throw new InvalidDataException("請選擇寫入範圍。");
            bool first=menu.SelectedIndex!=2, second=menu.SelectedIndex!=1;
            string Change(ChartMask mask,bool selected) => mask.Caption+(selected && !mask.Full ? " → 全亮" : "　保持原狀");
            return ExplorationPlan(file,new ExplorationChange.Chart(first,second),
                $"海圖迷霧　·　{menu.SelectedItem}\n遮罩一　{Change(masks.First,first)}\n遮罩二　{Change(masks.Second,second)}\n\n{note}");
        });
    }

    private SaveEditor RouteEditor(SlotRow row, SaveFile file)
    {
        var routes=file.ReadSeaRoutes();
        var all=ChartRoutes.All;
        var owned=all.Where(r=>routes.Owned.Contains(r.Id)).ToArray();
        ChartStock? stock=null;
        string error="";
        try { stock=file.ReadChartStock(); }
        catch (InvalidDataException ex) { error="無法核對航路圖背包。"+ex.Message; }
        bool Held(ChartRoute r) => stock?.Held.Contains(r.Item)==true;
        string State(ChartRoute r) => (routes.Owned.Contains(r.Id) ? "已收錄" : "未收錄")+
            (routes.Active.Contains(r.Id) ? "　·　已啟用" : "　·　未啟用")+
            (routes.New.Contains(r.Id) ? "　·　新航線" : "");
        string Route(ChartRoute r) => $"#{r.Id}　{r.Name}"+(Held(r) ? "　·　背包持有" : "");
        var menu=Menu("航路圖",all.Select(Route).Prepend("全部航路圖"));
        var change=Menu("航線操作",new[] { "啟用已收錄的航線","清除新航線提示","加入一張未取得的航路圖" });
        menu.SelectedIndex=0;
        change.SelectedIndex=0;
        var detail=Note("",Dark);
        var info=Note("",Dark);
        ChartRoute? Current() => menu.SelectedIndex>0 ? all[menu.SelectedIndex-1] : null;
        int[] Targets() => owned.Where(r=>(menu.SelectedIndex==0 || Current()?.Id==r.Id) &&
            (change.SelectedIndex==1 ? routes.New.Contains(r.Id) : !routes.Active.Contains(r.Id))).Select(r=>r.Id).ToArray();
        string Restriction() => stock==null ? error : Current() is { } r ? stock.Restriction(r.Item) : "請先選擇一張航路圖。";
        const string give="只新增背包實物與取得紀錄。圖鑑與航線不變。讀檔後請在遊戲內使用，實際解鎖與事件效果待驗證。";
        const string note="只啟用或清除圖鑑已收錄的航線。圖鑑提示、背包物品、自動航行、港口探索與派任條件均不變。";
        void Display()
        {
            var route=Current();
            if (route==null)
                info.Text=stock==null ? error :
                    $"背包持有 {stock.Held.Count} 張　·　曾取得 {stock.Gained.Count} 張　·　尚未取得 {all.Length-stock.Gained.Count} 張\n"+
                    "圖鑑收錄、啟用航線、持有實物與曾取得紀錄分開儲存。";
            else
            {
                string inventory=stock==null ? error : Held(route) ? "背包持有 1 張" :
                    stock.Gained.Contains(route.Item) ? "曾取得，目前未持有" : "尚未取得實物";
                info.Text=$"{route.Name}　·　航線 #{route.Id}　·　物品 #{route.Item}\n{State(route)}　·　{inventory}\n"+
                    "涵蓋地點　"+string.Join("、",route.Ports.Select(WorldPorts.Name));
            }
            if (change.SelectedIndex==2)
            {
                string reason=Restriction();
                detail.Text=give+"\n"+(reason.Length>0 ? reason :
                    $"背包　0 → 1 張　·　取得紀錄　無 → 有　·　剩餘空位　{stock!.Free} → {stock.Free-1}");
                return;
            }
            var targets=Targets();
            string next=change.SelectedIndex==1 ? "已讀" : "已啟用";
            detail.Text=note+"\n"+(route!=null && !routes.Owned.Contains(route.Id) ? "圖鑑尚未收錄，無法直接修改此航線。" :
                targets.Length==0 ? "沒有需要修改的航線。" :
                string.Join("\n",targets.Select(id=>{ var r=ChartRoutes.Find(id); return $"{Route(r)}　·　{State(r)} → {next}"; })));
        }
        menu.SelectionChanged+=(_,_)=>Display();
        change.SelectionChanged+=(_,_)=>Display();
        Display();
        var form=Stack(Card(Stack(LabelText($"共 {all.Length} 張　·　圖鑑收錄 {owned.Length} 張　·　已啟用 {owned.Count(r=>routes.Active.Contains(r.Id))} 條　·　新提示 {owned.Count(r=>routes.New.Contains(r.Id))} 條",16,Dark,true),
            Line(Split(menu,change,54)),info)),Card(detail));
        return new(this,row,"航線管理","同名航路圖請核對編號與涵蓋地點。加入背包時每次限選一張。",form,()=>
        {
            if (menu.SelectedIndex<0 || change.SelectedIndex<0) throw new InvalidDataException("請選擇航路圖和操作。");
            if (change.SelectedIndex==2)
            {
                if (Restriction() is { Length:>0 } reason) throw new InvalidDataException(reason);
                return ExplorationPlan(file,new ExplorationChange.GiveChart(Current()!.Id),
                    $"{change.SelectedItem}\n{info.Text}\n\n{detail.Text}");
            }
            var targets=Targets();
            if (targets.Length==0) throw new InvalidDataException("沒有需要修改的航線。");
            return ExplorationPlan(file,new ExplorationChange.Routes(targets,change.SelectedIndex==1),
                $"{change.SelectedItem}　·　{targets.Length} 條\n{detail.Text}");
        });
    }
}
