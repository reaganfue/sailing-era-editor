using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace SailingEra;

public partial class BridgeWindow
{
    private static int AtlasGroup(AtlasKind kind) => kind switch
    {
        AtlasKind.Item=>AtlasItems,AtlasKind.Map=>AtlasMaps,AtlasKind.Treasure=>AtlasTreasures,
        AtlasKind.Wreck=>AtlasWrecks,AtlasKind.Discovery=>AtlasDiscoveries,_=>AtlasClues
    };

    private static string AtlasSummary(WorldAtlas atlas,int group,int level)
    {
        if (!atlas.Loaded) return "大地圖資料拒讀";
        var refused=atlas.Issues.Where(s=>s.Contains("拒讀")).ToArray();
        string warning=refused.Length==0?"":"\n"+(level==2?string.Join("　",refused):"部分來源拒讀，僅顯示已核對的設定。");
        if (group==AtlasChart) return $"世界海圖　·　{atlas.Points.Count} 個固定點　·　選取目標查看附近位置"+warning;
        var entries=atlas.Entries.Values.Where(e=>AtlasGroup(e.Key.Kind)==group).ToArray();
        int named=entries.Count(e=>e.Name!="");
        string detail=level==2?string.Join("　·　",entries.GroupBy(e=>atlas.Evidence(e.Key)).Select(g=>$"{g.Key} {g.Count()}")):
            "完整流程可查獎勵與定位";
        return $"同版設定 {entries.Length} 筆　·　有譯名 {named}　·　缺名 {entries.Length-named}　·　{detail}"+warning;
    }

    private static IEnumerable<AtlasSource> Routes(WorldAtlas atlas,AtlasEntry e)
    {
        return atlas.Sources.GetValueOrDefault(e.Key)??Enumerable.Empty<AtlasSource>();
    }

    private static string SourceText(AtlasSource s,WorldCatalog c,bool full)
    {
        string role="";
        int port=s.Port;
        if (s.Role>0)
        {
            role=$" {SocialName(s.Role)} #{s.Role}";
            port=c.People.FirstOrDefault(p=>p.Person.Id==s.Role)?.Person.Port??0;
        }
        string place=port>0?$"　{WorldPorts.Name(port)} #{port}":"";
        string amount=s.Amount is int n?$" × {n}":"";
        string rule=s.Requirement.Length>0 && (full || s.Method!="陸地探索")?$"　·　{s.Requirement}":"";
        if (full && s.EventConditions!="" && !rule.Contains(s.EventConditions)) rule+="　"+s.EventConditions;
        if (full && s.OptionCondition is not ("" or "0" or "NoCondition")) rule+="　選項條件 "+s.OptionCondition;
        return $"{(s.ViaClue.HasValue?"取得線索 · ":"")}{s.Method}{role}{place}{amount}　·　{s.Reference}{rule}";
    }

    private static bool PublicRoute(AtlasSource s)=>s.Method is "商店" or "黑市" or "交易所" or "生產" or "陸地探索" or "魚類轉貨物";

    private static string AtlasSearch(WorldAtlas atlas,AtlasEntry e,WorldCatalog c,int level)
    {
        var sources=Routes(atlas,e).Where(s=>level==2 || PublicRoute(s));
        string known=string.Join(" ",sources.Select(s=>level>0?SourceText(s,c,level==2):s.Method+" "+(s.Port>0?WorldPorts.Name(s.Port):"")));
        return $"{e.NameKey} {known} "+(level==2?$"{atlas.Evidence(e.Key)} {e.Detail} {e.Target}":"");
    }

    private static FrameworkElement AtlasCard(WorldAtlas atlas,AtlasEntry e,WorldCatalog c,Lazy<DiscoveryEntry[]> readings,int level,bool chart,
        Action<AtlasKey,bool> open)
    {
        var key=e.Key;
        var target=e.Target??key;
        bool full=level==2;
        var content=Stack(Split(Note(e.Title,Dark),Badge(e.Category)));
        content.Children.Add(Badge(c.Acquisition(key)));
        if (TreasureIllustration(atlas,e,level) is { } art) content.Children.Add(art);
        void Section(string title) => content.Children.Add(Line(LabelText(title,15,Teal,true)));
        void Show(string text,string color=Dark) => content.Children.Add(Note(text,color));
        void State(AtlasKey k)
        {
            string root=k.Kind switch
            {
                AtlasKind.Item=>"5、6、18",AtlasKind.Treasure=>"31",AtlasKind.Wreck=>"33",AtlasKind.Discovery=>"9",_=>"13"
            };
            string value=c.Progress.Describe(k);
            Show($"{k}　·　{value}　·　根欄 {root}");
        }
        if (key.Kind==AtlasKind.Clue)
        {
            var entry=c.Journal.FirstOrDefault(x=>x.Id==e.Id && x.Category is "現有線索" or "完成線索");
            Show(c.Scanned["線索"]==null?"本槽線索紀錄未核對，請查看「變數與查證」。":
                entry==null?"本槽任務線索未列入":$"{entry.Category}　·　{entry.State}");
        }
        else if (key.Kind!=AtlasKind.Map) State(key);
        if (key.Kind is AtlasKind.Clue or AtlasKind.Map)
        {
            if (c.Progress.UnmatchedMarks.TryGetValue(key.Id,out string? reason)) Show(reason+"　·　根欄 13");
            else if (c.Progress.Errors.ContainsKey(AtlasKind.Map)) Show("本槽圖面標記未核對　·　根欄 13");
            else if (c.Progress.States.ContainsKey(key)) State(key);
            else if (key.Kind==AtlasKind.Map) Show("圖面標記未列入　·　根欄 13");
        }
        if (key.Kind==AtlasKind.Map && e.ItemId>0) State(new(AtlasKind.Item,e.ItemId));
        if (full && target!=key && atlas.Entries.ContainsKey(target)) State(target);
        if (target.Kind is AtlasKind.Treasure or AtlasKind.Wreck or AtlasKind.Discovery)
            Show("發現、挖掘或打撈、報告各自記錄。領取未核對。",Muted);
        if (full && atlas.Points.TryGetValue(target,out var p))
        {
            Section($"大地圖　·　{target}");
            string coordinates=SailingCoordinates.Format(p.X,p.Z);
            if (coordinates.Length>0) Show($"航行座標　{coordinates}");
            Show(FormattableString.Invariant($"世界座標　X {p.X:R}　Z {p.Z:R}　／　海圖格 {p.Column}，{p.Line}"));
            Show($"GameObjectLocation #{p.Row}　·　同版固定位置，未實機核對。",Muted);
            if (chart)
            {
                content.Children.Add(AtlasPlot(atlas,p));
                Show("金色為選取目標，青色為其他固定點，灰色為港口與登陸點出口。北方在上。",Muted);
                Section("附近目標　·　海圖格直線距離");
                static double Distance(AtlasPoint a,AtlasPoint b)
                {
                    int dx=Math.Abs(a.Column-b.Column),dy=a.Line-b.Line;
                    dx=Math.Min(1024-dx,dx);
                    return Math.Sqrt(dx*dx+dy*dy);
                }
                foreach (var (near,position) in atlas.Points.Where(x=>x.Key!=target).OrderBy(x=>Distance(x.Value,p)).Take(4))
                    content.Children.Add(ActionButton($"{atlas.Entries[near].Title}　約 {Distance(position,p):0.0} 格",()=>open(near,true),true));
            }
            else content.Children.Add(ActionButton("海圖定位",()=>open(target,true)));
        }
        else if (full && target.Kind is AtlasKind.Treasure or AtlasKind.Wreck or AtlasKind.Discovery)
            Show("無固定海圖座標。"+atlas.PositionNotes.GetValueOrDefault(target,"請查看地區提示或取得線索。"),"#99561C");
        else if (!full && (chart || key.Kind!=AtlasKind.Item)) Show("切換「完整流程」可查看後續關聯與定位。",Muted);

        Section(key.Kind==AtlasKind.Map?"取得方式　·　圖的來源":"取得方式與線索");
        if (level>=1)
        {
            var ids=Routes(atlas,e).Select(r=>r.BookId).Where(id=>id>0).ToHashSet();
            foreach (var book in DiscoveryCatalog.Current.Books.Where(b=>ids.Contains(b.Id)))
            {
                if (full && readings.Value.Any(b=>b.Id==book.Id)) continue;
                Show($"逐人核對　{book.Name} #{book.Id}　·　{book.School}",Teal);
                var readers=c.Members.Values.Where(m=>m.Languages.InTeam).ToArray();
                foreach (var member in readers) Show(member.Reading(book),Muted);
                if (readers.Length==0) Show("同行名冊未核對。",Muted);
            }
        }
        var routes=Routes(atlas,e).Where(s=>full || PublicRoute(s)).ToArray();
        if (routes.Length==0) Show(full?"尚未接到直接來源，保留原鍵供查證。":"未顯示其他途徑，可用「完整流程」查閱。",Muted);
        if (full)
            foreach (var problem in atlas.Issues.Where(s=>s.StartsWith(key+" ",StringComparison.Ordinal)))
                Show(problem,"#99561C");
        string Group(AtlasSource r)=>r.ViaClue!=null || r.Method=="藏寶圖"?"間接線索":r.Candidate?"關聯待查":"直接設定";
        string heading="";
        var shown=new HashSet<(string,string)>();
        void Rules(string label,string keys)
        {
            foreach (string k in keys.Split('、'))
            {
                if (k is "" or "0" or "NoCondition" || !shown.Add((label,k))) continue;
                var stories=DiscoveryCatalog.Current.Stories;
                var clause=stories.Conditions.GetValueOrDefault(k);
                Show(label+"　"+(clause?.Describe(stories)??k+"　條件定義未核對"),Muted);
                if (clause!=null) Show(c.Status(new("條件",0,k)).Evidence,Muted);
            }
        }
        foreach (var route in routes.OrderBy(r=>full?Group(r) switch {"直接設定"=>0,"間接線索"=>1,_=>2}:0))
        {
            if (full && heading!=Group(route)) Section(heading=Group(route));
            Show(level>0?SourceText(route,c,full):route.Method+(route.Port>0?$"　{WorldPorts.Name(route.Port)}":""));
            if (full)
            {
                Rules(route.OptionCondition!="" || route.Method=="航行事件"?"航行事件條件":"探索條件",route.EventConditions);
                Rules("選項條件",route.OptionCondition);
            }
            if (full && route.BookId!=0)
            {
                var book=readings.Value.FirstOrDefault(b=>b.Id==route.BookId);
                Show(book==null?"本槽閱讀紀錄未核對":$"{book.State}\n{book.Detail}",Muted);
            }
        }
        if (routes.Length>0) Show("列出同版配置。設施是否開放、實際存量和任務資格仍需核對。",Muted);
        if (full)
        {
            if (key.Kind!=AtlasKind.Treasure && e.Detail!="") Show("文字提示　"+e.Detail,Muted);
            if (key.Kind==AtlasKind.Map)
            {
                Show($"目標　{target}　{atlas.Entries.GetValueOrDefault(target)?.Name}　·　"+(e.ClueId==0?"未指定線索":$"引用線索 #{e.ClueId}"));
                if (atlas.Entries.TryGetValue(new(AtlasKind.Clue,e.ClueId),out var clue) &&
                    (atlas.Related.GetValueOrDefault(key)?.Contains(clue.Key)??false)) Show(clue.Detail);
            }
            if (atlas.Related.TryGetValue(key,out var links))
            {
                Section("關聯查詢　·　按編號前往");
                foreach (var k in links)
                {
                    var linked=atlas.Entries[k];
                    string text=$"{k.Label}　{linked.Title}";
                    var button=ActionButton(text,()=>open(k,false),true);
                    button.ToolTip=text;
                    content.Children.Add(button);
                }
            }
        }
        Show($"來源　{key.Kind} #{e.Id}　·　譯名鍵 {(e.NameKey==""?"未配對":e.NameKey)}",Muted);
        return Card(content);
    }

    private static Viewbox AtlasPlot(WorldAtlas atlas,AtlasPoint selected,bool showOtherPoints=true)
    {
        var drawing=new DrawingGroup();
        using (var g=drawing.Open())
        {
            g.DrawRectangle(Ink("#153D49"),null,new Rect(0,0,1024,512));
            var grid=new Pen(Ink("#305461"),1);
            for (int x=64;x<1024;x+=64) g.DrawLine(grid,new(x,0),new(x,512));
            for (int y=64;y<512;y+=64) g.DrawLine(grid,new(0,y),new(1024,y));
            foreach (var place in WorldPorts.Locations.Values)
                g.DrawEllipse(Ink("#8CA4A6"),null,new((place.X+65536d)/128,(32768d-place.Z)/128),2.5,2.5);
            if (showOtherPoints)
                foreach (var p in atlas.Points.Values)
                    g.DrawEllipse(Ink("#54D5CF"),null,new(p.Column,p.Line),4,4);
            var cursor=new Point(selected.Column,selected.Line);
            var gold=new Pen(Ink("#FFD478"),2);
            g.DrawLine(gold,new(cursor.X,0),new(cursor.X,512));
            g.DrawLine(gold,new(0,cursor.Y),new(1024,cursor.Y));
            g.DrawEllipse(Ink("#153D49"),gold,cursor,17,17);
            g.DrawEllipse(gold.Brush,null,cursor,8,8);
        }
        drawing.Freeze();
        var plot=new Viewbox {MaxHeight=320,Margin=new Thickness(0,8,0,4),
            Child=new Image {Source=new DrawingImage(drawing),Width=1024,Height=512}};
        AutomationProperties.SetName(plot,"世界海圖定位");
        return plot;
    }
}
