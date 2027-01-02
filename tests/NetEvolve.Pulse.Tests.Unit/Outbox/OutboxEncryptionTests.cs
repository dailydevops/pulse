namespace NetEvolve.Pulse.Tests.Unit.Outbox;

using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility.Outbox;
using NetEvolve.Pulse.Outbox;

[TestGroup("Outbox")]
public sealed class OutboxEncryptionTests
{
    private static AesGcmOutboxMessageEncryptor CreateEncryptor() =>
        new(new AesGcmEncryptorOptions { Key = RandomNumberGenerator.GetBytes(32) });

    [Test]
    [Arguments("")]
    [Arguments("{\"name\":\"Jürgen ✓\"}")]
    public async Task EncryptAsync_ThenDecryptAsync_ReturnsPlaintext(string plaintext, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var encryptor = CreateEncryptor();

        var ciphertext = await encryptor.EncryptAsync(plaintext, token).ConfigureAwait(false);
        var result = await encryptor.DecryptAsync(ciphertext, token).ConfigureAwait(false);

        _ = await Assert.That(result).IsEqualTo(plaintext);
        _ = await Assert.That(ciphertext).IsNotEqualTo(await encryptor.EncryptAsync(plaintext, token));
    }

    [Test]
    public async Task DecryptAsync_WithModifiedCiphertext_Throws(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var encryptor = CreateEncryptor();
        var envelope = Convert.FromBase64String(await encryptor.EncryptAsync("secret", token).ConfigureAwait(false));
        envelope[^1] ^= 1;

        _ = await Assert
            .That(async () => await encryptor.DecryptAsync(Convert.ToBase64String(envelope), token))
            .Throws<CryptographicException>();
    }

    [Test]
    public async Task DecryptAsync_WithTruncatedCiphertext_Throws(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        _ = await Assert
            .That(async () => await CreateEncryptor().DecryptAsync("AAAA", token))
            .Throws<CryptographicException>();
    }

    [Test]
    [Arguments(0)]
    [Arguments(16)]
    [Arguments(33)]
    public async Task AddOutboxEncryption_WithInvalidKeyLength_ThrowsAtRegistration(int length) =>
        _ = await Assert
            .That(() => new ServiceCollection().AddPulse(c => c.AddOutboxEncryption(o => o.Key = new byte[length])))
            .Throws<ArgumentException>();

    [Test]
    public async Task AddOutboxEncryption_WithBase64Key_RegistersBuiltInEncryptor()
    {
        var services = new ServiceCollection();
        var key = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

        _ = services.AddPulse(c => c.AddOutboxEncryption(o => o.SetKey(key)));

        await using var provider = services.BuildServiceProvider();
        _ = await Assert.That(provider.GetService<IOutboxMessageEncryptor>()).IsTypeOf<AesGcmOutboxMessageEncryptor>();
    }

    [Test]
    public async Task AddOutboxEncryption_WithCustomType_RegistersSingleton()
    {
        var services = new ServiceCollection();

        _ = services.AddPulse(c => c.AddOutboxEncryption<ReverseEncryptor>());

        await using var provider = services.BuildServiceProvider();
        var first = provider.GetService<IOutboxMessageEncryptor>();
        _ = await Assert.That(first).IsTypeOf<ReverseEncryptor>();
        _ = await Assert.That(provider.GetService<IOutboxMessageEncryptor>()).IsSameReferenceAs(first);
    }

    [Test]
    public async Task UnprotectAsync_WithEncryptedPayload_ReturnsCopyAndKeepsStoredMessage(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var encryptor = new ReverseEncryptor();
        var stored = Create(await OutboxPayloadProtection.ProtectAsync(encryptor, "abc", token).ConfigureAwait(false));

        var delivery = await OutboxPayloadProtection.UnprotectAsync(encryptor, stored, token).ConfigureAwait(false);

        _ = await Assert.That(stored.Payload).IsEqualTo("enc:v1:cba");
        _ = await Assert.That(delivery.Payload).IsEqualTo("abc");
        _ = await Assert.That(delivery.Id).IsEqualTo(stored.Id);
    }

    [Test]
    public async Task UnprotectAsync_WithPlaintextPayload_ReturnsSameMessage(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        var stored = Create("{}");

        var delivery = await OutboxPayloadProtection
            .UnprotectAsync(new ReverseEncryptor(), stored, token)
            .ConfigureAwait(false);

        _ = await Assert.That(delivery).IsSameReferenceAs(stored);
    }

    [Test]
    public async Task UnprotectAsync_WithoutEncryptor_RejectsEncryptedPayload(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        _ = await Assert
            .That(async () => await OutboxPayloadProtection.UnprotectAsync(null, Create("enc:v1:x"), token))
            .Throws<InvalidOperationException>();
    }

    private static OutboxMessage Create(string payload) =>
        new()
        {
            Id = Guid.NewGuid(),
            EventType = typeof(OutboxEncryptionTests),
            Payload = payload,
        };

    internal sealed class ReverseEncryptor : IOutboxMessageEncryptor
    {
        public ValueTask<string> EncryptAsync(string plaintext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(new string([.. plaintext.Reverse()]));

        public ValueTask<string> DecryptAsync(string ciphertext, CancellationToken cancellationToken) =>
            EncryptAsync(ciphertext, cancellationToken);
    }
}
