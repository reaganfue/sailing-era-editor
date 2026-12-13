using System;

namespace SailingEra;

internal sealed record RealtimeRequest(string Protocol, string Build, Guid SessionId,
    string Action, float ExpectedSpeed, float Speed)
{
    internal const string Version = "SailingEra.Controls/1";
    internal const string Name = "SailingEra.Controls";

    internal bool Valid(string build) => Protocol == Version && Build == build &&
        (Action == "Read" ? SessionId == Guid.Empty && ExpectedSpeed == 0 && Speed == 0 :
            SessionId != Guid.Empty && float.IsFinite(ExpectedSpeed) && ExpectedSpeed > 0 &&
            (Action == "Speed" ? Speed is 0.5f or 1 or 2 or 3 or 5 :
                Action is "Restore" or "SupplyOn" or "SupplyOff" && Speed == 0));
}

internal sealed record RealtimeState(string Protocol, string Build, Guid SessionId, int HeroId,
    int PortId, long Coins, long Supply, float Speed, bool Active, bool SupplyLocked, bool OwnSpeed,
    bool OwnSupply, string Message)
{
    internal bool Valid(string build) => Protocol == RealtimeRequest.Version && Build == build &&
        Message != null && Message.Length <= 256 && PortId >= 0 && float.IsFinite(Speed) && Speed >= 0 &&
        (SessionId == Guid.Empty ? !Active && HeroId == 0 : HeroId > 0) &&
        (!Active || (PortId == 0 && Speed > 0)) && (!OwnSpeed || Active) &&
        (!OwnSupply || Active && SupplyLocked);
}
