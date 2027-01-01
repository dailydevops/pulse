namespace NetEvolve.Pulse.Tests.Integration.AzureServiceBus;

using Azure.Messaging.ServiceBus.Administration;
using Microsoft.Extensions.Logging.Abstractions;
using NetEvolve.Pulse.Tests.Integration.Internals;
using Testcontainers.ServiceBus;
using TUnit.Core.Interfaces;

/// <summary>
/// Provides a shared Azure Service Bus emulator for integration tests.
/// </summary>
public sealed class ServiceBusContainerFixture : IAsyncDisposable, IAsyncInitializer
{
    private readonly ServiceBusContainer _container = new ServiceBusBuilder( /*dockerimage*/
        "mcr.microsoft.com/azure-messaging/servicebus-emulator:2.0.1"
    )
        .WithAcceptLicenseAgreement(true)
        .WithLogger(NullLogger.Instance)
        .Build();

    /// <summary>
    /// Gets the connection string for messaging.
    /// </summary>
    public string ConnectionString => _container.GetConnectionString();

    /// <summary>
    /// Gets the client that provisions the queues, as infrastructure code does for a real namespace.
    /// </summary>
    public ServiceBusAdministrationClient Administration => new(_container.GetHttpConnectionString());

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _container.DisposeIgnoringDockerErrorsAsync();

    /// <inheritdoc />
    public async Task InitializeAsync() => await _container.StartAsync().ConfigureAwait(false);
}
