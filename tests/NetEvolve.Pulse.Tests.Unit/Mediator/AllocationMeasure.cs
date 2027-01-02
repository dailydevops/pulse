namespace NetEvolve.Pulse.Tests.Unit.Mediator;

using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Pulse.Extensibility;

/// <summary>
/// Measures the bytes one call allocates. Only Release builds give meaningful numbers, because Debug builds turn
/// async state machines into classes; the allocation tests are therefore skipped in Debug builds.
/// </summary>
internal static class AllocationMeasure
{
    private const int Iterations = 1_000;

    public const string DebugSkipReason = "Allocations are only meaningful in Release builds.";

    public static bool IsDebugBuild =>
        typeof(IMediator)
            .Assembly.GetCustomAttributes(typeof(DebuggableAttribute), false)
            .Cast<DebuggableAttribute>()
            .Any(a => a.IsJITOptimizerDisabled);

    public static long Measure(Func<Task> action)
    {
        Run(action);

        var before = GC.GetAllocatedBytesForCurrentThread();
        Run(action);

        var bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / Iterations;
        Console.WriteLine($"{bytes} B/op");
        return bytes;
    }

    public static ServiceProvider Build(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        _ = services.AddLogging().AddPulse();
        _ = services.AddSingleton<ICommandHandler<Command, string>, CommandHandler>();
        configure(services);
        return services.BuildServiceProvider();
    }

    public static long MeasureSend(Action<IServiceCollection> configure, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var provider = Build(configure);
        using var scope = provider.CreateScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
        var command = new Command();

        return Measure(() => mediator.SendAsync<Command, string>(command, cancellationToken));
    }

    // The calls must finish synchronously: otherwise the work moves to other threads and is not counted.
    private static void Run(Func<Task> action)
    {
        for (var i = 0; i < Iterations; i++)
        {
            if (!action().IsCompletedSuccessfully)
            {
                throw new InvalidOperationException("The measured call did not complete synchronously.");
            }
        }
    }

    internal sealed class Command : ICommand<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    internal sealed class CommandHandler : ICommandHandler<Command, string>
    {
        private static readonly Task<string> Result = Task.FromResult("ok");

        public Task<string> HandleAsync(Command command, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Result;
        }
    }

    internal sealed class Notice : IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = "1";
        public DateTimeOffset? PublishedAt { get; set; }
    }

    internal sealed class NoticeHandler : IEventHandler<Notice>
    {
        public Task HandleAsync(Notice message, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }
    }
}
