using System;
using System.Buffers.Binary;
using System.Linq;

namespace SailingEra;

internal static class StoryDiffChecks
{
    private static void Check(bool ok,string reason)
    {
        if (!ok) throw new InvalidOperationException("W12 任務差異驗收失敗，"+reason);
    }

    internal static void Run(string root)
    {
        var sample=new WorldVariableChecks.Sample(root,4);
        var original=sample.FileCopy();
        WorldDiff Diff(SaveFile other)=>WorldDiff.Compare(original,other,RoleNames.Hero);
        Check(Diff(original) is {Changes:[],Regions:[]},"自比出現差異");
        int tracking=sample.Field(sample.Table(11),0);
        Check(sample.Read(tracking)==45301 && DiscoveryCatalog.Current.Stories.Tasks.ContainsKey(998201),
            "固定樣本或同版任務定義不符");
        sample.Set(tracking,998201);
        Check(Diff(sample.FileCopy()).Changes is ["追蹤任務 #45301 → #998201"],
            "只換 TracingTask 未列出唯一的追蹤變動");
        sample.Set(tracking,0);
        Check(Diff(sample.FileCopy()).Changes is ["追蹤任務 #45301 → 0（未追蹤）"],"明寫 0 被當成省略");
        sample.Bytes.AsSpan(sample.Table(11)-sample.Read(sample.Table(11))+4,2).Clear();
        Check(Diff(sample.FileCopy()).Changes is ["追蹤任務 #45301 → 省略"],"未分開省略與明寫 0");
        Tasks(root);
        Objectives(root,original);
        Commissions(root,original);
        Console.WriteLine("W12 通過任務、追蹤、目標旗標及數量、劇透層級與動態來源衝突對照。");
    }

    private static void Tasks(string root)
    {
        var s=new WorldVariableChecks.Sample(root,4);
        int tasks=s.Table(11),list=s.Child(tasks,2),mission=s.Row(tasks,2,45301);
        int group=s.Field(mission,1);
        Check(s.Read(group)==5 && s.Follow(list+s.Read(list)*4)==mission,"第 4 槽任務排序或目標組不符");
        s.Set(s.Field(tasks,0),998201);
        var baseline=s.FileCopy();
        WorldDiff Diff()=>WorldDiff.Compare(baseline,s.FileCopy(),RoleNames.Hero);
        s.Set(group,4);
        Check(Diff().Changes is ["任務 #45301 目標組 5 → 4"],"改組被當成任務狀態變更或未列出");
        s.Set(group,5);
        s.Set(list,s.Read(list)-1);
        Check(Diff().Changes is ["任務 #45301 紀錄 進行中 → 無紀錄"] &&
            WorldDiff.Compare(s.FileCopy(),baseline,RoleNames.Hero).Changes is ["任務 #45301 紀錄 無紀錄 → 進行中"],
            "任務列增減被推論為完成或未開始");
        s.Set(list,s.Read(list)+1);
        s.Set(s.Field(mission,0),998201);
        var duplicate=Diff();
        Check(duplicate.Changes.Length==0 && duplicate.Unavailable.Any(s=>s.Contains("任務簿 無法比較")) &&
            duplicate.Regions.Any(s=>s.StartsWith("根欄 11")),"重複任務未保留原始區段或誤配");
        s.Set(s.Field(mission,0),987654321);
        var unknown=Diff();
        Check(unknown.Unavailable.Any(x=>x.Contains("#987654321")) && !unknown.Changes.Any(x=>x.Contains("987654321")),
            "缺少定義仍以任務編號配對");
    }

    private static void Objectives(string root,SaveFile original)
    {
        var s=new WorldVariableChecks.Sample(root,4);
        int tasks=s.Table(11),row=s.Row(tasks,2,64100),goal=s.Row(row,3,6410003);
        int flag=s.Field(goal,2),amount=s.Field(goal,4);
        Check(s.Bytes[flag]==1 && s.Bytes[s.Field(goal,3)]==1 && s.Read(amount)==1,"第 4 槽目標旗標不符");
        WorldDiff Diff(SaveFile other,int level=0)=>WorldDiff.Compare(original,other,RoleNames.Hero,level);
        s.Bytes[flag]=0;
        s.Set(amount,0);
        const string label="任務 #64100 · 第 3 組 · 主目標 #6410003";
        Check(Diff(s.FileCopy()).Changes is [label+" 完成旗標 1 → 0",label+" 數量欄 1 → 0"],
            "目標完成、數量與任務狀態未分開");
        int table=goal-s.Read(goal),length=s.Bytes.Length;
        var omitted=new byte[length+14];
        s.Bytes.CopyTo(omitted,0);
        s.Bytes.AsSpan(table,14).CopyTo(omitted.AsSpan(length));
        BinaryPrimitives.WriteInt32LittleEndian(omitted.AsSpan(8),omitted.Length-12);
        BinaryPrimitives.WriteInt32LittleEndian(omitted.AsSpan(goal),goal-length);
        omitted.AsSpan(length+12,2).Clear();
        var absent=new SaveFile(Packed.Deflate(omitted),4);
        Check(WorldDiff.Compare(absent,s.FileCopy(),RoleNames.Hero).Changes is [label+" 數量欄 省略 → 0"],
            "數量省略被當成 0");
        s.Bytes[flag]=1;
        s.Set(amount,1);
        int targets=s.Child(s.Row(tasks,2,998201),3);
        s.Set(targets,2);
        var shortened=s.FileCopy();
        foreach (int level in new[] {0,1})
        {
            var masked=Diff(shortened,level);
            Check(masked.Changes.Length==0 && !masked.Unavailable.Any(x=>x.Contains("99820103")),
                "未啟用目標透過摘要或未配對提示洩漏");
        }
        Check(Diff(shortened,2).Changes is ["任務 #998201 · 第 3 組 · 主目標 #99820103 紀錄 有紀錄 → 無紀錄"],
            "完整模式未保留未啟用目標的紀錄增減");
        s.Set(targets,3);
        s.Set(s.Field(goal,1),4);
        var wrongGroup=Diff(s.FileCopy(),2);
        Check(wrongGroup.Changes.Length==0 && wrongGroup.Unavailable.Any(x=>x.Contains("#6410003")),
            "同號不同組誤配");
    }

    private static void Commissions(string root,SaveFile four)
    {
        var s=new WorldVariableChecks.Sample(root,7);
        var original=s.FileCopy();
        WorldDiff Diff()=>WorldDiff.Compare(original,s.FileCopy(),RoleNames.Hero);
        int tasks=s.Table(11),row=s.Row(tasks,1,2526571),days=s.Field(row,2);
        Check(s.Read(days)==102,"動態委託期限樣本不符");
        s.Set(days,0);
        Check(Diff().Changes is ["動態委託 #2526571 剩餘日 102 → 0"],"同份資料的委託期限漏列或誤判過期");
        var side=WorldDiff.Compare(four,original,RoleNames.Hero);
        Check(side.Unavailable.Any(x=>x.Contains("動態委託 #2526571")) &&
            !side.Changes.Any(x=>x.Contains("#2526571")),"跨來源動態委託被當成同一實例");
        int definition=s.Row(tasks,3,2526571);
        s.Bytes[s.Child(definition,2)+4]^=1;
        var changed=Diff();
        Check(!changed.Changes.Any(x=>x.Contains("#2526571")) &&
            changed.Unavailable.Any(x=>x.Contains("動態委託 #2526571")),"同槽委託定義已變仍沿用舊身分");
        s.Set(s.Field(definition,0),83001);
        s.Set(s.Field(s.Row(tasks,2,83001),1),3);
        var conflict=Diff();
        Check(conflict.Unavailable.Any(x=>x.Contains("#83001") && x.Contains("來源衝突")) &&
            !conflict.Changes.Any(x=>x.Contains("#83001")),"動態與固定同號仍比較組別");
    }
}
