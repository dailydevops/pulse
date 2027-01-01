namespace NetEvolve.Pulse.Tests.Integration.Internals;

using Docker.DotNet;

internal static class ContainerDisposeExtensions
{
    // Removing a container can fail on shared CI runners (Docker: "could not kill container: ... did not receive an
    // exit event" / zombie process). That is a runner problem, not a test result: the failure is reported, but must
    // not fail a test. The Testcontainers resource reaper (Ryuk) still removes the leftover container.
    internal static async ValueTask DisposeIgnoringDockerErrorsAsync(
        this IAsyncDisposable? container,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (container is null)
        {
            return;
        }

        try
        {
            await container.DisposeAsync().ConfigureAwait(false);
        }
        catch (DockerApiException ex)
        {
            await Console
                .Error.WriteLineAsync(
                    $"[{container.GetType().Name}] Removing the container failed and is ignored: {ex.Message}".AsMemory(),
                    cancellationToken
                )
                .ConfigureAwait(false);
        }
    }
}
