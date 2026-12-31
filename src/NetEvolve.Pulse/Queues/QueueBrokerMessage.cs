namespace NetEvolve.Pulse.Queues;

/// <summary>
/// A message received from a broker queue. Broker packages derive from it to carry their delivery handle.
/// </summary>
public class QueueBrokerMessage
{
    /// <summary>Initializes a new instance of the <see cref="QueueBrokerMessage"/> class.</summary>
    /// <param name="body">The serialized item.</param>
    public QueueBrokerMessage(ReadOnlyMemory<byte> body) => Body = body;

    /// <summary>Gets the serialized item.</summary>
    public ReadOnlyMemory<byte> Body { get; }
}
