namespace NetEvolve.Pulse.Interceptors;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

/// <summary>
/// Binds <see cref="LoggingInterceptorOptions"/> from the <c>Pulse:Logging</c> configuration section.
/// </summary>
internal sealed class LoggingInterceptorOptionsConfiguration : IConfigureOptions<LoggingInterceptorOptions>
{
    private readonly IConfiguration? _configuration;

    /// <summary>
    /// Initializes a new instance of the <see cref="LoggingInterceptorOptionsConfiguration"/> class for containers without an
    /// <see cref="IConfiguration"/>; nothing is bound then. The container prefers the other constructor when it can.
    /// </summary>
    public LoggingInterceptorOptionsConfiguration() { }

    public LoggingInterceptorOptionsConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        _configuration = configuration;
    }

    /// <inheritdoc />
    public void Configure(LoggingInterceptorOptions options) =>
        _configuration?.GetSection("Pulse:Logging").Bind(options);
}
