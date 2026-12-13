using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace SailingEra;

internal sealed record RoleEquipment(long Guid, int Id, int Slot, int Owner);

internal sealed partial class SaveFile
{
    // EquipmentInventory 已逐件核對背包、取得紀錄、ListEquip 與 DicRoleEquips。
    // 儲存資料沒有執行期的效果識別碼及專屬效果啟用狀態，不能據此推算換裝後的角色數值。
    internal RoleEquipment[] ReadRoleEquipment() => EquipmentInventory().Items
        .Select(g => new RoleEquipment(g.Item.Guid, g.Item.Id, g.Slot, g.Owner)).ToArray();

    internal static string? EquipmentLock(int roleId, int itemId)
    {
        if (itemId == 32016) return "唯一裝備受保護。";
        if (EquipmentCategory(itemId) == "") return "此裝備不在已核對的圖鑑內。";
        var definition = RoleEquipmentDefinition.Find(itemId);
        if (definition == null) return "缺少相符的本機裝備資料表。";
        if (definition.Special.Length != 0 || definition.Normal.Length == 0)
            return "特殊效果尚未核對。";
        if (definition.ExclusiveHero == roleId) return "此角色的專屬加成尚未核對。";
        return null;
    }

    private byte[] ChangeRoleEquipment(int roleId, int slot, long guid, out EquipmentStock expected)
    {
        Require(slot is >= 0 and < 4 && guid >= 0, "請選擇第 1 至 4 欄和有效的裝備。");
        var stock = expected = EquipmentInventory();
        var holding = Table(Pointer(Table(Pointer(12), 54)[19]), 7);
        var member = TableVector(holding[1], 512).Select(t => (Row: t, Fields: Table(t, 19, 20)))
            .SingleOrDefault(p => Scalar(p.Row, p.Fields[2]) == roleId);
        Require(member.Row != 0 && member.Fields[17] == member.Row + 7 && raw[member.Row + 7] == 1,
            "只能替仍在隊中的固定隊員換裝。");
        var current = stock.Items.SingleOrDefault(g => g.Owner == roleId && g.Slot == slot);
        if (guid == (current?.Item.Guid ?? 0)) return raw;
        if (current != null && EquipmentLock(roleId, current.Item.Id) is string locked)
            throw new InvalidDataException(locked);
        if (guid != 0)
        {
            var next = stock.Items.SingleOrDefault(g => g.Item.Guid == guid)
                ?? throw new InvalidDataException("找不到這件裝備。");
            Require(next.Owner == 0, "這件裝備已穿戴，請先由原穿戴者卸下。");
            if (EquipmentLock(roleId, next.Item.Id) is string reason) throw new InvalidDataException(reason);
            Require(!stock.Items.Any(g => g.Owner == roleId && g.Item.Id == next.Item.Id),
                "這名角色已穿戴同款裝備。");
        }

        // 同款物品以實例區分。原有穿戴向量未必依欄號排序，替換時沿用原位置。
        var items = stock.Items.Select(g => g == current ? g with { Slot = 0, Owner = 0 } :
            g.Item.Guid == guid ? g with { Slot = slot, Owner = roleId } : g).ToArray();
        var wearers = stock.Wearers.ToList();
        int index = wearers.FindIndex(p => p.Id == roleId);
        var ids = index < 0 ? new List<long>() : wearers[index].Guids.ToList();
        if (current == null) ids.Add(guid);
        else if (guid == 0) ids.Remove(current.Item.Guid);
        else ids[ids.IndexOf(current.Item.Guid)] = guid;
        var updated = new Wearer(roleId, ids.ToArray());
        if (index < 0) wearers.Add(updated);
        else if (ids.Count == 0) wearers.RemoveAt(index);
        else wearers[index] = updated;
        expected = stock with { Items = items, Wearers = wearers.ToArray() };

        // 只重建 ListEquip 與 DicRoleEquips。背包、取得紀錄、角色屬性及其他根欄不動。
        using var writer = new InventoryWriter(raw);
        WriteGearList(writer, stock.GearField, items);
        var byGuid = items.ToDictionary(g => g.Item.Guid);
        int list = writer.Vector(stock.WornField, wearers.Count);
        foreach (var wearer in wearers)
        {
            int row = writer.BeginTable(12, 4, 8);
            writer.Point(list, row);
            writer.Write(wearer.Id);
            writer.Write(0);
            WriteGearList(writer, row + 8, wearer.Guids.Select(id => byGuid[id]).ToArray());
            list += 4;
        }
        return writer.Finish();
    }

    internal byte[] WithRoleEquipment(int roleId, int slot, long guid)
    {
        var bytes = ChangeRoleEquipment(roleId, slot, guid, out var expected);
        if (ReferenceEquals(bytes, raw)) return original;
        var candidate = Packed.Deflate(bytes);
        CheckEquipment(candidate, bytes, expected);
        return candidate;
    }

    internal void VerifyRoleEquipment(byte[] candidate, int roleId, int slot, long guid)
    {
        var bytes = ChangeRoleEquipment(roleId, slot, guid, out var expected);
        CheckEquipment(candidate, bytes, expected);
    }
}

internal sealed record RoleEquipmentDefinition(string Name, string Normal, string Special,
    int ExclusiveHero, string Exclusive)
{
    private static readonly Lazy<Dictionary<int,RoleEquipmentDefinition>> Definitions = new(Load);
    internal static RoleEquipmentDefinition? Find(int id) => Definitions.Value.GetValueOrDefault(id);

    // Build 12609440。只讀取經 SHA-256 核對的本機資料表，保留文字和效果設定。
    private static Dictionary<int,RoleEquipmentDefinition> Load()
    {
        byte[] data;
        try { data = ShipImages.ReadTextAssets(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return new();
        }
        int Int(int p) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(p, 4));
        int Short(int p) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(p, 2));
        int Follow(int p) => p + Int(p);
        int Field(int row, int field)
        {
            int table = row - Int(row);
            int offset = Short(table + 4 + 2 * field);
            return offset == 0 ? 0 : row + offset;
        }
        string Text(int p) => p == 0 ? "" : Encoding.UTF8.GetString(data, p + 4, Int(p));
        string Key(int row, int field) => Text(Follow(Field(row, field)));
        IEnumerable<int> Rows(int p) => Enumerable.Range(0, Int(p)).Select(i => Follow(p + 4 + i * 4));

        var effects = Rows(1487204).ToDictionary(r => Key(r, 0)); // GameEffect
        string Describe(string key)
        {
            if (key == "0") return "";
            // 特殊效果沿用本機繁中文字。31023 的顯示鍵沒有 Sp 前綴。
            int description = key switch
            {
                "Equip_32016" => 28183284, "Equip_34025" => 28500508, "Equip_34046" => 27810016,
                "Equip_Sp_31023" => 28500568, "Equip_Sp_34004" => 28500636, "Equip_Sp_33071" => 28500704,
                _ => 0
            };
            if (description != 0) return Text(description);
            int row = effects[key];
            int atoms = Follow(Field(row, 3)), parameters = Follow(Field(row, 4)), values = Follow(Field(row, 6));
            var labels = new List<string>();
            for (int i = 4; i <= 4 * Int(atoms); i += 4)
            {
                string atom = Text(Follow(atoms + i));
                string label = atom switch
                {
                    "7" => "攻擊", "8" or "8_1" => "生命", "250" => RoleNames.Skill(Int(parameters + i)),
                    "36" => "接舷速度", _ => $"效果 #{atom}"
                };
                float amount = BinaryPrimitives.ReadSingleLittleEndian(data.AsSpan(values + i, 4));
                labels.Add(atom == "36" ? $"{label}（設定值 {amount:+0;-0;0}）" : $"{label} {amount:+0;-0;0}");
            }
            // 生命的兩個目標各自記一筆，相同數值不可相加。
            return string.Join("、", labels.Distinct());
        }

        var result = new Dictionary<int,RoleEquipmentDefinition>();
        foreach (int row in Rows(6619552)) // RoleEquipment
        {
            int id = Int(Field(row, 0)), hero = Field(row, 6);
            // 圖鑑以外的裝備只顯示本機 Item_Name，並不加入可發放清單。
            int name = id switch
            {
                10111 => 28680744, 10120 => 28655272, 10142 => 28587752, 10143 => 28587700,
                10157 => 28539828, 10175 => 28243880, 10215 => 28058264, 12028 => 27900368,
                32014 => 29762556, 34013 => 28473148, 1314029 => 28658044, _ => 0
            };
            result.Add(id, new(Text(name), Describe(Key(row, 2)), Describe(Key(row, 3)),
                hero == 0 ? 0 : Int(hero), Describe(Key(row, 7))));
        }
        return result;
    }
}
