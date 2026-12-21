using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal enum JournalEdit { None, Track, ReadClue }

internal sealed record JournalGoal(int Id,int Step,bool Extra,bool? Done,bool? Active,int? Amount);
internal sealed record JournalTask(int? Tracking, int Group, int? DaysLeft, bool HasTitle,string RawGoals,JournalGoal[] Goals)
{
    // 每次讀取都會建立新陣列。任務簿比對需包含目標的原始順序、欄位省略和明零。
    public bool Equals(JournalTask? other)=>ReferenceEquals(this,other) || other!=null &&
        Tracking==other.Tracking && Group==other.Group && DaysLeft==other.DaysLeft &&
        HasTitle==other.HasTitle && RawGoals==other.RawGoals && Goals.SequenceEqual(other.Goals);

    public override int GetHashCode()
    {
        var hash=new HashCode();
        hash.Add(Tracking);
        hash.Add(Group);
        hash.Add(DaysLeft);
        hash.Add(HasTitle);
        hash.Add(RawGoals);
        foreach (var goal in Goals) hash.Add(goal);
        return hash.ToHashCode();
    }
}

internal sealed record DiscoveryEntry(string Category, int Id, string Name, string State, string Detail,
    JournalEdit Edit = JournalEdit.None, int TrackedId = 0, TavernContact? Contact = null)
{
    internal string MonthSource { get; init; }="";
    internal JournalTask? TaskData { get; init; }
    internal int? ClueFlag { get; init; }
    internal ReadingGap ReadingGaps { get; init; }
    internal bool? BookRead { get; init; }
    internal bool UnreadWithoutClue => BookRead==false && ReadingGaps.HasFlag(ReadingGap.Clue);
    internal bool HasMonth => CalendarSeason.Read(this).Any() || MonthSource.Contains("月份") ||
        MonthSource.Contains("月初") || MonthSource.Contains("月末");
}

internal sealed partial class SaveFile
{
    private sealed record JournalRow(DiscoveryEntry Entry, int Field = 0);

    // FBPlayerTask.TracingTask 是單一任務編號，DoneTasks 與 DoingTasks 均為 FBDoingTaskData。
    private JournalRow[] JournalTasks(int[] root,out int? tracking)
    {
        int parent = Pointer(root[11]), bound = Pointer(root[10]);
        var tasks = Table(parent,8,9);
        tracking = OptionalInt(parent,tasks,0);
        int tracked = tracking ?? 0;
        Require((tasks[0] == 0 || tasks[0] == parent+4) && Pointer(tasks[2]) >= parent+Size(parent) &&
            Pointer(tasks[2]) < Pointer(tasks[1]) && Pointer(tasks[1]) < bound, "任務清單欄位順序不符。");
        var titles = ReadCalendarTaskTitles();
        var dynamicIds = new HashSet<int>();
        foreach (int row in TableVector(tasks[4],4096))
            dynamicIds.Add(Scalar(row,Table(row,9)[0]));
        var ids = new HashSet<int>();
        var result = new List<JournalRow>();
        foreach (int column in new[] { 2,1 })
        {
            bool done = column == 1;
            int limit = done ? bound : Pointer(tasks[1]);
            int list = Pointer(tasks[column]);
            foreach (int row in TableVector(tasks[column],4096))
            {
                var fields = Table(row,5);
                int id = Scalar(row,fields[0]), group = Scalar(row,fields[1]);
                int? left = OptionalInt(row,fields,2);
                Require(id > 0 && ids.Add(id) && group > 0 && row >= list+4+Int(list)*4 &&
                    row+Size(row) <= limit && fields[0] == row+4 && fields[1] == row+8,
                    "任務編號、目標組或資料邊界不符。");
                var details = new List<string>();
                var rawGoals = new List<string>();
                var activeGoals = new List<string>();
                var goals=new List<JournalGoal>();
                bool available = false;
                foreach (int field in new[] { 3,4 })
                {
                    int vector = Pointer(fields[field],limit);
                    Require(vector >= row+Size(row), "任務目標清單位置不符。");
                    foreach (int goal in TableVector(fields[field],512))
                    {
                        int count = (Short(Vtable(goal))-4)/2;
                        Require(goal+Size(goal) <= limit && count is >= 2 and <= 5, "目標資料超出任務範圍。");
                        var data = Table(goal,count);
                        int key = Scalar(goal,data[0]), step = Scalar(goal,data[1]);
                        bool Flag(int index)
                        {
                            if (index >= count || data[index] == 0) return false;
                            Require(raw[data[index]] <= 1, "目標旗標無法辨識。");
                            return raw[data[index]] == 1;
                        }
                        bool reached = Flag(2), active = Flag(3);
                        goals.Add(new(key,step,field==4,count>2 && data[2]!=0?reached:null,
                            count>3 && data[3]!=0?active:null,count>4?OptionalInt(goal,data,4):null));
                        if (!reached && !active) continue;
                        if (!done && step == group && active && !reached) available = true;
                        string name = "動態目標";
                        if (!dynamicIds.Contains(key))
                        {
                            var text = DiscoveryCatalog.Current.Objective(key);
                            name = text.Detail.Length > 0 ? text.Detail : text.Name;
                        }
                        if (!done && step==group && active && !reached) activeGoals.Add(name);
                        string rawGoal=$"{(field == 4 ? "額外" : "")}第 {step} 組　{(reached ? "完成" : "啟用")}　#{key}";
                        rawGoals.Add(rawGoal);
                        details.Add($"{rawGoal}　{name}");
                    }
                }
                string title = titles.GetValueOrDefault(id)?.Name ?? "名稱未核對";
                string status = done ? "已完成" : tracked == id ? "追蹤中" : "進行中";
                string state = $"{status} · 第 {group} 組" + (left.HasValue ? $" · 剩 {left} 日" : "");
                bool allow = available && tracked > 0 && tracked != id;
                result.Add(new(new(done ? "已完成任務" : "進行中任務",id,title,state,
                    details.Count > 0 ? string.Join("\n",details) : "沒有已完成或啟用的目標紀錄。",
                    allow ? JournalEdit.Track : JournalEdit.None,tracked) {
                        TaskData=new(tracking,group,left,titles.GetValueOrDefault(id)?.HasTitle==true,string.Join("\n",rawGoals),goals.ToArray()),
                        MonthSource=string.Join("\n",activeGoals) },
                    allow ? tasks[0] : 0));
                limit = row;
            }
        }
        Require(tracked == 0 || result.Any(t => t.Entry.Id == tracked && t.Entry.Category == "進行中任務"),
            "追蹤編號未對應進行中任務。");
        return result.OrderByDescending(t => t.Entry.Id == tracked).ToArray();
    }

    private JournalRow[] JournalClues(int[] root)
    {
        int parent = Pointer(root[8]), bound = Pointer(root[7]);
        var fields = Table(parent,3);
        var rows = TableVector(fields[0],4096).ToArray();
        var completed = ExplorationIds(fields[1]);
        int list = Pointer(fields[0]), end = Pointer(fields[1]);
        Require(end >= parent+Size(parent) && end+4+4*completed.Length <= list && list+4+4*rows.Length <= bound,
            "線索清單範圍不符。");
        var seen = completed.ToHashSet();
        var result = new List<JournalRow>();
        foreach (int row in rows)
        {
            var data = Table(row,1,3);
            bool flag = data.Length == 3;
            int id = Scalar(row,data[0]);
            Require(row+Size(row) <= bound && seen.Add(id) && id > 0 && (flag ?
                data[0] == row+8 && data[1] == 0 && data[2] == row+7 && raw[row+7] <= 1 : data[0] == row+4),
                "線索欄位、期限或完成清單未核對。");
            var text = DiscoveryCatalog.Current.Clue(id);
            bool fresh = flag && raw[data[2]] == 1;
            result.Add(new(new("現有線索",id,text.Name,fresh ? "未讀" : "已讀",text.Detail,
                fresh ? JournalEdit.ReadClue : JournalEdit.None) { ClueFlag=flag ? raw[data[2]] : null },
                fresh ? data[2] : 0));
            bound = row;
        }
        foreach (int id in completed)
        {
            var text = DiscoveryCatalog.Current.Clue(id);
            result.Add(new(new("完成線索",id,text.Name,"已完成",text.Detail)));
        }
        return result.ToArray();
    }

    private JournalRow[] JournalDiscoveries(int[] root)
    {
        var fields = Table(Pointer(root[9]),4);
        var seen = new HashSet<int>();
        var entries = new List<JournalRow>();
        foreach (int row in TableVector(fields[0],4096))
        {
            var data = Table(row,1,2);
            int id = Scalar(row,data[0]);
            Require(id > 0 && seen.Add(id), "發現物編號未核對。");
            // FBPlayerDiscoveryData.Status 的列舉為 NewFound、Confirmed、Reported，與領獎分開。
            string status = (data.Length == 1 ? 0 : raw[data[1]]) switch
            {
                0 => "新發現", 1 => "已確認", 2 => "已報告", _ => "狀態未核對"
            };
            var text = DiscoveryCatalog.Current.Discovery(id);
            entries.Add(new(new("發現物",id,text.Name,status,text.Detail)));
        }
        return entries.ToArray();
    }

    private JournalRow[] JournalTreasures(int[] root)
    {
        var fields = Table(Pointer(root[31]),10);
        var keys = ExplorationIds(fields[3]);
        int flags = Pointer(fields[4]);
        Require(Int(flags) == keys.Length && flags+4+keys.Length <= Pointer(fields[3]),"藏寶線索清單與旗標不符。");
        var known = ExplorationIds(fields[8]).ToHashSet();
        var items = ExplorationIds(fields[6]).ToHashSet();
        var dug = fields[0] == 0 ? new HashSet<int>() : ExplorationIds(fields[0]).ToHashSet();
        var entries = new List<JournalRow>();
        for (int i=0; i<keys.Length; ++i)
        {
            int id = keys[i], flag = raw[flags+4+i];
            Require(flag <= 1, "藏寶旗標無法辨識。");
            var text = DiscoveryCatalog.Current.Clue(id);
            string state = dug.Contains(id) ? "已挖掘" : known.Contains(id) ? "有發現紀錄" : "有線索";
            string note = $"線索旗標 {flag}　·　{(items.Contains(id) ? "有寶物資料" : "未記錄寶物資料")}，領取狀態未核對。";
            entries.Add(new(new("藏寶線索",id,text.Name,state,$"{text.Detail}\n{note}".Trim())));
        }
        return entries.ToArray();
    }

    private JournalRow[] JournalInvestigations(int[] root)
    {
        var logged = JournalDiscoveries(root).Select(r => r.Entry.Id).ToHashSet();
        var clues = JournalClues(root).ToDictionary(r => r.Entry.Id,r => r.Entry.Name);
        int[] knownClues=clues.Keys.ToArray();
        int time=Pointer(root[25]);
        int month=Scalar(time,Table(time,4)[1]);
        var (fields,_) = KnowledgeFields(root);
        var entries = new List<JournalRow>();
        var seen = new HashSet<int>();
        foreach (int row in TableVector(fields[6],4096))
        {
            int columns = (Short(Vtable(row))-4)/2;
            Require(columns is >= 2 and <= 4,"發現物圖鑑欄位不符。");
            var data = Table(row,columns);
            int id = Scalar(row,data[0]);
            bool unlocked = columns > 2 && data[2] != 0 && raw[data[2]] == 1;
            Require(id > 0 && seen.Add(id) && (columns < 3 || data[2] == 0 || raw[data[2]] <= 1) &&
                unlocked == logged.Contains(id),"圖鑑解鎖狀態與實際登錄清單不符。");
            if (unlocked) continue;
            var links = ExplorationIds(data[1]).Where(clues.ContainsKey).ToArray();
            if (links.Length == 0) continue;
            string hint = string.Join("、",links.Select(link => $"{clues[link]}  #{link}"));
            string method=DiscoveryCatalog.Current.Investigation(id);
            string conditions=DiscoveryCatalog.Current.ActivationHint(id,knownClues,month);
            entries.Add(new(new("待調查",id,DiscoveryCatalog.Current.Discovery(id).Name,"已有線索 · 未登錄",
                $"已取得線索　{hint}\n本機說明　{method}\n{conditions}\n請在遊戲調查，其他前置和獎勵條件仍須核對。")
                { MonthSource=method }));
        }
        Require(logged.IsSubsetOf(seen),"發現物登錄清單含圖鑑外項目。");
        return entries.ToArray();
    }

    private JournalRow[] JournalRows(out int? tracking)
    {
        var root = Table(Pointer(12),54);
        var results = new List<JournalRow>();
        void Add(string name, Func<int[],JournalRow[]> read)
        {
            try { results.AddRange(read(root)); }
            catch (InvalidDataException ex) { results.Add(new(new("未核對",0,name,"無法查閱",ex.Message))); }
        }
        int? value=null;
        Add("任務",r=>JournalTasks(r,out value));
        tracking=value;
        Add("線索",JournalClues);
        Add("發現物",JournalDiscoveries);
        Add("待調查",JournalInvestigations);
        Add("藏寶線索",JournalTreasures);
        return results.ToArray();
    }

    internal DiscoveryEntry[] ReadDiscoveryJournal() => ReadDiscoveryJournal(out _);
    internal DiscoveryEntry[] ReadDiscoveryJournal(out int? tracking) =>
        JournalRows(out tracking).Select(x => x.Entry).ToArray();

    private byte[] BuildJournal(DiscoveryEntry target)
    {
        var match = JournalRows(out _).SingleOrDefault(r => r.Field > 0 && r.Entry == target)
            ?? throw new InvalidDataException("線索已讀、任務不可追蹤或所選紀錄已有變動。");
        var copy = (byte[])raw.Clone();
        if (target.Edit == JournalEdit.Track)
            BinaryPrimitives.WriteInt32LittleEndian(copy.AsSpan(match.Field),target.Id);
        else if (target.Edit == JournalEdit.ReadClue) copy[match.Field] = 0;
        else throw new InvalidDataException("此項目僅供查閱。");
        return copy;
    }

    internal byte[] WithDiscoveryJournal(DiscoveryEntry target)
    {
        var candidate = Packed.Deflate(BuildJournal(target));
        VerifyDiscoveryJournal(candidate,target);
        return candidate;
    }

    internal void VerifyDiscoveryJournal(byte[] candidate, DiscoveryEntry target)
    {
        var read = new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(BuildJournal(target)) &&
            read.ReadDiscoveryJournal().Any(r => r.Id == target.Id && r.Category == target.Category &&
                (target.Edit == JournalEdit.Track ? r.TrackedId == r.Id : r.State == "已讀")),
            "線索、任務追蹤或其他資料與預覽不符。");
    }
}
