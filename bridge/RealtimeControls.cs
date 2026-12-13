using System;

namespace SailingEra;

internal interface ISupplyLock
{
    IntPtr Identity { get; }
    bool Locked { get; set; }
    bool External { get; }
}

internal sealed record Voyage(Guid SessionId, int HeroId, int PortId, long Coins, long Supply,
    string Blocked, ISupplyLock? Lock);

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
    private (Guid Player, int Hero, int Port, IntPtr Manager, bool Sailing) previous;
    private (float Original, float Applied)? speed;
    private ISupplyLock? supply;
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
        try { ReleaseSupply(); }
        finally { ReleaseSpeed(); }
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
        var key = (voyage.SessionId, voyage.HeroId, voyage.PortId, manager?.Identity ?? IntPtr.Zero, active);
        if (session == Guid.Empty || previous != key)
        {
            Restore();
            previous = key;
            session = Guid.NewGuid();
            current = game.Speed;
        }
        if (speed is { } applied && current != applied.Applied) speed = null;
        if (supply != null && !supply.Locked) supply = null;
        if (request == null) return Waiting;

        string message = active ? "海上航行中" : voyage.Blocked.Length > 0 ? voyage.Blocked : "遊戲暫停中。";
        if (request.Action != "Read")
        {
            if (!active || request.SessionId != session || request.ExpectedSpeed != current ||
                !request.Valid(InventoryServer.Build))
                message = "當局、場景或倍率已改變，未套用。";
            else switch (request.Action)
            {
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
        return new(RealtimeRequest.Version, InventoryServer.Build, session, voyage.HeroId, voyage.PortId,
            voyage.Coins, voyage.Supply, game.Speed, active, manager == null || manager.External || manager.Locked,
            speed.HasValue, supply != null, message);
    }
}
