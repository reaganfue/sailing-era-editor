using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SailingEra;

// ShipCabin 118 → 效果 1019，每間倉庫提供兩格。不預借角色、裝備等暫時加成。
internal readonly record struct FleetSpace(int Base, int Warehouses, int Used, int Reserved, float Ratio, int EntryBonus)
{
    internal int Total => Base + 2 * Warehouses + EntryBonus;
    internal int Goods => (int)Math.Round(Total * Ratio, MidpointRounding.ToEven);

    internal FleetSpace Resize(int capacityDelta, int warehouseDelta)
    {
        var next = this with { Base = Base + capacityDelta, Warehouses = Warehouses + warehouseDelta };
        if (next.Total >= Total) return next;
        if (next.Total <= Reserved || next.Total - Reserved < Used)
            throw new InvalidDataException($"貨品占 {Used} 格，補給預留 {Reserved} 格，改後共 {next.Total} 格，無法容納。");
        if (next.Goods > next.Total - Reserved || next.Goods < Used)
            next = next with { Ratio = Math.Clamp(next.Goods, Math.Max(Used, 1), next.Total - Reserved) / (float)next.Total };
        if (next.Goods < Used || next.Total - next.Goods < Reserved)
            throw new InvalidDataException("改後的貨艙比例無法保留現有貨品與補給。");
        return next;
    }
}

// 目的位置 → 原船索引。只有新增的位置才使用新船型的預設值。
internal sealed record ShipRefit(int[] Rooms, int[] Gear, int[] CabinIds, int[] GearIds, FleetSpace Space)
{
    internal bool Rearranges => Rooms.Where((source, i) => source != i).Any() ||
        Gear.Where((source, i) => source != i).Any();
}

internal sealed partial record FleetShip
{
    internal bool KnownCabins { get; init; }
    internal string? LegacyTypeLockReason { get; init; }
    internal FleetSpace Space { get; init; }

    internal int CrewAfterRefit(ShipType target) => Math.Min(Crew,target.MaximumCrew);

    internal ShipRefit Plan(ShipType target, IReadOnlyDictionary<long,int>? edits = null)
    {
        if (target.Id == ShipId) return PlanLegacy(target,edits);
        if (target.RefitModelLockReason is { } unavailable) throw new InvalidDataException(unavailable);
        if (TypeLockReason is { } blocked) throw new InvalidDataException(blocked);
        if (target.Draw != Type.Draw)
            throw new InvalidDataException("此船型的划槳數值尚無可對照的存檔樣本，暫不開放跨划槳配置換型。");
        if (edits is { Count:>0 })
            throw new InvalidDataException("換型會重設裝備與艙室。請先更換船型，再編輯新配置。");
        var space = Space.Resize(target.Capacity - Stats[14].Base,
            target.CabinIds.Count(id => id == 118) - Cabins.Count(c => c.Id == 118));
        return new(Enumerable.Repeat(-1,target.CabinCount).ToArray(),
            Enumerable.Repeat(-1,target.EquipmentSlots.Length).ToArray(),target.CabinIds,target.EquipmentIds,space);
    }

    private string? LegacyRestriction(ShipType target)
    {
        if (!target.IsIncorporate) return "此船型不可收編。";
        if (target.Dlc != 0) return "尚未核對此船型所需的 DLC。";
        if (target.Hidden && target.Id != 1005) return "圖鑑外的船型尚未核對主角艦隊適用性。";
        if (LegacyTypeLockReason != null) return LegacyTypeLockReason;
        if (target.Draw != Type.Draw) return "划槳屬性與原船不同，無法沿用原有欄位。";
        if (Crew < target.MinimumCrew || Crew > target.MaximumCrew)
            return $"現有水手 {Crew} 人，新船需 {target.MinimumCrew}–{target.MaximumCrew} 人。可先用「分配水手與士氣」或「基礎數值 → 水手與船況」調整。";
        return null;
    }

    internal ShipRefit PlanLegacy(ShipType target, IReadOnlyDictionary<long,int>? edits = null)
    {
        bool changing = target.Id != ShipId;
        if (changing && LegacyRestriction(target) is string reason) throw new InvalidDataException(reason);

        int[] rooms = Enumerable.Range(0, Cabins.Length).ToArray();
        int[] gear = Enumerable.Range(0, Gear.Length).ToArray();
        if (changing)
        {
            // 甲板固定格順序不變，同樣大小的內艙保留位置。擴艙時先對應同類，避免重複填入預設艙。
            if (target.CabinCount < Cabins.Length || target.DeckCount < Type.DeckCount ||
                target.CabinCount - target.DeckCount < Cabins.Length - Type.DeckCount)
                throw new InvalidDataException("新船的甲板或內艙較少，無法保留原有艙室。");
            rooms = Enumerable.Repeat(-1, target.CabinCount).ToArray();
            int deck = 0;
            for (int i = 0; i < target.DeckCount && deck < Type.DeckCount; i++)
                if (target.CabinIds[i] == Cabins[deck].Id) rooms[i] = deck++;
            if (deck != Type.DeckCount) throw new InvalidDataException("無法保留原船的甲板與桅桿配置。");
            if (target.CabinCount - target.DeckCount == Cabins.Length - Type.DeckCount)
            {
                for (int i = Type.DeckCount; i < Cabins.Length; i++)
                    rooms[i - Type.DeckCount + target.DeckCount] = i;
            }
            else
            {
                var free = Enumerable.Range(target.DeckCount, target.CabinCount - target.DeckCount).ToList();
                foreach (int i in Enumerable.Range(Type.DeckCount, Cabins.Length - Type.DeckCount))
                {
                    int match = free.FindIndex(j => target.CabinIds[j] == Cabins[i].Id);
                    if (match < 0) continue;
                    rooms[free[match]] = i;
                    free.RemoveAt(match);
                }
                for (int i = Type.DeckCount; i < Cabins.Length; i++)
                {
                    if (rooms.Contains(i)) continue;
                    int match = free.FindIndex(j => !target.Fixed(j));
                    if (match < 0 || Type.Fixed(i))
                        throw new InvalidDataException("無法保留原有的固定艙和內艙。");
                    rooms[free[match]] = i;
                    free.RemoveAt(match);
                }
            }
            gear = target.EquipmentSlots.Select((kind, i) =>
            {
                int index = target.EquipmentSlots.Take(i).Count(k => k == kind);
                return Array.FindIndex(Gear, s => s.Kind == kind && s.SlotIndex == index);
            }).ToArray();
            if (gear.Count(n => n >= 0) != Gear.Length)
                throw new InvalidDataException("新船缺少現有船裝所需的槽位。");
        }
        var ids = rooms.Select((source, i) => source < 0 ? target.CabinIds[i] :
            edits?.GetValueOrDefault(Cabins[source].Guid, Cabins[source].Id) ?? Cabins[source].Id).ToArray();
        var equipment = gear.Select((source, i) => source < 0 ? target.EquipmentIds[i] : Gear[source].Id).ToArray();
        if (changing)
        {
            for (int i = 0; i < ids.Length; i++)
            {
                if (target.Fixed(i) && target.CabinIds[i] != ids[i])
                    throw new InvalidDataException($"第 {i+1} 艙與新船型的固定艙不符。");
                if (target.Fixed(i) && rooms[i] >= 0 && Cabins[rooms[i]].Id != ids[i])
                    throw new InvalidDataException($"第 {i+1} 艙為新船型的保護位置。");
            }
            // 新增槽若與保留的唯一類別衝突，僅可改用本船型同槽型的另一項原廠預設。
            for (int i = 0; i < gear.Length; i++)
            {
                if (gear[i] >= 0 || !ShipGearCatalog.Items.TryGetValue(equipment[i], out var item) || !item.Unique ||
                    !Gear.Any(g => g.Current.Type == item.Type)) continue;
                int other = target.EquipmentIds.FirstOrDefault(id => ShipGearCatalog.Items.TryGetValue(id, out var part) &&
                    part.Kind == item.Kind && !part.Unique);
                if (other != 0) equipment[i] = other;
            }
            if (!ShipGearCatalog.Fits(target.EquipmentSlots, equipment))
                throw new InvalidDataException("新船預設裝備與現有船裝衝突。");
        }
        foreach (var group in ids.GroupBy(id => id))
            if (group.Count() > Cabins.Count(c => c.Id == group.Key) &&
                FleetCatalog.Cabins.TryGetValue(group.Key, out var cabin) && cabin.Editable && group.Count() > cabin.Limit)
                throw new InvalidDataException($"每艘船最多可配置 {cabin.Limit} 間{cabin.Name}。");
        if (ids.Count(id => id == 115) < Cabins.Count(c => c.Id == 115) && Crew > (changing ? target.MaximumCrew : Stats[8].Base))
            throw new InvalidDataException("現有人數超過船型基礎上限，無法拆除休息室。");
        var space = Space.Resize(target.Capacity - Type.Capacity, ids.Count(id => id == 118) - Cabins.Count(c => c.Id == 118));
        return new(rooms, gear, ids, equipment, space);
    }
}
