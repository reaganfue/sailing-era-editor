using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace SailingEra;

[Flags]
internal enum FleetEffect { None = 0, Supply = 1, Aging = 2, Hull = 4, Morale = 8, Rigging = 16, Coins = 32, Experience = 64 }

internal sealed partial class RunningGame
{
    private sealed record Meter(nint Property, Gauge Gauge);
    private sealed record Hull(nint Ship, long Guid, int Type, bool Flagship, nint Property, int Value, int Maximum,
        int Original, Hull? Next, Meter? Morale, Meter? Sail, Meter? Rudder);

    private static ShipReading? Readings(Hull? h) => h == null ? null :
        new(h.Type, h.Flagship, h.Value, h.Maximum, h.Original, Readings(h.Next),
            h.Morale?.Gauge, h.Sail?.Gauge, h.Rudder?.Gauge);

    private static bool SameShips(Hull? a, Hull? b)
    {
        while (a != null && b != null)
        {
            if (a.Ship != b.Ship || a.Guid != b.Guid || a.Property != b.Property || a.Type != b.Type ||
                a.Flagship != b.Flagship || a.Morale?.Property != b.Morale?.Property ||
                a.Sail?.Property != b.Sail?.Property || a.Rudder?.Property != b.Rudder?.Property) return false;
            a = a.Next;
            b = b.Next;
        }
        return a == null && b == null;
    }

    internal static int SupplySpace(long total, float ratio, int used)
    {
        if (total is <= 0 or > 4096 || !float.IsFinite(ratio) || ratio is < 0 or > 1 || used < 0) return 0;
        int goods = (int)Math.Round(total * ratio, MidpointRounding.ToEven);
        return goods < used ? 0 : (int)total - goods;
    }

    private static int SlotsFor(long amount) => (int)((amount + VoyageResources.PerSlot - 1) / VoyageResources.PerSlot);

    // 先保留增加的補給格。第二步未送出時，只能退回仍屬於同一艦隊且原量未變的預留。
    private bool SetSupply(SafeProcessHandle handle, nint image, Frame before, long target, CancellationToken stop)
    {
        if (before.Data.Supply < 0 || target <= before.Data.Supply || target > (long)before.SupplySlots * VoyageResources.PerSlot ||
            before.Reserved != SlotsFor(before.Data.Supply) || stop.IsCancellationRequested) return false;
        long slots = SlotsFor(target);
        var hold = before.Visit.Hold;
        var expected = before with { Reserved = (int)slots };
        bool extra = slots != before.Reserved;
        if (extra && (!WriteProcessMemory(handle, hold + 0x28, in slots, 4, out var length) || length != 4)) return false;
        bool done = false;
        try
        {
            if (Snapshot(handle, image) != expected || stop.IsCancellationRequested) return false;
            done = WriteProcessMemory(handle, before.Visit.Supply + 0x18, in target, 8, out var written) && written == 8;
            return done;
        }
        finally
        {
            if (extra && !done && SameReservation(Snapshot(handle, image), expected))
            {
                long previous = before.Reserved;
                if (!WriteProcessMemory(handle, hold + 0x28, in previous, 4, out var n) || n != 4 ||
                    !SameReservation(Snapshot(handle, image), before)) throw new InvalidDataException("補給格復原未確認。");
            }
        }
    }

    // 同一份預留不受跨日、其他餘額或船體受損影響。換人、換船隊、補給變動時不可回寫舊格數。
    private static bool SameReservation(Frame? actual, Frame expected) =>
        actual != null && actual.Visit == expected.Visit && actual.Data.Hero == expected.Data.Hero &&
        actual.Data.Port == expected.Data.Port && actual.Reserved == expected.Reserved &&
        actual.Data.Supply == expected.Data.Supply;

    // 比較兩次讀值之間的累計收入差。即使同一輪同時付款及收入，也不抹掉收入。
    internal sealed record BalanceFloor(long Value, long Earned)
    {
        internal BalanceFloor? Observe(long value, long earned)
        {
            if (value < 0 || Value < 0 || Earned < 0 || earned < Earned || earned - Earned > long.MaxValue - Value)
                return null;
            return new(Math.Max(value, Value + (earned - Earned)), earned);
        }
    }

    internal sealed record Watch(Guid Session, FleetEffect Effects, int SupplySlots,
        BalanceFloor? Coins, BalanceFloor? Experience)
    {
        internal static Watch Start(Status game, FleetEffect effects, Watch? previous = null)
        {
            if (previous?.Session != game.Session) previous = null;
            return new(game.Session, effects, game.SupplySlots,
                effects.HasFlag(FleetEffect.Coins) ? previous?.Coins ?? new(game.Data!.Coins, game.EarnedCoins) : null,
                effects.HasFlag(FleetEffect.Experience) ? previous?.Experience ?? new(game.Data!.Experience, game.EarnedExperience) : null);
        }

        // 只從當前場景建立新控制。單一項目暫不可用時，其他項目仍可繼續。
        internal static Watch? Bind(Status? game, FleetEffect requested, Watch? previous)
        {
            if (game?.Data == null || game.Bridge || game.Session == Guid.Empty || requested == FleetEffect.None)
                return null;
            if (game.Data.Port != 0 || game.Battle || !game.SupplyValid) requested &= ~FleetEffect.Supply;
            if (game.ShipCount == 0) requested &= ~(FleetEffect.Aging | FleetEffect.Hull);
            if (!game.HasGauges(FleetEffect.Morale)) requested &= ~FleetEffect.Morale;
            if (!game.HasGauges(FleetEffect.Rigging)) requested &= ~FleetEffect.Rigging;
            if (game.Data.Coins < 0 || game.EarnedCoins < 0) requested &= ~FleetEffect.Coins;
            if (game.Data.Experience < 0 || game.EarnedExperience < 0) requested &= ~FleetEffect.Experience;
            if (requested == FleetEffect.None) return null;
            var next = Start(game, requested, previous);
            return next.Accepts(game) ? next : null;
        }

        internal long? SupplyTarget(Status game) =>
            Effects.HasFlag(FleetEffect.Supply) && Accepts(game) && game.Data!.Supply < game.SupplyLimit
                ? game.SupplyLimit : null;

        internal bool Accepts(Status game) => Session != Guid.Empty && Session == game.Session && !game.Bridge &&
            game.Data != null && Effects != FleetEffect.None &&
            (!Effects.HasFlag(FleetEffect.Supply) || game.Data.Port == 0 && game.SupplyValid &&
                !game.Battle && SupplySlots == game.SupplySlots) &&
            ((Effects & (FleetEffect.Aging | FleetEffect.Hull)) == 0 || game.ShipCount > 0) &&
            ((Effects & (FleetEffect.Morale | FleetEffect.Rigging)) == 0 || game.HasGauges(Effects)) &&
            (Coins == null || Coins.Observe(game.Data.Coins, game.EarnedCoins) != null) &&
            (Experience == null || Experience.Observe(game.Data.Experience, game.EarnedExperience) != null);
    }

    internal static (int Value, int Maximum) RestoreHull(int value, int maximum, int original, FleetEffect effects)
    {
        // 沉沒、特殊高值及不完整資料均不介入，原始值永不覆寫。
        if (value <= 0 || value > maximum || original <= 0) return (value, maximum);
        if (effects.HasFlag(FleetEffect.Aging)) maximum = Math.Max(maximum, original);
        return (effects.HasFlag(FleetEffect.Hull) ? maximum : value, maximum);
    }

    internal sealed record Observation(Status Game, Watch? Watch, string? Issue = null);

    internal Observation Poll(Watch watch, CancellationToken stop)
    {
        lock (gate)
        {
            var game = Detect(true);
            if (stop.IsCancellationRequested || !watch.Accepts(game) || current is not { } frame || checkedBuild is not { } build)
                return new(game, null);
            var supplyTarget = watch.SupplyTarget(game);
            watch = watch with
            {
                Coins = watch.Coins?.Observe(frame.Data.Coins, frame.EarnedCoins),
                Experience = watch.Experience?.Observe(frame.Data.Experience, frame.EarnedExperience)
            };
            bool refundCoins = watch.Coins?.Value > frame.Data.Coins;
            bool refundExp = watch.Experience?.Value > frame.Data.Experience;
            bool morale = watch.Effects.HasFlag(FleetEffect.Morale);
            bool rigging = watch.Effects.HasFlag(FleetEffect.Rigging);
            bool repair = watch.Effects.HasFlag(FleetEffect.Hull) && game.Damaged != 0 ||
                          watch.Effects.HasFlag(FleetEffect.Aging) && game.Aged != 0;
            for (var h = frame.Hulls; !repair && h != null; h = h.Next)
                repair = h.Value > 0 && (morale && h.Morale?.Gauge.NeedsFill == true ||
                    rigging && (h.Rudder?.Gauge.NeedsFill == true || h.Sail?.Gauge.NeedsFill == true));
            if (supplyTarget == null && !repair && !refundCoins && !refundExp) return new(game, watch);

            Observation Failed() => new(Detect(true), null, "無法確認全部變更。已停止控制，請核對當局餘額及船況。");
            try
            {
                using var process = Process.GetProcessById(build.Id);
                if (process.StartTime.ToUniversalTime() != build.Started || process.ProcessName != "SailingEra") return Failed();
                using var handle = OpenProcess(0x0010 | 0x0020 | 0x0008, false, process.Id);
                if (handle.IsInvalid || process.HasExited || stop.IsCancellationRequested ||
                    Directory.GetFiles(@"\\.\pipe\", RealtimeRequest.Name).Length != 0)
                    return Failed();
                // 核對期間剛好換場或艙位重算，尚未送出任何變更，下一輪依新資料再判斷。
                if (Snapshot(handle, build.Base) != frame) return new(Detect(true), null);
                if (refundCoins)
                {
                    long target = watch.Coins!.Value;
                    if (stop.IsCancellationRequested ||
                        !WriteProcessMemory(handle, frame.Visit.Coins + 0x18, in target, 8, out var n) || n != 8) return Failed();
                    frame = frame with { Data = frame.Data with { Coins = target } };
                }
                if (refundExp)
                {
                    long target = watch.Experience!.Value;
                    if (Snapshot(handle, build.Base) != frame || stop.IsCancellationRequested ||
                        !WriteProcessMemory(handle, frame.Visit.Experience + 0x18, in target, 8, out var n) || n != 8) return Failed();
                    frame = frame with { Data = frame.Data with { Experience = target } };
                }
                if (supplyTarget is long targetSupply)
                {
                    if (Snapshot(handle, build.Base) != frame) return Failed();
                    if (!SetSupply(handle, build.Base, frame, targetSupply, stop)) return Failed();
                    frame = frame with { Reserved = SlotsFor(targetSupply), Data = frame.Data with { Supply = targetSupply } };
                }
                if (repair)
                {
                    for (var h = frame.Hulls; h != null; h = h.Next)
                    {
                        if (h.Value <= 0) continue;
                        if (morale && !FillMeter(h, FleetEffect.Morale, false) ||
                            rigging && (!FillMeter(h, FleetEffect.Rigging, true) || !FillMeter(h, FleetEffect.Rigging, false)))
                            return Failed();
                        var (value, maximum) = RestoreHull(h.Value, h.Maximum, h.Original, watch.Effects);
                        if (value == h.Value && maximum == h.Maximum) continue;
                        if (Snapshot(handle, build.Base) != frame || stop.IsCancellationRequested) return Failed();
                        // 兩個控制獨立。僅在兩欄都需修改時才一起寫入，永遠保留 OriginData。
                        bool both = value != h.Value && maximum != h.Maximum;
                        int offset = value == h.Value ? 0x1C : 0x18;
                        nuint size = both ? 8u : 4u;
                        long amount = both ? ((long)maximum << 32) | (uint)value : value == h.Value ? maximum : value;
                        if (!WriteProcessMemory(handle, h.Property + offset, in amount, size, out var written) || written != size)
                            return Failed();
                        frame = frame with { Hulls = Replace(frame.Hulls!, h, item => item with { Value = value, Maximum = maximum }) };
                    }
                }
                bool FillMeter(Hull h, FleetEffect effect, bool sail)
                {
                    var meter = effect == FleetEffect.Morale ? h.Morale : sail ? h.Sail : h.Rudder;
                    if (meter == null) return false;
                    if (!meter.Gauge.NeedsFill) return true;
                    long amount = meter.Gauge.Maximum;
                    if (Snapshot(handle, build.Base) != frame || stop.IsCancellationRequested ||
                        !WriteProcessMemory(handle, meter.Property + 0x18, in amount, 4, out var n) || n != 4) return false;
                    var full = meter with { Gauge = meter.Gauge with { Value = meter.Gauge.Maximum } };
                    frame = frame with { Hulls = Replace(frame.Hulls!, h, item => effect == FleetEffect.Morale
                        ? item with { Morale = full } : sail ? item with { Sail = full } : item with { Rudder = full }) };
                    return true;
                }
                var after = Detect(true);
                return current == frame && watch.Accepts(after) ? new(after, watch) :
                    new(after, null, "回讀時艦隊狀態有變，已停止控制。請核對遊戲。");
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or
                IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException)
            {
                return Failed();
            }
        }

        static Hull Replace(Hull first, Hull target, Func<Hull,Hull> update) =>
            first.Property == target.Property ? update(first) : first with { Next = Replace(first.Next!, target, update) };
    }
}
