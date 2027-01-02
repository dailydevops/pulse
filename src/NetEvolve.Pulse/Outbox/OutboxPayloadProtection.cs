namespace NetEvolve.Pulse.Outbox;

using NetEvolve.Pulse.Extensibility.Outbox;

/// <summary>
/// Marks encrypted payloads, so that payloads stored before encryption was enabled are still delivered.
/// </summary>
internal static class OutboxPayloadProtection
{
    internal const string Marker = "enc:v1:";

    internal static async ValueTask<string> ProtectAsync(
        IOutboxMessageEncryptor encryptor,
        string payload,
        CancellationToken cancellationToken
    ) => Marker + await encryptor.EncryptAsync(payload, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Returns the message to hand to the transport. The stored message is never modified,
    /// because a change tracking repository would write the plaintext back.
    /// </summary>
    internal static async ValueTask<OutboxMessage> UnprotectAsync(
        IOutboxMessageEncryptor? encryptor,
        OutboxMessage message,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!message.Payload.StartsWith(Marker, StringComparison.Ordinal))
        {
            return message;
        }

        if (encryptor is null)
        {
            throw new InvalidOperationException(
                "The outbox payload is encrypted, but no IOutboxMessageEncryptor is registered."
            );
        }

        return new OutboxMessage
        {
            Id = message.Id,
            EventType = message.EventType,
            Payload = await encryptor
                .DecryptAsync(message.Payload[Marker.Length..], cancellationToken)
                .ConfigureAwait(false),
            CorrelationId = message.CorrelationId,
            CausationId = message.CausationId,
            CreatedAt = message.CreatedAt,
            UpdatedAt = message.UpdatedAt,
            ProcessedAt = message.ProcessedAt,
            NextRetryAt = message.NextRetryAt,
            RetryCount = message.RetryCount,
            Error = message.Error,
            Status = message.Status,
        };
    }
}
