using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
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

    private void FleetPage(SaveFile file)
    {
        FleetShip[] fleet;
        try { fleet = file.ReadFleet(); }
        catch (InvalidDataException ex)
        {
            Add(Card(Note(ex.Message)));
            return;
        }
        var choice = Ships = Menu("主角艦隊", fleet.Select(ShipName).ToArray());
        choice.ItemContainerGenerator.StatusChanged += (_,_) =>
        {
            if (choice.ItemContainerGenerator.Status != System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated) return;
            for (int i = 0; i < fleet.Length; i++)
                if (choice.ItemContainerGenerator.ContainerFromIndex(i) is ComboBoxItem item)
                    item.ToolTip = fleet[i].Type.Tip;
        };
        int found = Array.FindIndex(fleet,s => s.Guid == shipGuid);
        choice.SelectedIndex = found >= 0 ? found : Array.FindIndex(fleet,s => s.Flagship);
        choice.Width = 275;
        void Open(int position)
        {
            if (choice.SelectedIndex < 0) return;
            int index = choice.SelectedIndex;
            var ship = fleet[index];
            Edit(row => ShipEditor(row, ship, index, position < 0 ? FirstAvailable(ship) : position));
        }
        Heading("點選船裝或船圖編號查看配置", Split(choice, Primary("編輯船艦", () => Open(-1)), gap:8));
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
            choice.ToolTip = ship.Type.Tip;
            var info = Stack(Split(LabelText(ship.Type.Name,18,Dark,true), Badge(ship.Type.Category)),
                Note($"{ship.Type.Family}系　·　{ship.Type.Size}{ship.Type.Usage}　·　#{ship.ShipId}"),
                Note($"船長　{(ship.Captain == 0 ? "未派任" : Game.Hero(ship.Captain))}　·　水手 {ship.Crew} 人"),
                Note($"HP {ship.Stats[1].Current}/{ship.Stats[1].Base}　橫帆 {ship.Stats[16].Base}　縱帆 {ship.Stats[17].Base}"),
                Line(Split(Primary("更換船型", () => Open(-1)),numbers,50,6)));
            int available = ship.CompatibleTypes.Count(t => t.Id != ship.ShipId);
            info.Children.Add(Note(ship.TypeLockReason ?? $"共 {FleetCatalog.Types.Count} 款船型，另有 {available} 款可換入。", Teal));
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
            detail.Content = Split(Stack(dock,ShipMap(ship, ship.Type, Open)), Card(info,14), 64);
        }
        choice.SelectionChanged += (_,_) => Render();
        Render();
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
            return Card(Note($"無法讀取此船的本機圖像，仍可從清單選取艙位。\n{ex.Message}"));
        }

        double width = art.Picture.PixelWidth, height = art.Picture.PixelHeight;
        var canvas = new Canvas { Width = width, Height = height };
        canvas.Children.Add(new Image { Source = art.Picture, Width = width, Height = height });
        bool blocked = type.Id != ship.ShipId && refit == null;
        bool relocated = refit?.Rearranges == true;
        for (int pos = 0; !blocked && pos < art.Places.Length; pos++)
        {
            int position = pos;
            int original = pos == 0 ? -1 : refit?.Rooms[pos-1] ?? pos-1;
            var cabin = original < 0 ? null : ship.Cabins[original];
            if (pos == 0 && ship.Figurehead == null) continue;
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
                hint = pos == 0 ? "船首像" : changed ? "新增艙位" : $"保留原第 {original+1} 艙";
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
        return Card(Stack(scene, Line(Note(blocked ? "船型圖鑑　·　此配置無法直接換入" :
            relocated ? "換型預覽　·　淺綠為新增艙位，滑鼠移至編號可查看原位置" :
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
        var all = FleetCatalog.Types.Values.Where(t => t.Id != ship.ShipId).Prepend(ship.Type).ToArray();
        var available = ship.CompatibleTypes.Select(t => t.Id).ToHashSet();
        var category = Menu("船艦分類", new[] { "全部分類", "混合船", "探險船", "戰船", "商船", "大型", "中型", "小型" }
            .Concat(all.Select(t => t.Category).Where(c => c.Length > 0).Distinct()).ToArray());
        category.SelectedIndex = 0;
        var family = Menu("船系篩選", new[] { "全部船系", "現用與可換入" }
            .Concat(all.Select(t => t.Family).Distinct()).ToArray());
        family.SelectedIndex = 0;
        var models = all.OrderBy(t => t.Id == ship.ShipId ? 0 : available.Contains(t.Id) ? 1 : 2)
            .ThenBy(t => t.Family != ship.Type.Family).ThenBy(t => t.Id).ToArray();
        var type = Menu("船艦型號", models);
        type.IsSynchronizedWithCurrentItem = false;
        var itemStyle = new Style(typeof(ComboBoxItem), (Style)FindResource(typeof(ComboBoxItem)));
        itemStyle.Setters.Add(new Setter(ToolTipProperty, new Binding(nameof(ShipType.Tip))));
        itemStyle.Setters.Add(new Setter(ToolTipService.InitialShowDelayProperty, 250));
        itemStyle.Setters.Add(new Setter(ToolTipService.ShowDurationProperty, 20000));
        type.ItemContainerStyle = itemStyle;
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
            var plan = model.Id != ship.ShipId && available.Contains(model.Id) ? ship.Plan(model) : null;
            preview.Content = ShipMap(ship,model,p => { if (places.IsEnabled) places.SelectedIndex = p; },
                places.IsEnabled ? places.SelectedIndex : -1,changes,figure,plan);
            if (SelectedGear() is { } slot)
                part.Content = PartPicture(gearChanges.GetValueOrDefault(slot.Position,slot.Id));
            else if (places.SelectedIndex == 0)
                part.Content = figure == null ? null : PartPicture(figure.Id);
            else
            {
                var cabin = ship.Cabins[places.SelectedIndex-1];
                part.Content = PartPicture(changes.GetValueOrDefault(cabin.Guid,cabin.Id));
            }
            type.ToolTip = type.SelectedItem is ShipType shown ? shown.Tip : null;
            if (type.SelectedItem == null)
            {
                spec.Text = type.Items.Count == 0 ? "此分類與船系沒有交集，請調整篩選。" :
                    $"找到 {type.Items.Count} 款，請選擇船型。";
                status.Foreground = Ink(Muted);
                status.Text = "篩選不會自動更換船型。";
                return;
            }
            spec.Text = $"{model.Size}{model.Usage}　·　{model.CabinCount} 艙　·　{model.EquipmentSlots.Length} 船裝槽\n" +
                $"耐久 {model.Hull}　載量 {model.Capacity}　水手 {model.MinimumCrew}–{model.MaximumCrew}";
            string? reason = available.Contains(model.Id) ? null : ship.BlockReason(model);
            status.Foreground = Ink(reason == null ? Teal : "#A55723");
            status.Text = reason != null ? "僅供查閱　" + reason : model.Id == ship.ShipId ?
                ship.TypeLockReason ?? $"現用船型　·　可換入 {available.Count-1} 款" : plan?.Rearranges == true ?
                $"可換入，保留原船裝及派任。新增 {model.CabinCount-ship.Cabins.Length} 艙、{model.EquipmentSlots.Length-ship.Gear.Length} 個船裝槽。" :
                "可換入，保留現有艙位與裝備。";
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
            string? filter = category.SelectedItem as string;
            var items = models.Where(t =>
                (category.SelectedIndex == 0 || t.Usage == filter || t.Size == filter || t.Category == filter) &&
                (family.SelectedIndex == 0 || (family.SelectedIndex == 1
                    ? available.Contains(t.Id) : t.Family == (string)family.SelectedItem))).ToArray();
            type.ItemsSource = items;
            type.IsEnabled = items.Length > 0;
            type.SelectedItem = items.Contains(model) ? model : null;
            if (type.SelectedItem == null) Render();
        }
        category.SelectionChanged += Filter;
        family.SelectionChanged += Filter;
        type.SelectionChanged += (_,_) =>
        {
            if (type.SelectedItem is not ShipType next) return;
            model = next;
            places.IsEnabled = model.Id == ship.ShipId || available.Contains(model.Id) && !ship.Plan(model).Rearranges;
            if (places.IsEnabled) SelectPlace();
            else panel.Content = Note(available.Contains(model.Id) ?
                "請先單獨更換船型，再編輯新配置。切回原型號可檢視草稿。" : "切回原船型可編輯目前配置。");
            part.Visibility = places.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            Render();
        };
        places.SelectionChanged += (_,_) => { SelectPlace(); Render(); };
        SelectPlace();
        Render();
        type.Margin = new Thickness(0,6,0,0);
        var controls = Stack(LabelText($"現用　{ship.Type.Name}  #{ship.ShipId}",16,Dark,true,new Thickness(0,0,0,8)),
            Split(category,family,41,6),type,Line(spec),status,
            LabelText("船裝與艙室",16,Dark,true,new Thickness(0,12,0,8)),places,panel,part);
        SavePlan Prepare()
        {
            if (type.SelectedItem == null && model.Id != ship.ShipId)
                throw new InvalidDataException("原先選定的型號已被篩除，請重新選取船型或清除篩選。");
            var target = model;
            var edits = new Dictionary<long,int>(changes);
            var bow = figure;
            var equipment = new Dictionary<int,int>(gearChanges);
            var plan = ship.Plan(target, edits);
            var text = new StringBuilder($"{ShipName(ship,index)}\n保留原船名、派任人員、其餘裝備和船隻詞條。");
            if (target.Id != ship.ShipId)
            {
                var old = ship.Type;
                text.Append($"\n\n型號　{old} → {target}");
                foreach (var (key, from, to) in new[] { ("耐久",old.Hull,target.Hull),("側舷炮",old.Guns,target.Guns),
                    ("基礎橫帆",old.Square,target.Square),("基礎縱帆",old.Triangle,target.Triangle),("船價",old.Price,target.Price),
                    ("基礎載量",old.Capacity,target.Capacity),("最低水手",old.MinimumCrew,target.MinimumCrew),
                    ("水手上限",old.MaximumCrew,target.MaximumCrew),("艙室數",old.CabinCount,target.CabinCount),
                    ("船裝槽",old.EquipmentSlots.Length,target.EquipmentSlots.Length),("傷害",old.Damage,target.Damage),
                    ("接舷速度",old.ContactSpeed,target.ContactSpeed) })
                    if (from != to) text.Append($"\n{key}　{Number(from)} → {Number(to)}");
                for (int i = 0; i < plan.Rooms.Length; i++)
                {
                    int source = plan.Rooms[i];
                    if (source < 0) text.Append($"\n新增第 {i+1} 艙　{FleetCatalog.Cabins[plan.CabinIds[i]].Name}");
                    else if (source != i) text.Append($"\n{ship.Cabins[source].Name}　原第 {source+1} 艙 → 第 {i+1} 艙");
                }
                for (int i = 0; i < plan.Gear.Length; i++)
                    if (plan.Gear[i] < 0) text.Append($"\n新增船裝　{ShipGearCatalog.Items[plan.GearIds[i]]}");
            }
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
        return new(this, row, $"編輯船艦　·　{ShipName(ship,index)}", "按用途、尺寸與船系篩選。將滑鼠移到船型上可看說明，點船圖編號可查看艙室。",
            Split(preview, Card(controls,16), 66), Prepare, 1080, 795);
    }
}
