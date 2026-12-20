using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

internal sealed record WorldMember(RoleInfo Role,RoleLanguages Languages)
{
    internal string Status=>Languages.InTeam ? "同行" : "持有，未同行";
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
                    Variables.Add(new("V07",role.Id,$"技能 · {skill.Name} #{skill.Id}",owner,skill.Value,
                        "角色 · 根欄 19／個人欄 15／技能屬性 23",
                        $"個人技能等級。直接等級欄 {skill.DirectLevel?.ToString()??"省略"}。",Field:skill.Id,Kind:2));
            }
            Scanned["持有角色"]=roles.Length;
        }
        catch (InvalidDataException ex) { Issues.Add(new("角色 · 根欄 19",0,ex.Message)); }
    }
}
