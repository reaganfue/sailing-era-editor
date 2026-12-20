using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record WorldMember(RoleInfo Role,RoleLanguages Languages)
{
    internal string Status=>Languages.InTeam ? "同行" : "持有，未同行";

    internal string Reading(ReadingBook book)=>$"{Role.Name} #{Role.Id}　"+ReadingStatus(book);

    internal string ReadingStatus(ReadingBook book)
    {
        var parts=new List<string>();
        bool gap=false,unknown=book.Languages.Length!=1 || book.Terms.Length==0 ||
            book.Terms.Any(t=>t.Requirements.Length==0);
        foreach (int id in book.Languages)
        {
            bool known=Languages.Known.Contains(id);
            bool valid=RoleLanguages.Recognized(id) && Languages.Known.All(RoleLanguages.Recognized);
            parts.Add((!valid?"未核對":known?"已懂":"缺")+RoleLanguages.Name(id));
            unknown|=!valid;
            gap|=valid && !known;
        }
        foreach (var group in book.Terms.SelectMany(t=>t.Requirements).GroupBy(t=>(t.Type,t.Id)))
        {
            var (type,id)=group.Key;
            int required=group.Max(t=>t.Value);
            var stat=type==1?Role.Stats.SingleOrDefault(s=>s.Id==id):null;
            var skill=type==2?Role.Skills.SingleOrDefault(s=>s.Id==id):null;
            string name=stat?.Name??skill?.Name??$"條件 {type} #{id}";
            int? current=stat?.Value??skill?.Value;
            if (current is null or <0 || group.Any(t=>t.Value<0) || skill?.DirectLevel!=null || skill?.Omitted==true)
            {
                parts.Add($"{name} 未核對");
                unknown=true;
                continue;
            }
            long need=required-(long)current;
            gap|=need>0;
            parts.Add($"{name} {current}/{required}"+(need>0?$"（缺 {need}）":""));
        }
        string result=!Languages.InTeam?"未同行":unknown?"未核對":gap?"尚缺條件":"個人已知門檻符合";
        return $"{result}　{string.Join("、",parts)}";
    }
}

internal sealed partial class WorldCatalog
{
    internal Dictionary<int,WorldMember> Members { get; }=new();

    private void ReadRoster(SaveFile file)
    {
        Scanned["持有角色"]=null;
        try
        {
            var roles=file.ReadRoles();
            var languages=file.ReadRoleLanguages().ToDictionary(r=>r.RoleId);
            if (roles.Length!=languages.Count || roles.Any(r=>!languages.ContainsKey(r.Id)))
                throw new InvalidDataException("角色與語言名冊不一致。");
            foreach (var role in roles)
            {
                var member=new WorldMember(role,languages[role.Id]);
                Members.Add(role.Id,member);
                string owner=$"{role.Name} · {member.Status}";
                var speech=member.Languages;
                foreach (int id in speech.Known)
                    Variables.Add(new("V06",role.Id,$"語言 · {RoleLanguages.Name(id)}",owner,id,
                        "角色 · 根欄 19／個人欄 16",$"已知語言編號。已登錄 {speech.Known.Length} 種。",Field:id));
                foreach (var stat in role.Stats)
                    Variables.Add(new("V07",role.Id,$"屬性 · {stat.Name} #{stat.Id}",owner,stat.Value,
                        "角色 · 根欄 19／個人欄 0","個人屬性現值，不能合併其他隊員的閱讀條件。",Field:stat.Id,Kind:1));
                foreach (var skill in role.Skills)
                    Variables.Add(new("V07",role.Id,$"技能 · {skill.Name} #{skill.Id}",owner,skill.Omitted?null:skill.Value,
                        "角色 · 根欄 19／個人欄 15／技能屬性 23",
                        $"個人技能等級。直接等級欄 {skill.DirectLevel?.ToString()??"省略"}。",Field:skill.Id,Kind:2));
            }
            Scanned["持有角色"]=roles.Length;
        }
        catch (InvalidDataException ex) { Issues.Add(new("角色 · 根欄 19",0,ex.Message)); }
    }
}
