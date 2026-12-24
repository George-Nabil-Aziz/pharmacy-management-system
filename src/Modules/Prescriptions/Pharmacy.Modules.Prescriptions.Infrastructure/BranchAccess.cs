using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Pharmacy.BuildingBlocks.Application;
using Pharmacy.BuildingBlocks.Domain;
using Pharmacy.BuildingBlocks.Infrastructure.Database;
using Pharmacy.BuildingBlocks.Web.Authorization;
using Pharmacy.Modules.Patients.Contracts;
using Pharmacy.Modules.Prescriptions.Domain;

namespace Pharmacy.Modules.Prescriptions.Infrastructure;

/// <summary>Who works with a prescription, in which branch and through which endpoint.</summary>
public sealed record BranchAccess(Actor Actor, Guid BranchId, string Endpoint)
{
    /// <summary>The branch of the route; the authorization check made sure that the user has it.</summary>
    public ActorBranch Branch => Actor.Branches.First(b => b.Id == BranchId);

    /// <summary>The business date of the branch (BR-G-23).</summary>
    public DateOnly Today(TimeProvider clock) => new BusinessCalendar(clock).BusinessDateNow(Branch.TimeZone);

    /// <summary>Null when a prescription of this date is valid today.</summary>
    internal Error? CheckDate(TimeProvider clock, DateOnly prescriptionDate, int validityDays)
    {
        var today = Today(clock);
        return prescriptionDate > today ? PrescriptionErrors.DateInFuture
            : Validity.IsExpired(Validity.ExpiresOn(prescriptionDate, validityDays), today) ? PrescriptionErrors.AlreadyExpired
            : null;
    }

    public static BranchAccess Of(HttpContext http, Guid branchId)
    {
        ArgumentNullException.ThrowIfNull(http);
        http.Response.Headers.CacheControl = "no-store"; // the answer may contain medical data
        return new BranchAccess(http.Actor(), branchId, $"{http.Request.Method} {(http.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText}");
    }

    /// <summary>
    /// Records that the answer shows a prescription of this patient (BR-08-020). On an error answer with it and without the
    /// prescription. A prescription without a patient is not about a known person and is not logged.
    /// </summary>
    internal async Task<Error?> LogAsync(DbSession s, IMedicalAccessLog log, Guid? patientId)
        => patientId is not { } patient
            || await log.TryRecordAsync(s.Transaction!, new PrescriptionAccess(Actor.OrganizationId, BranchId, patient, Actor.UserId, Actor.FullName, Endpoint, Actor.CorrelationId), s.Ct)
            ? null
            : PrescriptionErrors.AccessLogUnavailable;
}
