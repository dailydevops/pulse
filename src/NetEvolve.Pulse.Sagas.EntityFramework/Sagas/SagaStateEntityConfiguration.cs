namespace NetEvolve.Pulse.Sagas;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

/// <summary>
/// Maps <see cref="SagaStateEntity"/>. Apply it in <c>OnModelCreating</c> of the <see cref="DbContext"/> which is
/// used by <see cref="EntityFrameworkSagaRepository{TState}"/>.
/// </summary>
/// <remarks>
/// The table is <c>pulse.SagaState</c>; providers without schema support ignore the schema. To use another name,
/// call <c>ToTable</c> after applying this configuration.
/// </remarks>
public sealed class SagaStateEntityConfiguration : IEntityTypeConfiguration<SagaStateEntity>
{
    // Keeps the composite primary key within the index size limits of SQL Server (900 bytes) and MySQL (3072 bytes).
    private const int SagaTypeMaxLength = 400;

    /// <inheritdoc />
    public void Configure(EntityTypeBuilder<SagaStateEntity> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        _ = builder.ToTable("SagaState", "pulse");
        _ = builder.HasKey(e => new { e.SagaType, e.CorrelationId });
        _ = builder.Property(e => e.SagaType).HasMaxLength(SagaTypeMaxLength);
        _ = builder.Property(e => e.CorrelationId).ValueGeneratedNever();
        _ = builder.Property(e => e.StateJson).IsRequired();
    }
}
