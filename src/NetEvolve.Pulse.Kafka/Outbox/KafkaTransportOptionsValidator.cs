namespace NetEvolve.Pulse.Outbox;

using Microsoft.Extensions.Options;

/// <summary>
/// Validates the settings of <see cref="KafkaTransportOptions"/> that are used to create topics.
/// </summary>
internal sealed class KafkaTransportOptionsValidator : IValidateOptions<KafkaTransportOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, KafkaTransportOptions options)
    {
        // Without auto-creation the values are never used.
        if (!options.AutoCreateTopics)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();

        // -1 stands for the default of the broker.
        if (options.DefaultPartitionCount is not (-1 or > 0))
        {
            failures.Add($"{nameof(KafkaTransportOptions.DefaultPartitionCount)} must be positive or -1.");
        }

        if (options.DefaultReplicationFactor is not (-1 or > 0))
        {
            failures.Add($"{nameof(KafkaTransportOptions.DefaultReplicationFactor)} must be positive or -1.");
        }

        // -1 milliseconds keeps the messages forever.
        if (options.MessageRetention < TimeSpan.FromMilliseconds(-1))
        {
            failures.Add($"{nameof(KafkaTransportOptions.MessageRetention)} must not be negative, except -1 ms.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
