using System;

namespace SailingEra;

internal interface ISupplyLock
{
    IntPtr Identity { get; }
    bool Locked { get; set; }
    bool External { get; }
}

internal interface IPlayerHulls
{
    IntPtr Identity { get; }
    bool PlayerOnly { get; }
    bool Locked { get; set; }
    bool Maintain(bool aging, bool repair);
}

internal sealed record Voyage(Guid SessionId, int HeroId, int PortId, long Coins, long Supply,
    string Blocked, ISupplyLock? Lock, IPlayerHulls? Hulls = null);

internal interface IVoyageGame
{
    Voyage? Read();
    float Speed { get; set; }
}

// 僅在遊戲主執行緒操作。每次進入可控制的航行場景，都要重新取得預覽。
internal sealed class RealtimeControls
{
    private readonly IVoyageGame game;
    private Guid session;
    private (Guid Player, int Hero, int Port, IntPtr Manager, bool Sailing, IntPtr Team) previous;
    private (float Original, float Applied)? speed;
    private ISupplyLock? supply;
    private IPlayerHulls? protection;
    private bool aging, repair;
    private static readonly RealtimeState Waiting = new(RealtimeRequest.Version, InventoryServer.Build,
        Guid.Empty, 0, 0, 0, 0, 0, false, false, false, false, "請先載入遊戲進度。");

    internal RealtimeControls(IVoyageGame game) => this.game = game;

    private void ReleaseSpeed()
    {
        if (speed is not { } owned) return;
        if (game.Speed == owned.Applied) game.Speed = owned.Original;
        speed = null;
    }

    private void ReleaseSupply()
    {
        if (supply is not { } owned) return;
        if (owned.Locked) owned.Locked = false;
        supply = null;
    }

    internal void Restore()
    {
        session = Guid.Empty;
        aging = repair = false;
        try { ReleaseProtection(); }
        finally
        {
            try { ReleaseSupply(); }
            finally { ReleaseSpeed(); }
        }
    }

    private void ReleaseProtection()
    {
        if (protection?.Locked == true) protection.Locked = false;
        protection = null;
    }

    internal RealtimeState Handle(RealtimeRequest? request)
    {
        if (session == Guid.Empty && request == null) return Waiting;
        var voyage = game.Read();
        if (voyage == null)
        {
            Restore();
            return Waiting;
        }
        var manager = voyage.Lock;
        float current = game.Speed;
        bool active = voyage.Blocked.Length == 0 && voyage.PortId == 0 && current > 0 && float.IsFinite(current);
        var hulls = voyage.PortId == 0 ? voyage.Hulls : null;
        var key = (voyage.SessionId, voyage.HeroId, voyage.PortId, manager?.Identity ?? IntPtr.Zero, active,
            hulls?.Identity ?? IntPtr.Zero);
        if (session == Guid.Empty || previous != key)
        {
            Restore();
            previous = key;
            session = Guid.NewGuid();
            current = game.Speed;
        }
        if (speed is { } applied && current != applied.Applied) speed = null;
        if (supply != null && !supply.Locked) supply = null;
        if (protection != null && (!protection.PlayerOnly || !protection.Locked || hulls?.PlayerOnly != true))
            ReleaseProtection();
        string message = active ? "海上航行中" : voyage.Blocked.Length > 0 ? voyage.Blocked : "遊戲暫停中。";
        if (request != null && request.Action != "Read")
        {
            bool ship = request.Action is "HullOn" or "HullOff" or "AgeOn" or "AgeOff";
            if ((ship ? hulls == null : !active) || request.SessionId != session || request.ExpectedSpeed != current ||
                !request.Valid(InventoryServer.Build))
                message = "當局、場景或倍率已改變，未套用。";
            else switch (request.Action)
            {
                case "AgeOn":
                case "AgeOff":
                    aging = request.Action == "AgeOn";
                    message = aging ? "已開啟老化上限回復。" : "已停止回復耐久上限。";
                    break;
                case "HullOn":
                    repair = true;
                    if (hulls!.PlayerOnly && !hulls.Locked)
                    {
                        protection = hulls;
                        hulls.Locked = true;
                        if (!hulls.Locked) protection = null;
                    }
                    message = protection == null ? "已開啟船體自動修復，未接管共用保護。" :
                        "已讀回玩家船體保護開關，實際傷害請在遊戲核對。";
                    break;
                case "HullOff":
                    repair = false;
                    ReleaseProtection();
                    message = "已停止船體保護與修復。";
                    break;
                case "Speed":
                    if (current != request.Speed)
                    {
                        speed = (speed?.Original ?? current, request.Speed);
                        game.Speed = request.Speed;
                        if (game.Speed != request.Speed) speed = null;
                    }
                    message = game.Speed == request.Speed ? "已讀回指定倍率。" : "倍率變動未確認。";
                    break;
                case "Restore":
                    ReleaseSpeed();
                    message = "已交回遊戲控制速度。";
                    break;
                case "SupplyOn":
                    if (manager == null || manager.External || manager.Locked)
                        message = "水糧已由遊戲或其他模組控制，未接管。";
                    else
                    {
                        supply = manager;
                        manager.Locked = true;
                        if (!manager.Locked) supply = null;
                        message = supply == null ? "水糧開關未確認。" : "已讀回水糧開關，請在跨日時核對存量。";
                    }
                    break;
                case "SupplyOff":
                    ReleaseSupply();
                    message = "已解除本工具的水糧控制。";
                    break;
            }
        }
        // 先執行本幀的開關要求，避免關閉後再修復一次。
        if ((aging || repair) && hulls?.Maintain(aging, repair) != true)
        {
            Restore();
            session = Guid.NewGuid();
            message = "無法核對主角艦隊，已解除本工具的當局控制。";
        }
        if (request == null) return Waiting;
        return new(RealtimeRequest.Version, InventoryServer.Build, session, voyage.HeroId, voyage.PortId,
            voyage.Coins, voyage.Supply, game.Speed, active, manager == null || manager.External || manager.Locked,
            speed.HasValue, supply != null, message, hulls == null ? HullState.None :
                HullState.Available | (aging ? HullState.Aging : 0) | (repair ? HullState.Repair : 0) |
                (protection != null ? HullState.Prevent : 0));
    }
}
