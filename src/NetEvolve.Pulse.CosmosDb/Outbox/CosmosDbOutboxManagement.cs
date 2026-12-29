namespace NetEvolve.Pulse.Outbox;

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Options;
using NetEvolve.Pulse.Extensibility.Outbox;

/// <summary>
/// Azure Cosmos DB implementation of <see cref="IOutboxManagement"/> using the official
/// <c>Microsoft.Azure.Cosmos</c> SDK.
/// </summary>
/// <remarks>
/// Provides dead-letter inspection, message replay, and statistics queries against
/// the configured Cosmos DB container.
/// </remarks>
[SuppressMessage(
    "Reliability",
    "CA2007:Consider calling ConfigureAwait on the awaited task",
    Justification = "await using statements in library code; ConfigureAwait applied to all Task-returning awaits."
)]
internal sealed class CosmosDbOutboxManagement : IOutboxManagement
{
    /// <summary>
    /// Shared <see cref="QueryRequestOptions"/> for the cross-partition management and dashboard
    /// queries in this class. With the default partition key path <c>/id</c> these queries cannot
    /// target a single partition and fan out to every physical partition; enabling maximum
    /// parallelism keeps latency from scaling linearly with the partition count.
    /// </summary>
    private static readonly QueryRequestOptions ParallelQueryOptions = new() { MaxConcurrency = -1 };

    private readonly Container _container;
    private readonly TimeProvider _timeProvider;
    private readonly bool _enableTtl;
    private readonly string _orderBy;

    /// <summary>
    /// Initializes a new instance of the <see cref="CosmosDbOutboxManagement"/> class.
    /// </summary>
    /// <param name="cosmosClient">The Cosmos DB client.</param>
    /// <param name="options">The Cosmos DB outbox configuration options.</param>
    /// <param name="timeProvider">The time provider for timestamps.</param>
    public CosmosDbOutboxManagement(
        CosmosClient cosmosClient,
        IOptions<CosmosDbOutboxOptions> options,
        TimeProvider timeProvider
    )
    {
        ArgumentNullException.ThrowIfNull(cosmosClient);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var opts = options.Value;
        ArgumentException.ThrowIfNullOrWhiteSpace(opts.DatabaseName);
        ArgumentException.ThrowIfNullOrWhiteSpace(opts.ContainerName);
        opts.ThrowIfPartitionKeyPathIsNotSupported();

        _container = cosmosClient.GetContainer(opts.DatabaseName, opts.ContainerName);
        _timeProvider = timeProvider;
        _enableTtl = opts.EnableTimeToLive;
        _orderBy = opts.UseStablePaging ? "ORDER BY c.updatedAt DESC, c.id DESC" : "ORDER BY c.updatedAt DESC";
    }

    /// <inheritdoc />
    /// <remarks>
    /// Results are sorted by <c>updatedAt</c> only, unless <see cref="CosmosDbOutboxOptions.UseStablePaging"/> is
    /// enabled, which adds <c>id</c> as tie-breaker and requires a matching composite index. Without it, the relative
    /// order of messages sharing the same <see cref="OutboxMessage.UpdatedAt"/> value is not guaranteed and may shift
    /// between pages.
    /// </remarks>
    public async Task<IReadOnlyList<OutboxMessage>> GetDeadLetterMessagesAsync(
        int pageSize = 50,
        int page = 0,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        if (page > int.MaxValue / pageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(page), "The requested page is too large.");
        }

        var offset = page * pageSize;
        var query = new QueryDefinition($"SELECT * FROM c WHERE c.status = 4 {_orderBy} OFFSET @offset LIMIT @limit")
            .WithParameter("@offset", offset)
            .WithParameter("@limit", pageSize);

        return await ExecuteQueryAsync(query, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<OutboxMessage?> GetDeadLetterMessageAsync(
        Guid messageId,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var id = messageId.ToString();

        try
        {
            var response = await _container
                .ReadItemAsync<CosmosDbOutboxDocument>(id, new PartitionKey(id), cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            return response.Resource.Status == (int)OutboxMessageStatus.DeadLetter
                ? response.Resource.ToOutboxMessage()
                : null;
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<long> GetDeadLetterCountAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var query = new QueryDefinition("SELECT VALUE COUNT(1) FROM c WHERE c.status = 4");

        using var iterator = _container.GetItemQueryIterator<long>(query, requestOptions: ParallelQueryOptions);

        var count = 0L;

        while (iterator.HasMoreResults)
        {
            var response = await iterator.ReadNextAsync(cancellationToken).ConfigureAwait(false);

            count += response.Sum();
        }

        return count;
    }

    /// <inheritdoc />
    public async Task<bool> ReplayMessageAsync(Guid messageId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var id = messageId.ToString();
        var partitionKey = new PartitionKey(id);

        try
        {
            var current = await _container
                .ReadItemAsync<CosmosDbOutboxDocument>(id, partitionKey, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (current.Resource.Status != (int)OutboxMessageStatus.DeadLetter)
            {
                return false;
            }

            var requestOptions = new PatchItemRequestOptions { IfMatchEtag = current.ETag };
            var patches = CreateReplayPatches();

            _ = await _container
                .PatchItemAsync<CosmosDbOutboxDocument>(id, partitionKey, patches, requestOptions, cancellationToken)
                .ConfigureAwait(false);

            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<int> ReplayAllDeadLetterAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var query = new QueryDefinition("SELECT * FROM c WHERE c.status = 4");
        var replayed = 0;

        using var iterator = _container.GetItemQueryIterator<CosmosDbOutboxDocument>(
            query,
            requestOptions: ParallelQueryOptions
        );

        while (iterator.HasMoreResults)
        {
            var page = await iterator.ReadNextAsync(cancellationToken).ConfigureAwait(false);

            foreach (var document in page)
            {
                if (await TryReplayDocumentAsync(document, cancellationToken).ConfigureAwait(false))
                {
                    replayed++;
                }
            }
        }

        return replayed;
    }

    /// <summary>
    /// Attempts to reset a dead-letter document to pending using the <c>_etag</c> returned by the
    /// query as an <c>IfMatchEtag</c> precondition, avoiding an additional point read per document.
    /// Documents modified or deleted by another worker in the meantime are silently skipped.
    /// </summary>
    private async Task<bool> TryReplayDocumentAsync(
        CosmosDbOutboxDocument document,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var requestOptions = new PatchItemRequestOptions { IfMatchEtag = document.ETag };
        var patches = CreateReplayPatches();

        try
        {
            _ = await _container
                .PatchItemAsync<CosmosDbOutboxDocument>(
                    document.Id,
                    new PartitionKey(document.Id),
                    patches,
                    requestOptions,
                    cancellationToken
                )
                .ConfigureAwait(false);

            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates the patch operations that reset a dead-letter document to <see cref="OutboxMessageStatus.Pending"/>.
    /// </summary>
    /// <remarks>
    /// When TTL is enabled, dead-letter documents carry a <c>ttl</c> value. Cosmos DB counts TTL from the last
    /// modification, so a replayed document would still be deleted <see cref="CosmosDbOutboxOptions.TtlSeconds"/>
    /// after the replay. Setting <c>ttl</c> to <c>-1</c> keeps the replayed message until it is processed again.
    /// </remarks>
    private List<PatchOperation> CreateReplayPatches()
    {
        var patches = new List<PatchOperation>
        {
            PatchOperation.Set("/status", (int)OutboxMessageStatus.Pending),
            PatchOperation.Set("/retryCount", 0),
            PatchOperation.Set("/error", (string?)null),
            PatchOperation.Set("/updatedAt", _timeProvider.GetUtcNow()),
            PatchOperation.Set("/processedAt", (DateTimeOffset?)null),
            PatchOperation.Set("/nextRetryAt", (DateTimeOffset?)null),
        };

        if (_enableTtl)
        {
            patches.Add(PatchOperation.Set("/ttl", -1));
        }

        return patches;
    }

    /// <inheritdoc />
    /// <remarks>
    /// Results are sorted by <c>updatedAt</c> only, unless <see cref="CosmosDbOutboxOptions.UseStablePaging"/> is
    /// enabled, which adds <c>id</c> as tie-breaker and requires a matching composite index. Without it, the relative
    /// order of messages sharing the same <see cref="OutboxMessage.UpdatedAt"/> value is not guaranteed and may shift
    /// between pages.
    /// </remarks>
    public async Task<IReadOnlyList<OutboxMessage>> GetMessagesAsync(
        int pageSize = 50,
        int page = 0,
        OutboxMessageStatus? status = null,
        CancellationToken cancellationToken = default
    )
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);
        ArgumentOutOfRangeException.ThrowIfNegative(page);
        if (page > int.MaxValue / pageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(page), "The requested page is too large.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        var query = (
            status is { } value
                ? new QueryDefinition(
                    $"SELECT * FROM c WHERE c.status = @status {_orderBy} OFFSET @offset LIMIT @limit"
                ).WithParameter("@status", (int)value)
                : new QueryDefinition($"SELECT * FROM c {_orderBy} OFFSET @offset LIMIT @limit")
        )
            .WithParameter("@offset", page * pageSize)
            .WithParameter("@limit", pageSize);

        return await ExecuteQueryAsync(query, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<OutboxMessage?> GetMessageAsync(Guid messageId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var id = messageId.ToString();

        try
        {
            var response = await _container
                .ReadItemAsync<CosmosDbOutboxDocument>(id, new PartitionKey(id), cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            return response.Resource.ToOutboxMessage();
        }
        catch (CosmosException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<bool> DismissMessageAsync(Guid messageId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var id = messageId.ToString();
        var partitionKey = new PartitionKey(id);

        try
        {
            var current = await _container
                .ReadItemAsync<CosmosDbOutboxDocument>(id, partitionKey, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (current.Resource.Status != (int)OutboxMessageStatus.DeadLetter)
            {
                return false;
            }

            var requestOptions = new ItemRequestOptions { IfMatchEtag = current.ETag };

            _ = await _container
                .DeleteItemAsync<CosmosDbOutboxDocument>(id, partitionKey, requestOptions, cancellationToken)
                .ConfigureAwait(false);

            return true;
        }
        catch (CosmosException ex) when (ex.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.PreconditionFailed)
        {
            return false;
        }
    }

    /// <inheritdoc />
    public async Task<OutboxStatistics> GetStatisticsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var query = new QueryDefinition("SELECT c.status, COUNT(1) AS count FROM c GROUP BY c.status");

        var counts = new Dictionary<int, long>();

        using var iterator = _container.GetItemQueryIterator<StatusCount>(query, requestOptions: ParallelQueryOptions);

        while (iterator.HasMoreResults)
        {
            var page = await iterator.ReadNextAsync(cancellationToken).ConfigureAwait(false);

            foreach (var item in page)
            {
                counts[item.Status] = item.Count;
            }
        }

        return new OutboxStatistics
        {
            Pending = counts.GetValueOrDefault((int)OutboxMessageStatus.Pending),
            Processing = counts.GetValueOrDefault((int)OutboxMessageStatus.Processing),
            Completed = counts.GetValueOrDefault((int)OutboxMessageStatus.Completed),
            Failed = counts.GetValueOrDefault((int)OutboxMessageStatus.Failed),
            DeadLetter = counts.GetValueOrDefault((int)OutboxMessageStatus.DeadLetter),
        };
    }

    /// <summary>
    /// Executes a parameterized query and returns all matching documents as <see cref="OutboxMessage"/> instances.
    /// </summary>
    private async Task<IReadOnlyList<OutboxMessage>> ExecuteQueryAsync(
        QueryDefinition query,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var messages = new List<OutboxMessage>();

        using var iterator = _container.GetItemQueryIterator<CosmosDbOutboxDocument>(
            query,
            requestOptions: ParallelQueryOptions
        );

        while (iterator.HasMoreResults)
        {
            var page = await iterator.ReadNextAsync(cancellationToken).ConfigureAwait(false);

            foreach (var doc in page)
            {
                messages.Add(doc.ToOutboxMessage());
            }
        }

        return messages;
    }

    /// <summary>
    /// Projection for grouped status counts.
    /// </summary>
    private sealed class StatusCount
    {
        [System.Text.Json.Serialization.JsonPropertyName("status")]
        public int Status { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("count")]
        public long Count { get; set; }
    }
}
