namespace NetEvolve.Pulse.Outbox;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

/// <summary>
/// Binds the <c>Pulse:Transports:Kafka</c> configuration section to <see cref="KafkaTransportOptions"/>.
/// </summary>
/// <param name="configuration">
/// The configuration root, or <see langword="null"/> if none is registered; binding is then skipped.
/// </param>
internal sealed class KafkaTransportOptionsConfiguration(IConfiguration? configuration)
    : IConfigureOptions<KafkaTransportOptions>
{
    /// <inheritdoc />
    public void Configure(KafkaTransportOptions options) =>
        configuration?.GetSection("Pulse:Transports:Kafka").Bind(options);
}
