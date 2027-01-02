namespace NetEvolve.Pulse.Tests.Unit.EntityFramework;

using Microsoft.EntityFrameworkCore;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.DeadLetter;
using NetEvolve.Pulse.Extensibility.DeadLetter;
using TUnit.Core;

/// <summary>
/// The ExceptionType column holds 500 characters. A longer value makes SQL Server, PostgreSQL and MySQL
/// reject the insert, which loses the dead letter.
/// </summary>
[TestGroup("EntityFramework")]
public sealed class EntityFrameworkCommandDeadLetterExceptionTypeLengthTests
{
    [Test]
    public async Task StoreAsync_WithLongExceptionTypeName_TruncatesToColumnLength(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var context = new TestCommandDeadLetterDbContext(
            new DbContextOptionsBuilder<TestCommandDeadLetterDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );
        var store = new EntityFrameworkCommandDeadLetterStore<TestCommandDeadLetterDbContext>(
            context,
            TimeProvider.System
        );
        var exception =
            new GenericFailureException<Dictionary<Guid, Dictionary<string, List<Dictionary<int, DateTimeOffset>>>>>();

        await store.StoreAsync("Command", "{}", exception, cancellationToken).ConfigureAwait(false);

        var entry = await context.CommandDeadLetterEntries.SingleAsync(cancellationToken).ConfigureAwait(false);
        _ = await Assert
            .That(entry.ExceptionType!.Length)
            .IsLessThanOrEqualTo(CommandDeadLetterSchema.MaxLengths.ExceptionType);
    }

    private sealed class GenericFailureException<T> : Exception
    {
        public GenericFailureException() { }

        public GenericFailureException(string message)
            : base(message) { }

        public GenericFailureException(string message, Exception innerException)
            : base(message, innerException) { }
    }
}
