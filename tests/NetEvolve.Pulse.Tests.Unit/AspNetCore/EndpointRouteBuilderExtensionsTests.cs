namespace NetEvolve.Pulse.Tests.Unit.AspNetCore;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using TUnit.Core;
using PulseEndpoints = EndpointRouteBuilderExtensions;

[TestGroup("AspNetCore")]
public sealed class EndpointRouteBuilderExtensionsTests
{
    // Represents an undefined CommandHttpMethod value used to verify validation behaviour.
    private const CommandHttpMethod UndefinedHttpMethod = (CommandHttpMethod)99;

    // MapCommand<TCommand, TResponse> — null-argument guards

    [Test]
    public void MapCommand_WithResponseAndNullEndpoints_ThrowsArgumentNullException() =>
        _ = Assert.Throws<ArgumentNullException>(() => PulseEndpoints.MapCommand<TestCommand, string>(null!, "/test"));

    [Test]
    public async Task MapCommand_WithResponseAndNullPattern_ThrowsArgumentNullException()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            _ = Assert.Throws<ArgumentNullException>(() => endpoints.MapCommand<TestCommand, string>(null!));
        }
    }

    // MapCommand<TCommand, TResponse> — httpMethod validation

    [Test]
    public async Task MapCommand_WithResponse_WithUndefinedMethod_ThrowsArgumentOutOfRangeException()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(() =>
                endpoints.MapCommand<TestCommand, string>("/test", UndefinedHttpMethod)
            );
        }
    }

    // MapCommand<TCommand, TResponse> — valid cases

    [Test]
    public async Task MapCommand_WithResponse_DefaultPost_ReturnsRouteHandlerBuilder()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            var builder = endpoints.MapCommand<TestCommand, string>("/test");

            _ = await Assert.That(builder).IsNotNull();
        }
    }

    [Test]
    public async Task MapCommand_WithResponse_WithPutMethod_ReturnsRouteHandlerBuilder()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            var builder = endpoints.MapCommand<TestCommand, string>("/test", CommandHttpMethod.Put);

            _ = await Assert.That(builder).IsNotNull();
        }
    }

    [Test]
    public async Task MapCommand_WithResponse_WithPatchMethod_ReturnsRouteHandlerBuilder()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            var builder = endpoints.MapCommand<TestCommand, string>("/test", CommandHttpMethod.Patch);

            _ = await Assert.That(builder).IsNotNull();
        }
    }

    [Test]
    public async Task MapCommand_WithResponse_WithDeleteMethod_ReturnsRouteHandlerBuilder()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            var builder = endpoints.MapCommand<TestCommand, string>("/test", CommandHttpMethod.Delete);

            _ = await Assert.That(builder).IsNotNull();
        }
    }

    // MapCommand<TCommand> (void) — null-argument guards

    [Test]
    public void MapCommand_VoidAndNullEndpoints_ThrowsArgumentNullException() =>
        _ = Assert.Throws<ArgumentNullException>(() => PulseEndpoints.MapCommand<VoidTestCommand>(null!, "/test"));

    [Test]
    public async Task MapCommand_VoidAndNullPattern_ThrowsArgumentNullException()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            _ = Assert.Throws<ArgumentNullException>(() => endpoints.MapCommand<VoidTestCommand>(null!));
        }
    }

    // MapCommand<TCommand> (void) — httpMethod validation

    [Test]
    public async Task MapCommand_Void_WithUndefinedMethod_ThrowsArgumentOutOfRangeException()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            _ = Assert.Throws<ArgumentOutOfRangeException>(() =>
                endpoints.MapCommand<VoidTestCommand>("/test", UndefinedHttpMethod)
            );
        }
    }

    // MapCommand<TCommand> (void) — valid cases

    [Test]
    public async Task MapCommand_Void_DefaultPost_ReturnsRouteHandlerBuilder()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            var builder = endpoints.MapCommand<VoidTestCommand>("/test");

            _ = await Assert.That(builder).IsNotNull();
        }
    }

    [Test]
    public async Task MapCommand_Void_WithDeleteMethod_ReturnsRouteHandlerBuilder()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            var builder = endpoints.MapCommand<VoidTestCommand>("/test", CommandHttpMethod.Delete);

            _ = await Assert.That(builder).IsNotNull();
        }
    }

    [Test]
    public async Task MapCommand_Void_WithPutMethod_ReturnsRouteHandlerBuilder()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            var builder = endpoints.MapCommand<VoidTestCommand>("/test", CommandHttpMethod.Put);

            _ = await Assert.That(builder).IsNotNull();
        }
    }

    // MapQuery — null-argument guards

    [Test]
    public void MapQuery_WithNullEndpoints_ThrowsArgumentNullException() =>
        _ = Assert.Throws<ArgumentNullException>(() => PulseEndpoints.MapQuery<TestQuery, string>(null!, "/test"));

    [Test]
    public async Task MapQuery_WithNullPattern_ThrowsArgumentNullException()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            _ = Assert.Throws<ArgumentNullException>(() => endpoints.MapQuery<TestQuery, string>(null!));
        }
    }

    [Test]
    public async Task MapQuery_ReturnsRouteHandlerBuilder()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            var builder = endpoints.MapQuery<TestQuery, string>("/test");

            _ = await Assert.That(builder).IsNotNull();
        }
    }

    // MapStreamQuery — null-argument guards

    [Test]
    public void MapStreamQuery_WithNullEndpoints_ThrowsArgumentNullException() =>
        _ = Assert.Throws<ArgumentNullException>(() =>
            PulseEndpoints.MapStreamQuery<TestStreamQuery, string>(null!, "/stream")
        );

    [Test]
    public async Task MapStreamQuery_WithNullPattern_ThrowsArgumentNullException()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            _ = Assert.Throws<ArgumentNullException>(() => endpoints.MapStreamQuery<TestStreamQuery, string>(null!));
        }
    }

    // MapStreamQuery — valid registration

    [Test]
    public async Task MapStreamQuery_ReturnsEndpointConventionBuilder()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            var builder = endpoints.MapStreamQuery<TestStreamQuery, string>("/stream");

            _ = await Assert.That(builder).IsNotNull();
        }
    }

    // MapStreamQueryHub — null-argument guards

    [Test]
    public void MapStreamQueryHub_WithNullEndpoints_ThrowsArgumentNullException() =>
        _ = Assert.Throws<ArgumentNullException>(() =>
            PulseEndpoints.MapStreamQueryHub<TestStreamQuery, string>(null!, "/hubs/stream")
        );

    [Test]
    public async Task MapStreamQueryHub_WithNullPath_ThrowsArgumentNullException()
    {
        var builder = WebApplication.CreateBuilder();
        _ = builder.Services.AddSignalR();
        var endpoints = builder.Build();
        await using (endpoints.ConfigureAwait(false))
        {
            _ = Assert.Throws<ArgumentNullException>(() => endpoints.MapStreamQueryHub<TestStreamQuery, string>(null!));
        }
    }

    // MapStreamQueryHub — registration

    [Test]
    public async Task MapStreamQueryHub_WithSignalR_RegistersHubAndNegotiateEndpoints()
    {
        var builder = WebApplication.CreateBuilder();
        _ = builder.Services.AddSignalR();
        var endpoints = builder.Build();
        await using (endpoints.ConfigureAwait(false))
        {
            var conventionBuilder = endpoints.MapStreamQueryHub<TestStreamQuery, string>("/hubs/stream");

            var patterns = ((IEndpointRouteBuilder)endpoints)
                .DataSources.SelectMany(dataSource => dataSource.Endpoints)
                .OfType<RouteEndpoint>()
                .Select(endpoint => endpoint.RoutePattern.RawText)
                .ToArray();

            _ = await Assert.That(conventionBuilder).IsNotNull();
            _ = await Assert.That(patterns).Contains("/hubs/stream");
            _ = await Assert.That(patterns).Contains("/hubs/stream/negotiate");
        }
    }

    [Test]
    public async Task MapStreamQueryHub_WithoutSignalR_ThrowsInvalidOperationException()
    {
        var endpoints = WebApplication.CreateBuilder().Build();
        await using (endpoints.ConfigureAwait(false))
        {
            _ = Assert.Throws<InvalidOperationException>(() =>
                endpoints.MapStreamQueryHub<TestStreamQuery, string>("/hubs/stream")
            );
        }
    }

    // MapStreamQuery — SSE format

    [Test]
    public async Task MapStreamQuery_WithItems_WritesSSEFormatByDefault(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var host = await CreateTestHostAsync(["first", "second"], cancellationToken).ConfigureAwait(false);
        var client = host.GetTestClient();

        using var response = await client
            .GetAsync(new Uri("/stream", UriKind.Relative), cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        _ = await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("text/event-stream");

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(body).Contains("data: \"first\"\n\n");
        _ = await Assert.That(body).Contains("data: \"second\"\n\n");
    }

    // MapStreamQuery — NDJSON format

    [Test]
    public async Task MapStreamQuery_WithItems_WritesNdjsonWhenAcceptHeaderRequests(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var host = await CreateTestHostAsync(["alpha", "beta"], cancellationToken).ConfigureAwait(false);
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-ndjson"));

        using var response = await client
            .GetAsync(new Uri("/stream", UriKind.Relative), cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        _ = await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/x-ndjson");

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(body).Contains("\"alpha\"\n");
        _ = await Assert.That(body).Contains("\"beta\"\n");
    }

    // MapStreamQuery — NDJSON newline delimiter

    [Test]
    public async Task MapStreamQuery_WithMultipleItems_WritesExactlyOneNewlinePerItem(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var host = await CreateTestHostAsync(["alpha", "beta"], cancellationToken).ConfigureAwait(false);
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-ndjson"));

        using var response = await client
            .GetAsync(new Uri("/stream", UriKind.Relative), cancellationToken)
            .ConfigureAwait(false);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(body).IsEqualTo("\"alpha\"\n\"beta\"\n");
    }

    // INVARIANT: Media types are case-insensitive per RFC 7231 §3.1.1.1, so a request
    // sending the upper-cased / mixed-case ndjson media type must be treated as ndjson.
    [Test]
    public async Task MapStreamQuery_WithMixedCaseNdjsonAccept_ReturnsNdjson(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var host = await CreateTestHostAsync(["alpha"], cancellationToken).ConfigureAwait(false);
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("Application/X-NDJSON"));

        using var response = await client
            .GetAsync(new Uri("/stream", UriKind.Relative), cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        _ = await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/x-ndjson");

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(body).Contains("\"alpha\"\n");
    }

    // INVARIANT: The Accept header may carry a q-value parameter (e.g. "application/x-ndjson;q=0.9")
    // or be part of a comma-separated list; whole-string equality must not be used to detect it.
    [Test]
    public async Task MapStreamQuery_WithNdjsonAcceptQValue_ReturnsNdjson(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var host = await CreateTestHostAsync(["alpha"], cancellationToken).ConfigureAwait(false);
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-ndjson", 0.9));

        using var response = await client
            .GetAsync(new Uri("/stream", UriKind.Relative), cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        _ = await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo("application/x-ndjson");

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(body).Contains("\"alpha\"\n");
    }

    // INVARIANT: RFC 9110 §12.4.2 and §12.5.1 — the effective weight of each media type comes from
    // the most specific matching range, q=0 means "not acceptable", and SSE wins ties and the case
    // where neither type is acceptable.
    [Test]
    [Arguments("text/event-stream, application/x-ndjson;q=0", "text/event-stream")]
    [Arguments("text/event-stream;q=1, application/x-ndjson;q=0.1", "text/event-stream")]
    [Arguments("application/x-ndjson;q=0", "text/event-stream")]
    [Arguments("text/event-stream, application/x-ndjson", "text/event-stream")]
    [Arguments("*/*", "text/event-stream")]
    [Arguments("*/*, application/x-ndjson;q=0", "text/event-stream")]
    [Arguments("application/*, application/x-ndjson;q=0", "text/event-stream")]
    [Arguments("text/event-stream;q=0.1, application/x-ndjson;q=0.5", "application/x-ndjson")]
    [Arguments("*/*;q=0.5, text/event-stream;q=0", "application/x-ndjson")]
    [Arguments("application/*", "application/x-ndjson")]
    [Arguments("text/*;q=0.2, application/x-ndjson;q=0.3", "application/x-ndjson")]
    public async Task MapStreamQuery_WithWeightedAccept_SelectsMediaTypeByQuality(
        string accept,
        string expectedMediaType,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var host = await CreateTestHostAsync(["alpha"], cancellationToken).ConfigureAwait(false);
        var client = host.GetTestClient();
        _ = client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", accept);

        using var response = await client
            .GetAsync(new Uri("/stream", UriKind.Relative), cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);
        _ = await Assert.That(response.Content.Headers.ContentType?.MediaType).IsEqualTo(expectedMediaType);
    }

    // INVARIANT: The representation depends on the Accept header, so the response must carry
    // "Vary: Accept" (RFC 9110 §12.5.5) to keep shared caches from mixing SSE and NDJSON.
    [Test]
    [Arguments("text/event-stream")]
    [Arguments("application/x-ndjson")]
    public async Task MapStreamQuery_WithAccept_SetsVaryAcceptHeader(string accept, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var host = await CreateTestHostAsync(["alpha"], cancellationToken).ConfigureAwait(false);
        var client = host.GetTestClient();
        _ = client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", accept);

        using var response = await client
            .GetAsync(new Uri("/stream", UriKind.Relative), cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(response.Headers.Vary).Contains("Accept");
    }

    // MapStreamQuery — empty stream

    [Test]
    public async Task MapStreamQuery_EmptyStream_ReturnsOkWithEmptyBody(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var host = await CreateTestHostAsync([], cancellationToken).ConfigureAwait(false);
        var client = host.GetTestClient();

        using var response = await client
            .GetAsync(new Uri("/stream", UriKind.Relative), cancellationToken)
            .ConfigureAwait(false);

        _ = await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);

        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        _ = await Assert.That(body).IsEqualTo(string.Empty);
    }

    // MapStreamQuery — exception from handler

    [Test]
    public async Task MapStreamQuery_WhenHandlerThrows_StreamTerminates(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var host = await CreateThrowingTestHostAsync(cancellationToken).ConfigureAwait(false);
        var client = host.GetTestClient();

        // The handler throws; the exception propagates from the streaming delegate and
        // terminates the stream. TestServer surfaces it directly to the caller.
        _ = await Assert
            .That(async () =>
                await client.GetAsync(new Uri("/stream", UriKind.Relative), cancellationToken).ConfigureAwait(false)
            )
            .Throws<InvalidOperationException>();
    }

    // MapStreamQuery — cancellation not caused by client disconnect

    [Test]
    public async Task MapStreamQuery_WhenForeignCancellationThrown_PropagatesAsError(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var host = await CreateForeignCancellationTestHostAsync(cancellationToken).ConfigureAwait(false);
        var client = host.GetTestClient();
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-ndjson"));

        // The handler throws an OperationCanceledException tied to an unrelated token while the
        // client stays connected (the request token is never canceled). This must not be treated
        // as a clean client disconnect; it must propagate as an error.
        _ = await Assert
            .That(async () =>
                await client.GetAsync(new Uri("/stream", UriKind.Relative), cancellationToken).ConfigureAwait(false)
            )
            .Throws<OperationCanceledException>();
    }

    // MapStreamQuery — client disconnect

    [Test]
    public async Task MapStreamQuery_WhenClientDisconnects_CompletesGracefully(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var host = await CreateInfiniteTestHostAsync(cancellationToken).ConfigureAwait(false);
        var client = host.GetTestClient();

        using var requestMessage = new HttpRequestMessage(HttpMethod.Get, "/stream");

        // Start the request, read just enough to confirm streaming started, then abort.
        using var response = await client
            .SendAsync(requestMessage, HttpCompletionOption.ResponseHeadersRead, cts.Token)
            .ConfigureAwait(false);

        _ = await Assert.That(response.StatusCode).IsEqualTo(HttpStatusCode.OK);

        var stream = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var reader = new StreamReader(stream);

            // Read one SSE line to confirm streaming has started.
            _ = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);

            // Cancel the token to simulate client disconnect; endpoint should not throw.
            await cts.CancelAsync().ConfigureAwait(false);
        }
    }

    private static async Task<IHost> CreateTestHostAsync(IEnumerable<string> items, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var host = new HostBuilder()
            .ConfigureWebHost(webBuilder =>
            {
                _ = webBuilder.UseTestServer();
                _ = webBuilder.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddSingleton<IStreamQueryHandler<TestStreamQuery, string>>(
                        new FixedItemsStreamQueryHandler(items)
                    );
                    _ = services.AddPulse(_ => { });
                });
                _ = webBuilder.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseEndpoints(endpoints => endpoints.MapStreamQuery<TestStreamQuery, string>("/stream"));
                });
            })
            .Build();

        await host.StartAsync(cancellationToken).ConfigureAwait(false);
        return host;
    }

    private static async Task<IHost> CreateThrowingTestHostAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var host = new HostBuilder()
            .ConfigureWebHost(webBuilder =>
            {
                _ = webBuilder.UseTestServer();
                _ = webBuilder.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddSingleton<IStreamQueryHandler<TestStreamQuery, string>>(
                        new ThrowingStreamQueryHandler()
                    );
                    _ = services.AddPulse(_ => { });
                });
                _ = webBuilder.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseEndpoints(endpoints => endpoints.MapStreamQuery<TestStreamQuery, string>("/stream"));
                });
            })
            .Build();

        await host.StartAsync(cancellationToken).ConfigureAwait(false);
        return host;
    }

    private static async Task<IHost> CreateForeignCancellationTestHostAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var host = new HostBuilder()
            .ConfigureWebHost(webBuilder =>
            {
                _ = webBuilder.UseTestServer();
                _ = webBuilder.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddSingleton<IStreamQueryHandler<TestStreamQuery, string>>(
                        new ForeignCancellationStreamQueryHandler()
                    );
                    _ = services.AddPulse(_ => { });
                });
                _ = webBuilder.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseEndpoints(endpoints => endpoints.MapStreamQuery<TestStreamQuery, string>("/stream"));
                });
            })
            .Build();

        await host.StartAsync(cancellationToken).ConfigureAwait(false);
        return host;
    }

    private static async Task<IHost> CreateInfiniteTestHostAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var host = new HostBuilder()
            .ConfigureWebHost(webBuilder =>
            {
                _ = webBuilder.UseTestServer();
                _ = webBuilder.ConfigureServices(services =>
                {
                    _ = services.AddRouting();
                    _ = services.AddSingleton<IStreamQueryHandler<TestStreamQuery, string>>(
                        new InfiniteStreamQueryHandler()
                    );
                    _ = services.AddPulse(_ => { });
                });
                _ = webBuilder.Configure(app =>
                {
                    _ = app.UseRouting();
                    _ = app.UseEndpoints(endpoints => endpoints.MapStreamQuery<TestStreamQuery, string>("/stream"));
                });
            })
            .Build();

        await host.StartAsync(cancellationToken).ConfigureAwait(false);
        return host;
    }

    internal sealed record TestCommand(string Value) : ICommand<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    internal sealed record VoidTestCommand(string Value) : ICommand
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    internal sealed record TestQuery(string Id) : IQuery<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    internal sealed record TestStreamQuery : IStreamQuery<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private sealed class FixedItemsStreamQueryHandler : IStreamQueryHandler<TestStreamQuery, string>
    {
        private readonly IEnumerable<string> _items;

        public FixedItemsStreamQueryHandler(IEnumerable<string> items) => _items = items;

        public async IAsyncEnumerable<string> HandleAsync(
            TestStreamQuery request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach (var item in _items)
            {
                yield return item;
            }
        }
    }

    private sealed class ThrowingStreamQueryHandler : IStreamQueryHandler<TestStreamQuery, string>
    {
        public async IAsyncEnumerable<string> HandleAsync(
            TestStreamQuery request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            await Task.FromException(new InvalidOperationException("Handler failure.")).ConfigureAwait(false);
            yield break;
        }
    }

    private sealed class ForeignCancellationStreamQueryHandler : IStreamQueryHandler<TestStreamQuery, string>
    {
        public async IAsyncEnumerable<string> HandleAsync(
            TestStreamQuery request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            using var foreignCts = new CancellationTokenSource();
            await foreignCts.CancelAsync().ConfigureAwait(false);
            foreignCts.Token.ThrowIfCancellationRequested();
            yield break;
        }
    }

    private sealed class InfiniteStreamQueryHandler : IStreamQueryHandler<TestStreamQuery, string>
    {
        public async IAsyncEnumerable<string> HandleAsync(
            TestStreamQuery request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();

            var counter = 0;
            while (!cancellationToken.IsCancellationRequested)
            {
                yield return $"item-{counter++}";
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [Test]
    public async Task Map_methods_return_RouteHandlerBuilder_as_documented()
    {
        var wrong = typeof(NetEvolve.Pulse.EndpointRouteBuilderExtensions)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name is "MapCommand" or "MapQuery" or "MapStreamQuery")
            .Where(m => m.ReturnType != typeof(RouteHandlerBuilder))
            .Select(m => m.Name)
            .ToArray();

        _ = await Assert.That(wrong).IsEmpty();
    }
}
