namespace NetEvolve.Pulse.Tests.Integration.Internals.Services;

using Microsoft.Extensions.Logging.Abstractions;
using Testcontainers.MySql;
using TUnit.Core.Interfaces;

/// <summary>
/// Manages the lifecycle of a MySQL Testcontainer shared across a test session.
/// </summary>
public sealed class MySqlContainerFixture : IAsyncDisposable, IAsyncInitializer
{
    private readonly MySqlContainer _container = new MySqlBuilder(
        /*dockerimage*/"mysql:26.10.0"
    )
        .WithLogger(NullLogger.Instance)
        .WithUsername(UserName)
        .WithPrivileged(true)
        .WithCommand("--max-connections=500")
        .Build();

    public string ConnectionString =>
        _container.GetConnectionString()
        + ";SslMode=Disabled;AllowPublicKeyRetrieval=True;ConnectionTimeout=30;Maximum Pool Size=10;";

    public static string UserName => "root";

    public ValueTask DisposeAsync() => _container.DisposeIgnoringDockerErrorsAsync();

    public async Task InitializeAsync() => await _container.StartAsync().ConfigureAwait(false);
}
