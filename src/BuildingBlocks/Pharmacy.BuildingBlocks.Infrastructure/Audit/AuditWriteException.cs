using System.Data.Common;

namespace Pharmacy.BuildingBlocks.Infrastructure.Audit;

/// <summary>The audit entry could not be stored, so the change it belongs to must not be committed (FR-10-001).</summary>
public sealed class AuditWriteException(string action, Exception inner) : DbException($"The audit entry {action} could not be written.", inner);
