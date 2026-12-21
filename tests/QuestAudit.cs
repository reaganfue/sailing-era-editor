using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SailingEra;

internal static partial class QuestGuideChecks
{
    // 用同版原表界定分母。只收進行中任務的實例，保留每次可重測的來源，不累加重複目標。
    private sealed class Samples
    {
        internal readonly List<string> Starts=new();
        internal readonly List<string> Completed=new(),Inactive=new();
        internal string Status=>Starts.Count>0?"起點":Completed.Count>0?"僅完成":Inactive.Count>0?"未啟用":"未見";
        internal string Sources=>Format("啟用",Starts)+Format("完成",Completed)+Format("未啟用",Inactive);
        private static string Format(string label,List<string> slots)=>
            slots.Count==0?"":$"　來源（{label}）{string.Join("、",slots)}";
    }

    internal static int Audit(string[] roots,TextWriter output,TextWriter errors)
    {
        try
        {
            if (roots.Length==0 || Game.Build()!=Game.Supported)
                throw new InvalidDataException($"請核對 Build {Game.Supported}，並指定至少一組隔離 GameData。");
            var rows=SourceRows().Partial.OrderBy(g=>g.Id).ToArray();
            var samples=rows.ToDictionary(g=>g.Id,_=>new Samples());
            var stories=DiscoveryCatalog.Current.Stories;
            if (stories.TaskError!=null || stories.EventError!=null || rows.Length!=331)
                throw new InvalidDataException("固定任務或條件表無法完整核對。");
            var snapshots=new List<string>();
            for (int i=0;i<roots.Length;i++)
            {
                string root=Game.Resolve(roots[i]);
                if (Game.Same(root,Game.Local) || Game.ReadOnlyReason(root)!=null)
                    throw new InvalidDataException("只接受隔離的存檔副本。");
                int before=snapshots.Count;
                foreach (string path in Directory.EnumerateFiles(Path.Combine(root,"PlayerData")).Order())
                {
                    string name=Path.GetFileName(path);
                    if (!char.IsAsciiDigit(name[0]) || name.Length!=1 && name[1..]!=".old") continue;
                    var file=new SaveFile(File.ReadAllBytes(path),name[0]-'0');
                    string label=$"{i+1}/{name}";
                    var local=file.ReadCommissions(stories);
                    var journal=file.ReadDiscoveryJournal();
                    if (journal.Any(e=>e.Category=="未核對" && e.Name=="任務"))
                        throw new InvalidDataException($"{label} 任務簿未讀，停止統計。");
                    snapshots.Add($"樣本 {label}　主角 #{file.Hero}　港口 #{file.Port}　{file.Date}");
                    foreach (var entry in journal.Where(e=>e.Category=="進行中任務"))
                    {
                        if (!stories.Tasks.TryGetValue(entry.Id,out var task)) continue;
                        if (local.Tasks.ContainsKey(entry.Id))
                            throw new InvalidDataException($"{label} 任務 #{entry.Id} 與委託同號，來源待核對。");
                        var data=entry.TaskData!;
                        var seen=new HashSet<int>();
                        foreach (var goal in data.Goals)
                        {
                            if (!samples.TryGetValue(goal.Id,out var sample)) continue;
                            var definition=stories.Goals[goal.Id];
                            if (!seen.Add(goal.Id) || !(goal.Extra?task.Extra:task.Objectives).Contains(goal.Id) ||
                                definition.Group>0 && definition.Group!=goal.Step ||
                                goal is {Active:true,Done:not true} && goal.Step!=data.Group)
                                throw new InvalidDataException($"{label} 目標 #{goal.Id} 的歸屬或組別不符。");
                            if (goal.Done==true) sample.Completed.Add(label);
                            else if (goal.Active==true) sample.Starts.Add(label);
                            else sample.Inactive.Add(label);
                        }
                    }
                }
                if (before==snapshots.Count) throw new InvalidDataException($"第 {i+1} 組找不到主檔或舊檔。");
            }
            var counts=new Dictionary<string,int>();
            var bySnapshot=new Dictionary<string,List<int>>();
            output.WriteLine($"Build {Game.Supported}　僅列快照起點，不能由持有量或過去完成推定原版結算。");
            foreach (string line in snapshots) output.WriteLine(line);
            foreach (var row in rows)
            {
                var task=stories.Tasks[row.Owner];
                var goal=stories.Goals[row.Id];
                var sample=samples[row.Id];
                bool observed=row.Conditions is [var group] &&
                    WorldCatalog.ObservedCaptain(task,goal,stories.Conditions.GetValueOrDefault(group.Key));
                string status=observed?"實測":sample.Status;
                if (!observed)
                    foreach (string label in sample.Starts)
                    {
                        if (!bySnapshot.TryGetValue(label,out var ids)) bySnapshot[label]=ids=new();
                        ids.Add(row.Id);
                    }
                counts[status]=counts.GetValueOrDefault(status)+1;
                string terms=string.Join(" | ",row.Conditions.Select(g=>g.Key+" "+
                    string.Join("、",g.Types.Select((t,i)=>$"{t}/{g.Parameters[i]}/{g.Amounts[i]}/"+
                        g.SecondParameters[g.SecondParameters.Length==1?0:i]))+
                    $" 回傳 {g.Result?.ToString()??"省略"}"));
                output.WriteLine($"{status} #{row.Id} 任務 #{row.Owner} {task.Name}　第 {goal.Group} 組　{goal.Name}　{terms}{sample.Sources}");
            }
            // 只合併完全相同的待驗目標集合。可任選一份作為起點，但庫存、任務組別與日期仍須逐局確認。
            foreach (var batch in bySnapshot.GroupBy(pair=>string.Join("、",pair.Value.Select(id=>$"#{id}")))
                         .OrderByDescending(g=>g.First().Value.Count).ThenBy(g=>g.Key,StringComparer.Ordinal))
                output.WriteLine($"可同局核對　{batch.Key}　候選來源 {string.Join("、",batch.Select(p=>p.Key).Order(StringComparer.Ordinal))}");
            int total=rows.Sum(r=>r.Conditions.Sum(g=>g.Types.Length));
            output.WriteLine($"{snapshots.Count} 份快照　{rows.Length} 筆目標　{total} 項條件　"+
                string.Join("　",new[]{"實測","起點","僅完成","未啟用","未見"}.Select(s=>$"{s} {counts.GetValueOrDefault(s)}")));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            ArgumentException or OverflowException)
        {
            errors.WriteLine($"無法完成任務盤點。{ex.Message}");
            return 2;
        }
    }

    internal static void AuditChecks(string source,string work)
    {
        // 八槽樣本的第 3 槽是船數條件的唯一候選。重複一份仍只列一個目標。
        string folder=Path.Combine(work,"Audit","PlayerData");
        Directory.CreateDirectory(folder);
        string original=Path.Combine(source,"PlayerData","3");
        File.Copy(original,Path.Combine(folder,"3"));
        File.Copy(original,Path.Combine(folder,"3.old"));
        using var output=new StringWriter();
        if (Audit([folder],output,Console.Error)!=0) throw new InvalidOperationException("R44 無法讀取兩份樣本");
        string[] lines=output.ToString().Split(Environment.NewLine,StringSplitOptions.RemoveEmptyEntries);
        if (!lines.Where(l=>l.StartsWith("可同局核對")).SequenceEqual(["可同局核對　#5410109　候選來源 1/3、1/3.old"]))
            throw new InvalidOperationException("R44.b 同一目標集合未保留所有候選來源或重複分批");
        if (lines.Count(l=>l.StartsWith("起點 #5410109 任務 #54101 ") && l.Contains("來源（啟用）1/3、1/3.old") &&
                l.Contains("30/30000/1/0、50/5/0/0"))!=1 ||
            !lines.Any(l=>l.StartsWith("未見 #5010101 ")) ||
            !lines[^1].Contains("2 份快照　331 筆目標　589 項條件"))
            throw new InvalidOperationException("R44 重複樣本、條件或來源錯配");
        Console.WriteLine("R44 重複進度保留兩個來源，金幣與船數合計一個目標，未見目標分列");
        using var full=new StringWriter();
        if (Audit([source],full,Console.Error)!=0 ||
            !full.ToString().Split(Environment.NewLine).Any(l=>l.StartsWith("僅完成 #1075201 ") && l.Contains("來源（完成）1/4")) ||
            !full.ToString().Split(Environment.NewLine).Any(l=>l.StartsWith("未啟用 #5410305 ") && l.Contains("來源（未啟用）1/5")))
            throw new InvalidOperationException("R44 完成及未啟用目標缺來源");
        void Reject(string name,WorldVariableChecks.Sample sample,string reason)
        {
            string dir=Directory.CreateDirectory(Path.Combine(work,name,"PlayerData")).FullName;
            File.WriteAllBytes(Path.Combine(dir,"7"),Packed.Deflate(sample.Bytes));
            using var error=new StringWriter();
            using var result=new StringWriter();
            if (Audit([folder,dir],result,error)!=2 || !error.ToString().Contains(reason) || result.ToString()!="")
                throw new InvalidOperationException($"R44 {name} 應拒絕彙總，實際為 {error}");
            Console.WriteLine($"R44 {name} 結束碼 2，無部分統計。{error.ToString().Trim()}");
        }
        var conflict=new WorldVariableChecks.Sample(source,7);
        conflict.Set(conflict.Field(conflict.Row(conflict.Table(11),3,2526571),0),83001);
        Reject("Conflict",conflict,"與委託同號");
        var unread=new WorldVariableChecks.Sample(source,7);
        unread.Set(unread.Field(unread.Row(unread.Table(11),2,83001),1),0);
        Reject("Unread",unread,"任務簿未讀");
    }
}
