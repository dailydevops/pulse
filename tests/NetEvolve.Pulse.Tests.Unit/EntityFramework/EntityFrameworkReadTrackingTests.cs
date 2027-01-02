namespace NetEvolve.Pulse.Tests.Unit.EntityFramework;

using Microsoft.EntityFrameworkCore;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Audit;
using NetEvolve.Pulse.DeadLetter;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Audit;
using NetEvolve.Pulse.Extensibility.DeadLetter;
using NetEvolve.Pulse.Serialization;
using TUnit.Core;
using TUnit.Mocks;

/// <summary>
/// Read-only management queries must not fill the caller's change tracker.
/// </summary>
[TestGroup("EntityFramework")]
public sealed class EntityFrameworkReadTrackingTests
{
    [Test]
    public async Task AuditQueryAsync_DoesNotTrackReturnedRecords(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var context = new TestAuditStoreDbContext(
            new DbContextOptionsBuilder<TestAuditStoreDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );
        _ = context.AuditEntries.Add(new AuditRecord { Id = Guid.NewGuid(), CommandType = "Command" });
        _ = await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        context.ChangeTracker.Clear();

        var records = await new EntityFrameworkAuditManagement<TestAuditStoreDbContext>(context)
            .QueryAsync(new AuditFilter(), cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(records).Count().IsEqualTo(1);
        _ = await Assert.That(context.ChangeTracker.Entries().Count()).IsEqualTo(0);
    }

    [Test]
    public async Task CommandDeadLetterGetPendingAsync_DoesNotTrackReturnedEntries(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var context = new TestCommandDeadLetterDbContext(
            new DbContextOptionsBuilder<TestCommandDeadLetterDbContext>()
                .UseInMemoryDatabase(Guid.NewGuid().ToString())
                .Options
        );
        _ = context.CommandDeadLetterEntries.Add(
            new CommandDeadLetterEntry
            {
                Id = Guid.NewGuid(),
                CommandType = "Command",
                Payload = "{}",
            }
        );
        _ = await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        context.ChangeTracker.Clear();

        var management = new EntityFrameworkCommandDeadLetterManagement<TestCommandDeadLetterDbContext>(
            context,
            Mock.Of<IMediatorSendOnly>().Object,
            Mock.Of<IPayloadSerializer>().Object,
            TimeProvider.System
        );
        var entries = await management.GetPendingAsync(cancellationToken: cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(entries).Count().IsEqualTo(1);
        _ = await Assert.That(context.ChangeTracker.Entries().Count()).IsEqualTo(0);
    }
}
