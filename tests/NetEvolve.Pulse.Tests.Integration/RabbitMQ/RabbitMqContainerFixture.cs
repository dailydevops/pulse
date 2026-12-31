namespace NetEvolve.Pulse.Tests.Integration.RabbitMQ;

using Microsoft.Extensions.Logging.Abstractions;
using NetEvolve.Pulse.Tests.Integration.Internals;
using Testcontainers.RabbitMq;
using TUnit.Core.Interfaces;

/// <summary>
/// Provides a shared RabbitMQ container fixture for integration tests.
/// </summary>
public sealed class RabbitMqContainerFixture : IAsyncDisposable, IAsyncInitializer
{
    private readonly RabbitMqContainer _container = new RabbitMqBuilder( /*dockerimage*/
        "rabbitmq:4.4.2"
    )
        .WithLogger(NullLogger.Instance)
        .Build();

    /// <summary>
    /// Gets the connection string for the running RabbitMQ container.
    /// </summary>
    public string ConnectionString => _container.GetConnectionString();

    /// <summary>
    /// Stops and starts the broker inside the container, which closes all connections and keeps the data.
    /// </summary>
    public async Task RestartBrokerAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var command in new[] { "stop_app", "start_app" })
        {
            var result = await _container.ExecAsync(["rabbitmqctl", command], cancellationToken).ConfigureAwait(false);
            if (result.ExitCode != 0)
            {
                throw new InvalidOperationException($"rabbitmqctl {command} failed: {result.Stderr}");
            }
        }
    }

    /// <summary>
    /// Waits until the queue has the given number of consumers, including those that wait to become the single
    /// active one. A passive declare reports only the active one of those.
    /// </summary>
    public async Task WaitForConsumersAsync(string queueName, int count, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        while (true)
        {
            var result = await _container
                .ExecAsync(["rabbitmqctl", "-q", "list_consumers", "queue_name"], cancellationToken)
                .ConfigureAwait(false);
            if (result.Stdout.Split('\n').Count(line => line.Trim() == queueName) >= count)
            {
                return;
            }

            await Task.Delay(100, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _container.DisposeIgnoringDockerErrorsAsync();

    /// <inheritdoc />
    public async Task InitializeAsync() => await _container.StartAsync().ConfigureAwait(false);
}
