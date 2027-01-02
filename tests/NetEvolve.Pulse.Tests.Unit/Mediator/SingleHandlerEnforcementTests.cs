namespace NetEvolve.Pulse.Tests.Unit.Mediator;

using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Internals;
using TUnit.Core;

[TestGroup("Mediator")]
public class SingleHandlerEnforcementTests
{
    [Test]
    public async Task SendAsync_TwoDifferentCommandHandlers_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s =>
            s.AddScoped<ICommandHandler<Command, string>, FirstHandler>()
                .AddScoped<ICommandHandler<Command, string>, SecondHandler>()
        );
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        _ = await Assert
            .That(() => mediator.SendAsync<Command, string>(new Command(), cancellationToken))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task QueryAsync_TwoDifferentQueryHandlers_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s =>
            s.AddScoped<IQueryHandler<Query, string>, FirstHandler>()
                .AddScoped<IQueryHandler<Query, string>, SecondHandler>()
        );
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        _ = await Assert
            .That(() => mediator.QueryAsync<Query, string>(new Query(), cancellationToken))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task StreamQueryAsync_TwoDifferentStreamQueryHandlers_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s =>
            s.AddScoped<IStreamQueryHandler<Stream, string>, FirstHandler>()
                .AddScoped<IStreamQueryHandler<Stream, string>, SecondHandler>()
        );
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        _ = await Assert
            .That(() => mediator.StreamQueryAsync<Stream, string>(new Stream(), cancellationToken))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task SendAsync_SameHandlerTypeRegisteredTwice_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var provider = Build(s =>
            s.AddScoped<ICommandHandler<Command, string>, FirstHandler>()
                .AddScoped<ICommandHandler<Command, string>, FirstHandler>()
        );
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        _ = await Assert
            .That(() => mediator.SendAsync<Command, string>(new Command(), cancellationToken))
            .Throws<InvalidOperationException>();
    }

    [Test]
    public async Task SendAsync_ScannedHandler_UsesIt(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddPulse(c => c.AddHandlersFromAssemblyContaining<SingleHandlerEnforcementTests>());
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        var result = await mediator.SendAsync<ScannedCommand, string>(new ScannedCommand(), cancellationToken);

        _ = await Assert.That(result).IsEqualTo("scanned");
    }

    [Test]
    public async Task SendAsync_ScanningPlusExplicitRegistration_Throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var services = new ServiceCollection();
        _ = services.AddPulse(c =>
            c.AddHandlersFromAssemblyContaining<SingleHandlerEnforcementTests>()
                .AddCommandHandler<ScannedCommand, string, ScannedHandler>()
        );
        await using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        _ = await Assert
            .That(() => mediator.SendAsync<ScannedCommand, string>(new ScannedCommand(), cancellationToken))
            .Throws<InvalidOperationException>();
    }

    // Containers other than Microsoft's may resolve IEnumerable<T> as something else than an array.
    [Test]
    public async Task SendAsync_ContainerReturningAList_UsesTheHandler(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var mediator = new PulseMediator(new ListServiceProvider(), TimeProvider.System);

        var result = await mediator.SendAsync<Command, string>(new Command(), cancellationToken);

        _ = await Assert.That(result).IsEqualTo("first");
    }

    private static ServiceProvider Build(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        _ = services.AddPulse();
        configure(services);
        return services.BuildServiceProvider();
    }

    private sealed class ListServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(IEnumerable<ICommandHandler<Command, string>>))
            {
                return new List<ICommandHandler<Command, string>> { new FirstHandler() };
            }

            return serviceType == typeof(IEnumerable<IRequestInterceptor<Command, string>>)
                ? Array.Empty<IRequestInterceptor<Command, string>>()
                : null;
        }
    }

    private sealed class Command : ICommand<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private sealed class Query : IQuery<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private sealed class Stream : IStreamQuery<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private sealed class FirstHandler
        : ICommandHandler<Command, string>,
            IQueryHandler<Query, string>,
            IStreamQueryHandler<Stream, string>
    {
        public Task<string> HandleAsync(Command command, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult("first");
        }

        public Task<string> HandleAsync(Query query, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult("first");
        }

        public async IAsyncEnumerable<string> HandleAsync(
            Stream query,
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return "first";
        }
    }

    private sealed class SecondHandler
        : ICommandHandler<Command, string>,
            IQueryHandler<Query, string>,
            IStreamQueryHandler<Stream, string>
    {
        public Task<string> HandleAsync(Command command, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult("second");
        }

        public Task<string> HandleAsync(Query query, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult("second");
        }

        public async IAsyncEnumerable<string> HandleAsync(
            Stream query,
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return "second";
        }
    }

    internal sealed class ScannedCommand : ICommand<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    internal sealed class ScannedHandler : ICommandHandler<ScannedCommand, string>
    {
        public Task<string> HandleAsync(ScannedCommand command, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult("scanned");
        }
    }
}
