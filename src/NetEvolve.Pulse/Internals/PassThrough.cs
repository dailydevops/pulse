namespace NetEvolve.Pulse.Internals;

using System;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// Calls the next delegate of a request pipeline without the allocation of an <see langword="async"/> wrapper.
/// </summary>
internal static class PassThrough
{
    /// <summary>
    /// Returns the task of <paramref name="handler"/>. A synchronous exception becomes a faulted or canceled task,
    /// exactly as an <see langword="async"/> interceptor would report it.
    /// </summary>
    public static Task<TResponse> InvokeAsync<TRequest, TResponse>(
        Func<TRequest, CancellationToken, Task<TResponse>> handler,
        TRequest request,
        CancellationToken cancellationToken
    )
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<TResponse>(cancellationToken);
        }

        try
        {
            return handler(request, cancellationToken);
        }
        catch (Exception ex)
        {
            return FailAsync<TResponse>(ex);
        }
    }

    private static async Task<TResponse> FailAsync<TResponse>(Exception exception) =>
        await Task.FromException<TResponse>(exception).ConfigureAwait(false);
}
