namespace ASPIRE.Common.Extensions.Logging;

/// <summary>
///     Destructures a <see cref="DbUpdateException"/> as any other exception, without its entries.
///     The entries reference the database context which tracks them, so destructuring them by reflection, as an exception without a destructurer of its own is destructured, walks the database context, its model, and its services, and stalls the request which logs the exception for many seconds.
///     The inner exception still names the row which the database refused.
/// </summary>
public sealed class DatabaseUpdateExceptionDestructurer : ExceptionDestructurer
{
    public override Type[] TargetTypes => [typeof(DbUpdateException), typeof(DbUpdateConcurrencyException)];
}
