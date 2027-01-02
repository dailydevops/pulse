namespace NetEvolve.Pulse.Configurations;

using System;
using System.Globalization;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

/// <summary>
/// Value converters that store identifiers and timestamps in SQLite exactly like the ADO.NET provider
/// <c>NetEvolve.Pulse.SQLite</c>, so that both providers can work on the same tables.
/// </summary>
/// <remarks>
/// Timestamps are normalized to UTC before they are written, which keeps the ordinal order of the TEXT
/// values equal to their chronological order and lets EF Core translate comparisons and <c>ORDER BY</c>.
/// </remarks>
internal static class SqliteValueConverters
{
    /// <summary>Lowercase, hyphenated <see cref="Guid"/> text.</summary>
    public static readonly ValueConverter<Guid, string> Identifier = new(v => v.ToString(), v => Guid.Parse(v));

    /// <summary>
    /// The text format of <c>Microsoft.Data.Sqlite</c>, used by the outbox, audit and command dead letter tables.
    /// </summary>
    public static readonly ValueConverter<DateTimeOffset, string> Timestamp = new(
        v => v.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.FFFFFFFzzz", CultureInfo.InvariantCulture),
        v => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture)
    );

    /// <summary>The round-trip format used by the idempotency key table.</summary>
    public static readonly ValueConverter<DateTimeOffset, string> RoundTripTimestamp = new(
        v => v.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        v => DateTimeOffset.Parse(v, CultureInfo.InvariantCulture)
    );
}
