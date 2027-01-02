namespace NetEvolve.Pulse.Tests.Unit.Internals;

using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Internals;
using TUnit.Core;

[TestGroup("Internals")]
public class PassThroughTests
{
    [Test]
    public async Task InvokeAsync_ReturnsTheTaskOfTheHandler(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Task<string>? returned = null;

        var task = PassThrough.InvokeAsync<string, string>(
            (_, _) => returned = Task.FromResult("ok"),
            "request",
            cancellationToken
        );

        _ = await Assert.That(ReferenceEquals(task, returned)).IsTrue();
    }

    // An async interceptor reports a synchronous exception through the task; the pass-through path keeps that.
    [Test]
    public async Task InvokeAsync_HandlerThrows_ReturnsFaultedTask(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var task = PassThrough.InvokeAsync<string, string>(
            (_, _) => throw new InvalidOperationException("failed"),
            "request",
            cancellationToken
        );

        using (Assert.Multiple())
        {
            _ = await Assert.That(task.IsFaulted).IsTrue();
            _ = await Assert.That(task.Exception!.InnerException).IsTypeOf<InvalidOperationException>();
        }
    }

    [Test]
    public async Task InvokeAsync_HandlerThrowsCancellation_ReturnsCanceledTask(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var task = PassThrough.InvokeAsync<string, string>(
            (_, _) => throw new OperationCanceledException(),
            "request",
            cancellationToken
        );

        _ = await Assert.That(task.IsCanceled).IsTrue();
    }

    [Test]
    public async Task InvokeAsync_Canceled_DoesNotCallTheHandler(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        await source.CancelAsync().ConfigureAwait(false);
        var calls = 0;

        var task = PassThrough.InvokeAsync<string, string>(
            (_, _) => Task.FromResult($"{++calls}"),
            "request",
            source.Token
        );

        using (Assert.Multiple())
        {
            _ = await Assert.That(task.IsCanceled).IsTrue();
            _ = await Assert.That(calls).IsEqualTo(0);
        }
    }
}
