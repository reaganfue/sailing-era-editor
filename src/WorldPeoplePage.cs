using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;

namespace SailingEra;

public partial class BridgeWindow
{
    private const int Persons=15,Companions=16,Schedule=17;

    private void PopulatePeople(List<WorldItem>[] groups,WorldCatalog c,SaveFile file,DateOnly? date,Action<int> follow)
    {
        bool full=worldSpoilers==2;
        var locations=DiscoveryCatalog.Current.Locations;
        foreach (var p in c.PeopleForDisplay(locations.People))
        {
            var member=c.Members.GetValueOrDefault(p.Id);
            var hire=c.Seamen.GetValueOrDefault(p.Id);
            bool fixedRole=p.Companion || p.Captain;
            if (!full && !fixedRole && member==null && hire==null && !c.People.Any(s=>s.Person.Id==p.Id)) continue;
            string state=p.Id==file.Hero?"本槽主角":member?.Status??
                (fixedRole ? (c.Scanned["持有角色"]==null?"名冊未核對":"名冊未列入") :
                 hire!=null ? (hire.Employed?"已雇用":"未雇用"):p.Kind);
            string ports=full?string.Join("、",p.Ports.Select(id=>$"{WorldPorts.Name(id)} #{id}")):"";
            string language=member==null?"":string.Join("、",member.Languages.Known.Select(RoleLanguages.Name));
            string skills=member==null?"":string.Join("　",member.Role.Skills.Select(s=>$"{s.Name} {(s.Omitted?"省略":s.Value.ToString())}"));
            string stats=member==null?"":string.Join("　",member.Role.Stats.Select(s=>$"{s.Name} {s.Value}"));
            string personal=full?$"{p.Identity} {p.Introduction} {p.Biography}":"";
            int selection=0;
            FrameworkElement Show()
            {
                var body=Stack(Split(LabelText($"{p.Title}　#{p.Id}",18,Dark,true),Badge(state)),
                    Line(Note(p.Type==0?"本槽名冊　·　靜態角色設定未核對":$"{p.Kind}　·　來源 Role #{p.Id}／類型 {p.Type}",Teal)));
                if (member!=null)
                {
                    body.Children.Add(Note($"等級 {member.Role.Level}　·　語言　{(language==""?"未登錄":language)}",Dark));
                    body.Children.Add(Line(Note(stats,Dark)));
                    body.Children.Add(Line(Note(skills,Dark)));
                    body.Children.Add(Note("本槽角色 · 根欄 19。可至變數與條件查 V06、V07 原值。"));
                }
                if (hire!=null) body.Children.Add(Note($"雇員名冊　{WorldPorts.Name(hire.Port)} #{hire.Port}　等級 {hire.Level}"));
                if (fixedRole) body.Children.Add(Line(Note("持有、同行及曾經招募分開核對。入隊、離隊與重逢條件待驗。")));
                if (full) CrewDetails(body,c,p.Id,follow,selection,index=>selection=index);
                if (p.Dlc>0) body.Children.Add(Note($"追加內容 #{p.Dlc}　持有狀況未核對。"));
                if (ports!="") body.Children.Add(Line(Note($"港口人物設定　{ports}。出現時機待查。",Dark)));
                if (full && locations.Encounters.TryGetValue(p.Id,out var encounters))
                    body.Children.Add(Line(Note(string.Join("\n",encounters),Dark)));
                if (full && p.Identity!="") body.Children.Add(Line(LabelText(p.Identity,16,Teal,true)));
                if (full && p.Introduction!="") body.Children.Add(Note(p.Introduction,Dark));
                if (full && p.Biography!="") body.Children.Add(Line(Note(p.Biography)));
                if (!full) body.Children.Add(Note("「完整流程」可查人物設定、簡介及港口關聯。"));
                return Card(body);
            }
            var item=new WorldItem(new("Role",p.Id),$"{p.Title}　·　{p.Kind}",
                $"{state} {ports} {language} {skills} {stats} {personal}",Show);
            groups[Persons].Add(item);
            if (fixedRole) groups[Companions].Add(item);
        }
        var byPort=locations.People.Values.SelectMany(x=>x.Ports.Select(id=>(Id:id,Person:x)))
            .ToLookup(x=>x.Id,x=>x.Person);
        foreach (var p in WorldPorts.Locations.Values)
        {
            string category=WorldPorts.Category(p.Kind);
            string info=c.Places[p.Id].Visible(worldSpoilers);
            var names=full?byPort[p.Id]
                .Select(x=>$"{x.Title} #{x.Id}").ToArray():[];
            if (names.Length!=0) info+="\n港口人物設定　"+string.Join("、",names);
            groups[Places].Add(new(new(category,p.Id),$"{p.Name}　·　{category}",info,()=>Card(Stack(
                Split(LabelText($"{p.Name}  #{p.Id}",18,Dark,true),Badge(category)),
                Line(Note(info,Dark)),Note("本槽紀錄及同版地點設定。實際開放與首次事件仍待核對。")))));
        }
        foreach (var (task,i) in c.Deadlines.Select((t,i)=>(t,i)))
        {
            string time=$"剩餘 {task.Remaining?.ToString()??"未記錄"}　·　設定期限 {task.Limit?.ToString()??"未記錄"}";
            groups[Schedule].Add(new(new("期限",task.Id,i),$"{task.State} · 期限",time,()=>Card(Stack(
                LabelText($"任務 #{task.Id}　{task.State}",17,Dark,true),Line(Note(time+"（日）",Dark)),
                Note("任務與已接委託。剩餘 0 日仍須核對結算時點，不能從設定期限推算到期日。")))));
        }
        if (date is not DateOnly day) return;
        var clock=file.WorldClock();
        string next=day.Year==9999 && day.Month==12?"超過範圍":day.AddMonths(1).ToString("yyyy-MM");
        groups[Schedule].Insert(0,new(new("日期",0),$"世界日期　{day:yyyy-MM-dd}","本月 下月 累計",()=>
            Card(Stack(LabelText($"本月 {day:yyyy-MM}　·　下月 {next}",17,Dark,true),
                Note($"累計 {clock.Total} 日。根欄 25。期限與每年月份窗口分列，查閱不會推進日期。")))));
        if (!full) return;
        foreach (var h in CalendarEventCatalog.Seasons.OrderBy(h=>h.Includes(day)?day:h.Eve(day)??DateOnly.MaxValue))
        {
            string when=h.Includes(day)?"本月在窗口內":h.Eve(day) is DateOnly eve?$"準備日 {eve:yyyy-MM-dd}":"下次日期未核對";
            groups[Schedule].Add(new(new("事件期間",h.Id,h.First,h.Last),h.ToString(),when,()=>Card(Stack(
                LabelText($"期間 #{h.Id}　{h.First}–{h.Last} 月",17,Dark,true),Line(Note(h.Name,Dark)),
                Note(when,Teal),Note("來源　事件表的月份條件。只核對期間，其他前置、觸發與重訪資格待驗。")))));
        }
    }
}
