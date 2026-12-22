using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace SailingEra;

public partial class BridgeWindow
{
    private sealed record Feature(string Title,int Group,string Path,string Source,string Limit);
    private static readonly Feature[] Features=
    [
        new("任務攻略",TaskQuery,"原「任務進度」及「攻略與查證」的個人化攻略　·　任務與分支、任務簿、個人化攻略",
            "任務簿、本槽委託與同版條件表。副本已驗分支查詢及降低劇透。",
            "未列進度無法直接判為未觸發。完整流程可看設定，結局與實際觸發仍待遊戲驗證。"),
        new("人物與夥伴",Companions,"原「人物與地點」的人物入口　·　主角與夥伴、人物名錄、酒館人物",
            "角色名冊、港口與設施設定。副本已驗同名地點和不同主角。",
            "設定位置無法保證正在場或可招募。閱讀條件須由同一名隊員滿足。"),
        new("大地圖與尋寶",Treasures,"原「人物與地點」的地點入口也在此　·　藏寶線索、地點、海圖、圖鑑與來源",
            "同版物品與尋寶設定、所選進度的持有和發現紀錄。副本已驗查詢。",
            "已取得、現有、已發現和已領取分開核對。座標仍須在遊戲內尋找。"),
        new("行程與期限",Schedule,"原「人物與地點」的月份提示與期限、原「攻略與查證」的航程",
            "同版任務與本槽進度。副本已驗港序、交付、提示月份與剩餘日數。",
            "直線未避開陸地，不能保證抵達日。規劃不會移船或跳日。"),
        new("變數與查證",Variables,"原「變數與條件」及「攻略與查證」的查證入口　·　中文變數、試算、待查資料、存檔差異比較",
            "所選進度、原始欄位與條件表。副本已驗單項前後差異。",
            "完整流程中，符合條件的瓦倫蒂娜好感或納賽爾地理、拉丁語可轉至單項編輯器。持有量只供試算。學院閱讀尚未驗證。"),
        new("離線批次與復原",-1,"日期與任務　·　先加入草稿，再開草稿總表與批次準備",
            "同槽主檔、共用索引和兩份舊檔。副本已驗中斷、交易核對與還原整槽。",
            "寫回後先在遊戲重讀。未查明時保留草稿和備份，禁止重送。確認部分完成後先記下並捨棄草稿，再由存檔管理還原整槽。"),
        new("當局攻略",-2,"遊戲當局　·　核對連線後使用固定或跟隨",
            $"原版可直接跟隨港內與海上進度。選用攻略模組時需要同版 {StoryWire.Protocol}。",
            "攻略模組未完成遊戲內驗證。失聯即清空，不會改讀已存進度。"),
        new("版本與回退",-3,"關閉修改器，保留備份與原目錄，再從原目錄啟動先前版本",
            "本導覽適用原始碼開發版。既有 0.2.0 壓縮包只開放離線金幣寫入。",
            "1.0 尚待實機與交付驗收。切回舊版不會復原存檔，如需復原請用建立備份的版本核對原槽，再還原整槽。")
    ];

    private Button VersionGuideButton()=>VersionGuideButton(Game.Build);

    internal Button VersionGuideButton(Func<string?> readBuild)
    {
        Border? panel=null;
        Button toggle=null!;
        void Open()
        {
            if (panel!=null)
            {
                PageBody.Children.Remove(panel);
                panel=null;
                toggle.Content="版本與導覽";
                return;
            }
            toggle.Content="收起導覽";
            string version=typeof(BridgeWindow).Assembly.GetName().Version!.ToString(3);
            var build=readBuild();
            var menu=Menu("功能驗證範圍",Features.Select(f=>f.Title).ToArray());
            menu.SelectedIndex=0;
            var text=Stack();
            void Draw()
            {
                text.Children.Clear();
                var feature=Features[menu.SelectedIndex];
                bool live=feature.Group==-2;
                bool supported=build==Game.Supported;
                bool ready=live?supported:selected?.File!=null && (feature.Group==-1 || supported);
                var open=ActionButton("前往此頁",()=>
                {
                    if (live)
                    {
                        if (tab!=11) Navigate(11);
                        OpenLiveGuide();
                        return;
                    }
                    if (feature.Group==-1) { Navigate(9); return; }
                    worldGroup=feature.Group;
                    Navigate(11);
                });
                open.IsEnabled=ready;
                text.Children.Add(Line(Note(feature.Path,Teal)));
                text.Children.Add(Line(Note("來源與驗證　"+feature.Source,Dark)));
                text.Children.Add(Line(Note("限制　"+feature.Limit,Dark)));
                if (feature.Group==-3) return;
                string status=supported?"":feature.Group==-1 ?
                    "本機遊戲版本未核對，可查日期，禁止寫回。" : "本機遊戲版本未核對，暫停此功能。";
                if (!live && selected?.File==null) status+="需要可讀存檔。";
                text.Children.Add(Line(Split(Note(status),open)));
            }
            menu.SelectionChanged+=(_,_)=>Draw();
            Draw();
            panel=Card(Stack(Split(Stack(LabelText("版本與功能驗證",17,Dark,true),
                Note($"桌面 {version}　·　Steam 1.3.0　·　已驗 Build {Game.Supported}"),
                Note($"本機 Build {build??"未核對"}　·　原始碼開發版")),menu,62),text),14);
            panel.Margin=new Thickness(0,10,0,0);
            // 空目錄的世界頁把切換按鈕放在空狀態卡之下，Tab 應先到剛展開的選單。
            int index=PageBody.Children.IndexOf(toggle);
            PageBody.Children.Insert(index>=0?index+1:1,panel);
            Viewport.ScrollToTop();
        }
        toggle=ActionButton("版本與導覽",Open,true);
        return toggle;
    }
}
