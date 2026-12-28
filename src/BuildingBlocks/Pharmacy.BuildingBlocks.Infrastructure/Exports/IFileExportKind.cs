using System.Text.Json;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;

namespace Pharmacy.BuildingBlocks.Infrastructure.Exports;

/// <summary>
/// A kind of file that a background job makes for one user. A module registers it with
/// <c>services.AddSingleton&lt;IFileExportKind, …&gt;()</c>, and its own endpoint asks for a file with <see cref="FileExports.RequestAsync"/>.
/// State, list and download are the same for all kinds (<c>/api/v1/exports</c>).
/// </summary>
public interface IFileExportKind
{
    /// <summary>For example <c>report</c>. The web application has a name for it (<c>exports:kinds</c>).</summary>
    string Kind { get; }

    /// <summary>How long the finished file can be downloaded.</summary>
    TimeSpan Lifetime { get; }

    /// <summary>
    /// Null when this user may have this file. Asked when it is requested, when it is made and at every look at it, each time with the
    /// permissions of that moment. <see cref="ExportAccess.Require"/> is enough for most kinds.
    /// </summary>
    Error? Check(Actor actor, FileExport export);

    /// <summary>
    /// Writes the file from the start; it may be called again after a failure or a restart. Write row by row
    /// (<see cref="DbSession.StreamAsync{T}"/>, <see cref="CsvLines"/>), never the whole file in memory. A failure ends the export with
    /// its code; an exception is tried again, at most three times.
    /// </summary>
    /// <param name="actor">The requester with the present permissions and branches.</param>
    Task<Result<ExportedFile>> WriteAsync(Actor actor, FileExport export, Stream output, CancellationToken cancellationToken);

    /// <summary>In the transaction that ends the export, for audit and access log. <see cref="FileExport.Status"/> is <c>Completed</c> or <c>Failed</c>.</summary>
    Task OnFinishedAsync(DbSession s, Actor actor, FileExport export) => Task.CompletedTask;

    /// <summary>In a transaction before the file is sent. Without its success nothing is sent.</summary>
    Task OnDownloadAsync(DbSession s, Actor actor, FileExport export) => Task.CompletedTask;
}

/// <param name="FileName">What the browser saves it as. It also stands in lists and notifications, so never a name of a patient.</param>
public sealed record ExportedFile(string FileName, string ContentType, long RowCount);

public static class ExportStatus
{
    public const string Queued = "Queued";
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
    public const string Expired = "Expired";
}

/// <param name="Parameters">JSON; read it with <see cref="Read{T}"/>.</param>
/// <param name="CorrelationId">Of the request, so that all its audit entries have the same.</param>
public sealed record FileExport(
    Guid Id, Guid OrganizationId, Guid? BranchId, Guid RequestedBy, string Kind, string Parameters, string CorrelationId, string Status, string? FileName, string? ContentType,
    long? RowCount, long? SizeBytes, string? FailureCode, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt, DateTimeOffset? ExpiresAt)
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The file on the disk; only while it is written and until it expires.</summary>
    internal Guid? FileId { get; init; }

    internal int Attempts { get; init; }

    public T Read<T>() => JsonSerializer.Deserialize<T>(Parameters, Json)!;
}

/// <summary>What the requester sees.</summary>
/// <param name="FailureCode">An error code with a text, only when it failed.</param>
public sealed record FileExportView(
    Guid Id, string Kind, Guid? BranchId, string Status, string? FileName, long? RowCount, long? SizeBytes, string? FailureCode, DateTimeOffset RequestedAt, DateTimeOffset? CompletedAt, DateTimeOffset? ExpiresAt)
{
    public static FileExportView Of(FileExport e)
    {
        ArgumentNullException.ThrowIfNull(e);
        return new(e.Id, e.Kind, e.BranchId, e.Status, e.FileName, e.RowCount, e.SizeBytes, e.FailureCode, e.RequestedAt, e.CompletedAt, e.ExpiresAt);
    }
}

public static class ExportAccess
{
    /// <summary>All permissions and, when the file belongs to one branch, that branch. The errors are those of the authorization of a request.</summary>
    public static Error? Require(Actor actor, Guid? branchId, params IEnumerable<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return !permissions.All(actor.Can) ? new Error("IDENTITY.PERMISSION_DENIED", "You do not have permission to do this.", ErrorKind.Forbidden)
            : branchId is { } branch && !actor.HasBranch(branch) ? new Error("IDENTITY.BRANCH_ACCESS_DENIED", "You do not have access to this branch.", ErrorKind.Forbidden)
            : null;
    }
}
