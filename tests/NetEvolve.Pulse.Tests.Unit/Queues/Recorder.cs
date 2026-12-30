namespace NetEvolve.Pulse.Tests.Unit.Queues;

using System.Collections.Concurrent;

internal sealed class Recorder : IDisposable
{
    private readonly SemaphoreSlim _signal = new(0);
    private int _seen;

    public ConcurrentQueue<string> Entries { get; } = new();

    public string Ids => string.Join(',', Entries);

    public Func<Job, CancellationToken, Task> OnConsume { get; set; } = static (_, _) => Task.CompletedTask;

    public void Add(string entry)
    {
        Entries.Enqueue(entry);
        _ = _signal.Release();
    }

    public void Dispose() => _signal.Dispose();

    // The timeout only turns a hanging test into a failing one; no test depends on its length.
    public async Task WaitForAsync(int total, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        for (; _seen < total; _seen++)
        {
            if (!await _signal.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken))
            {
                throw new TimeoutException($"Expected {total} entries, got '{Ids}'.");
            }
        }
    }
}
