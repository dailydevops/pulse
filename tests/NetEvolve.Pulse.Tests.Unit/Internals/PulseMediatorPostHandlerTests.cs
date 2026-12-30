namespace NetEvolve.Pulse.Tests.Unit.Internals;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Dispatchers;
using NetEvolve.Pulse.Extensibility;
using TUnit.Core;

[TestGroup("Sagas")]
public sealed class PulseMediatorPostHandlerTests
{
    private static async Task<List<string>> PublishAsync(
        Action<IServiceCollection, List<string>> configure,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var journal = new List<string>();
        var services = new ServiceCollection();
        _ = services.AddLogging();
        _ = services.AddSingleton<IEventDispatcher>(new RecordingDispatcher(journal));
        _ = services.AddPulse();
        configure(services, journal);

        var provider = services.BuildServiceProvider();
        await using (provider.ConfigureAwait(false))
        {
            var scope = provider.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                await scope
                    .ServiceProvider.GetRequiredService<IMediator>()
                    .PublishAsync(new Happened(), cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        return journal;
    }

    private static void AddRegular(IServiceCollection services, List<string> journal, string name) =>
        services.AddSingleton<IEventHandler<Happened>>(new RegularHandler(journal, name));

    private static void AddPost(IServiceCollection services, List<string> journal, string name, bool fails = false) =>
        services.AddSingleton<IEventHandler<Happened>>(new PostHandler(journal, name, fails));

    [Test]
    public async Task PublishAsync_PostHandler_RunsAfterDispatcherAndIsNotPassedToIt(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var journal = await PublishAsync(
            (services, entries) =>
            {
                AddPost(services, entries, "post");
                AddRegular(services, entries, "regular");
            },
            cancellationToken
        );

        _ = await Assert
            .That(journal)
            .IsEquivalentTo(["dispatch 1", "regular", "post"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    [Test]
    public async Task PublishAsync_OnlyPostHandler_RunsWithoutDispatcher(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var journal = await PublishAsync((services, entries) => AddPost(services, entries, "post"), cancellationToken);

        _ = await Assert.That(journal).IsEquivalentTo(["post"]);
    }

    [Test]
    public async Task PublishAsync_InapplicablePostHandler_CountsAsNotRegistered(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var journal = await PublishAsync(
            (services, entries) =>
            {
                _ = services.AddSingleton<IEventHandler<Happened>>(new InapplicableHandler(entries));
                _ = services.AddSingleton<IEventInterceptor<Happened>>(new JournalInterceptor(entries));
            },
            cancellationToken
        );

        _ = await Assert.That(journal).IsEmpty();
    }

    [Test]
    public async Task PublishAsync_PostHandlerFails_OtherPostHandlersStillRun(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<string>? journal = null;

        var exception = await Assert.ThrowsAsync<AggregateException>(() =>
            PublishAsync(
                (services, entries) =>
                {
                    journal = entries;
                    AddPost(services, entries, "failing", fails: true);
                    AddPost(services, entries, "second");
                },
                cancellationToken
            )
        );

        _ = await Assert.That(exception!.InnerExceptions.Select(x => x.Message)).IsEquivalentTo(["failing"]);
        _ = await Assert
            .That(journal!)
            .IsEquivalentTo(["failing", "second"], TUnit.Assertions.Enums.CollectionOrdering.Matching);
    }

    private sealed class Happened : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; } = Guid.NewGuid().ToString();
        public DateTimeOffset? PublishedAt { get; set; }
    }

    private sealed class RecordingDispatcher(List<string> journal) : IEventDispatcher
    {
        public async Task DispatchAsync<TEvent>(
            TEvent message,
            IEnumerable<IEventHandler<TEvent>> handlers,
            Func<IEventHandler<TEvent>, TEvent, CancellationToken, Task> invoker,
            CancellationToken cancellationToken
        )
            where TEvent : IEvent
        {
            cancellationToken.ThrowIfCancellationRequested();

            var all = handlers.ToArray();
            journal.Add($"dispatch {all.Length}");

            foreach (var handler in all)
            {
                await invoker(handler, message, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private sealed class RegularHandler(List<string> journal, string name) : IEventHandler<Happened>
    {
        public Task HandleAsync(Happened message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            journal.Add(name);
            return Task.CompletedTask;
        }
    }

    // Deliberately does not implement IsApplicable, so the interface default applies.
    private sealed class PostHandler(List<string> journal, string name, bool fails) : IPostEventHandler<Happened>
    {
        public Task HandleAsync(Happened message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            journal.Add(name);
            return fails ? Task.FromException(new InvalidOperationException(name)) : Task.CompletedTask;
        }
    }

    private sealed class InapplicableHandler(List<string> journal) : IPostEventHandler<Happened>
    {
        public bool IsApplicable => false;

        public Task HandleAsync(Happened message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            journal.Add("inapplicable");
            return Task.CompletedTask;
        }
    }

    private sealed class JournalInterceptor(List<string> journal) : IEventInterceptor<Happened>
    {
        public Task HandleAsync(
            Happened message,
            Func<Happened, CancellationToken, Task> handler,
            CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            journal.Add("intercepted");
            return handler(message, cancellationToken);
        }
    }
}
