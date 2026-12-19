using System;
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
        }
        finally
        {
            window.ClearDraft();
            window.Close();
        }
    }
}
