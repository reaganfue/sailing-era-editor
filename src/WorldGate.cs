using System;
using System.Linq;

namespace SailingEra;

internal sealed record WorldChange(string? Build,int Hero,int Person,int Context,StoryNode Field,int Before,int After);

internal sealed record WorldProof(WorldChange Scope,bool Read,bool Preview,bool Restore,
    bool InGame,bool Reload,bool Reviewed,bool Approved)
{
    internal bool FileVerified=>Read && Preview && Restore;
    internal bool Allows(WorldChange? requested)=>requested!=null && requested==Scope && FileVerified &&
        InGame && Reload && Reviewed && Approved;
}

// 同版副本 A、E 的隔離紀錄。每筆只對應一個方向和一個目標值，未取得 §7.3 的遊戲與開放證據。
internal static class WorldGate
{
    private static WorldProof Isolated(WorldChange scope)=>new(scope,Read:true,Preview:true,Restore:true,
        InGame:false,Reload:false,Reviewed:false,Approved:false);

    private static readonly WorldProof[] Evidence=
    [
        Isolated(new("12609440",151,303,237,new("好感度",303),200,650)),
        Isolated(new("12609440",153,131,70001,new("技能",116),1,2)),
        Isolated(new("12609440",153,131,70001,new("語言",11),0,1))
    ];

    internal static (bool FileVerified,bool MayApply) Check(WorldChange? key)
    {
        var proof=Evidence.SingleOrDefault(p=>p.Scope==key);
        return (proof?.FileVerified==true,proof?.Allows(key)==true);
    }

    internal static WorldChange? Favor(string? build,int hero,SaveFile.SocialState state,int target)
    {
        var p=state.Person;
        if (!state.HasFavor || !state.HasLimit || !state.CanSetFavor || !state.HasStage || p.CompletedStages!=1 ||
            p.Limit!=650 || p.Favor==target || target<0 || target>p.Limit) return null;
        return new(build,hero,p.Id,p.Port,new("好感度",p.Id),p.Favor,target);
    }

    internal static WorldChange? Reading(string? build,int hero,int book,BookReader reader,ReadingTarget[] selected)
    {
        if (selected is not [{Selectable:true} t] || !reader.Targets.Contains(t) ||
            !reader.Languages.InTeam || reader.Role.Id!=reader.Languages.RoleId) return null;
        // 副本 E 的原語言只有阿拉伯語。相同空位數不保證原語言相同。
        if (reader.Languages.Known is not [15] || reader.Languages.Free!=4) return null;
        if (t.Type==0 && !reader.Languages.Known.Contains(t.Id) && RoleLanguages.Recognized(t.Id))
            return new(build,hero,reader.Role.Id,book,new("語言",t.Id),0,t.Value);
        if (t.Type==2 && reader.Role.Skills.SingleOrDefault(s=>s.Id==t.Id) is {Omitted:false,DirectLevel:null} skill &&
            skill.Value<t.Value) return new(build,hero,reader.Role.Id,book,new("技能",t.Id),skill.Value,t.Value);
        return null;
    }

    internal static string Explain(WorldChange? key,string label,string action,bool hasDraft)
    {
        var result=Check(hasDraft?null:key);
        if (result.MayApply) return $"單項核對　{label}　·　已取得開放核准。";
        var reason=hasDraft?"單項驗收未涵蓋草稿合計。":
            key!=null && key.Build!=Game.Supported?"遊戲版本未核對，未涵蓋此操作。":
            result.FileVerified?"隔離副本已驗查詢與試算。寫回及還原限既有入口。":"隔離驗收未涵蓋此操作。";
        return $"單項核對　{label}　·　{reason}\n此頁尚未開放直接套用。仍缺{action}、換場、另存重讀及獨立開放核准。"+
            "\n既有入口寫回前會備份，下次讀取該槽才生效。草稿可撤回，寫回後須整槽還原。";
    }
}
