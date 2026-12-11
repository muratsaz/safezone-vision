using SafeZoneVision.Domain.Common;

namespace SafeZoneVision.Application.Common.Extensions;

/// <summary>
/// Explicit soft-delete query helpers for active management screens.
/// Intentionally used instead of EF Core global query filters so historical <c>ViolationEvent</c>
/// archive queries always retain full <c>Camera</c>, <c>DangerZone</c>, and <c>ReviewedByUser</c> data.
/// </summary>
public static class SoftDeleteQueryableExtensions
{
    /// <summary>
    /// Filters out logically deleted (<c>IsDeleted == true</c>) entities for management queries.
    /// </summary>
    public static IQueryable<T> WhereNotDeleted<T>(this IQueryable<T> query)
        where T : class, ISoftDeletable
    {
        return query.Where(entity => !entity.IsDeleted);
    }
}
