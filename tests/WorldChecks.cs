using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace SailingEra;

internal static class WorldChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException("世界狀態驗收失敗，" + message);
    }

    private static IEnumerable<T> Find<T>(DependencyObject node) where T : FrameworkElement
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            var child = VisualTreeHelper.GetChild(node,i);
            if (child is T control && control.IsVisible) yield return control;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }

    // 獨立讀取隔離樣本的社交向量，以原始欄位核對差異，不呼叫產品的讀寫規劃器。
    private static int SocialField(byte[] raw, int person, int field)
    {
        int Int(int pos) => BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(pos));
        int Pointer(int pos) => pos+Int(pos);
        int Field(int row,int index)
        {
            int offset=BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(row-Int(row)+4+index*2));
            Check(offset>0,"對照欄位不存在");
            return row+offset;
        }
        int list=Pointer(Field(Pointer(Field(Pointer(12),30)),0));
        int target=Enumerable.Range(1,Int(list)).Select(i=>Pointer(list+i*4))
            .Single(row=>Int(Field(row,0))==person);
        return Field(target,field);
    }

    internal static async Task Run(string source, string work)
    {
        string root = Path.Combine(work,"World","GameData");
        foreach (var sub in new[] { "PlayerData", "PlayerDataHistory" })
        {
            string dir = Directory.CreateDirectory(Path.Combine(root,sub)).FullName;
            foreach (var name in new[] { "0","0.old","5","5.old","7" })
            {
                string path = Path.Combine(source,sub,name);
                if (File.Exists(path)) File.Copy(path,Path.Combine(dir,name));
            }
        }
        var disk = SlotSnapshot.Open(root,7);
        var person = new SaveFile(disk.Data,7).ReadContacts().Single(c => c.Id == 303);
        Check(person is { Port:237, Favor:200, Limit:650, CompletedStages:1 }, "第 7 槽樣本與 A 不符");
        var window = new BridgeWindow(false,root) { ShowInTaskbar=false, ShowActivated=false,
            WindowStartupLocation=WindowStartupLocation.Manual, Left=-12000, Top=-12000 };
        async Task Idle()
        {
            await window.Dispatcher.InvokeAsync(() => { },DispatcherPriority.ApplicationIdle);
            window.UpdateLayout();
        }
        T Named<T>(string name) where T:FrameworkElement =>
            Find<T>(window.PageBody).Single(c => AutomationProperties.GetName(c)==name);
        void Click(string caption)
        {
            window.UpdateLayout();
            var button = Find<Button>(window.PageBody).SingleOrDefault(b => Equals(b.Content,caption));
            Check(button?.IsEnabled==true, $"找不到可用的「{caption}」");
            button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        string Text()
        {
            window.UpdateLayout();
            return string.Join("\n",Find<TextBlock>(window.PageBody).Select(t => t.Text));
        }
        void Expect(params string[] parts)
        {
            string text=Text();
            foreach (var part in parts) Check(text.Contains(part),$"缺少「{part}」\n{text}");
        }
        window.Show();
        try
        {
            await window.ScanAsync(root,7);
            var entry=window.Navigation.Children.OfType<Button>().SingleOrDefault(b =>
                AutomationProperties.GetName(b)=="世界狀態與攻略");
            Check(entry != null,"側欄沒有世界狀態與攻略入口");
            entry!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Idle();
            var search=Named<TextBox>("搜尋世界狀態");
            search.Text="＃３０３";
            Expect("存檔 7","瓦倫蒂娜","哈瓦那","#237","好感度","200 / 650","階段一","唯讀","欄 17");
            search.Text="哈瓦那";
            Expect("#303");
            search.Text="美洲藏寶圖";
            Expect("沒有符合");
            Check(!Text().Contains("#303"),"隱藏獎品洩露關係");
            search.Text="#303";
            Expect("階段一");
            Console.WriteLine("R01.a 通過人物身分、好感、唯讀階段、搜尋與空結果。");
            Check(Find<TextBox>(window.PageBody).Any(c=>AutomationProperties.GetName(c)=="試算好感度"),"沒有好感試算");
            var value=Named<TextBox>("試算好感度");
            void Preview(string target)
            {
                value.Text=target;
                Click("預覽修改");
            }
            Preview("６５０");
            Expect("已存 200","草稿 無","200 → 650","階段一","不變","尚未寫入");
            Program.Capture(window,Path.Combine(work,"world-preview.png"));
            Click("取消預覽");
            Check(!Text().Contains("→ 650") && value.Text=="200","取消未清除候選");
            Preview("200");
            Expect("無變更");
            Preview("0");
            Expect("200 → 0");
            foreach (string bad in new[] { "-1","651","2147483648","1.5","" })
            {
                Preview(bad);
                Expect("請輸入 0 至 650");
                Check(!Text().Contains("200 →"),"無效輸入保留舊預覽");
            }
            string history=Path.Combine(root,"PlayerDataHistory","0.old");
            byte[] original=File.ReadAllBytes(history);
            File.AppendAllText(history,"!");
            Preview("650");
            Expect("已變動");
            File.WriteAllBytes(history,original);
            Check(disk.Fingerprint==SlotSnapshot.Open(root,7).Fingerprint && !Directory.Exists(disk.BackupRoot)
                && !window.DraftBar.IsVisible && !window.OwnedWindows.Cast<Window>().Any(),"預覽不應寫回、開啟編輯器或加入草稿");
            Console.WriteLine("R01.b 通過隔離預覽、取消、同值、上下界、錯誤輸入與共用索引變動。");
            Expect("我的航海世界","地點","186");
            var mode=Named<ComboBox>("劇透層級");
            mode.SelectedIndex=2;
            search.Text="美洲藏寶圖";
            Expect("#303","美洲藏寶圖");
            mode.SelectedIndex=0;
            Check(!Text().Contains("美洲藏寶圖") && !Text().Contains("#303"),"降低劇透層級未隱藏獎品命中");
            search.Text="#303";
            void Group(string section)
            {
                window.UpdateLayout();
                Find<Button>(window.PageBody).Single(b=>AutomationProperties.GetName(b)==section)
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Group("地點");
            search.Text="雷克雅維克";
            Check(Named<ComboBox>("世界狀態對象").Items.Count==2,"同名港未分開");
            search.Text="#267";
            Expect("商港","設施設定　碼頭、酒館");
            search.Text="#2671";
            Expect("補給港","設施設定　碼頭");
            Check(!Text().Contains("碼頭、酒館"),"借用了商港設施");
            Group("酒館人物");
            Check(search.Text=="#303","分類返回未保留查詢");
            Expect("200 / 650","階段一");
            window.Navigate(9);
            window.Navigate(11);
            await Idle();
            Check(Named<TextBox>("搜尋世界狀態").Text=="#303","頁面返回遺失原選取");
            await window.ScanAsync(root,5);
            await Idle();
            search=Named<TextBox>("搜尋世界狀態");
            Check(search.Text=="","換槽沿用舊搜尋");
            search.Text="#303";
            Expect("存檔 5","預設 0","省略");
            Check(!Text().Contains("階段一") && !Text().Contains("200 / 650"),"跨槽污染");
            Group("月份提示");
            search.Text="#64097";
            var options=Named<ComboBox>("世界狀態對象");
            options.SelectedItem=options.Items.Cast<object>().Single(o=>o.ToString()!.Contains("現有線索"));
            Expect("現有線索","6 月","1456-05-31","待確認");
            window.Width=960;
            window.Height=620;
            await Idle();
            Program.Capture(window,Path.Combine(work,"world-month.png"));
            await window.ScanAsync(root,7);
            Group("月份提示");
            Named<TextBox>("搜尋世界狀態").Text="#64097";
            Expect("沒有符合");
            Check(!Text().Contains("1456-05-31"),"舊月份提示殘留");
            await window.ScanAsync(root,7);
            await Idle();
            Check(Named<TextBox>("搜尋世界狀態").Text=="","重掃未作廢舊查詢");
            Named<TextBox>("搜尋世界狀態").Text="#303";
            window.Navigate(0);
            int previous=window.SlotChoice.SelectedIndex;
            window.SlotChoice.SelectedIndex=(previous+1)%window.SlotChoice.Items.Count;
            Check(window.SelectedSlot!=7,"未切換到對照槽");
            window.SlotChoice.SelectedIndex=previous;
            window.Navigate(11);
            await Idle();
            Check(window.SelectedSlot==7 && Named<TextBox>("搜尋世界狀態").Text=="","離頁往返切槽後沿用舊查詢");
            string path=Path.Combine(root,"PlayerData","7");
            var raw=Packed.Inflate(disk.Data,32<<20);
            int stage=SocialField(raw,303,17), favor=SocialField(raw,303,1);
            foreach (int n in new[] { 0,4 })
            {
                BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(stage),n);
                BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(favor),651);
                File.WriteAllBytes(path,Packed.Deflate(raw));
                await window.ScanAsync(root,7);
                await Idle();
                Named<TextBox>("搜尋世界狀態").Text="#303";
                Expect("651 / 650","僅供查閱",n==0 ? "原值 0" : "未核對（4）");
                Check(!Find<Button>(window.PageBody).Any(b=>Equals(b.Content,"預覽修改")),"超額原值可試算");
            }
            File.WriteAllBytes(path,disk.Data);
            await window.ScanAsync(root,7);
            Console.WriteLine("R01.c 通過摘要、劇透過濾、返回、切槽、月份與同名港對照。");
        }
        finally
        {
            window.ClearDraft();
            window.Close();
        }
    }
}
