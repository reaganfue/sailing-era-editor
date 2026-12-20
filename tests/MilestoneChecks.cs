using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace SailingEra;

internal static partial class ResearchChecks
{
    internal static async Task PathScreen(string source,string work)
    {
        using var w=new Screen(source);
        await w.Start();
        w.Click("任務進度");
        w.Click("任務與分支");
        Expect(!w.Text().Contains("GameFinish_"),"預設洩漏結局");
        w.Mode.SelectedIndex=2;
        w.Click("判讀分支與結局");
        var type=w.Field<ComboBox>("判讀類別");
        var search=w.Field<TextBox>("搜尋分支證據");
        var targets=w.Field<ComboBox>("判讀對象");
        Expect(!w.Text().Contains("GameFinish_"),"結局未收起");
        search.Text="#555820108";
        Expect(targets.Items.Count==1 && w.Text().Contains("單次互斥") && w.Text().Contains("持有未核對"),"成敗判據或 DLC 漏列");
        w.Click("等價清單");
        Expect(w.Text().Contains("#5558501"),"清單缺失敗分支");
        w.Click("流程圖");
        var steps=w.Field<ComboBox>("分支與步驟");
        steps.SelectedItem=steps.Items.Cast<object>().Single(x=>x.ToString()!.Contains("成功出口"));
        Expect(w.Text().Contains("目前節點　對話段 #5558301"),"下拉與圖未同步");
        search.Clear();
        Expect(w.Text().Contains("目前節點　對話段 #5558301"),"擴大搜尋時遺失分支");
        w.Click("上一步");
        type.SelectedItem="匯合";
        search.Text="#9970401";
        Expect(w.Text().Contains("#99703011") && w.Text().Contains("#99703014"),"同果清單不完整");
        type.SelectedItem="隱藏條件";
        Expect(targets.Items.Count==0 && w.Text().Contains("沒有明示隱藏條件"),"誤報隱藏事件");
        type.SelectedItem="追加內容";
        var hero=w.Field<ComboBox>("判讀主角");
        foreach (int id in new[]{55915,55917})
        {
            search.Text=$"#{id}";
            hero.SelectedIndex=1;
            Expect(targets.Items.Count==0,"主角交叉過濾失效");
            hero.SelectedIndex=5;
            Expect(targets.Items.Count==1 && w.Text().Contains("2401890") && w.Text().Contains("持有未核對") &&
                w.Text().Contains("共同要求") && w.Text().Contains("5591501、5591701"),"兩路交叉判據缺失");
        }
        var dlc=w.Field<ComboBox>("判讀追加內容");
        dlc.SelectedIndex=1;
        Expect(targets.Items.Count==0,"混入別的 DLC");
        hero.SelectedIndex=0;
        search.Text="#9006";
        Expect(targets.Items.Count==1 && w.Text().Contains("2224340"),"DLC 1 遺漏");
        dlc.SelectedIndex=2;
        Expect(targets.Items.Count==0,"DLC 2 含 DLC 1");
        type.SelectedItem="結局";
        Expect(targets.Items.Count==5,"未列五主角的結局事件");
        for (int i=1;i<=5;i++)
        {
            hero.SelectedIndex=i;
            Expect(targets.Items.Count==1 && w.Text().Contains($"GameFinish_{150+i}") &&
                w.Text().Contains(i==5?"動作缺鍵":"結尾動畫") && w.Text().Contains("是否達成未核對"),"結局誤接或冒認已達成");
        }
        search.Text="GameFinish_155";
        await w.Idle();
        Program.Capture(w.Window,Path.Combine(work,"paths.png"));
        w.Mode.SelectedIndex=0;
        Expect(!w.Text().Contains("GameFinish_") && !w.Text().Contains("是否達成") &&
            !WorldChecks.Find<TextBox>(w.Window.PageBody).Any(x=>x.Text=="GameFinish_155"),"調低劇透留下結局");
        Console.WriteLine("R15.b 通過五主角、結局缺鍵、切換、出口、匯合與防劇透。");
    }

    internal static void Paths(string source,string work)
    {
        var c=WorldGuideChecks.Slot(source,0);
        var option=new StoryNode("選項",555820108);
        string paths=c.Status(option).Evidence;
        Expect(paths.Contains("成功出口") && paths.Contains("#5558301") && paths.Contains("失敗出口") &&
            paths.Contains("#5558501") && paths.Contains("單次互斥") && paths.Contains("持有未核對") &&
            c.Status(option).Progress=="未核對","R15.a 缺少兩個出口、互斥範圍或 DLC 判據");
        Expect(c.Status(new("對話段",9970401)).Evidence.Contains("匯合") &&
            c.Status(new("對話段",9970401)).Evidence.Contains("#99703014") &&
            c.Status(new("選項",102407)).Evidence.Contains("停止推論"),"匯合或候選判讀錯誤");
        foreach (var (kind,id,count) in new[]{("港口事件",45609,4),("一般事件",12502,3)})
        {
            var state=c.Status(new(kind,id));
            Expect(state.Requirement=="未核對" && state.Evidence.Contains($"同果 {count} 組") &&
                state.Evidence.Contains("組合方式未核對"),"多組條件被合併");
        }
        var completed=WorldGuideChecks.Slot(source,7).Status(new("委託目標",513021));
        Expect(completed.Done==true && completed.Trigger=="已觸發" && completed.Progress=="未核對" &&
            completed.Evidence.Contains("完成 是"),"目標完成不能推論已走路線");
        var hidden=new StoryNode("選項",9100001);
        var key=DiscoveryCatalog.Current.Stories.Conditions.Values.First(x=>x.Aligned && x.Types is [33] &&
            x.Param is [153] && x.Param2 is [0] && x.Amount is [1]).Key;
        c.Graph.Link(hidden,new("條件",0,key),"隱藏條件",4);
        var vice=c.Status(hidden);
        Expect(vice.Evidence.Contains("命中隱藏條件") && vice.Requirement=="未核對" && vice.Progress!="已走","反向條件當成正向");
        c.Graph.Link(hidden,hidden,"成功出口",10);
        Expect(c.Status(hidden).Evidence.Contains("循環") && !c.Graph.Branches(hidden).Any(),"循環無法停止");
        Console.WriteLine("R15.a 通過同果、歧義、循環、反向條件、多組與已走對照。");
    }

}
