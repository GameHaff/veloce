namespace Veloce.Core.Configuration;

public enum GameMonitoringMode
{
    Always,
    Scheduled,
    LaunchOnly
}

public readonly record struct GameMonitoringPolicy(GameMonitoringMode Mode, TimeOnly Start, TimeOnly End)
{
    public bool AllowsDiscovery(TimeOnly localTime) => Mode switch
    {
        GameMonitoringMode.LaunchOnly => false,
        GameMonitoringMode.Scheduled when Start < End => localTime >= Start && localTime < End,
        GameMonitoringMode.Scheduled when Start > End => localTime >= Start || localTime < End,
        GameMonitoringMode.Scheduled => false,
        _ => true
    };
}
