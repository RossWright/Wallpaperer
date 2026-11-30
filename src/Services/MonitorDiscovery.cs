namespace Wallpaperer.Services;

public enum MonitorDiscovery
{
    Mutter,
    MonitorsFile,
    Avalonia,
}

public static class MonitorDiscoveryNames
{
    public const string Mutter = "mutter";
    public const string MonitorsFile = "monitors-file";
    public const string Avalonia = "avalonia";

    public static MonitorDiscovery Parse(string? value) => value switch
    {
        Avalonia => MonitorDiscovery.Avalonia,
        MonitorsFile => MonitorDiscovery.MonitorsFile,
        _ => MonitorDiscovery.Mutter,
    };

    public static string Format(MonitorDiscovery value) => value switch
    {
        MonitorDiscovery.Avalonia => Avalonia,
        MonitorDiscovery.MonitorsFile => MonitorsFile,
        _ => Mutter,
    };
}
