namespace Pharmacy.BuildingBlocks.Application;

/// <summary>
/// One request sent with an <c>Idempotency-Key</c>. The endpoint gets it from <c>http.IdempotentRequest()</c> and the
/// service passes it to <c>db.TransactOnceAsync(request, ...)</c>.
/// </summary>
/// <param name="Endpoint">Method and route, for support questions.</param>
/// <param name="Hash">SHA-256 of the method, path, query and body: the same key with another hash is a client mistake (422).</param>
public sealed record IdempotentRequest(Guid OrganizationId, Guid UserId, Guid Key, string Endpoint, byte[] Hash)
{
    /// <summary>Set when the stored result was returned instead of running the operation again.</summary>
    public bool Replayed { get; set; }
}
