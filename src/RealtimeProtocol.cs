using System;
using System.Text.Json.Serialization;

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
                Action is "Restore" or "SupplyOn" or "SupplyOff" or "HullOn" or "HullOff" or "AgeOn" or "AgeOff" && Speed == 0));
}

[Flags]
internal enum HullState { None = 0, Available = 1, Aging = 2, Repair = 4, Prevent = 8 }

internal sealed record RealtimeState(string Protocol, string Build, Guid SessionId, int HeroId,
    int PortId, long Coins, long Supply, float Speed, bool Active, bool SupplyLocked, bool OwnSpeed,
    bool OwnSupply, string Message,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] HullState Fleet = HullState.None)
{
    internal bool Valid(string build) => Protocol == RealtimeRequest.Version && Build == build &&
        Message != null && Message.Length <= 256 && PortId >= 0 && float.IsFinite(Speed) && Speed >= 0 &&
        (SessionId == Guid.Empty ? !Active && HeroId == 0 : HeroId > 0) &&
        (!Active || (PortId == 0 && Speed > 0)) && (!OwnSpeed || Active) &&
        (!OwnSupply || Active && SupplyLocked) &&
        (Fleet == HullState.None || (PortId == 0 && SessionId != Guid.Empty && Fleet.HasFlag(HullState.Available) &&
            ((int)Fleet & ~15) == 0 && (!Fleet.HasFlag(HullState.Prevent) || Fleet.HasFlag(HullState.Repair))));
}
