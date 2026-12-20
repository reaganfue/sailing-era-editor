using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace SailingEra;

internal sealed record CalendarEventInfo(string Name,string Detail);
internal sealed record WorldEvent(int Id,byte[][] Flags,CalendarEventCatalog.Definition? Definition,
    string? Issue,bool UnlinkedFacility,int Position);

// Build 12609440。DoingGameEvents 只對照 GameEvent，不以條件鍵的數字尾碼猜事件或對話。
internal sealed class CalendarEventCatalog
{
    internal sealed record Definition(string Name,string Action,string[][] Groups);
    private static readonly Lazy<CalendarEventCatalog?> Local=new(Load);
    internal static CalendarEventCatalog? Current=>Local.Value;
    internal Definition? Find(int id)=>events.GetValueOrDefault(id);
    internal bool UnlinkedFacility(int id)=>unlinkedFacilities.Contains(id);
    private readonly HashSet<int> unlinkedFacilities=new();
    internal static CalendarSeason[] Seasons=>Local.Value?.seasons.ToArray() ?? [];
    private readonly Dictionary<int,Definition> events=new();
    private readonly List<CalendarSeason> seasons=new();

    private static CalendarEventCatalog? Load()
    {
        try { return TryRead(ShipImages.ReadTextAssets()); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    // 補充資料不參與寫入或跳日限制。不完整或缺少關聯時一併停用標題及備查月份。
    internal static CalendarEventCatalog? TryRead(byte[] data)
    {
        if (data.Length!=38161612) return null;
        try { return new(data); }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or KeyNotFoundException or
            OverflowException or FormatException or InvalidOperationException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private CalendarEventCatalog(byte[] data)
    {
        int Int(int p)=>BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p,4));
        int Short(int p)=>BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p,2));
        int Follow(int p)
        {
            int offset=Int(p);
            if (p<0 || offset<4 || offset>data.Length-p-4) throw new InvalidDataException("事件表索引越界。");
            return p+offset;
        }
        int Field(int t,int i)
        {
            int v=checked(t-Int(t)), offset=Short(v)>4+i*2 ? Short(v+4+i*2) : 0;
            if (offset!=0 && (offset<4 || offset>Short(v+2)-4))
                throw new InvalidDataException("事件表欄位越界。");
            return offset==0 ? 0 : t+offset;
        }
        int Number(int t,int i)=>Field(t,i) switch { 0=>0, int p=>Int(p) };
        int Vector(int t,int i)=>Field(t,i) switch { 0=>0, int p=>Follow(p) };
        string Text(int p)=>p==0 ? "" : Encoding.UTF8.GetString(data,p+4,Int(p));
        IEnumerable<int> Elements(int t,int i)
        {
            int p=Vector(t,i);
            if (p==0) yield break;
            int n=Int(p);
            if (n is <0 or >30970 || n>(data.Length-p-4)/4) throw new InvalidDataException("事件表向量長度不符。");
            for (int j=1;j<=n;j++) yield return p+j*4;
        }
        IEnumerable<int> Rows(int root)=>Elements(Follow(root),0).Select(Follow);
        IEnumerable<string> Strings(int t,int i)=>Elements(t,i).Select(p=>Text(Follow(p)));
        long[] Values(int t,int i)
        {
            int p=Vector(t,i);
            if (p==0 || Int(p) is <1 or >4096 || Int(p)>(data.Length-p-4)/8)
                throw new InvalidDataException("事件條件的參數長度不符。");
            return Enumerable.Range(0,Int(p)).Select(j=>BinaryPrimitives.ReadInt64LittleEndian(data.AsSpan(p+4+j*8,8))).ToArray();
        }
        var conditions=Rows(633136).ToDictionary(r=>Text(Vector(r,0)),StringComparer.Ordinal);
        var actions=Rows(384264).ToDictionary(r=>Text(Vector(r,0)),StringComparer.Ordinal);
        var parts=Rows(12051924).ToDictionary(t=>Number(t,0));
        var lines=Rows(7365928).ToDictionary(t=>Number(t,0));
        var dialogue=Rows(15536204).ToDictionary(t=>Text(Vector(t,0)),t=>Text(Vector(t,1)),StringComparer.Ordinal);
        var names=Rows(27696832).ToDictionary(t=>Text(Vector(t,0)),t=>Text(Vector(t,1)),StringComparer.Ordinal);
        string Name(int t,int i)=>names.GetValueOrDefault(Text(Vector(t,i))) ?? "";
        var people=Rows(5276100).ToDictionary(t=>Number(t,0),t=>Name(t,2));
        var discoveries=Rows(252452).ToDictionary(t=>Number(t,0),t=>Name(t,1));

        // GameEvent 沒有標題欄。用實際動作標明用途，對話經 TalkPart.TalkStart 查首句。
        CalendarEventInfo Action(int t,int column)
        {
            string key=Text(Vector(t,column));
            int action=actions[key];
            string arg=Strings(action,2).First();
            switch (Number(action,1))
            {
                case 1:
                    int part=int.Parse(arg,System.Globalization.CultureInfo.InvariantCulture);
                    int line=lines[Number(parts[part],3)];
                    string speaker=people.GetValueOrDefault(Number(line,6)) ?? "";
                    string title=$"對話 #{part}"+(speaker=="" ? "" : $" · {speaker}");
                    string text=dialogue[Text(Vector(line,3))];
                    text=Regex.Replace(text,@"\[color=#[a-fA-F0-9]+\]|\[/color\]","").Trim();
                    return new(title,$"對話開場　{text}");
                case 4: return new($"戰鬥 NPC #{arg}","事件動作為生成戰鬥 NPC。");
                case 16: return new($"取得發現物 {discoveries[int.Parse(arg,System.Globalization.CultureInfo.InvariantCulture)]} #{arg}","發現物");
                case 46: return new($"移除議會任務 #{arg}","事件動作為移除議會任務。");
                default: throw new InvalidDataException("事件動作未核對。");
            }
        }

        string GroupLabel(int type,long p,long amount,long other)
        {
            string name=type switch
            {
                1=>"所在海域", 2=>"停靠港口", 3=>"所在設施", 4=>"對話完成狀態", 5=>"取得物品",
                6=>"任務完成狀態", 9=>"人物在隊", 11=>"任務目標完成狀態", 12=>"海上場景", 13=>"隨機條件",
                14=>"天候", 16=>"經度範圍", 17=>"緯度範圍", 19=>"航行天數", 22=>"人物艙室派任",
                23=>"船體耐久", 25=>"港口狀態", 26=>"任務目標啟用狀態", 27=>"取得線索", 28=>"港口文化",
                30=>"金幣", 33=>"主角身分", 34=>"持有發現物", 35=>"玩家造船", 61=>"圖鑑解鎖",
                64=>"人物等級", 104=>"指揮官效果", 107=>"艙室人物等級", 110=>"擁有 DLC",
                113=>"物品取得紀錄", 120=>"議會任務", 121=>"港口勢力對抗進度", 129=>"已接受議會任務",
                _=>$"條件類型 #{type}"
            };
            if (type is 9 or 22 or 33 or 64 && people.TryGetValue((int)p,out var role)) name+=$" {role}";
            if (type==121 && WorldPorts.Locations.TryGetValue((int)p,out var place)) name+=$" {place.Name}";
            if (type==22 && FleetCatalog.Cabins.TryGetValue((int)amount,out var room)) name+=$" {room.Name}";
            return $"{name}（{p} / {amount} / {other}）";
        }
        string[] Group(string key)
        {
            int row=conditions[key];
            int[] types=Elements(row,2).Select(Int).ToArray();
            long[] param=Values(row,3),amount=Values(row,4),extra=Values(row,5);
            if (types.Length!=param.Length || amount.Length!=types.Length ||
                extra.Length!=types.Length && extra is not [0]) throw new InvalidDataException("事件條件與參數數量不符。");
            // Param2 可能只存一個 0，不能當成各項都另存了條件。
            return types.Select((type,i)=>GroupLabel(type,param[i],amount[i],extra.Length==1 ? extra[0] : extra[i])).ToArray();
        }
        foreach (int row in Rows(1650624))
        {
            var info=Action(row,4);
            events.Add(Number(row,0),new(info.Name,info.Detail,Strings(row,1).Select(Group).ToArray()));
        }

        // 另三張表才有 MonthRange。依原始事件鍵回查港口、設施或海域觸發清單，不解讀為本槽活動。
        var ports=new Dictionary<int,string>();
        foreach (int row in Rows(4104808))
            foreach (int p in Elements(row,33)) ports[Int(p)]=WorldPorts.Name(Number(row,0));
        var facilities=new Dictionary<int,string>();
        foreach (int row in Rows(4260252))
            foreach (int p in Elements(row,10)) facilities[Int(p)]=$"{WorldPorts.Name(Number(row,5))} {Name(row,1)}";
        var seas=new Dictionary<int,string>();
        foreach (int row in Rows(6895660))
            foreach (int p in Elements(row,1)) seas[Int(p)]="海域事件";
        void AddSeasons(int root,int column,Dictionary<int,string> locations)
        {
            foreach (int row in Rows(root))
            {
                int id=Number(row,0);
                if (!locations.TryGetValue(id,out var place))
                {
                    if (root==1700784) unlinkedFacilities.Add(id);
                    continue;
                }
                foreach (string key in Strings(row,column))
                {
                    if (!conditions.TryGetValue(key,out int condition)) continue;
                    int[] types=Elements(condition,2).Select(Int).ToArray();
                    int index=Array.IndexOf(types,15);
                    if (index<0) continue;
                    var param=Values(condition,3);
                    int first=(int)param[index],last=(int)Values(condition,4)[index];
                    if (first<1 || first>last || last>12) continue;
                    int hero=Array.IndexOf(types,33);
                    string restriction=hero>=0 ? $" · 主角 {people[(int)param[hero]]}" : "";
                    string purpose=Action(row,column+1).Name;
                    if (purpose.StartsWith("對話 #",StringComparison.Ordinal)) purpose="劇情對話";
                    string name=$"{place}{restriction} · {purpose}";
                    var season=new CalendarSeason(id,name,"資料表備查",first,last);
                    if (!seasons.Contains(season)) seasons.Add(season);
                }
            }
        }
        AddSeasons(1686184,3,ports);
        AddSeasons(1700784,2,facilities);
        AddSeasons(1760984,2,seas);
        if (events.Count!=215 || seasons.Count!=16) throw new InvalidDataException("事件或月份設定不完整。");
    }
}

internal sealed partial class SaveFile
{
    internal WorldEvent[] ReadWorldEvents(CalendarEventCatalog? catalog,bool titlesOnly=false)
    {
        var events=Table(Pointer(Table(Pointer(12),54)[23]),2);
        var rows=TableVector(events[1],65536).Select(row=>
        {
            var entry=Table(row,2);
            return (Id:Scalar(row,entry[0]),Groups:entry[1]);
        }).ToArray();
        var repeated=rows.GroupBy(r=>r.Id).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        var result=new List<WorldEvent>(rows.Length);
        var seen=new HashSet<int>();
        // 只保留通過存檔邊界核對的向量。累計大小也要受限，避免重複指標放大記憶體用量。
        int budget=raw.Length;
        for (int index=0;index<rows.Length;index++)
        {
            var (id,field)=rows[index];
            var definition=catalog?.Find(id);
            // 舊日曆只讀有定義的首列，組數或項數不合即停止解讀該列。
            if (titlesOnly && (definition==null || !seen.Add(id))) continue;
            int[] groups=TableVector(field,512).ToArray();
            if (titlesOnly && groups.Length!=definition!.Groups.Length) continue;
            budget-=groups.Length*4;
            Require(budget>=0,"事件條件組超出存檔範圍。");
            var values=new byte[groups.Length][];
            for (int i=0;i<groups.Length;i++)
            {
                int vector=Pointer(Table(groups[i],1)[0]),length=Int(vector);
                if (titlesOnly && length!=definition!.Groups[i].Length) break;
                Require(length is >=0 and <=4096 && length<=budget,"事件條件數量異常。");
                budget-=length;
                var flags=At(vector+4,length);
                foreach (byte flag in flags) Require(flag<=1,"事件條件標記未核對。");
                values[i]=flags.ToArray();
            }
            if (titlesOnly && values.Any(v=>v==null)) continue;
            string? issue=repeated.Contains(id) ? "同一事件編號重複" :
                catalog==null ? "事件資源未核對" :
                definition==null ? "未找到同版一般事件定義" :
                groups.Length!=definition.Groups.Length ? "條件組數不符" :
                values.Where((v,i)=>v.Length!=definition.Groups[i].Length).Any() ? "組內條件數不符" : null;
            result.Add(new(id,values,issue==null ? definition : null,issue,catalog?.UnlinkedFacility(id)==true,index+1));
        }
        return result.ToArray();
    }

    internal Dictionary<int,CalendarEventInfo> ReadCalendarEventTitles()
    {
        var result=new Dictionary<int,CalendarEventInfo>();
        foreach (var row in ReadWorldEvents(CalendarEventCatalog.Current,titlesOnly:true))
        {
            if (row.Definition is not { } definition) continue;
            var detail=new StringBuilder(definition.Action);
            detail.Append("\n括號依序為參數、數值、第二參數。方括號為本槽標記，不能據此判定完成或觸發日期。");
            for (int i=0;i<row.Flags.Length;i++)
            {
                detail.Append($"\n第 {i+1} 組　");
                detail.AppendJoin("、",definition.Groups[i].Select((term,j)=>$"[{row.Flags[i][j]}] {term}"));
            }
            result.Add(row.Id,new(definition.Name,detail.ToString()));
        }
        return result;
    }
}
