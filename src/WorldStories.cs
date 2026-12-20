using System;
using System.Collections.Generic;
using System.Linq;

namespace SailingEra;

internal sealed record StoryGoal(int Id,string Name,string Detail,int Group,string[] Conditions,
    int[] Active,int Location,int[] Items,int TraceType,int[] Trace,int Param1=0,int Param2=0)
{
    internal int Port=>TraceType==1 && Trace.Length==1 && WorldPorts.Locations.ContainsKey(Trace[0])?Trace[0]:0;
}

internal sealed record StoryTask(int Id,string Name,string Chapter,string Detail,int Type,string TypeName,
    int[] Objectives,int[] Extra,int? Days,string[] Rewards,string[] ExtraRewards,int[] Active,int[] Finish,
    int Role,WorldPerson? Person,bool Dynamic=false,int Port=0,int Influence=0)
{
    internal IEnumerable<int> GoalIds=>Objectives.Concat(Extra);
    // 身分標籤只採任務直接指定的角色。角色屬於哪個任務，與當局招募紀錄無關。
    internal string Kind=>Type switch { 1=>"主線",2=>"支線",3=>"懸賞",4 or 5=>"委託",_=>Dynamic?"委託":"" };
    internal string Relation=>Person switch
    {
        {Companion:true}=>"夥伴任務",
        not null when Type!=1=>"人物任務",
        _=>""
    };
    internal string Category=>TypeName!=""?TypeName:Kind!=""?Kind:Relation!=""?Relation:"未分類";
    internal bool Matches(string category)=>category=="全部" || category==Kind || category==Relation ||
        category=="未分類" && Kind=="" && Relation=="" || category=="委託" && Dynamic;
    internal string RoleLabel=>Person==null?(Role==0?"":$"人物未核對 #{Role}"):$"{Person.Title} #{Role} · {Person.Kind}";
    internal string Route(int hero)=>Type!=1 || Person?.Captain!=true?"適用路線未核對":
        Role==hero?"符合本槽主角，其他前提未判讀":"其他主角路線，非本槽主角";
}

internal sealed partial class WorldStories
{
    internal Dictionary<int,StoryTask> Tasks { get; }=new();
    internal Dictionary<int,StoryGoal> Goals { get; }=new();
    internal Dictionary<int,string> Types { get; }=new();
    internal IReadOnlyDictionary<string,string> Names { get; private set; }=new Dictionary<string,string>();
    internal string? TaskError { get; private set; }="未讀取任務設定";
    internal List<string> Gaps { get; }=new();

    // 12609440 的 Task 和 TaskObjective。保留原順序及主目標、額外目標的界線。
    internal void LoadTasks(AtlasTables t,WorldLocations locations)
    {
        try
        {
            var n=t.Number;
            Names=t.Names;
            foreach (int r in t.Rows(25223708)) Types.Add(n(r,0),t.Caption(r,2));
            foreach (int r in t.Rows(25035560))
            {
                int id=n(r,0);
                Goals.Add(id,new(id,t.Caption(r,1),t.Caption(r,2),n(r,3),t.Strings(r,4),
                    t.Values(r,5),n(r,6),t.Values(r,7),n(r,8),t.Values(r,9)));
            }
            foreach (int r in t.Rows(24947312))
            {
                int id=n(r,0),type=n(r,4),role=n(r,16);
                int[] GoalsAt(int field)=>t.Values(r,field).Where(v=>v!=0).ToArray();
                Tasks.Add(id,new(id,t.Caption(r,2),t.Caption(r,1),t.Caption(r,3),type,Types.GetValueOrDefault(type,""),
                    GoalsAt(5),GoalsAt(6),n(r,7)==0?null:n(r,7),t.Strings(r,8),t.Strings(r,9),
                    t.Values(r,10),t.Values(r,11),role,locations.People.GetValueOrDefault(role)));
            }
            var linked=Tasks.Values.SelectMany(task=>task.GoalIds).ToHashSet();
            foreach (int id in linked.Except(Goals.Keys)) Gaps.Add($"任務引用缺少目標 #{id}");
            foreach (int id in Goals.Keys.Except(linked)) Gaps.Add($"未連至固定任務的目標 #{id}");
            TaskError=null;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            Tasks.Clear();
            Goals.Clear();
            Types.Clear();
            TaskError="同版任務或目標欄位未核對。";
        }
    }
}
