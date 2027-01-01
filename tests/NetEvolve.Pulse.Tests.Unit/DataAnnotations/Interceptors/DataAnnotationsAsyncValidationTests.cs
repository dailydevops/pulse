#if NET11_0_OR_GREATER
namespace NetEvolve.Pulse.Tests.Unit.DataAnnotations.Interceptors;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Interceptors;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

[TestGroup("DataAnnotations")]
public sealed class DataAnnotationsAsyncValidationTests
{
    [Test]
    public async Task HandleAsync_RequestWithAsyncRule_ThrowsValidationException(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var interceptor = new DataAnnotationsRequestInterceptor<AsyncRequest, string>();

        _ = await Assert
            .That(() => interceptor.HandleAsync(new AsyncRequest(), (_, _) => Task.FromResult("no"), cancellationToken))
            .Throws<ValidationException>();
    }

    [Test]
    public async Task HandleAsync_EventWithAsyncRule_ThrowsValidationException(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var interceptor = new DataAnnotationsEventInterceptor<AsyncEvent>();

        _ = await Assert
            .That(() => interceptor.HandleAsync(new AsyncEvent(), (_, _) => Task.CompletedTask, cancellationToken))
            .Throws<ValidationException>();
    }

    [Test]
    public async Task HandleAsync_StreamQueryWithAsyncRule_ThrowsValidationException(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var interceptor = new DataAnnotationsStreamQueryInterceptor<AsyncStreamQuery, string>();

        _ = await Assert
            .That(async () =>
            {
                await foreach (
                    var _ in interceptor
                        .HandleAsync(new AsyncStreamQuery(), (_, ct) => YieldAsync(ct), cancellationToken)
                        .ConfigureAwait(false)
                )
                {
                    // consume
                }
            })
            .Throws<ValidationException>();
    }

    private static async IAsyncEnumerable<string> YieldAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        yield return "no";
    }

    // The synchronous Validate passes, so only asynchronous validation rejects these models.
    private abstract record AsyncModel : IAsyncValidatableObject
    {
        public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) => [];

        public async IAsyncEnumerable<ValidationResult> ValidateAsync(
            ValidationContext validationContext,
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Yield();
            yield return new ValidationResult("rejected asynchronously");
        }
    }

    private sealed record AsyncRequest : AsyncModel, IRequest<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private sealed record AsyncStreamQuery : AsyncModel, IStreamQuery<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private sealed record AsyncEvent : AsyncModel, IEvent
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
        public string Id { get; init; } = "event";
        public DateTimeOffset? PublishedAt { get; set; }
    }
}
#endif
