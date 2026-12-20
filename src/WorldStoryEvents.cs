using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record StoryCondition(string Key,int[] Types,long[] Param,long[] Amount,long[] Param2,int? Result)
{
    internal static string Label(int type)=>type switch
    {
            1=>"所在海域", 2=>"停靠港口", 3=>"所在設施", 4=>"對話完成狀態", 5=>"取得物品",
            6=>"任務完成狀態", 9=>"人物在隊", 11=>"任務目標完成狀態", 12=>"海上場景", 13=>"隨機條件",
            14=>"天候", 16=>"經度範圍", 17=>"緯度範圍", 19=>"航行天數", 22=>"人物艙室派任",
            23=>"船體耐久", 25=>"港口狀態", 26=>"任務目標啟用狀態", 27=>"取得線索", 28=>"港口文化",
            30=>"金幣", 33=>"主角身分", 34=>"持有發現物", 35=>"玩家造船", 61=>"圖鑑解鎖",
            64=>"人物等級", 104=>"指揮官效果", 107=>"艙室人物等級", 110=>"擁有 DLC",
            113=>"物品取得紀錄", 120=>"議會任務", 121=>"港口勢力對抗進度", 129=>"已接受議會任務",
        0=>"無條件",8=>"戰鬥結束",10=>"購買物品",15=>"月份範圍",21=>"主角屬性",29=>"港口勢力增加",
        37=>"提交任務",38=>"陸地探索事件完成",50=>"艦隊船數",51=>"港口屬性",52=>"港口商會設立",
        57=>"累積經驗",62=>"主角技能",96=>"貨品交易數量",98=>"成就達成",102=>"習得語言",
        112=>"僚艦艦長",122=>"議會支持度",124=>"持有商品",128=>"玩家船上貨品",
        _=>$"條件類型 #{type}"
    };

    internal bool Aligned=>Types.Length>0 && Types.Length==Param.Length && Types.Length==Amount.Length &&
        (Types.Length==Param2.Length || Param2 is [0]);

    internal string Describe(WorldStories s)
    {
        string Vector<T>(T[] values)=>"["+string.Join(", ",values)+"]";
        string raw=$"類型 {Vector(Types)}　參數 {Vector(Param)}　數值 {Vector(Amount)}　第二參數 {Vector(Param2)}"+
            $"　回傳索引 {Result?.ToString()??"省略"}";
        if (!Aligned) return $"{Key}　向量長度未核對，停止配對\n{raw}";
        string Term(int i)
        {
            int type=Types[i];
            long p=Param[i];
            string label=Label(type);
            if (p is >0 and <=int.MaxValue)
            {
                int id=(int)p;
                var source=DiscoveryCatalog.Current;
                string? name=type switch
                {
                    9 or 22 or 33 or 64=>source.Locations.People.GetValueOrDefault(id)?.Title,
                    2 or 28 or 51 or 52 or 121=>WorldPorts.Locations.GetValueOrDefault(id)?.Name,
                    1=>source.Locations.Seas.GetValueOrDefault(id),
                    5 or 10 or 113=>source.Atlas.Entries.GetValueOrDefault(new(AtlasKind.Item,id))?.Name,
                    34=>source.Atlas.Entries.GetValueOrDefault(new(AtlasKind.Discovery,id))?.Name,
                    110=>s.Dlc.GetValueOrDefault(id,"代碼未核對")+"，持有狀態未核對",
                    _=>null
                };
                if (!string.IsNullOrEmpty(name)) label+=" "+name;
            }
            if (type is 61 or 98) label+="（解鎖歸屬未核對）";
            return $"項 {i+1}　{label}（{p} / {Amount[i]} / {(Param2.Length==1?Param2[0]:Param2[i])}）";
        }
        return $"{Key}\n{string.Join("\n",Enumerable.Range(0,Types.Length).Select(Term))}\n{raw}";
    }
}

internal sealed record StoryAction(string Key,int Type,string[] Args)
{
    internal string Name=>Type switch
    {
        1=>"對話",2=>"接受任務",4=>"生成戰鬥 NPC",14=>"生成人物",16=>"取得發現物",
        23=>"測試結束",26=>"結束過場動畫",41=>"開放港口需求",46=>"移除議會任務",_=>$"動作類型未核對"
    };
    internal string Caption=>$"{Name}　{string.Join("、",Args)}　·　類型 {Type}　·　動作鍵 {Key}";
}

internal sealed record StoryEvent(string Source,int Id,string[] Conditions,string Action,string[] Sites)
{
    internal string Location=>Sites.Length>0?string.Join("、",Sites):
        Source is "港口事件" or "設施事件" or "海域事件"?"未找到地點掛接":"";
}

internal sealed partial class WorldStories
{
    internal Dictionary<string,StoryCondition> Conditions { get; }=new(StringComparer.Ordinal);
    internal Dictionary<string,StoryAction> Actions { get; }=new(StringComparer.Ordinal);
    internal Dictionary<int,string> Dlc { get; }=new();
    internal Dictionary<(string Source,int Id),StoryEvent> Events { get; }=new();
    internal string? EventError { get; private set; }="未讀取事件設定";

    internal void LoadEvents(AtlasTables t,Func<int,int,long[]> longs)
    {
        try
        {
            foreach (int r in t.Rows(349848))
                Dlc.Add(t.Number(r,0),t.Names.GetValueOrDefault(t.Strings(r,1).FirstOrDefault()??"","缺名")+" · Steam "+t.Text(r,3));
            foreach (int r in t.Rows(633136))
            {
                string key=t.Text(r,0);
                Conditions.Add(key,new(key,t.Values(r,2),longs(r,3),longs(r,4),longs(r,5),t.Number(r,6)));
            }
            foreach (int r in t.Rows(384264))
            {
                string key=t.Text(r,0);
                Actions.Add(key,new(key,t.Number(r,1),t.Strings(r,2)));
            }
            void Load(string source,int root,int group,int action,int site=0,int column=0)
            {
                string Place(int r)=>site switch
                {
                    4104808=>$"{WorldPorts.Name(t.Number(r,0))} #{t.Number(r,0)}",
                    4260252=>$"{WorldPorts.Name(t.Number(r,5))} #{t.Number(r,5)} · 設施 #{t.Number(r,0)}",
                    _=>$"海域設定 #{t.Number(r,0)}"
                };
                var links=site==0?null:t.Rows(site).SelectMany(r=>t.Values(r,column).Select(id=>(id,r))).ToLookup(p=>p.id,p=>Place(p.r));
                foreach (int r in t.Rows(root))
                {
                    int id=t.Number(r,0);
                    var e=new StoryEvent(source,id,t.Strings(r,group),t.Text(r,action),links?[id].Distinct().ToArray()??[]);
                    Events.Add((source,id),e);
                    foreach (string k in e.Conditions.Where(key=>!Conditions.ContainsKey(key))) Gaps.Add($"{source} #{id} 缺條件鍵 {k}");
                    if (!Actions.ContainsKey(e.Action)) Gaps.Add($"{source} #{id} 缺動作鍵 {e.Action}");
                }
            }
            Load("一般事件",1650624,1,4);
            Load("港口事件",1686184,3,4,4104808,33);
            Load("設施事件",1700784,2,3,4260252,10);
            Load("海域事件",1760984,2,3,6895660,1);
            Load("任務事件",1772964,2,3);
            EventError=null;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            Events.Clear();
            Conditions.Clear();
            Actions.Clear();
            Dlc.Clear();
            EventError="同版事件、動作或條件欄位未核對。";
        }
    }
}
