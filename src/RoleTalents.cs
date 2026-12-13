using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SailingEra;

internal enum TalentKind { Unknown, Initial, Story, Conditional }
internal sealed record RoleTalent(int Id, string Name, string Description, string Condition, TalentKind Kind, bool Unlocked)
{
    internal bool CanUnlock => !Unlocked && Kind == TalentKind.Conditional;
}

// Build 12609440。以 Hero.talentSkills 對照每個人的完整清單，不由編號推測所屬人物。
internal sealed class RoleTalentCatalog
{
    internal static readonly Lazy<RoleTalentCatalog?> Local = new(Load);
    internal readonly Dictionary<int,int[]> Heroes = new();
    internal readonly Dictionary<int,RoleTalent> Definitions = new();

    private static RoleTalentCatalog? Load()
    {
        byte[] data;
        try { data = ShipImages.ReadTextAssets(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
        // ReadTextAssets 已核對本機資源包及資料版本。直接走訪資料表，不儲存遊戲資源。
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p,4));
        int Short(int p) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p,2));
        int Follow(int p) => p + Int(p);
        int Field(int t, int index) => t + Short(t - Int(t) + 4 + 2 * index);
        int Vector(int t, int index) => Follow(Field(t,index));
        string Text(int t, int index)
        {
            int p = Vector(t,index);
            return Encoding.UTF8.GetString(data,p+4,Int(p));
        }
        IEnumerable<int> Rows(int p) => Enumerable.Range(0,Int(p)).Select(j => Follow(p + 4 + 4*j));
        var translations = new Dictionary<string,string>();
        foreach (int row in Rows(Vector(Follow(27696832),0)))
        {
            string key = Text(row,0);
            if (key.StartsWith("Talent_Skill_",StringComparison.Ordinal)) translations[key] = Text(row,1);
        }
        var effects = Rows(1487204).Select(t=>Text(t,0)).ToHashSet(StringComparer.Ordinal); // GameEffect
        var catalog = new RoleTalentCatalog();
        foreach (int row in Rows(2387476)) // HeroTalentSkill
        {
            int id = Int(Field(row,0));
            string condition = Text(row,4);
            // 特性 1553、1554 的解鎖鍵與特性編號交錯，須採用實際字串鍵。
            // 特性 1183 雖有一般條件，效果鍵卻是 0。保留狀態，不能據此確認其解鎖效果。
            string effectKey = Text(row,6);
            var kind = condition switch
            {
                "NoCondition" => TalentKind.Initial,
                "0" => TalentKind.Story,
                _ when condition.StartsWith("Hero_Talent_Condition_",StringComparison.Ordinal)
                    && effectKey == condition.Replace("_Condition_","_Skill_",StringComparison.Ordinal)
                    && effects.Contains(effectKey) => TalentKind.Conditional,
                _ => TalentKind.Unknown
            };
            var name = translations.GetValueOrDefault(Text(row,1));
            var effect = translations.GetValueOrDefault(Text(row,2));
            var requirement = kind == TalentKind.Initial ? "初始特性" : translations.GetValueOrDefault(Text(row,5));
            if (name == null || effect == null || requirement == null) kind = TalentKind.Unknown;
            catalog.Definitions.Add(id,new(id,name ?? $"特性 #{id}",effect ?? "效果未核對",
                requirement ?? "條件未核對",kind,false));
        }
        foreach (int row in Rows(2179988)) // Hero
        {
            int list = Vector(row,13);
            catalog.Heroes.Add(Int(Field(row,0)),Enumerable.Range(0,Int(list)).Select(j=>Int(list+4+4*j)).ToArray());
        }
        return catalog;
    }
}

internal sealed partial class SaveFile
{
    private RoleTalent[] TalentRows(int roleId, out int list)
    {
        int[] root = Table(Pointer(12),54);
        var holding = Table(Pointer(root[19]),7);
        var rows = TableVector(holding[1],512).ToArray();
        int[] matches = rows.Where(t => Scalar(t,Table(t,19,20)[2]) == roleId).ToArray();
        Require(roleId > 0 && matches.Length == 1, "找不到唯一的在隊角色。");
        int row = matches[0], start = row + Size(row);
        int end = rows.Where(t => t > row).Append(Pointer(root[18])).Min();
        var role = Table(row,19,20);
        Require(row >= Pointer(holding[1])+4+4*rows.Length && role[2] == row+12 &&
            role[14] == row+24 && role[7] == row+20 && role[15] == row+28 && role[16] == row+32 &&
            role[17] == row+7 && raw[role[17]]==1, "角色不在隊中或特性欄位尚未核對。");
        // 特性向量緊接最後一筆技能的空屬性清單。語言及技能書向量可獨立移到檔尾。
        int parent = Pointer(role[0],end);
        int ceiling = OriginalOfficerJob(role[7], parent);
        list = Pointer(role[14],ceiling);
        int skills = Pointer(role[15],list);
        Require(skills >= start && Int(skills) is > 0 and <= 512 && skills+4+4*Int(skills)<=list &&
            ceiling+Size(ceiling)==parent, "特性區段與其他角色欄位重疊。");
        int last = TableVector(role[15],512).Max();
        int properties = Pointer(Table(last,3,4)[2],list);
        int tail = Pointer(Table(properties,6)[0],list);
        Require(properties >= last+Size(last) && tail >= properties+Size(properties) && tail+4 == list &&
            Int(tail)==0, "特性清單與個人技能邊界不符。");
        int count = Int(list);
        Require(count is >=0 and <=4 && list+4+4*count<=ceiling, "特性筆數與本版角色表不符。");
        var catalog = RoleTalentCatalog.Local.Value;
        var result = new RoleTalent[count];
        var seen = new HashSet<int>();
        int previous = ceiling;
        for (int j = 0; j < count; j++)
        {
            int reference = list + 4 + 4*j;
            int item = Pointer(reference);
            var fields = Table(item,1,2);
            bool unlocked = fields.Length == 2;
            Require(unlocked ? Size(item)==12 && fields[0]==item+8 && fields[1]==item+7 && raw[fields[1]]==1
                : Size(item)==8 && fields[0]==item+4, "角色特性編號或解鎖狀態未核對。");
            if (item >= ceiling)
            {
                Require(unlocked && item-12 >= ExplorationTail(root) && Vtable(item)==item-8 && Int(item-12)==reference,
                    "新增特性紀錄的位置或歸屬不符。");
            }
            else
            {
                Require(item>=list+4+4*count && item+Size(item)<=previous, "原特性紀錄超出區段或相互重疊。");
                previous = item;
            }
            int id = Scalar(item,fields[0]);
            Require(id>0 && seen.Add(id), "特性編號無效或重複。");
            result[j] = catalog?.Definitions.GetValueOrDefault(id) is { } descriptor
                ? descriptor with { Unlocked = unlocked }
                : new(id,$"特性 #{id}","未讀取對應的本機特性表。","條件未核對",TalentKind.Unknown,unlocked);
        }
        if (catalog != null)
            Require(catalog.Heroes.TryGetValue(roleId,out var known) && known.SequenceEqual(result.Select(t=>t.Id)),
                "存檔特性與此角色的本機設定不一致，停止編輯。");
        return result;
    }

    internal RoleTalent[] ReadRoleTalents(int roleId) => TalentRows(roleId,out _);

    private byte[] BuildRoleTalents(int roleId, int[] ids, out RoleTalent[] expected)
    {
        expected = TalentRows(roleId,out int list);
        var pending = ids.ToHashSet();
        Require(pending.Count > 0 && pending.Count == ids.Length &&
            pending.IsSubsetOf(expected.Where(t=>t.CanUnlock).Select(t=>t.Id)),
            "只可選取此角色尚未解鎖的一般條件特性，每項限一次。");
        using var writer = new InventoryWriter(raw);
        for (int j = 0; j < expected.Length; j++)
        {
            if (!pending.Contains(expected[j].Id)) continue;
            // 鎖定時 IsUnlock 欄位被省略。只改向量內這一筆引用，保留所有共用表頭與原資料。
            int reference = list+4+4*j;
            writer.Write(reference);
            int item = writer.BeginTable(12,8,7);
            writer.Point(reference,item);
            writer.Write((ushort)0);
            writer.Write((byte)0);
            writer.Write(true);
            writer.Write(expected[j].Id);
            expected[j] = expected[j] with { Unlocked=true };
        }
        return writer.Finish();
    }

    internal byte[] UnlockRoleTalents(int roleId, int[] ids)
    {
        var result = Packed.Deflate(BuildRoleTalents(roleId,ids,out _));
        VerifyRoleTalents(result,roleId,ids);
        return result;
    }

    internal void VerifyRoleTalents(byte[] candidate, int roleId, int[] ids)
    {
        var bytes = BuildRoleTalents(roleId,ids,out var expected);
        var read = new SaveFile(candidate,Slot);
        Require(read.raw.AsSpan().SequenceEqual(bytes) && read.ReadRoleTalents(roleId).SequenceEqual(expected),
            "特性解鎖回讀不符，或其他存檔資料有變動。");
    }
}
