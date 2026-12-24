namespace Pharmacy.Modules.Identity.Domain;

/// <summary>A short name such as "Chrome on Windows", so a person can recognize a session. A guess, never used for a decision.</summary>
public static class DeviceLabel
{
    // Order matters: Edge and Opera also say Chrome, Chrome also says Safari, Android also says Linux, iPhones also say Mac OS X.
    private static readonly (string Token, string Name)[] Browsers =
        [("Edg", "Edge"), ("OPR/", "Opera"), ("Firefox/", "Firefox"), ("Chrome/", "Chrome"), ("Safari/", "Safari")];

    private static readonly (string Token, string Name)[] Systems =
        [("Windows", "Windows"), ("Android", "Android"), ("iPhone", "iPhone"), ("iPad", "iPad"), ("Mac OS X", "macOS"), ("Linux", "Linux")];

    public static string From(string? userAgent)
        => (Find(Browsers, userAgent), Find(Systems, userAgent)) switch
        {
            (null, null) => "Unknown device",
            (var browser, null) => browser,
            (null, var system) => system,
            var (browser, system) => $"{browser} on {system}",
        };

    private static string? Find((string Token, string Name)[] known, string? userAgent)
        => userAgent is null ? null : known.FirstOrDefault(k => userAgent.Contains(k.Token, StringComparison.Ordinal)).Name;
}
