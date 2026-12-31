namespace Pharmacy.Modules.Platform.Domain;

/// <summary>What the daily evaluation looks for (FR-10-017).</summary>
public static class SuspiciousRule
{
    public const string Voids = "ExcessiveVoids";
    public const string DiscountsAsked = "ExcessiveDiscountRequests";
    public const string DiscountsApproved = "ExcessiveDiscountApprovals";
    public const string AfterHours = "AfterHoursLogin";
    public const string FailedLogins = "FailedLoginBurst";
}

/// <summary>An audit entry or a sign-in that a finding rests on.</summary>
public sealed record FindingSource(Guid Id, DateTimeOffset At);

/// <summary>Something that one user did, or that happened with their account.</summary>
public sealed record UserAct(Guid UserId, FindingSource Source);

/// <param name="Threshold">The number that was exceeded, or for failed sign-ins reached. Null when a single event is enough.</param>
public sealed record SuspiciousFinding(string Rule, Guid UserId, int? Threshold, IReadOnlyList<FindingSource> Sources);

/// <summary>
/// The hours in which nobody should sign in, for example 23:00 to 07:00: from the first moment, up to but not including the last. Local time of
/// the branch, so an hour that comes twice when the clocks go back belongs to the same day both times.
/// </summary>
public sealed record AfterHours(TimeOnly Start, TimeOnly End)
{
    public bool Contains(TimeOnly local) => Start < End ? local >= Start && local < End : local >= Start || local < End;
}

/// <summary>The rules of suspicious activity of one business date (US-10-07). Pure: the same events always give the same findings.</summary>
public static class SuspiciousActivity
{
    public const int FailedLoginLimit = 5;
    public static readonly TimeSpan FailedLoginWindow = TimeSpan.FromMinutes(15);

    /// <summary>More than the threshold for one user; exactly the threshold is still normal.</summary>
    public static IEnumerable<SuspiciousFinding> MoreThan(string rule, int threshold, IEnumerable<UserAct> acts)
        => ByUser(acts).Where(u => u.Sources.Count > threshold).Select(u => new SuspiciousFinding(rule, u.UserId, threshold, u.Sources));

    /// <summary>One finding for each user with all their sign-ins of the date inside the hours.</summary>
    public static IEnumerable<SuspiciousFinding> SignInsAfterHours(DateOnly date, TimeZoneInfo zone, AfterHours hours, IEnumerable<UserAct> signIns)
        => ByUser(signIns.Where(a => DateOf(a.Source.At, zone) == date && hours.Contains(TimeOnly.FromDateTime(TimeZoneInfo.ConvertTime(a.Source.At, zone).DateTime))))
            .Select(u => new SuspiciousFinding(SuspiciousRule.AfterHours, u.UserId, null, u.Sources));

    /// <summary>
    /// Five or more failures of one user within 15 minutes. A burst belongs to the date on which a fifth failure came, also when it began before
    /// midnight. The failures must reach back 15 minutes before the date.
    /// </summary>
    public static IEnumerable<SuspiciousFinding> FailedSignIns(DateOnly date, TimeZoneInfo zone, IEnumerable<UserAct> failures)
    {
        foreach (var (user, sources) in ByUser(failures))
        {
            var burst = new SortedSet<int>();
            for (var last = FailedLoginLimit - 1; last < sources.Count; last++)
            {
                if (DateOf(sources[last].At, zone) == date && sources[last].At - sources[last - FailedLoginLimit + 1].At <= FailedLoginWindow)
                {
                    burst.UnionWith(Enumerable.Range(last - FailedLoginLimit + 1, FailedLoginLimit));
                }
            }

            if (burst.Count > 0)
            {
                yield return new SuspiciousFinding(SuspiciousRule.FailedLogins, user, FailedLoginLimit, [.. burst.Select(i => sources[i])]);
            }
        }
    }

    public static DateOnly DateOf(DateTimeOffset at, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(at, zone).DateTime);

    private static IEnumerable<(Guid UserId, List<FindingSource> Sources)> ByUser(IEnumerable<UserAct> acts)
        => acts.GroupBy(a => a.UserId).Select(g => (g.Key, g.Select(a => a.Source).OrderBy(x => x.At).ThenBy(x => x.Id).ToList()));
}
