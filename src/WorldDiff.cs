using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace SailingEra;

internal sealed partial class SaveFile
{
    // 依原始根指標分段，只描述位元組。指標、共用表或尾端新增資料不可當作事件。
    internal IEnumerable<string> CompareRegions(SaveFile other)
    {
        static Dictionary<int,int> Starts(SaveFile file)
        {
            var fields=file.Table(file.Pointer(12),54);
            var starts=new Dictionary<int,int> { [0]=0 };
            for (int i=1;i<fields.Length;i++)
                if (fields[i]!=0) starts[i]=file.Pointer(fields[i]);
            return starts;
        }
        static string Describe(byte[] data,int start,int end) =>
            $"{start} 起 {end-start} B · {Convert.ToHexString(SHA256.HashData(data.AsSpan(start,end-start)))[..16]}";
        var a=Starts(this);
        var b=Starts(other);
        int endA=raw.Length,endB=other.raw.Length;
        foreach (int id in a.Keys.Union(b.Keys).OrderBy(n=>n==0 ? int.MaxValue : n))
        {
            int startA=a.GetValueOrDefault(id,endA), startB=b.GetValueOrDefault(id,endB);
            string title=id==0 ? "檔頭與指標" : $"根欄 {id}";
            if (!raw.AsSpan(startA,endA-startA).SequenceEqual(other.raw.AsSpan(startB,endB-startB)))
            {
                string status=startA==startB && endA==endB ? "" : "（位置或長度不同，不可逐位對齊）";
                yield return $"{title}　{Describe(raw,startA,endA)} → {Describe(other.raw,startB,endB)}{status}";
            }
            endA=startA;
            endB=startB;
        }
    }

    internal Dictionary<int,string> WorldClues() =>
        JournalClues(Table(Pointer(12),54)).ToDictionary(r=>r.Entry.Id,r=>r.Entry.State);

    internal Dictionary<int,DiscoveryEntry> WorldTasks(out int? tracking) =>
        JournalTasks(Table(Pointer(12),54),out tracking).ToDictionary(r=>r.Entry.Id,r=>r.Entry);

    // 動態委託沒有已核對的跨檔實例鍵。只比對同一基準的進度差異，連同本槽定義及其他區段都須相符。
    internal bool SameCommissionSource(SaveFile other)
    {
        static (int Track,int Start,int End) Bounds(SaveFile f)
        {
            var root=f.Table(f.Pointer(12),54);
            var tasks=f.Table(f.Pointer(root[11]),8,9);
            return (tasks[0],f.Pointer(tasks[2]),f.Pointer(root[10]));
        }
        var (track,start,end)=Bounds(this);
        if (raw.Length!=other.raw.Length || (track,start,end)!=Bounds(other)) return false;
        int next=track==0?0:track+4;
        return raw.AsSpan(0,track).SequenceEqual(other.raw.AsSpan(0,track)) &&
            raw.AsSpan(next,start-next).SequenceEqual(other.raw.AsSpan(next,start-next)) &&
            raw.AsSpan(end).SequenceEqual(other.raw.AsSpan(end));
    }
}

internal sealed record WorldInput(string PathName,SaveFile File,string Fingerprint,string Description)
{
    internal static WorldInput Read(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            throw new InvalidDataException("請選擇 PlayerData 下的主檔或舊檔。");
        string full=Path.GetFullPath(path);
        string name=Path.GetFileName(full);
        bool old=name.EndsWith(".old",StringComparison.OrdinalIgnoreCase);
        string stem=old ? name[..^4] : name;
        if (stem.Length!=1 || !char.IsAsciiDigit(stem[0]))
            throw new InvalidDataException("對照檔名須為一位槽號或其 .old 舊檔。");
        int slot=stem[0]-'0';
        var dir=new FileInfo(full).Directory!;
        if (!old && dir.Name.Equals("PlayerData",StringComparison.OrdinalIgnoreCase) && dir.Parent!=null)
        {
            if (System.IO.File.Exists(Path.Combine(dir.Parent.FullName,"manifest.json")))
            {
                var backup=SlotSnapshot.ReadBackup(dir.Parent.FullName);
                if (backup.Slot!=slot) throw new InvalidDataException("備份紀錄的槽號與所選主檔不符。");
                var saved=new SlotRow(backup);
                return new(full,saved.File!,backup.Fingerprint,"備份內容已核對，不代表可還原到本槽");
            }
            var row=new SlotRow(dir.Parent.FullName,slot);
            if (row.File==null || row.Snapshot==null) throw new InvalidDataException(row.Error);
            return new(full,row.File,row.Snapshot.Fingerprint,
                row.Index==null ? "主檔 · 索引未核對，有限查閱" : "主檔 · 索引相符");
        }
        // 舊檔不借用目前的索引。獨立檔案沒有可信的配套資料。
        using var stream=new FileStream(full,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (stream.Length>64*1024*1024) throw new InvalidDataException("檔案超過支援大小。");
        byte[] bytes=new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return new(full,new SaveFile(bytes,slot),Convert.ToHexString(SHA256.HashData(bytes)),
            (old ? "舊檔" : "獨立主檔")+" · 無配套索引，有限查閱");
    }
}

internal sealed record WorldDiff(string[] Changes,string[] Unavailable,string[] Regions)
{
    internal static WorldDiff Compare(SaveFile a,SaveFile b,Func<int,string> personName,int spoilers=0)
    {
        var changes=new List<string>();
        var issues=new List<string>();
        void Read(string category,Action compare)
        {
            try { compare(); }
            catch (Exception ex) when (ex is InvalidDataException or ArgumentOutOfRangeException or OverflowException)
            { issues.Add($"{category} 無法比較。{ex.Message}"); }
        }
        void Change(string label,string first,string second,string note="")
        {
            if (first!=second) changes.Add($"{label} {first} → {second}{note}");
        }
        static string Value(int number,bool present) => present ? $"{number}" : "省略";
        Read("酒館人物",()=>
        {
            var left=a.ReadSocialStates().ToDictionary(s=>s.Person.Id);
            var right=b.ReadSocialStates().ToDictionary(s=>s.Person.Id);
            foreach (int id in left.Keys.Union(right.Keys).Order())
            {
                var x=left.GetValueOrDefault(id);
                var y=right.GetValueOrDefault(id);
                int port=(x??y)!.Person.Port;
                if (port==0) continue;
                string label=$"{WorldPorts.Name(port)} #{port} · {personName(id)} #{id}";
                if (x==null || y==null)
                {
                    changes.Add($"{label}　{(x==null ? "新增紀錄" : "少了紀錄")}");
                    continue;
                }
                var p=x.Person;
                var q=y.Person;
                string stage=Value(p.CompletedStages,x.HasStage), next=Value(q.CompletedStages,y.HasStage);
                Change(label+" 好感度",Value(p.Favor,x.HasFavor),Value(q.Favor,y.HasFavor),
                    stage==next ? $"　·　任務階段 {stage} 不變" : "");
                Change(label+" 上限",Value(p.Limit,x.HasLimit),Value(q.Limit,y.HasLimit));
                Change(label+" 任務階段",stage,next);
            }
        });
        Read("任務簿",()=>
        {
            var left=a.WorldTasks(out int? before);
            var right=b.WorldTasks(out int? after);
            var stories=DiscoveryCatalog.Current.Stories;
            if (stories.TaskError!=null) throw new InvalidDataException(stories.TaskError);
            var first=a.ReadCommissions(stories);
            var second=b.ReadCommissions(stories);
            bool local=first.Tasks.Count>0 && second.Tasks.Count>0 && a.SameCommissionSource(b);
            bool Fixed(int id)=>stories.Tasks.ContainsKey(id) &&
                !first.Tasks.ContainsKey(id) && !second.Tasks.ContainsKey(id);
            bool Commission(int id)=>local && !stories.Tasks.ContainsKey(id) &&
                first.Tasks.ContainsKey(id) && second.Tasks.ContainsKey(id);
            bool Known(int? id)=>id is null or 0 || Fixed(id.Value) || Commission(id.Value);
            string Tracked(int? id)=>id switch
            {
                null=>"省略",0=>"0（未追蹤）",_=>Commission(id.Value)?$"動態委託 #{id}":$"#{id}"
            };
            if (before!=after)
            {
                if (a.Hero==b.Hero && Known(before) && Known(after))
                    Change("追蹤任務",Tracked(before),Tracked(after));
                else issues.Add("追蹤任務的主角或任務來源未能核對，未配對。");
            }
            if (a.Hero!=b.Hero) issues.Add("主角不同，任務僅比較兩邊都有紀錄的共通定義，略過主線與委託實例。");
            static string State(DiscoveryEntry? e)=>e?.Category switch
            {
                "進行中任務"=>"進行中","已完成任務"=>"已完成",_=>"無紀錄"
            };
            foreach (int id in left.Keys.Union(right.Keys).Order())
            {
                var x=left.GetValueOrDefault(id);
                var y=right.GetValueOrDefault(id);
                if (!Known(id))
                {
                    if (stories.Tasks.ContainsKey(id)) issues.Add($"任務 #{id} 固定與動態來源衝突，未配對。");
                    else if (first.Tasks.ContainsKey(id) || second.Tasks.ContainsKey(id))
                        issues.Add($"動態委託 #{id} 無法核對為同一實例，未配對。");
                    else issues.Add($"任務 #{id} 定義未核對，未配對。");
                    continue;
                }
                var task=Commission(id)?first.Tasks[id]:stories.Tasks[id];
                if (a.Hero!=b.Hero && (x==null || y==null || task.Type==1)) continue;
                string label=task.Dynamic?$"動態委託 #{id}":$"任務 #{id}";
                Change(label+" 紀錄",State(x),State(y));
                if (x?.TaskData is not { } p || y?.TaskData is not { } q) continue;
                Change(label+" 目標組",p.Group.ToString(),q.Group.ToString());
                Change(label+" 剩餘日",p.DaysLeft?.ToString()??"省略",q.DaysLeft?.ToString()??"省略");
                Goals(label,task,task.Dynamic?first.Goals:stories.Goals,p.Goals,q.Goals);
            }
        });
        void Goals(string label,StoryTask task,Dictionary<int,StoryGoal> definitions,JournalGoal[] from,JournalGoal[] to)
        {
            static bool Visible(JournalGoal g)=>g.Active==true || g.Done==true;
            static string Flag(bool? value)=>value switch {true=>"1",false=>"0",_=>"省略"};
            var left=from.ToLookup(g=>g.Id);
            var right=to.ToLookup(g=>g.Id);
            foreach (int id in left.Select(g=>g.Key).Union(right.Select(g=>g.Key)))
            {
                var x=left[id].ToArray();
                var y=right[id].ToArray();
                // 降低劇透層級時先遮蔽未能在兩邊確認已觸發的目標，連未配對提示也不顯示。
                if (spoilers!=2 && (x.Length==0 || y.Length==0 || !x.All(Visible) || !y.All(Visible))) continue;
                var g=x.FirstOrDefault()??y[0];
                if (x.Length>1 || y.Length>1 || !definitions.TryGetValue(id,out var def) ||
                    !(g.Extra?task.Extra:task.Objectives).Contains(id) || task.GoalIds.Count(k=>k==id)!=1 ||
                    g.Step<=0 || def.Group>0 && def.Group!=g.Step ||
                    y.Any(h=>h.Step!=g.Step || h.Extra!=g.Extra))
                {
                    issues.Add($"{label} · 目標 #{id}（{x.Length} → {y.Length} 筆）所屬任務、組別或實例未核對，未配對。");
                    continue;
                }
                string key=$"{label} · 第 {g.Step} 組 · {(g.Extra?"額外":"主")}目標 #{id}";
                if (x.Length==0 || y.Length==0)
                {
                    Change(key+" 紀錄",x.Length==0?"無紀錄":"有紀錄",y.Length==0?"無紀錄":"有紀錄");
                    continue;
                }
                Change(key+" 啟用旗標",Flag(x[0].Active),Flag(y[0].Active));
                Change(key+" 完成旗標",Flag(x[0].Done),Flag(y[0].Done));
                Change(key+" 數量欄",x[0].Amount?.ToString()??"省略",y[0].Amount?.ToString()??"省略");
            }
        }
        Read("線索",()=>
        {
            var left=a.WorldClues();
            var right=b.WorldClues();
            foreach (int id in left.Keys.Union(right.Keys).Order())
            {
                if (!DiscoveryCatalog.Current.HasClue(id))
                {
                    issues.Add($"線索 #{id} 定義未核對，未配對。");
                    continue;
                }
                Change($"線索 #{id}",left.GetValueOrDefault(id,"無紀錄"),right.GetValueOrDefault(id,"無紀錄"),
                    $"　·　{DiscoveryCatalog.Current.Clue(id).Name}");
            }
        });
        Read("物品與探索",()=>
        {
            var left=a.ReadAtlasProgress();
            var right=b.ReadAtlasProgress();
            var skipped=left.Errors.Keys.Union(right.Errors.Keys).ToHashSet();
            foreach (int id in left.UnmatchedMarks.Keys.Union(right.UnmatchedMarks.Keys))
                issues.Add($"圖面標記 #{id} 無法唯一配對，未比較。");
            bool skipCargo=left.CargoError!=null || right.CargoError!=null;
            bool skipBag=left.BagError!=null || right.BagError!=null;
            if (skipBag) issues.Add("背包無法比較。"+(left.BagError??right.BagError));
            if (skipCargo) issues.Add("船艙無法比較。"+(left.CargoError??right.CargoError));
            foreach (var kind in skipped)
                issues.Add($"{new AtlasKey(kind,0).Label} 無法比較。{left.Errors.GetValueOrDefault(kind)??right.Errors[kind]}");
            // 線索與圖面標記共用根欄 13 的位置向量，只有圖面標記有獨立的拒讀原因。
            if (skipped.Contains(AtlasKind.Map)) skipped.Add(AtlasKind.Clue);
            foreach (var key in left.States.Keys.Union(right.States.Keys).OrderBy(k=>k.Kind).ThenBy(k=>k.Id))
            {
                if (skipped.Contains(key.Kind)) continue;
                string label=key.Kind is AtlasKind.Map or AtlasKind.Clue?$"圖面標記 · {key}":key.ToString();
                if (!DiscoveryCatalog.Current.Atlas.Entries.ContainsKey(key))
                {
                    issues.Add($"{label} 定義未核對，未配對。");
                    continue;
                }
                string Describe(AtlasProgress progress)
                {
                    if (key.Kind!=AtlasKind.Item) return progress.Describe(key);
                    var stock=progress.Stock.GetValueOrDefault(key.Id,new(0,0,false));
                    return (stock with {Bag=skipBag?null:stock.Bag,Cargo=skipCargo?null:stock.Cargo}).ToString();
                }
                Change(label,Describe(left),Describe(right));
            }
        });
        Read("日期與累計日",()=>
        {
            var first=a.WorldClock();
            var second=b.WorldClock();
            Change("日期",a.Date,b.Date);
            Change("累計日",first.Total.ToString(),second.Total.ToString());
        });
        static string Location(int port) => port==0 ? "海上" : $"{WorldPorts.Name(port)} #{port}";
        Change("目前所在",Location(a.Port),Location(b.Port));
        Read("海域",()=>Change("海域",$"#{a.SeaArea}",$"#{b.SeaArea}"));
        Read("港口",()=>
        {
            static Dictionary<int,string> Places(SaveFile file)
            {
                var history=file.ReadExploration();
                var stayed=history.Stayed.ToHashSet();
                return history.Discovered.ToDictionary(id=>id,id=>stayed.Contains(id) ? "曾停靠" : "已探索");
            }
            var left=Places(a);
            var right=Places(b);
            foreach (int id in left.Keys.Union(right.Keys).Order())
            {
                if (!WorldPorts.Locations.ContainsKey(id))
                {
                    issues.Add($"地點 #{id} 定義未核對，未配對。");
                    continue;
                }
                Change($"港口 {WorldPorts.Name(id)} #{id}",left.GetValueOrDefault(id,"無探索紀錄"),
                    right.GetValueOrDefault(id,"無探索紀錄"));
            }
        });
        return new(changes.ToArray(),issues.ToArray(),a.CompareRegions(b).ToArray());
    }
}
