namespace NetEvolve.Pulse.Tests.Unit.Mediator;

using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using TUnit.Core;

[TestGroup("Mediator")]
public class PassThroughInterceptorTests
{
    // The interceptors which pass requests through without an async wrapper still report cancellation through the task.
    [Test]
    public async Task HandleAsync_CanceledToken_ReturnsCanceledTaskWithoutCallingTheHandler(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services
            .AddLogging()
            .AddPulse(c =>
                c.AddRequestTimeout()
                    .AddIdempotency()
                    .AddCacheInvalidation()
                    .AddQueryCaching()
                    .AddCommandDeadLetter()
                    .AddAudit()
            );
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var interceptors = scope.ServiceProvider.GetServices<IRequestInterceptor<Query, string>>().ToArray();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await source.CancelAsync().ConfigureAwait(false);
        var calls = 0;

        _ = await Assert.That(interceptors).Count().IsEqualTo(6);
        foreach (var interceptor in interceptors)
        {
            var task = interceptor.HandleAsync(new Query(), (_, _) => Task.FromResult($"{++calls}"), source.Token);

            _ = await Assert.That(task.IsCanceled).IsTrue();
        }

        _ = await Assert.That(calls).IsEqualTo(0);
    }

    // Value type requests and responses take the lookup for the interceptors registered for NativeAOT.
    [Test]
    public async Task Mediator_ValueTypeResponses_ReachTheHandlers(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddPulse();
        _ = services.AddScoped<ICommandHandler<NumberCommand, int>, NumberHandler>();
        _ = services.AddScoped<IQueryHandler<NumberQuery, int>, NumberHandler>();
        _ = services.AddScoped<IStreamQueryHandler<NumberStream, int>, NumberHandler>();
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var command = await mediator.SendAsync<NumberCommand, int>(new NumberCommand(), cancellationToken);
        var query = await mediator.QueryAsync<NumberQuery, int>(new NumberQuery(), cancellationToken);
        var items = new List<int>();
        await foreach (var item in mediator.StreamQueryAsync<NumberStream, int>(new NumberStream(), cancellationToken))
        {
            items.Add(item);
        }

        using (Assert.Multiple())
        {
            _ = await Assert.That(command).IsEqualTo(1);
            _ = await Assert.That(query).IsEqualTo(2);
            _ = await Assert.That(items).Count().IsEqualTo(1);
        }
    }

    private sealed class Query : IQuery<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private struct NumberCommand : ICommand<int>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private struct NumberQuery : IQuery<int>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private struct NumberStream : IStreamQuery<int>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private sealed class NumberHandler
        : ICommandHandler<NumberCommand, int>,
            IQueryHandler<NumberQuery, int>,
            IStreamQueryHandler<NumberStream, int>
    {
        public Task<int> HandleAsync(NumberCommand command, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(1);
        }

        public Task<int> HandleAsync(NumberQuery query, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(2);
        }

        public async IAsyncEnumerable<int> HandleAsync(
            NumberStream query,
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return 3;
        }
    }
}
