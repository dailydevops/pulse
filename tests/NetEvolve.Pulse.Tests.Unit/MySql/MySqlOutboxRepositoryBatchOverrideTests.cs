namespace NetEvolve.Pulse.Tests.Unit.MySql;

using global::MySql.Data.MySqlClient;
using Microsoft.Extensions.Options;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility.Outbox;
using NetEvolve.Pulse.Outbox;
using TUnit.Core;

/// <summary>
/// <see cref="IOutboxRepository"/> asks implementations to replace the one-round-trip-per-id default batch methods.
/// </summary>
[TestGroup("MySql")]
public sealed class MySqlOutboxRepositoryBatchOverrideTests
{
    [Test]
    [Arguments(nameof(IOutboxRepository.MarkAsCompletedAsync))]
    [Arguments(nameof(IOutboxRepository.MarkAsFailedAsync))]
    [Arguments(nameof(IOutboxRepository.MarkAsDeadLetterAsync))]
    public async Task BatchOverload_IsImplementedByTheRepository(string methodName)
    {
        var map = typeof(MySqlOutboxRepository).GetInterfaceMap(typeof(IOutboxRepository));
        var index = Array.FindIndex(map.InterfaceMethods, m =>
            m.Name == methodName && m.GetParameters()[0].ParameterType == typeof(IReadOnlyCollection<Guid>)
        );

        _ = await Assert.That(map.TargetMethods[index].DeclaringType).IsEqualTo(typeof(MySqlOutboxRepository));
    }

    [Test]
    public async Task BatchOverloads_WithoutIds_DoNotConnect(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Nothing listens at this address, so any connection attempt fails the test.
        var repository = new MySqlOutboxRepository(
            Options.Create(new OutboxOptions { ConnectionString = "Server=invalid.invalid;Database=pulse" }),
            TimeProvider.System
        );

        _ = await Assert
            .That(async () =>
            {
                await repository.MarkAsCompletedAsync([], cancellationToken).ConfigureAwait(false);
                await repository.MarkAsFailedAsync([], "error", cancellationToken).ConfigureAwait(false);
                await repository.MarkAsDeadLetterAsync([], "error", cancellationToken).ConfigureAwait(false);
            })
            .ThrowsNothing();
        // With an identifier the repository does connect, which proves that the calls above returned early.
        _ = await Assert
            .That(() => repository.MarkAsCompletedAsync([Guid.NewGuid()], cancellationToken))
            .Throws<MySqlException>();
    }
}
