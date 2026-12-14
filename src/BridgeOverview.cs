using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace SailingEra;

public partial class BridgeWindow
{
    private static string Number(long? value) => value.HasValue ? Game.Number(value.Value) : "—";
    private static Border Metric(string name, long? amount, string icon, string color, string bg)
    {
        var mark = new Border { Width=42, Height=42, CornerRadius=new CornerRadius(12), Background=Ink(bg), Child=Symbol(icon,color,23) };
        var panel = new DockPanel();
        panel.Children.Add(mark);
        panel.Children.Add(Stack(LabelText(name,13,Muted,false,new Thickness(13,0,0,4)),
            LabelText(Number(amount),21,Dark,true,new Thickness(13,0,0,0))));
        return Card(panel,15);
    }

    private void Overview(SaveFile file)
    {
        var index = selected?.Index;
        var coinsEditor=ActionButton("編輯金幣與備份  ↗", Editor);
        coinsEditor.IsEnabled=!DraftApplies(selected);
        Heading("所選存檔的資料",Split(Split(ActionButton("存檔管理",SlotManager),ActionButton("複製存檔",OpenSlotCopy),gap:8),
            Split(ActionButton("補給與歷練", EditVoyageResources),coinsEditor,gap:8),gap:8));
        var banner = new Grid { Height=164, Background=Ink("#164F60") };
        var ship = (Viewbox)Application.LoadComponent(new Uri("/SailingEra.Editor;component/Harbor.xaml", UriKind.Relative));
        ship.HorizontalAlignment = HorizontalAlignment.Right;
        ship.Width = 483;
        ship.Stretch = Stretch.UniformToFill;
        ship.OpacityMask = new LinearGradientBrush(Colors.Transparent, Colors.White, 0)
        {
            StartPoint = new Point(0,0), EndPoint = new Point(0.16,0)
        };
        banner.Children.Add(ship);
        var hero = new StackPanel { Orientation=Orientation.Horizontal };
        hero.Children.Add(LabelText(RoleNames.Hero(file.Hero),29,"#FFFFFF",true,new Thickness(0,0,16,0)));
        hero.Children.Add(Badge($"Lv. {file.Level}","#FFE1A6","#366670"));
        var caption = Stack(LabelText("船 長    /    " + selected!.Title,12,"#E6D3A7",true,new Thickness(0,0,0,8)),hero,
            LabelText($"{PortName(file.Port)}    ·    {file.Date}",15,"#E3F6F4",false,new Thickness(0,11,0,0)),
            LabelText(index == null ? "無法核對遊戲時間" : $"遊玩 {index.Minutes / 60} 小時 {index.Minutes % 60} 分鐘",13,"#B4DADB",false,new Thickness(0,9,0,0)));
        caption.VerticalAlignment = VerticalAlignment.Center;
        caption.Margin = new Thickness(24,0,0,0);
        banner.Children.Add(caption);
        banner.SizeChanged += (_,_) => banner.Clip = new RectangleGeometry(new Rect(banner.RenderSize),12,12);
        Add(banner,18);
        var coins = Metric("持有金幣",file.Coins,"M2 8 A9 4 0 1 0 20 8 A9 4 0 1 0 2 8 M2 8V18 A9 4 0 0 0 20 18V8 M2 13 A9 4 0 0 0 20 13","#AA7323","#FFF1D6");
        var exp = Metric("艦隊歷練",file.FleetExperience,"M12 1L15.2 8 23 9 17.2 14.5 18.8 22 12 18 5.2 22 6.8 14.5 1 9 8.8 8Z","#147B71","#E3F4EF");
        var supply = Metric("船隊補給",file.Supplies,Icons[2],"#4377A0","#E6F0FA");
        Add(Split(coins,Split(exp,supply,50),33.3));
        var prepare = Primary("出航整備", () => Edit(VoyagePreparationEditor));
        prepare.ToolTip = "勾選要修復的部位、士氣和水糧。核對整隊變更後一次寫回，可從備份還原。";
        Add(Card(Split(Stack(LabelText("主角艦隊", 16, Dark, true),
            Note("修復船體、舵與帆，補滿士氣和水糧。各項可分開勾選。")), prepare), 14));
        AddWeather(file);
        var team = Stack(Split(LabelText($"船員名單   {roles.Length}",17,Dark,true),ActionButton("全部角色  ›",()=>Navigate(1),true)));
        if (roleIssue != null) team.Children.Add(LabelText(roleIssue,13,Muted));
        foreach (var r in roles.Take(4))
        {
            var button = ActionButton("",()=> { roleId=r.Id; Navigate(1); });
            button.Padding=new Thickness(0,9,4,9);
            button.Background = button.BorderBrush = Brushes.Transparent;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            var dot = new Border { Width=36,Height=36,CornerRadius=new CornerRadius(18),
                Background=Ink(r.Id==file.Hero ? "#D7EDE9" : "#EBF0F4"),
                Child=new TextBlock { Text=r.Name[..1], FontSize=15, FontWeight=FontWeights.Bold, HorizontalAlignment=HorizontalAlignment.Center,
                    VerticalAlignment=VerticalAlignment.Center, Foreground=Ink(r.Id==file.Hero ? Teal : Muted) } };
            var person = new DockPanel();
            person.Children.Add(dot);
            person.Children.Add(LabelText(r.Name,14,Dark,true,new Thickness(11,0,0,0)));
            button.Content=Split(person,LabelText($"Lv. {r.Level}    ›",14,Muted));
            team.Children.Add(button);
        }
        var port = ports.FirstOrDefault(p=>p.Id==file.Port);
        var localPort = Stack(Split(LabelText(PortName(file.Port),17,Dark,true),
            ActionButton("港口管理  ›",()=>Navigate(3,file.Port==0 ? null : file.Port),true)));
        if (port != null && WorldPorts.Kind(port.Id)==1)
        {
            foreach (var (name,value) in new[]{("人口",port.Population),("技術",port.Technology),("貿易",port.Trade)})
                localPort.Children.Add(Line(Split(LabelText(name,14,Muted),LabelText(Number(value),15,Teal,true))));
        }
        else if (WorldPorts.Kind(file.Port)==2)
            localPort.Children.Add(Line(Note("補給港　·　僅有碼頭，不提供商港交易與酒館服務。")));
        else localPort.Children.Add(Line(Note(portIssue ?? "本槽目前未停靠已辨識的港口。")));
        localPort.Children.Add(Line(ActionButton("探索與海圖  ›",()=>Navigate(7,file.Port==0 ? null : file.Port),true)));
        Add(Split(Card(team),Card(localPort),54));
    }

    internal ComboBox? People { get; private set; }
    private void RolePage()
    {
        if (roles.Length==0) { Add(Card(LabelText(roleIssue ?? "此槽沒有可辨識的角色。"))); return; }
        var file = selected!.File!;
        var duties = ShipDuties(file, out string? issue);
        string Title(int id) => issue != null ? "未核對" : duties.GetValueOrDefault(id)?.Title ?? "待命";
        var choice = People = new ComboBox { Width=229, ItemsSource=roles.Select(r=>$"{r.Name} · {Title(r.Id)}").ToArray(),
            SelectedIndex=Math.Max(0, Array.FindIndex(roles,r=>r.Id==roleId)) };
        System.Windows.Automation.AutomationProperties.SetName(choice,"角色");
        void Open(Func<SlotRow,RoleInfo,SaveEditor> create)
        {
            if (choice.SelectedIndex < 0) return;
            var role = roles[choice.SelectedIndex];
            Edit(row => create(row, role));
        }
        var languages = ActionButton("語言", () => Open(RoleLanguageEditor));
        var talents = ActionButton("特性", () => Open(RoleTalentEditor));
        var gear = ActionButton("換裝", () => Open((row, role) => RoleEquipmentEditor(row, role)));
        var edit = Primary("編輯角色數值", () => Open(RoleEditor));
        Heading("能力、技能與裝備", Split(choice,Split(Split(Split(languages,talents,gap:6),gear,gap:6),edit,gap:8),gap:8));
        var detail = new ContentControl { HorizontalContentAlignment=HorizontalAlignment.Stretch };
        Add(detail,20);
        void Render()
        {
            if (choice.SelectedIndex<0) return;
            var r=roles[choice.SelectedIndex];
            roleId=r.Id;
            choice.ToolTip = $"{r.Name}　·　Lv. {r.Level}　·　{Title(r.Id)}";
            var info = Stack(LabelText(r.Name,19,Dark,true),
                LabelText($"角色 #{r.Id}     ·     等級 {r.Level}",13,Muted,false,new Thickness(0,5,0,4)),
                issue == null ? OfficerPost(file, r, duties.GetValueOrDefault(r.Id)) : Note(issue));
            try
            {
                var member = file.ReadRoleLanguages().Single(x => x.RoleId == r.Id);
                info.Children.Add(Note($"語言 {member.Known.Length}/{RoleLanguages.Limit}　" +
                    string.Join("、",member.Known.Select(RoleLanguages.Name).DefaultIfEmpty("無")),Teal));
            }
            catch (InvalidDataException ex) { info.Children.Add(Note(ex.Message)); }
            try
            {
                var list = file.ReadRoleTalents(r.Id);
                var active = list.Where(t=>t.Unlocked).Select(t=>t.Name).ToArray();
                info.Children.Add(Note($"已解鎖特性 {active.Length}/{list.Length}　" +
                    string.Join("、",active.DefaultIfEmpty("無")),Teal));
            }
            catch (InvalidDataException ex) { info.Children.Add(Note(ex.Message)); }
            foreach (var b in r.Bars)
            {
                var line = Line(Split(LabelText(b.Name,14,Muted),LabelText($"{Number(b.Current)} / {Number(b.Base)}",14,Teal,true)));
                line.ToolTip = "目前值 / 基礎值";
                info.Children.Add(line);
            }
            var header=Split(LabelText("屬性",13,Muted),Split(LabelText("原始值",13,Muted),LabelText("存檔值",13,Muted),50),37);
            header.Margin = new Thickness(0,20,0,6);
            header.ToolTip = "同一存檔中的 OriginData 與 BaseData";
            info.Children.Add(header);
            foreach (var a in r.Stats)
                info.Children.Add(Line(Split(LabelText(a.Name), Split(LabelText(Number(a.Origin),14,Muted),LabelText(Number(a.Value),14,Teal,true),50),37)));
            var skills=Stack(Split(LabelText("個人技能",17,Dark,true),Badge($"{r.Skills.Length} 項")));
            var columns = new System.Windows.Controls.Primitives.UniformGrid { Columns=2,Margin=new Thickness(-7,12,-7,0) };
            foreach (var s in r.Skills)
            {
                var entry=Line(Split(LabelText(s.Name),LabelText(Number(s.Value),15,Teal,true)));
                entry.Margin = new Thickness(8,1,8,1);
                entry.ToolTip = $"技能 #{s.Id}　屬性 23 的存檔值" + (s.DirectLevel is int n ? $"　另有 Level {n}" : "");
                columns.Children.Add(entry);
            }
            skills.Children.Add(columns);
            detail.Content = Stack(Split(Card(info,20),Card(skills,20),40),
                RoleEquipmentPanel(file,r, slot => Open((row,role) => RoleEquipmentEditor(row,role,slot))));
        }
        choice.SelectionChanged += (_,_)=>Render();
        Render();
    }
}
