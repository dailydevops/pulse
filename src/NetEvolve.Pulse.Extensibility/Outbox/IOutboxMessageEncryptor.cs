namespace NetEvolve.Pulse.Extensibility.Outbox;

/// <summary>
/// Encrypts and decrypts outbox message payloads at rest.
/// </summary>
/// <remarks>
/// <para>
/// When an implementation is registered, the outbox encrypts <see cref="OutboxMessage.Payload"/> before it is
/// persisted and decrypts it before the message is handed to the <see cref="IMessageTransport"/>.
/// </para>
/// <para>
/// Management APIs return the stored value. Call <see cref="DecryptAsync"/> in application code when the
/// plaintext is needed; stored values of encrypted messages start with <c>enc:v1:</c>, which must be removed first.
/// </para>
/// <para>Implementations are used concurrently and must be thread safe.</para>
/// </remarks>
public interface IOutboxMessageEncryptor
{
    /// <summary>Encrypts a serialized payload.</summary>
    /// <param name="plaintext">The serialized payload.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The ciphertext.</returns>
    ValueTask<string> EncryptAsync(string plaintext, CancellationToken cancellationToken);

    /// <summary>Decrypts a value produced by <see cref="EncryptAsync"/>.</summary>
    /// <param name="ciphertext">The ciphertext.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>The serialized payload.</returns>
    ValueTask<string> DecryptAsync(string ciphertext, CancellationToken cancellationToken);
}
