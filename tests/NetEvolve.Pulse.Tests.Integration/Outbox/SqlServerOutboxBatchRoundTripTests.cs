namespace NetEvolve.Pulse.Tests.Integration.Outbox;

using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility.Outbox;
using NetEvolve.Pulse.Outbox;
using NetEvolve.Pulse.Tests.Integration.Internals;
using NetEvolve.Pulse.Tests.Integration.Internals.Outbox;
using NetEvolve.Pulse.Tests.Integration.Internals.Services;

/// <summary>
/// A batch status update must not cost one round trip per message.
/// </summary>
[ClassDataSource<SqlServerDatabaseServiceFixture, SqlServerAdoNetOutboxInitializer>(
    Shared = [SharedType.None, SharedType.None]
)]
[TestGroup("SqlServer")]
[TestGroup("AdoNet")]
[Timeout(300_000)] // SQL Server containers can take a long time to cold-start in CI environments.
public sealed class SqlServerOutboxBatchRoundTripTests(
    IServiceFixture databaseServiceFixture,
    IServiceInitializer databaseInitializer
) : PulseTestsBase(databaseServiceFixture, databaseInitializer)
{
    [Test]
    public async Task Should_MarkBatch_WithHundredIds_InOneRoundTrip(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await RunAndVerify(
                async (services, token) =>
                {
                    var outbox = services.GetRequiredService<IOutboxRepository>();
                    var ids = Enumerable.Range(0, 100).Select(_ => Guid.NewGuid()).ToArray();

                    using var counter = new CommandCounter();
                    await outbox.MarkAsCompletedAsync(ids, token).ConfigureAwait(false);
                    await outbox.MarkAsFailedAsync(ids, "Batch error", token).ConfigureAwait(false);
                    await outbox.MarkAsDeadLetterAsync(ids, "Fatal error", token).ConfigureAwait(false);
                    // A missing error message is sent as NULL, like the single-message overloads do.
                    await outbox.MarkAsFailedAsync(ids, null!, token).ConfigureAwait(false);
                    await outbox.MarkAsDeadLetterAsync(ids, null!, token).ConfigureAwait(false);

                    _ = await Assert.That(counter.Count).IsEqualTo(5);
                },
                cancellationToken,
                configureServices: services =>
                    services.Configure<OutboxProcessorOptions>(options => options.DisableProcessing = true)
            )
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Counts the SqlClient requests of the current asynchronous flow; tests running in parallel are ignored.
    /// </summary>
    private sealed class CommandCounter
        : IObserver<DiagnosticListener>,
            IObserver<KeyValuePair<string, object?>>,
            IDisposable
    {
        private static readonly AsyncLocal<CommandCounter?> Current = new();

        private readonly List<IDisposable> _subscriptions = [];
        private int _count;

        public CommandCounter()
        {
            Current.Value = this;
            _subscriptions.Add(DiagnosticListener.AllListeners.Subscribe(this));
        }

        public int Count => _count;

        public void OnNext(DiagnosticListener value)
        {
            if (value.Name == "SqlClientDiagnosticListener")
            {
                _subscriptions.Add(value.Subscribe(this));
            }
        }

        public void OnNext(KeyValuePair<string, object?> value)
        {
            if (Current.Value == this && value.Key.EndsWith("WriteCommandBefore", StringComparison.Ordinal))
            {
                _ = Interlocked.Increment(ref _count);
            }
        }

        public void OnCompleted() { }

        public void OnError(Exception error) { }

        public void Dispose() => _subscriptions.ForEach(s => s.Dispose());
    }
}
