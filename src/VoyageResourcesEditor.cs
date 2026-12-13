using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private void EditVoyageResources() => Edit(VoyageResourcesEditor);

    internal SaveEditor VoyageResourcesEditor(SlotRow row)
    {
        var file = row.File!;
        var before = file.ReadVoyageResources();
        var exp = NumberInput("艦隊歷練",0);
        var supply = NumberInput("補給存量",0);
        var slots = NumberInput("補給艙數",before.SupplySlots);
        var preview = Note("",Teal);
        var left = Stack(LabelText("航行資源",17,Dark,true));
        void Field(string name, long value, TextBox input)
        {
            input.Text = value.ToString(CultureInfo.InvariantCulture);
            left.Children.Add(Line(Split(LabelText(name), Split(LabelText(Number(value),13,Muted),input,40),27)));
        }
        Field("艦隊歷練",before.Experience,exp);
        Field("補給存量",before.Supply,supply);
        var right = Stack(LabelText("分配艙位",17,Dark,true));

        static long Amount(TextBox input, string name)
        {
            string text = input.Text.Trim().Normalize(NormalizationForm.FormKC);
            if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value))
                throw new InvalidDataException($"{name}請輸入整數，不含逗號。");
            return value;
        }
        if (before.Space is FleetSpace space)
        {
            Field("補給艙數",before.SupplySlots,slots);
            int limit = space.Total - Math.Max(1,space.Used);
            right.Children.Add(Line(Note($"可核對的常駐艙位共 {space.Total} 格，現有貨品 {space.Used} 件。可分配 1 至 {limit} 格補給艙，每格 {VoyageResources.PerSlot} 單位。")));
            right.Children.Add(Line(preview));
            var fill = ActionButton("依艙位補滿", () =>
            {
                int count = ReadNumber(slots,"補給艙數");
                supply.Text = ((long)count * VoyageResources.PerSlot).ToString(CultureInfo.InvariantCulture);
            },true);
            void Update()
            {
                try
                {
                    int count = ReadNumber(slots,"補給艙數");
                    fill.IsEnabled = count > 0 && count <= limit;
                    if (!fill.IsEnabled) { preview.Text = $"補給艙數請填 1 至 {limit}。"; return; }
                    long maximum = (long)count * VoyageResources.PerSlot;
                    preview.Text = $"補給上限　{Number(before.Capacity)} → {Number(maximum)}\n" +
                        $"貨艙格數　{space.Goods} → {space.Total-count}";
                    long amount = Amount(supply,"補給存量");
                    if (amount > maximum) preview.Text += "\n超過可核對上限。只改歷練可保留原值。";
                }
                catch (InvalidDataException ex) { preview.Text = ex.Message; fill.IsEnabled = false; }
            }
            slots.TextChanged += (_,_) => Update();
            supply.TextChanged += (_,_) => Update();
            Update();
            left.Children.Add(Line(fill));
            right.Children.Add(Line(Note("調整上限會同步改變貨艙比例。只計船體、倉庫與已核對的常駐詞條，不預借暫時加成。")));
        }
        else
        {
            supply.IsEnabled = false;
            right.Children.Add(Line(Note($"補給資料僅供查閱。{before.SupplyIssue}仍可單獨修改艦隊歷練。")));
        }
        left.Children.Add(ActionButton("重設所有輸入", () =>
        {
            exp.Text = before.Experience.ToString(CultureInfo.InvariantCulture);
            supply.Text = before.Supply.ToString(CultureInfo.InvariantCulture);
            slots.Text = before.SupplySlots.ToString(CultureInfo.InvariantCulture);
        },true));
        SavePlan Prepare()
        {
            var next = before.Plan(Amount(exp,"艦隊歷練"),Amount(supply,"補給存量"),ReadNumber(slots,"補給艙數"));
            var summary = new StringBuilder($"{row.Name}　·　主角艦隊\n保留持有金幣、各項累計收入、已裝載貨品及所有角色的等級與技能點。\n");
            void Change(string name, long oldValue, long newValue)
            {
                if (oldValue != newValue) summary.Append($"\n{name}　{Number(oldValue)} → {Number(newValue)}");
            }
            Change("艦隊歷練",before.Experience,next.Experience);
            Change("補給存量",before.Supply,next.Supply);
            if (before.Space is FleetSpace from && next.Space is FleetSpace to)
            {
                Change("補給占用格數",from.Reserved,to.Reserved);
                Change("補給艙數",before.SupplySlots,next.SupplySlots);
                Change("補給上限",before.Capacity,next.Capacity);
                Change("貨艙格數",from.Goods,to.Goods);
                if (from.Ratio != to.Ratio) summary.Append($"\n貨艙分配比例　{from.Ratio:P2} → {to.Ratio:P2}");
            }
            return new(summary.ToString(), () => file.WithVoyageResources(next.Experience,next.Supply,next.SupplySlots),
                bytes => file.VerifyVoyageResources(bytes,next.Experience,next.Supply,next.SupplySlots));
        }
        return new(this,row,"補給與歷練","艦隊歷練是全隊共用的經驗值。請輸入最終數量。補給變更會同步核對占用格數，與陸地探險補給分開。",
            Split(Card(left),Card(right),53),Prepare,940,585);
    }
}
