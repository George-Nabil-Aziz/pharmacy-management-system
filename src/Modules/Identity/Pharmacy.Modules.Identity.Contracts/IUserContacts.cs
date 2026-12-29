using System.Data.Common;

namespace Pharmacy.Modules.Identity.Contracts;

/// <param name="IsConfirmed">The user used a link that was sent to this address.</param>
/// <param name="Language">ar or en, for e-mails.</param>
public sealed record UserContact(Guid UserId, string FullName, string Email, bool IsConfirmed, string Language);

/// <summary>E-mail addresses of active users, only for sending something to them.</summary>
public interface IUserContacts
{
    Task<IReadOnlyList<UserContact>> ListAsync(Guid organizationId, IReadOnlyCollection<Guid> userIds, DbTransaction? transaction, CancellationToken cancellationToken);
}
