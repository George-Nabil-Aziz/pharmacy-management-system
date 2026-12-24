using System.Net;

namespace Pharmacy.BuildingBlocks.Application;

/// <summary>
/// Where the current request came from, for the audit log (FR-10-002). It flows with the request instead of being passed
/// through every service, so no module can forget it. Null outside a request: background jobs and commands.
/// </summary>
public sealed record RequestSource(IPAddress? IpAddress, string? UserAgent)
{
    private static readonly AsyncLocal<RequestSource?> Value = new();

    public static RequestSource? Current
    {
        get => Value.Value;
        set => Value.Value = value;
    }
}
