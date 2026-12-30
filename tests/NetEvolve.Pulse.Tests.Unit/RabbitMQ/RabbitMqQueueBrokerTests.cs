namespace NetEvolve.Pulse.Tests.Unit.RabbitMQ;

using System.Text;
using global::RabbitMQ.Client;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility.Queues;
using NetEvolve.Pulse.Internals;
using TUnit.Assertions.Extensions;
using TUnit.Core;
using TUnit.Mocks;

[TestGroup("RabbitMQ")]
public sealed class RabbitMqQueueBrokerTests
{
    private sealed record Job(int Id);

    [Test]
    [Arguments("3.13.7")]
    [Arguments("4.3.9")]
    [Arguments("unknown")]
    [Arguments(null)]
    public async Task InitializeAsync_Delay_on_a_broker_without_support_throws(
        string? version,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var connection = Mock.Of<IConnection>();
        _ = connection.ServerProperties.Returns(Properties(version));
        await using var broker = new RabbitMqQueueBroker(connection.Object, "jobs", false, useDelay: true);

        var exception = await Assert
            .That(() => broker.InitializeAsync(cancellationToken))
            .Throws<NotSupportedException>();

        _ = await Assert.That(exception!.Message).Contains(version ?? "no version");
    }

    [Test]
    public async Task InitializeAsync_Delay_without_server_properties_throws(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var connection = Mock.Of<IConnection>();
        _ = connection.ServerProperties.Returns((IDictionary<string, object?>?)null);
        await using var broker = new RabbitMqQueueBroker(connection.Object, "jobs", false, useDelay: true);

        _ = await Assert.That(() => broker.InitializeAsync(cancellationToken)).Throws<NotSupportedException>();
    }

    [Test]
    [Arguments("4.4.0-rc.1")]
    [Arguments("4.4.2")]
    [Arguments("5.0")]
    public async Task InitializeAsync_Delay_on_a_supporting_broker_declares_the_queues(
        string version,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var channel = Mock.Of<IChannel>();
        var connection = Mock.Of<IConnection>();
        _ = connection.ServerProperties.Returns(Properties(version));
        _ = connection
            .CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
            .Returns(channel.Object);
        await using var broker = new RabbitMqQueueBroker(connection.Object, "jobs", false, useDelay: true);

        await broker.InitializeAsync(cancellationToken);

        connection
            .CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
            .WasCalled(Times.Once);
    }

    [Test]
    public async Task CreateReceiverAsync_Failing_setup_closes_the_channel(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var channel = Mock.Of<IChannel>();
        _ = channel
            .BasicQosAsync(Arg.Any<uint>(), Arg.Any<ushort>(), Arg.Any<bool>(), Arg.Any<CancellationToken>())
            .Throws(new IOException("gone"));
        var connection = Mock.Of<IConnection>();
        _ = connection
            .CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
            .Returns(channel.Object);
        await using var broker = new RabbitMqQueueBroker(connection.Object, "jobs", false, false);

        _ = await Assert.That(() => broker.CreateReceiverAsync(cancellationToken)).Throws<IOException>();

        channel.DisposeAsync().WasCalled(Times.Once);
    }

    [Test]
    public async Task SendAsync_Replaces_a_closed_publish_channel(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var channel = Mock.Of<IChannel>();
        _ = channel.IsOpen.Returns(false);
        var connection = Mock.Of<IConnection>();
        _ = connection
            .CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
            .Returns(channel.Object);
        var broker = new RabbitMqQueueBroker(connection.Object, "jobs", false, false);

        await broker.SendAsync(new byte[] { 1 }, null, cancellationToken);
        await broker.SendAsync(new byte[] { 2 }, null, cancellationToken);
        await broker.DisposeAsync();

        connection
            .CreateChannelAsync(Arg.Any<CreateChannelOptions?>(), Arg.Any<CancellationToken>())
            .WasCalled(Times.Exactly(2));
        // The first one when it was replaced, the second one with the broker.
        channel.DisposeAsync().WasCalled(Times.Exactly(2));
    }

    [Test]
    public async Task Receiver_closes_its_channel_once(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var channel = Mock.Of<IChannel>();
        var receiver = await RabbitMqQueueReceiver.StartAsync(channel.Object, "jobs", cancellationToken);

        await receiver.DisposeAsync();
        await receiver.DisposeAsync();

        channel.DisposeAsync().WasCalled(Times.Once);
    }

    [Test]
    public async Task UseRabbitMq_Registers_the_queue(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var connection = Mock.Of<IConnection>();
        var services = new ServiceCollection();
        _ = services.AddLogging().AddSingleton(connection.Object).AddPulse(x => x.AddQueue<Job>(o => o.UseRabbitMq()));
        await using var provider = services.BuildServiceProvider(validateScopes: true);

        _ = await Assert.That(provider.GetRequiredService<IQueueHandler<Job>>()).IsNotNull();
    }

    private static Dictionary<string, object?> Properties(string? version) =>
        version is null
            ? []
            : new Dictionary<string, object?>(StringComparer.Ordinal) { ["version"] = Encoding.UTF8.GetBytes(version) };
}
