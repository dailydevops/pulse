namespace NetEvolve.Pulse.Outbox;

/// <summary>
/// Options for <see cref="AesGcmOutboxMessageEncryptor"/>.
/// </summary>
public sealed class AesGcmEncryptorOptions
{
    /// <summary>
    /// Gets or sets the 256-bit (32 byte) encryption key. Load it from a secret store.
    /// </summary>
    public ReadOnlyMemory<byte> Key { get; set; }

    /// <summary>
    /// Sets <see cref="Key"/> from its Base64 representation.
    /// </summary>
    /// <param name="base64Key">The Base64 encoded 256-bit key.</param>
    public void SetKey(string base64Key)
    {
        ArgumentException.ThrowIfNullOrEmpty(base64Key);

        Key = Convert.FromBase64String(base64Key);
    }
}
