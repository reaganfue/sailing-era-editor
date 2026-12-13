using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace SailingEra;

public partial class BridgeWindow
{
    internal ComboBox? Ships { get; private set; }
    private long shipGuid;
    private (int Model, ShipImages? Images) lastPicture;
    private const string Gold = "#F8CD79";

    private static string ShipName(FleetShip ship, int index) =>
        $"{index + 1:00}   {(ship.Flagship ? "旗艦" : "僚艦")}　{ship.Name}　·　#{ship.ShipId}";

    private static string PositionName(int position) => position == 0 ? "船首像" : $"第 {position} 艙";
    private static int FirstAvailable(FleetShip ship) =>
        ship.Cabins.FirstOrDefault(c => c.LockReason == null)?.Position ?? (ship.Figurehead == null ? 1 : 0);

    private static ComboBox Menu(string name, System.Collections.IEnumerable items)
    {
        var box = new ComboBox { ItemsSource = items };
        AutomationProperties.SetName(box, name);
        return box;
    }

    private SaveEditor FleetRepairEditor(SlotRow row)
    {
        var file = row.File!;
        var fleet = file.ReadFleet();
        const string note = "恢復上限時，若也勾選修復，船體 HP 會補到新上限。只恢復上限則保留現值。航行日歸零保留航次天數、日期與老化速度係數，老化效果待遊戲重算確認。";
        var repair = new CheckBox { IsChecked = true };
        AutomationProperties.SetName(repair,"修復全隊耐久");
        var reset = new CheckBox[fleet.Length];
        var limits = new CheckBox[fleet.Length];
        var preview = new TextBlock[fleet.Length];
        var title = LabelText("",16,Dark,true);
        var toggleLimits = ActionButton("全選可恢復上限", () =>
        {
            bool select = limits.Any(b => b.IsEnabled && b.IsChecked != true);
            foreach (var box in limits.Where(b => b.IsEnabled)) box.IsChecked = select;
        },true);
        ToolTipService.SetShowOnDisabled(toggleLimits,true);
        var selectDays = ActionButton("全選航行日", () =>
        {
            foreach (var box in reset.Where(b => b.IsEnabled)) box.IsChecked = true;
        },true);
        var panel = Stack(Split(repair, Split(toggleLimits,selectDays)), Line(Note(note)));
        var lines = new string[fleet.Length];
        void Refresh()
        {
            bool fix = repair.IsChecked == true;
            int count = 0;
            for (int i = 0; i < fleet.Length; i++)
            {
                var changes = new List<string>();
                bool restore = limits[i].IsEnabled && limits[i].IsChecked == true;
                var repairs = fleet[i].PlanRepair(fix,restore);
                if (fix && repairs.Length>0) count++;
                foreach (var stat in repairs)
                {
                    var before = fleet[i].Stats[stat.Id];
                    if (stat.Base!=before.Base)
                        changes.Add($"船體 HP 上限 {Number(before.Base)} → {Number(stat.Base)}");
                    changes.Add(stat.Current==before.Current ? $"現值 {Number(stat.Current)} 不變" :
                        $"{stat.Name} {Number(before.Current)} → {Number(stat.Current)}");
                }
                if (reset[i].IsChecked == true) changes.Add($"累計航行日 {Number(fleet[i].SailingDays)} → 0");
                lines[i] = changes.Count == 0 ? "保持原值" : string.Join("　·　", changes);
                preview[i].Text = lines[i];
                preview[i].Foreground = Ink(changes.Count == 0 ? Muted : Teal);
            }
            repair.Content = fix ? $"修復 {count} / {fleet.Length} 艘的船體、舵與帆耐久" : "修復全隊船體、舵與帆耐久";
            int eligible = limits.Count(b => b.IsEnabled);
            int chosen = limits.Count(b => b.IsEnabled && b.IsChecked == true);
            toggleLimits.IsEnabled = eligible > 0;
            toggleLimits.Content = eligible > 0 && chosen == eligible ? "取消上限全選" : "全選可恢復上限";
            toggleLimits.ToolTip = eligible == 0 ? "目前沒有可恢復船體 HP 上限的船隻。" :
                $"僅切換符合條件的 {eligible} 艘船，保留修復耐久與航行日設定。";
            title.Text = $"修復 {count} / {fleet.Length} 艘　·　恢復上限 {chosen} 艘　·　航行日歸零 {reset.Count(b => b.IsChecked == true)} 艘";
        }
        for (int i = 0; i < fleet.Length; i++)
        {
            string name = ShipName(fleet[i], i);
            var days = fleet[i].SailingDays;
            reset[i] = new CheckBox { Content = days == null ? "航行日未核對" : $"航行 {Number(days)} 日歸零",
                IsEnabled = days > 0 && FleetCatalog.Types.ContainsKey(fleet[i].ShipId), IsChecked = false };
            AutomationProperties.SetName(reset[i],$"重設航行日 {fleet[i].Guid}");
            var hull = fleet[i].Stats[1];
            var reason = fleet[i].HullLimitLockReason;
            limits[i] = new CheckBox
            {
                Content = reason==null ? $"恢復船體 HP 上限 {Number(hull.Base)} → {Number(hull.Origin)}" :
                    $"船體 HP 上限 {Number(hull.Base)}　·　{reason}",
                IsChecked = false, IsEnabled = reason==null
            };
            AutomationProperties.SetName(limits[i],$"恢復船體 HP 上限 {fleet[i].Guid}");
            preview[i] = Note("");
            panel.Children.Add(Line(Stack(Split(LabelText(name,15,Dark,true),reset[i]),limits[i],preview[i])));
            reset[i].Checked += (_,_) => Refresh();
            reset[i].Unchecked += (_,_) => Refresh();
            limits[i].Checked += (_,_) => Refresh();
            limits[i].Unchecked += (_,_) => Refresh();
        }
        var clearDays = ActionButton("取消全選", () =>
        {
            foreach (var box in reset) box.IsChecked = false;
        },true);
        clearDays.ToolTip = "只取消航行日歸零，保留船體 HP 上限與耐久設定。";
        panel.Children.Add(Split(title,clearDays));
        repair.Checked += (_,_) => Refresh();
        repair.Unchecked += (_,_) => Refresh();
        Refresh();
        SavePlan Prepare()
        {
            bool fix = repair.IsChecked == true;
            var chosen = fleet.Where((_,i) => reset[i].IsChecked == true).Select(s => s.Guid).ToArray();
            var hulls = fleet.Where((_,i) => limits[i].IsChecked == true).Select(s => s.Guid).ToArray();
            var summary = new StringBuilder(title.Text).AppendLine().AppendLine(note);
            for (int i = 0; i < fleet.Length; i++)
                summary.AppendLine().AppendLine(ShipName(fleet[i], i)).AppendLine(lines[i]);
            return new(summary.ToString(), () => file.WithFleetRepair(fix,chosen,hulls),
                bytes => file.VerifyFleetRepair(bytes,fix,chosen,hulls));
        }
        return new(this,row,"修復全艦隊","預設只補耐久。可逐船恢復船體 HP 上限或重設航行日，水手、士氣、裝備與補給保持原值。",Card(panel),Prepare,850,660);
    }

    private void FleetPage(SaveFile file)
    {
        FleetShip[] fleet;
        try { fleet = file.ReadFleet(); }
        catch (InvalidDataException ex)
        {
            Add(Card(Note(ex.Message)));
            return;
        }
        var shipTips = fleet.Select((s,i)=>(Label:$"{i+1:00} {(s.Flagship ? "旗艦" : "僚艦")} #{s.ShipId}　{s.Name}",s.Type))
            .ToDictionary(x=>x.Label,x=>x.Type);
        var choice = Ships = Menu("主角艦隊",shipTips.Keys.ToArray());
        DescribeOptions<string>(choice,label=>shipTips[label].Tip);
        int found = Array.FindIndex(fleet,s => s.Guid == shipGuid);
        choice.SelectedIndex = found >= 0 ? found : Array.FindIndex(fleet,s => s.Flagship);
        choice.Width = 238;
        void Open(int position)
        {
            if (choice.SelectedIndex < 0) return;
            int index = choice.SelectedIndex;
            var ship = fleet[index];
            Edit(row => ShipEditor(row, ship, index, position < 0 ? FirstAvailable(ship) : position));
        }
        var repair = ActionButton("修復全艦隊", () => Edit(FleetRepairEditor));
        var order = ActionButton("編隊", () => Edit(row => FleetOrderEditor(row,shipGuid)));
        order.IsEnabled = fleet.Length > 1 && WorldPorts.Kind(file.Port) == 1;
        order.ToolTip = order.IsEnabled ? "互換僚艦順序或更換旗艦" : "請選擇有兩艘以上船隻的商港內存檔。";
        ToolTipService.SetShowOnDisabled(order,true);
        Heading("點船裝或艙位查看配置", Split(choice,
            Split(Split(order,repair,gap:8), Primary("編輯船艦", () => Open(-1)),gap:8),gap:8));
        var detail = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        Add(detail);
        void Render()
        {
            if (choice.SelectedIndex < 0) return;
            int index = choice.SelectedIndex;
            var ship = fleet[index];
            shipGuid = ship.Guid;
            var numbers = ActionButton("基礎數值", () => Edit(row => ShipStatEditor(row,ship,index)));
            numbers.IsEnabled = FleetCatalog.Types.ContainsKey(ship.ShipId);
            var choices = file.ReadShipModelChoices(ship.Guid);
            var refit = Primary("更換船型", () => Open(-1));
            refit.IsEnabled = choices.Types.Length > 0;
            refit.ToolTip = choices.Reason ?? "查看目前可換入的船型。";
            ToolTipService.SetShowOnDisabled(refit,true);
            var heading = LabelText(ship.Type.Name,18,Dark,true);
            heading.ToolTip = ship.Type.Tip;
            var info = Stack(Split(heading, Badge(ship.Type.Category)),
                Note($"船名　{ship.Name}",Dark),
                Note($"{ship.Type.Family}系　·　{ship.Type.Size}{ship.Type.Usage}　·　#{ship.ShipId}"),
                Note($"船長　{(ship.Captain == 0 ? "未派任" : Game.Hero(ship.Captain))}　·　水手 {ship.Crew} 人"),
                Note($"船體 HP　{ship.Stats[1].Current}/{ship.Stats[1].Base}\n橫帆 {ship.Stats[16].Base}　·　縱帆 {ship.Stats[17].Base}"),
                Line(Split(refit,numbers,50,6)));
            var transfer=ActionButton("套用他槽數值",()=>Edit(row=>ShipTransferEditor(row,ship)));
            transfer.Padding=new Thickness(4,6,4,6);
            transfer.ToolTip="從另一個槽位選同型船，或先換型，再套用勾選的基礎值、船裝與艙室。";
            info.Children.Add(Line(Split(ActionButton("港口船務",()=>Edit(ShipReserveEditor)),transfer,46,6)));
            var crew=ActionButton("分配水手與士氣",()=>Edit(FleetCrewEditor));
            var rename=ActionButton("修改船名",()=>Edit(row=>ShipNameEditor(row,ship.Guid,ship.Name,ship.Type,
                ship.Flagship ? "現役旗艦" : "現役僚艦",ship.Flagship)));
            ConfigureShipName(rename,ship.Type,ship.Name,ship.Flagship);
            crew.Padding=rename.Padding=new Thickness(2,7,2,7);
            crew.FontSize=rename.FontSize=13;
            info.Children.Add(Line(Split(crew,rename,53,6)));
            if (ship.Type.HasFixedName) info.Children.Add(Note($"{ship.Type.Category}無法手動改名。"));
            var reverse=ActionButton("回復原船型",()=>Edit(row=>ShipModelReturnEditor(row,ship.Guid)),true);
            reverse.ToolTip="查找最近一次換型前的本槽備份，核對能否保留後來的換裝。";
            info.Children.Add(reverse);
            info.Children.Add(Note(choices.Reason ?? $"本船可換入 {choices.Types.Length} 款", Teal));
            int replaceable = ship.Cabins.Count(c => c.LockReason == null);
            info.Children.Add(Line(Split(LabelText($"艙室　{ship.Cabins.Length}"), Badge($"{replaceable} 可改造"))));
            var list = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-3,6,-3,0) };
            foreach (var cabin in ship.Cabins)
            {
                var button = ActionButton($"{cabin.Position:00}   {cabin.Name}", () => Open(cabin.Position));
                button.Margin = new Thickness(3);
                button.Padding = new Thickness(5,6,5,6);
                button.FontSize = 13;
                button.Foreground = Ink(cabin.LockReason == null ? Teal : Muted);
                button.ToolTip = cabin.LockReason ?? "點選以改造此艙";
                list.Children.Add(button);
            }
            info.Children.Add(list);
            info.Children.Add(Note("灰色艙位僅供查看，點選可查鎖定原因。"));
            var gear = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(-3,5,-3,0) };
            foreach (var slot in ship.Gear.OrderBy(g => g.Kind == 1 ? 0 : g.Kind))
            {
                int position = slot.Kind == 1 ? 0 : ship.Cabins.Length + ship.Gear.Count(s => s.Kind != 1 && s.Position <= slot.Position);
                var button = ActionButton(slot.Name, () => Open(position));
                AutomationProperties.SetName(button, $"{ShipGearCatalog.SlotName(slot.Kind)} {slot.SlotIndex + 1}");
                button.Margin = new Thickness(3);
                button.Padding = new Thickness(5,6,5,6);
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.Content = Stack(LabelText(slot.Name,13,Teal,true), LabelText(slot.Current.Name,12));
                button.ToolTip = $"{slot.Current}\n{slot.Current.Effect}";
                gear.Children.Add(button);
            }
            var dock = Card(Stack(Split(LabelText("船裝",16,Dark,true), Note("點選插槽更換")),gear),12);
            dock.Margin = new Thickness(0,0,0,10);
            var entries=file.ReadShipEntries(ship.Guid);
            bool different=entries.Special && !entries.MatchesFactory;
            var title=different ? "船隻詞條　·　與船型設定不同" : $"船隻詞條　·　{entries.Current.Length} 項";
            var body=Stack(Line(Note(entries.Summary,Dark)));
            if (different)
            {
                if (entries.RestoreLockReason is string locked) body.Children.Add(Note(locked));
                else body.Children.Add(Primary("補回固定詞條",()=>Edit(row=>FactoryEditor(row,ship,index))));
            }
            var buffs=new Expander
            {
                Header=LabelText(title,14,different ? "#A55723" : Teal,true),
                Content=body,
                Margin=new Thickness(0,0,0,10)
            };
            AutomationProperties.SetName(buffs,"船隻詞條");
            detail.Content = Split(Stack(dock,buffs,ShipMap(ship, ship.Type, Open)), Card(info,14), 64);
        }
        choice.SelectionChanged += (_,_) => Render();
        Render();
    }

    private SaveEditor FactoryEditor(SlotRow row,FleetShip ship,int index)
    {
        var file=row.File!;
        var entries=file.ReadShipEntries(ship.Guid);
        if (entries.RestoreLockReason is string reason) throw new InvalidDataException(reason);
        string title=$"{ShipName(ship,index)}　·　{ship.Type.Name}　·　識別碼 {ship.Guid}";
        string list=string.Join("\n",entries.Factory.Select(e=>e.ToString()));
        string note=entries.RestoreImpact;
        string change=$"固定詞條　無 → {entries.Factory.Length} 項";
        SavePlan Prepare()=>new($"{title}\n{change}\n\n{list}\n\n{note}",
            ()=>file.WithFactoryEntries(ship.Guid),bytes=>file.VerifyFactoryEntries(bytes,ship.Guid));
        return new(this,row,"補回固定詞條","只補入同型船已核對的整組固定詞條，不覆蓋已有詞條。",
            Card(Stack(LabelText(title,16,Dark,true),Line(LabelText(change,15,Teal,true)),
                Line(Note(list,Dark)),Note(note))),Prepare,850,600);
    }

    private FrameworkElement ShipMap(FleetShip ship, ShipType type, Action<int> choose,
        int selectedPosition = -1, IReadOnlyDictionary<long,int>? edits = null, Figurehead? figurehead = null,
        ShipRefit? refit = null)
    {
        ShipImages art;
        try
        {
            if (type.ModelId != lastPicture.Model || lastPicture.Images == null)
                lastPicture = (type.ModelId, ShipImages.Load(type.ModelId));
            art = lastPicture.Images;
            if (art.Places.Length != type.CabinCount + 1 || art.DeckCount != type.DeckCount)
                throw new InvalidDataException("船圖的艙位與此存檔不同。");
        }
        catch (Exception ex) when (ImageUnavailable(ex))
        {
            var unavailable=Note($"無法讀取此船的本機圖像，仍可從清單選取艙位。\n{ex.Message}");
            unavailable.ToolTip=type.Tip;
            return Card(unavailable);
        }

        double width = art.Picture.PixelWidth, height = art.Picture.PixelHeight;
        var canvas = new Canvas { Width = width, Height = height };
        canvas.Children.Add(new Image { Source = art.Picture, Width = width, Height = height });
        bool relocated = refit?.Rearranges == true;
        for (int pos = 0; pos < art.Places.Length; pos++)
        {
            int position = pos;
            int original = pos == 0 ? -1 : refit?.Rooms[pos-1] ?? pos-1;
            var cabin = original < 0 ? null : ship.Cabins[original];
            int bowSlot=Array.IndexOf(type.EquipmentSlots,1);
            int bow = refit!=null && bowSlot>=0 ? refit.GearIds[bowSlot] : 0;
            if (pos == 0 && (relocated ? bow == 0 : ship.Figurehead == null)) continue;
            bool current = selectedPosition == pos;
            bool locked = cabin != null && (cabin.LockReason != null || type.Fixed(pos-1));
            var point = art.Places[pos];
            double size = 94;
            foreach (var other in art.Places)
                if (point != other)
                    size = Math.Min(size, Math.Max(Math.Abs(point.X - other.X), Math.Abs(point.Y - other.Y)) - 5);
            var marker = ActionButton(pos == 0 ? "首" : pos.ToString(), () => choose(position));
            AutomationProperties.SetName(marker, PositionName(pos));
            marker.Width = marker.Height = size;
            marker.FontSize = size * (pos >= 10 ? 0.54 : 0.6);
            marker.Padding = new Thickness(0);
            marker.FontWeight = FontWeights.Bold;
            string name = figurehead?.Name ?? ship.Figurehead?.Name ?? "";
            bool changed = figurehead != null && figurehead.Id != ship.Figurehead?.Id;
            if (cabin != null)
            {
                int id = edits?.GetValueOrDefault(cabin.Guid, cabin.Id) ?? cabin.Id;
                changed = id != cabin.Id;
                name = changed ? FleetCatalog.Cabins[id].Name : cabin.Name;
            }
            string hint = cabin?.LockReason ?? "點選更換";
            if (relocated)
            {
                if (pos != 0)
                {
                    name = FleetCatalog.Cabins[refit!.CabinIds[pos-1]].Name;
                    changed = original < 0;
                }
                else name = FleetCatalog.Figureheads.GetValueOrDefault(bow)?.Name ?? "預設船首像";
                hint = "新船出廠配置";
                marker.Cursor = System.Windows.Input.Cursors.Arrow;
                marker.Focusable = false;
            }
            marker.ToolTip = $"{PositionName(pos)}　{name}\n{hint}";
            marker.Background = Ink(current ? Gold : changed ? "#B3F1CF" : locked ? "#3E5260" : Teal);
            marker.BorderBrush = Brushes.White;
            marker.Foreground = current || changed ? Ink(Dark) : Brushes.White;
            Canvas.SetLeft(marker,point.X-size/2);
            Canvas.SetTop(marker,point.Y-size/2);
            canvas.Children.Add(marker);
        }
        var picture = new Viewbox { Child = canvas, Stretch = Stretch.Uniform, MaxHeight = 505 };
        RenderOptions.SetBitmapScalingMode(picture,BitmapScalingMode.HighQuality);
        var scene = new Border { Child = picture, Background = new LinearGradientBrush(Color.FromRgb(224,241,244),Color.FromRgb(187,220,221),90),
            CornerRadius = new CornerRadius(8), Padding = new Thickness(9) };
        scene.ToolTip = type.Tip;
        string legend = selectedPosition < 0 ? "綠色可修改　·　灰色保留配置" : "金色為選取位置　·　淺綠為待寫入";
        return Card(Stack(scene, Line(Note(relocated ? "換型預覽　·　移至編號可查看新船的預設配置" :
            legend + "　·　編號對應艙位"))),10);
    }

    private static bool ImageUnavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or
        InvalidDataException or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException;

    private static FrameworkElement PartPicture(int id)
    {
        if (id is 101 or 102) return Note(id == 101 ? "無法改造" : "空白艙室");
        try
        {
            var image = new Image { Source=ShipImages.Icon(id), Height=id > 12000 ? 90 : 58, Margin=new Thickness(0,10,0,4) };
            RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.HighQuality);
            return image;
        }
        catch (Exception ex) when (ImageUnavailable(ex)) { return Note("此配置的本機圖示無法顯示。"); }
    }

    private SaveEditor ShipEditor(SlotRow row, FleetShip ship, int index, int position)
    {
        var changes = new Dictionary<long,int>();
        var gearChanges = new Dictionary<int,int>();
        var choices = row.File!.ReadShipModelChoices(ship.Guid);
        var available = choices.Types.Select(t => t.Id).ToHashSet();
        var availableGroups = choices.Types.Select(t=>t.RefitGroup).Distinct().Order().ToArray();
        var groups = new[] { "風帆戰列艦", "特殊船", "獨特船" }.Where(availableGroups.Contains)
            .Concat(availableGroups).Distinct().Prepend("全部船系").ToArray();
        var family = Menu("船系篩選", groups);
        DescribeOptions<string>(family,group=>group switch
        {
            "全部船系" => "顯示目前可換入的船型，以及現用船型。",
            "特殊船" => "顯示目前可換入的特殊船，船名採固定名稱。",
            "獨特船" => "顯示目前可換入的獨特船，船名採固定名稱。",
            _ => choices.Types.FirstOrDefault(t=>t.Name==group)?.Tip ?? $"顯示目前可換入的{group}系船型。"
        });
        family.SelectedIndex = 0;
        family.IsEnabled = choices.Types.Length>0;
        var models = choices.Types.OrderBy(t=>t.Family!=ship.Type.Family).ThenBy(t=>t.Id).Prepend(ship.Type).ToArray();
        var type = Menu("船艦型號", models);
        type.IsSynchronizedWithCurrentItem = false;
        DescribeOptions<ShipType>(type,t=>t.Tip);
        type.SelectedItem = ship.Type;
        var parts = ship.Gear.Where(s => s.Kind != 1).ToArray();
        var places = Menu("船艦位置", new[] { "船首像" }.Concat(ship.Cabins.Select(c =>
            $"{c.Position:00}　{(c.Position <= ship.Type.DeckCount ? "甲板" : "內艙")}　·　{c.Name}"))
            .Concat(parts.Select(g => $"{g.Name}　·　{g.Current.Name}")).ToArray());
        places.SelectedIndex = position;
        var model = ship.Type;
        var figure = ship.Figurehead;
        var spec = Note("");
        var status = Note("");
        ShipGearSlot? SelectedGear() => places.SelectedIndex <= ship.Cabins.Length ? null :
            parts[places.SelectedIndex - ship.Cabins.Length - 1];
        var panel = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var preview = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var part = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch };
        void Render()
        {
            var plan = model.Id != ship.ShipId ? ship.Plan(model) : null;
            preview.Content = ShipMap(ship,model,p => { if (places.IsEnabled) places.SelectedIndex = p; },
                places.IsEnabled ? places.SelectedIndex : -1,changes,figure,plan);
            if (!places.IsEnabled)
                part.Content = null;
            else if (SelectedGear() is { } slot)
                part.Content = PartPicture(gearChanges.GetValueOrDefault(slot.Position,slot.Id));
            else if (places.SelectedIndex == 0)
                part.Content = figure == null ? null : PartPicture(figure.Id);
            else
            {
                var cabin = ship.Cabins[places.SelectedIndex-1];
                part.Content = PartPicture(changes.GetValueOrDefault(cabin.Guid,cabin.Id));
            }
            if (type.SelectedItem == null)
            {
                spec.Text = type.Items.Count == 0 ? "這個船系沒有可列出的船型。" :
                    $"找到 {type.Items.Count} 款，請選擇船型。";
                status.Foreground = Ink(Muted);
                status.Text = "篩選不會自動更換船型。";
                return;
            }
            spec.Text = $"{model.Size}{model.Usage}　·　{model.CabinCount} 艙　·　{model.EquipmentSlots.Length} 船裝槽\n" +
                $"耐久 {model.Hull}　載量 {model.Capacity}　水手 {model.MinimumCrew}–{model.MaximumCrew}";
            status.Foreground = Ink(Teal);
            status.Text = model.Id == ship.ShipId ?
                choices.Reason ?? $"現用船型　·　可換入 {available.Count} 款" :
                "可換入。艙室、船首像和其他船裝會套用新船型的出廠配置，原艙派任將解除。";
            if (model.Id!=ship.ShipId)
                status.Text+=$"\n船名　{ship.Name} → {model.Name}"+(model.HasFixedName ? $"（{model.Category}，名稱固定）" : "");
        }
        void SelectPlace()
        {
            if (SelectedGear() is { } slot)
            {
                int id = gearChanges.GetValueOrDefault(slot.Position, slot.Id);
                var menu = Menu("更換船裝", slot.Options);
                var item = slot.Options.Single(x => x.Id == id);
                menu.SelectedItem = item;
                menu.IsEnabled = slot.LockReason == null;
                var effect = Note(slot.LockReason ?? item.Effect, Teal);
                menu.SelectionChanged += (_,_) =>
                {
                    if (menu.SelectedItem is not ShipGearType next) return;
                    if (next.Id == slot.Id) gearChanges.Remove(slot.Position);
                    else gearChanges[slot.Position] = next.Id;
                    effect.Text = next.Effect;
                    Render();
                };
                panel.Content = Stack(Line(Note($"原有{slot.Name}　{slot.Current.Name}")), menu, Line(effect));
            }
            else if (places.SelectedIndex == 0)
            {
                if (figure == null) { panel.Content = Note("這艘船沒有已核對的船首像插槽。"); return; }
                var menu = Menu("更換船首像", ship.FigureheadOptions);
                menu.SelectedItem = figure;
                var effect = Note(figure.Effect, Teal);
                menu.SelectionChanged += (_,_) =>
                {
                    if (menu.SelectedItem is not Figurehead next) return;
                    figure = next;
                    effect.Text = next.Effect;
                    Render();
                };
                panel.Content = Stack(Line(Note("原有船首像　" + ship.Figurehead!.Name)), menu, Line(effect));
            }
            else
            {
                var cabin = ship.Cabins[places.SelectedIndex-1];
                int choice = changes.GetValueOrDefault(cabin.Guid,cabin.Id);
                var menu = Menu("艙室類型", cabin.Options);
                menu.SelectedItem = cabin.Options.Single(x => x.Id == choice);
                menu.IsEnabled = cabin.LockReason == null && !model.Fixed(cabin.Position-1);
                menu.SelectionChanged += (_,_) =>
                {
                    if (menu.SelectedItem is not CabinType next) return;
                    if (next.Id == cabin.Id) changes.Remove(cabin.Guid);
                    else changes[cabin.Guid] = next.Id;
                    Render();
                };
                string occupant = cabin.HeroId > 0 ? "　·　" + Game.Hero(cabin.HeroId) : "";
                panel.Content = Stack(Line(Note("原有配置　" + cabin.Name + occupant)), menu,
                    Line(Note(cabin.LockReason ?? (menu.IsEnabled ? "可繼續選取其他位置，一次預覽修改。" :
                        "此處為新船型的保護位置。"),Teal)));
            }
        }
        void Filter(object sender, SelectionChangedEventArgs e)
        {
            var items = models.Where(t=>family.SelectedIndex==0 || t.RefitGroup==(string)family.SelectedItem).ToArray();
            type.ItemsSource = items;
            type.IsEnabled = items.Length > 0;
            type.SelectedItem = items.Contains(model) ? model : null;
            if (type.SelectedItem == null) Render();
        }
        family.SelectionChanged += Filter;
        type.SelectionChanged += (_,_) =>
        {
            if (type.SelectedItem is not ShipType next) return;
            model = next;
            places.IsEnabled = model.Id == ship.ShipId;
            if (places.IsEnabled) SelectPlace();
            else panel.Content = Note("請先確認更換船型，再編輯新配置。切回原型號可檢視草稿。");
            part.Visibility = places.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            Render();
        };
        places.SelectionChanged += (_,_) => { SelectPlace(); Render(); };
        SelectPlace();
        Render();
        type.Margin = new Thickness(0,6,0,0);
        var currentModel=LabelText($"現用　{ship.Type.Name}  #{ship.ShipId}",16,Dark,true,new Thickness(0,0,0,8));
        currentModel.ToolTip=ship.Type.Tip;
        var controls = Stack(currentModel, family,type,Line(spec),status,
            LabelText("船裝與艙室",16,Dark,true,new Thickness(0,12,0,8)),places,panel,part);
        SavePlan Prepare()
        {
            if (type.SelectedItem == null && model.Id != ship.ShipId)
                throw new InvalidDataException("原先選定的型號已被篩除，請重新選取船型或清除篩選。");
            var target = model;
            bool changing=target.Id!=ship.ShipId;
            if (changing && !available.Contains(target.Id))
                throw new InvalidDataException("此船型已不在可換範圍，請重選船型。");
            var edits = changing ? new Dictionary<long,int>() : new(changes);
            var bow = changing ? null : figure;
            var equipment = changing ? new Dictionary<int,int>() : new(gearChanges);
            var plan = ship.Plan(target, edits);
            var text = new StringBuilder(ShipName(ship,index));
            if (changing)
            {
                text.Append("\n艙室、船首像與其他船裝將改用出廠配置。保留船長與船隻詞條。重新讀檔後核對，如需復原可使用換型前備份。");
                var old = ship.Type;
                text.Append($"\n\n型號　{old} → {target}");
                text.Append($"\n船名　{ship.Name} → {target.Name}");
                if (target.HasFixedName) text.Append($"（{target.Category}，名稱固定）");
                int crew=ship.CrewAfterRefit(target);
                if (crew!=ship.Crew) text.Append($"\n水手　{ship.Crew} → {crew} 人（超出新船上限的人數移除）");
                if (crew<target.MinimumCrew)
                    text.Append($"\n水手低於出航所需的 {target.MinimumCrew} 人，讀檔後請補員。");
                var released=ship.Cabins.Where(c=>c.Id!=103 && c.HeroId!=0).Select(c=>Game.Hero(c.HeroId)).ToArray();
                if (released.Length>0) text.Append($"\n撤任並保留名冊　{string.Join("、",released)}");
                if (changes.Count>0 || gearChanges.Count>0 || figure!=ship.Figurehead)
                    text.Append("\n舊船編輯草稿會隨本次換型捨棄。");
                if (ShipEntryCatalog.Local.Value?.Factory.GetValueOrDefault(target.Id) is { Length:>0 } factory)
                {
                    var held=row.File!.ReadShipEntries(ship.Guid);
                    if (!held.Current.SequenceEqual(factory))
                    {
                        text.Append("\n此船型有固定詞條。換型會保留原有詞條，以下設定不會自動套用。");
                        foreach (var entry in factory) text.Append($"\n　{entry}");
                    }
                }
                foreach (var (key, from, to) in new[] { ("耐久",old.Hull,target.Hull),("側舷炮",old.Guns,target.Guns),
                    ("基礎橫帆",old.Square,target.Square),("基礎縱帆",old.Triangle,target.Triangle),("船價",old.Price,target.Price),
                    ("基礎載量",old.Capacity,target.Capacity),("最低水手",old.MinimumCrew,target.MinimumCrew),
                    ("水手上限",old.MaximumCrew,target.MaximumCrew),("艙室數",old.CabinCount,target.CabinCount),
                    ("船裝槽",old.EquipmentSlots.Length,target.EquipmentSlots.Length),("傷害",old.Damage,target.Damage),
                    ("接舷速度",old.ContactSpeed,target.ContactSpeed) })
                    if (from != to) text.Append($"\n{key}　{Number(from)} → {Number(to)}");
                for (int i = 0; i < plan.Rooms.Length; i++)
                {
                    text.Append($"\n第 {i+1} 艙　{FleetCatalog.Cabins[plan.CabinIds[i]].Name}");
                }
                for (int i = 0; i < plan.Gear.Length; i++)
                    text.Append($"\n出廠船裝　{ShipGearCatalog.Items[plan.GearIds[i]]}");
            }
            else text.Append("\n保留派任人員、其餘裝備和船隻詞條。");
            if (plan.Space != ship.Space)
            {
                var before = ship.Space;
                var after = plan.Space;
                text.Append($"\n\n艦隊基礎載量　{before.Base} → {after.Base}　·　倉庫 {before.Warehouses} → {after.Warehouses} 間");
                if (after.EntryBonus > 0) text.Append($"　·　詞條另加 {after.EntryBonus} 格");
                text.Append($"\n貨艙　{before.Goods} → {after.Goods} 格，現有貨品 {after.Used} 件");
                text.Append($"\n補給艙　{before.Total-before.Goods} → {after.Total-after.Goods} 格，預留 {after.Reserved} 格");
                if (before.Ratio != after.Ratio) text.Append($"\n貨艙分配比例　{before.Ratio:P2} → {after.Ratio:P2}");
            }
            if (bow != null && bow.Id != ship.Figurehead?.Id)
                text.Append($"\n\n船首像　{ship.Figurehead!.Name} → {bow.Name}\n資料表效果　{ship.Figurehead.Effect} → {bow.Effect}");
            foreach (var cabin in ship.Cabins)
                if (edits.TryGetValue(cabin.Guid,out int id))
                    text.Append($"\n第 {cabin.Position} 艙　{cabin.Name} → {FleetCatalog.Cabins[id].Name}");
            foreach (var slot in ship.Gear)
                if (equipment.TryGetValue(slot.Position, out int item))
                {
                    var next = ShipGearCatalog.Items[item];
                    text.Append($"\n\n{slot.Name}　{slot.Current.Name} → {next.Name}\n資料表效果　{slot.Current.Effect} → {next.Effect}");
                }
            return new(text.ToString(), () => row.File!.WithShipChanges(ship.Guid,target.Id,edits,bow?.Id,equipment),
                bytes => row.File!.VerifyShipChanges(bytes,ship.Guid,target.Id,edits,bow?.Id,equipment));
        }
        return new(this, row, $"編輯船艦　·　{ShipName(ship,index)}", "可按船系、特殊船與獨特船篩選。將滑鼠移到船型上可看說明，點船圖編號可查看艙室。",
            Split(preview, Card(controls,16), 66), Prepare, 1080, 795, compactConfirmation:true);
    }
}
