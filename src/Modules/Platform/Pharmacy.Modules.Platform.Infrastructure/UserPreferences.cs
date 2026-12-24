using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web;
using Pharmacy.Modules.Organization.Contracts;

namespace Pharmacy.Modules.Platform.Infrastructure;

/// <param name="Language">ar, en, or null to follow the organization.</param>
/// <param name="Theme">Light, Dark or System.</param>
public sealed record PreferencesRequest(string? Language, string? Theme);

/// <param name="EffectiveLanguage">The language to show: the user's choice, otherwise the organization's default.</param>
public sealed record Preferences(string? Language, string Theme, string EffectiveLanguage);

/// <summary>Language and theme of the signed-in user, loaded by the web app after sign-in on any device (US-10-20).</summary>
public sealed class UserPreferences(Db db, ISettingsReader settings, TimeProvider clock)
{
    private sealed record Row(string? Language, string Theme);

    public async Task<Preferences> GetAsync(Actor actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        await using var s = await db.OpenAsync(cancellationToken);
        var row = await s.FirstAsync("SELECT language, theme FROM platform.user_preferences WHERE organization_id = @o AND user_id = @u",
            r => new Row(r.IsDBNull(0) ? null : r.GetString(0), r.GetString(1)), ("o", actor.OrganizationId), ("u", actor.UserId)) ?? new Row(null, "System");
        return new Preferences(row.Language, row.Theme, row.Language ?? await settings.GetAsync(PharmacySettings.DefaultLanguage, actor.OrganizationId, null, cancellationToken));
    }

    public async Task<Result<Preferences>> SetAsync(Actor actor, PreferencesRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        var errors = new List<(string, string)>();
        if (request.Language is not (null or "ar" or "en")) errors.Add(("language", "SETTINGS.UNSUPPORTED_LANGUAGE"));
        if (request.Theme is not ("Light" or "Dark" or "System")) errors.Add(("theme", "SETTINGS.INVALID_THEME"));
        if (errors.Count > 0)
        {
            return Result<Preferences>.Failure(Errors.Validation([.. errors]));
        }

        await using (var s = await db.OpenAsync(cancellationToken))
        {
            await s.ExecuteAsync("""
                INSERT INTO platform.user_preferences (organization_id, user_id, language, theme, updated_at) VALUES (@o, @u, @l, @t, @now)
                ON CONFLICT (user_id) DO UPDATE SET language = EXCLUDED.language, theme = EXCLUDED.theme, updated_at = EXCLUDED.updated_at
                """, ("o", actor.OrganizationId), ("u", actor.UserId), ("l", request.Language), ("t", request.Theme), ("now", clock.GetUtcNow()));
        }

        return Result<Preferences>.Success(await GetAsync(actor, cancellationToken));
    }
}
