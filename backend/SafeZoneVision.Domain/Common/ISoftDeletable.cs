namespace SafeZoneVision.Domain.Common;

/// <summary>
/// Marks an entity as supporting logical (soft) deletion.
/// </summary>
/// <remarks>
/// Distinction between <c>IsActive</c> and <c>IsDeleted</c>:
/// <list type="bullet">
///   <item>
///     <description><c>IsActive</c> represents the operational state (enabled vs. paused/disabled for live monitoring).</description>
///   </item>
///   <item>
///     <description><c>IsDeleted</c> represents logical/soft deletion: the entity is hidden from active management lists
///     while remaining in the database to preserve referential integrity for historical <see cref="Entities.ViolationEvent"/> archive queries.</description>
///   </item>
/// </list>
/// </remarks>
public interface ISoftDeletable
{
    /// <summary>
    /// Logical delete flag. Soft-deleted entities are excluded from active management queries via <c>WhereNotDeleted()</c>
    /// but remain accessible in historical violation archive reads.
    /// </summary>
    bool IsDeleted { get; set; }

    /// <summary>
    /// UTC timestamp when the entity was logically deleted; <c>null</c> if not deleted.
    /// </summary>
    DateTime? DeletedAtUtc { get; set; }
}
