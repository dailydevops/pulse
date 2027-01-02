namespace NetEvolve.Pulse.Outbox;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

/// <summary>
/// Binds <see cref="OutboxProcessorOptions"/> from the <c>Pulse:OutboxProcessor</c> configuration section.
/// </summary>
internal sealed class OutboxProcessorOptionsConfiguration : IConfigureOptions<OutboxProcessorOptions>
{
    private readonly IConfiguration? _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="OutboxProcessorOptionsConfiguration"/> class for containers without an
    /// <see cref="IConfiguration"/>; nothing is bound then. The container prefers the other constructor when it can.
    /// </summary>
    public OutboxProcessorOptionsConfiguration() { }

    public OutboxProcessorOptionsConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        _configuration = configuration;
    }

    /// <inheritdoc />
    public void Configure(OutboxProcessorOptions options) =>
        _configuration?.GetSection("Pulse:OutboxProcessor").Bind(options);
}
