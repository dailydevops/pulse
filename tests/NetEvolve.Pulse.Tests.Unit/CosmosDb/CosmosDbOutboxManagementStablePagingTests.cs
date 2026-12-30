namespace NetEvolve.Pulse.Tests.Unit.CosmosDb;

using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Options;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility.Outbox;
using NetEvolve.Pulse.Outbox;
using TUnit.Core;

[TestGroup("CosmosDb")]
public sealed class CosmosDbOutboxManagementStablePagingTests
{
    private const string DefaultOrder = "ORDER BY c.updatedAt DESC OFFSET";
    private const string StableOrder = "ORDER BY c.updatedAt DESC, c.id DESC OFFSET";

    [Test]
    public async Task Options_UseStablePaging_DefaultsToFalse(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _ = await Assert.That(new CosmosDbOutboxOptions().UseStablePaging).IsFalse();
    }

    [Test]
    [Arguments(false, DefaultOrder)]
    [Arguments(true, StableOrder)]
    public async Task GetDeadLetterMessagesAsync_UsesExpectedOrderBy(
        bool useStablePaging,
        string expectedOrder,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (management, queryText) = Create(useStablePaging);

        _ = await management.GetDeadLetterMessagesAsync(10, 0, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(queryText.Value).Contains(expectedOrder);
    }

    [Test]
    [Arguments(false, null, DefaultOrder)]
    [Arguments(true, null, StableOrder)]
    [Arguments(false, OutboxMessageStatus.Failed, DefaultOrder)]
    [Arguments(true, OutboxMessageStatus.Failed, StableOrder)]
    public async Task GetMessagesAsync_UsesExpectedOrderBy(
        bool useStablePaging,
        OutboxMessageStatus? status,
        string expectedOrder,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var (management, queryText) = Create(useStablePaging);

        _ = await management.GetMessagesAsync(10, 0, status, cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(queryText.Value).Contains(expectedOrder);
    }

    private static (CosmosDbOutboxManagement Management, StrongBox<string?> QueryText) Create(bool useStablePaging)
    {
        var queryText = new StrongBox<string?>();
        var container = new FakeCosmosContainer
        {
            OnQueryIterator = (_, query, _) =>
            {
                queryText.Value = query.QueryText;
                return new FakeFeedIterator<CosmosDbOutboxDocument>([]);
            },
        };

        using var client = new FakeCosmosClient(container);

        return (
            new CosmosDbOutboxManagement(
                client,
                Options.Create(
                    new CosmosDbOutboxOptions { DatabaseName = "TestDb", UseStablePaging = useStablePaging }
                ),
                TimeProvider.System
            ),
            queryText
        );
    }
}
