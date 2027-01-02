namespace NetEvolve.Pulse.Interceptors;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

/// <summary>
/// Binds <see cref="TimeoutRequestInterceptorOptions"/> from the <c>Pulse:Timeout</c> configuration section.
/// </summary>
internal sealed class TimeoutRequestInterceptorOptionsConfiguration
    : IConfigureOptions<TimeoutRequestInterceptorOptions>
{
    private readonly IConfiguration? _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="TimeoutRequestInterceptorOptionsConfiguration"/> class for containers without an
    /// <see cref="IConfiguration"/>; nothing is bound then. The container prefers the other constructor when it can.
    /// </summary>
    public TimeoutRequestInterceptorOptionsConfiguration() { }

    public TimeoutRequestInterceptorOptionsConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        _configuration = configuration;
    }

    /// <inheritdoc />
    public void Configure(TimeoutRequestInterceptorOptions options) =>
        _configuration?.GetSection("Pulse:Timeout").Bind(options);
}
