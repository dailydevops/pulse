namespace NetEvolve.Pulse.Outbox;

using System.Security.Cryptography;
using System.Text;
using NetEvolve.Pulse.Extensibility.Outbox;

/// <summary>
/// AES-256-GCM implementation of <see cref="IOutboxMessageEncryptor"/>.
/// </summary>
/// <remarks>
/// <para>
/// The result is the Base64 encoding of a random 96-bit nonce, the ciphertext and the 128-bit authentication tag.
/// </para>
/// <para>
/// The ciphertext is not bound to the message it belongs to. Nonces are random, so rotate the key before
/// it has encrypted 2^32 messages.
/// </para>
/// </remarks>
public sealed class AesGcmOutboxMessageEncryptor : IOutboxMessageEncryptor
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    private readonly byte[] _key;

    /// <summary>
    /// Initializes a new instance of the <see cref="AesGcmOutboxMessageEncryptor"/> class.
    /// </summary>
    /// <param name="options">The options holding the key.</param>
    /// <exception cref="ArgumentException">The key is not 256 bits long.</exception>
    public AesGcmOutboxMessageEncryptor(AesGcmEncryptorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (options.Key.Length != KeySize)
        {
            throw new ArgumentException("The encryption key must be 256 bits (32 bytes) long.", nameof(options));
        }

        _key = options.Key.ToArray();
    }

    /// <inheritdoc />
    public ValueTask<string> EncryptAsync(string plaintext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plaintext);
        cancellationToken.ThrowIfCancellationRequested();

        var length = Encoding.UTF8.GetByteCount(plaintext);
        var envelope = new byte[NonceSize + length + TagSize];
        var nonce = envelope.AsSpan(0, NonceSize);
        var data = envelope.AsSpan(NonceSize, length);

        RandomNumberGenerator.Fill(nonce);
        _ = Encoding.UTF8.GetBytes(plaintext, data);

        // AesGcm is not documented as thread safe, so one instance per call.
        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, data, data, envelope.AsSpan(NonceSize + length));

        return ValueTask.FromResult(Convert.ToBase64String(envelope));
    }

    /// <inheritdoc />
    /// <exception cref="CryptographicException">The value was modified, truncated or encrypted with another key.</exception>
    public ValueTask<string> DecryptAsync(string ciphertext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ciphertext);
        cancellationToken.ThrowIfCancellationRequested();

        var envelope = Convert.FromBase64String(ciphertext);
        var length = envelope.Length - NonceSize - TagSize;

        if (length < 0)
        {
            throw new CryptographicException("The encrypted payload is truncated.");
        }

        var data = envelope.AsSpan(NonceSize, length);

        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(envelope.AsSpan(0, NonceSize), data, envelope.AsSpan(NonceSize + length), data);

        return ValueTask.FromResult(Encoding.UTF8.GetString(data));
    }
}
