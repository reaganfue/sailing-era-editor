using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SailingEra;

public partial class BridgeWindow
{
    private static readonly string[] VisitLabels = { "未發現", "已發現、未停靠", "已停靠" };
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
        var one = Primary("編輯所選港口",()=> {
            if (Current() is { Protection:null } p) Edit(row=>VisitEditor(row,file,new[] {p},0));
        });
        var many = ActionButton("編輯篩選結果",()=> {
            var batch = results.Where(p=>p.Protection==null).ToArray();
            if (batch.Length>0) Edit(row=>VisitEditor(row,file,batch,results.Length-batch.Length));
        });
        void Show()
        {
            var port = Current();
            anchor.IsEnabled = port!=null && file.Port==0;
            one.IsEnabled = port is { Protection:null };
            many.IsEnabled = results.Any(p=>p.Protection==null);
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
        Add(Card(facilities,9),8);
        chartSelection = portId ?? chartSelection ?? file.Port;
        FilterPlaces();
    }

    private static SavePlan ExplorationPlan(SaveFile file, ExplorationChange change, string summary) =>
        new(summary,()=>file.WithExploration(change),bytes=>file.VerifyExploration(bytes,change));

    private SaveEditor VisitEditor(SlotRow row, SaveFile file, ChartPlace[] ports, int skipped)
    {
        var menu = Menu("目標探索狀態",VisitLabels);
        menu.SelectedIndex = ports.Length==1 ? (int)ports[0].Visit : -1;
        string scope = ports.Length==1 ? $"{ports[0].Name}　#{ports[0].Id}" : $"篩選結果中的 {ports.Length} 個港口";
        var changes = Note("",Dark);
        ChartPlace[] Changed() => ports.Where(p=>(int)p.Visit!=menu.SelectedIndex).ToArray();
        string List()
        {
            if (menu.SelectedIndex<0) return "請選擇目標狀態。";
            var diff = Changed();
            return $"變更 {diff.Length} 處　·　相同 {ports.Length-diff.Length} 處　·　受保護略過 {skipped} 處\n"+
                string.Join("\n",diff.Select(p=>$"{p.Name}  #{p.Id}　{p.Status} → {VisitLabels[menu.SelectedIndex]}"));
        }
        menu.SelectionChanged+=(_,_)=>changes.Text=List();
        changes.Text=List();
        const string note = "停靠紀錄與港口圖鑑同步。取消停靠會移除該港圖鑑的新提示。這不會移動艦隊、揭開迷霧、重播入港事件或發放獎勵。";
        var form = Stack(Card(Stack(Line(LabelText(scope,17,Dark,true)),Line(menu),Note(note))),Card(changes));
        return new(this,row,"港口探索紀錄","批次操作只影響列出的未受保護港口。",form,()=>
        {
            if (menu.SelectedIndex<0) throw new InvalidDataException("請先選擇目標探索狀態。");
            int[] ids = Changed().Select(p=>p.Id).ToArray();
            if (ids.Length==0) throw new InvalidDataException("所選港口已是目標狀態。");
            return ExplorationPlan(file,new ExplorationChange.Ports(ids,(PortVisit)menu.SelectedIndex),$"{scope}\n{note}\n\n{List()}");
        });
    }

    private SaveEditor ChartEditor(SlotRow row, SaveFile file)
    {
        var masks = file.ReadSeaChart();
        var menu = Menu("寫入範圍",new[] { "揭開兩張遮罩","只揭開遮罩一","只揭開遮罩二" });
        menu.SelectedIndex=0;
        var preview = new CheckBox {Content="顯示變更後的遮罩", VerticalAlignment=VerticalAlignment.Center};
        Border Render(ChartMask mask,string title)
        {
            var image = new Image { Source=mask.Image, Height=220, Stretch=Stretch.Uniform };
            return Card(Stack(LabelText(title,16,Dark,true),Line(new Border {Child=image,Background=Ink("#193446")}),Note(mask.Caption)));
        }
        var view = new ContentControl();
        void Display()
        {
            Border Half(ChartMask mask,string title,bool reveal)
            {
                if (!reveal || preview.IsChecked!=true) return Render(mask,title);
                return Card(Stack(LabelText(title,16,Dark,true),Line(new Border {Height=220,Width=220,Background=Brushes.White,
                    BorderBrush=Ink("#CBDDE2"),BorderThickness=new Thickness(1)}),Note("整張全亮　·　預覽")));
            }
            view.Content=Split(Half(masks.First,"遮罩一",menu.SelectedIndex!=2),Half(masks.Second,"遮罩二",menu.SelectedIndex!=1),50);
        }
        preview.Click+=(_,_)=>Display();
        menu.SelectionChanged+=(_,_)=>Display();
        Display();
        const string note = "白色代表遮罩已全亮。寫回會永久改變本槽的海圖遮罩，不更動地區解鎖、港口發現、停靠、航線與劇情。要取回原有迷霧須還原整槽備份。";
        var form = Stack(view,Card(Stack(Line(Split(menu,preview)),Note(note))));
        return new(this,row,"海圖迷霧","兩張圖層按存檔順序顯示。預覽不影響遊戲，實際顯示仍需在遊戲內確認。",form,()=>
        {
            bool first=menu.SelectedIndex!=2, second=menu.SelectedIndex!=1;
            string Change(ChartMask mask,bool selected) => mask.Caption+(selected && !mask.Full ? " → 全亮" : "　保持原狀");
            return ExplorationPlan(file,new ExplorationChange.Chart(first,second),
                $"海圖迷霧　·　{menu.SelectedItem}\n遮罩一　{Change(masks.First,first)}\n遮罩二　{Change(masks.Second,second)}\n\n{note}");
        });
    }

    private SaveEditor RouteEditor(SlotRow row, SaveFile file)
    {
        var routes=file.ReadSeaRoutes();
        var ids=routes.Owned.Where(id=>id is >=1 and <=61).ToArray();
        string Route(int id) => $"航路圖 #{id}　·　"+(routes.Active.Contains(id)?"已啟用":"未啟用")+(routes.New.Contains(id)?"　·　新航線":"");
        var menu=Menu("已持有的航路圖",ids.Select(Route).Prepend("所有已核對的航路圖"));
        var change=Menu("航線操作",new[] { "啟用已持有的航線","清除新航線提示" });
        menu.SelectedIndex=0;
        change.SelectedIndex=0;
        var detail=Note("",Dark);
        int[] Targets() => (menu.SelectedIndex==0 ? ids : new[] {ids[menu.SelectedIndex-1]})
            .Where(id=>change.SelectedIndex==1 ? routes.New.Contains(id) : !routes.Active.Contains(id)).ToArray();
        void Display()
        {
            var selected = Targets();
            string next = change.SelectedIndex==1 ? "已讀" : "已啟用";
            detail.Text = selected.Length==0 ? "沒有需要修改的航線。" :
                string.Join("\n",selected.Select(id=>$"{Route(id)} → {next}"));
        }
        menu.SelectionChanged+=(_,_)=>Display();
        change.SelectionChanged+=(_,_)=>Display();
        Display();
        const string note = "只處理已持有且核對過的航路圖。新航線提示與圖鑑的已讀狀態分開。不變更自動航行、港口探索或派任條件。";
        var form=Stack(Card(Stack(LabelText($"已核對 {ids.Length} 條　·　已啟用 {ids.Count(routes.Active.Contains)} 條　·　新提示 {ids.Count(routes.New.Contains)} 條",16,Dark,true),
            Line(Split(menu,change,54)),Note(note))),Card(detail));
        return new(this,row,"航線管理","按航路圖編號選擇單條航線或全部。",form,()=>
        {
            var targets=Targets();
            if (targets.Length==0) throw new InvalidDataException("沒有需要修改的航線。");
            return ExplorationPlan(file,new ExplorationChange.Routes(targets,change.SelectedIndex==1),
                $"{change.SelectedItem}　·　{targets.Length} 條\n{note}\n\n{detail.Text}");
        });
    }
}
