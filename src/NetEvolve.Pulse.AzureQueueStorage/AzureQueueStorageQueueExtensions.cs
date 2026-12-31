namespace NetEvolve.Pulse;

using System.Text.RegularExpressions;
using Azure.Storage.Queues;
using NetEvolve.Pulse.Internals;
using NetEvolve.Pulse.Queues;

/// <summary>
/// Extension methods for queues on Azure Queue Storage.
/// </summary>
public static partial class AzureQueueStorageQueueExtensions
{
    /// <summary>
    /// Keeps the items of the queue on Azure Queue Storage. Failed items move to the queue <c>{name}-poison</c>.
    /// </summary>
    /// <typeparam name="TItem">The type of the queued items.</typeparam>
    /// <param name="options">The queue options.</param>
    /// <param name="configure">
    /// Configures the broker queue. <see cref="QueueBrokerOptions.QueueName"/> is required.
    /// </param>
    /// <returns>The queue options for chaining.</returns>
    /// <exception cref="InvalidOperationException">
    /// <see cref="QueueBrokerOptions.QueueName"/> is not set or is not a valid name.
    /// </exception>
    /// <remarks>
    /// <para><c>QueueServiceClient</c> must be registered in the DI container.</para>
    /// <para>
    /// Pulse never creates queues. Both <c>{name}</c> and <c>{name}-poison</c> have to exist before the application
    /// starts. An application that may peek messages verifies this at startup, otherwise the first operation on a
    /// missing queue fails.
    /// </para>
    /// </remarks>
    public static QueueOptions<TItem> UseAzureQueueStorage<TItem>(
        this QueueOptions<TItem> options,
        Action<QueueBrokerOptions> configure
    )
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(configure);

        var broker = new AzureQueueStorageQueueOptions();
        configure(broker);

        // The name is never rewritten, otherwise applications could silently use different queues.
        if (broker.QueueName is not { } name || !QueueName().IsMatch(name))
        {
            throw new InvalidOperationException(
                $"The queue of '{typeof(TItem)}' on Azure Queue Storage needs a '{nameof(broker.QueueName)}' of 3 to "
                    + "56 lowercase letters, digits and single hyphens, starting and ending with a letter or digit."
            );
        }

        return options.UseBroker(broker);
    }

    // Azure allows 63 characters, "-poison" takes seven of them.
    [GeneratedRegex(@"\A(?!.*--)[a-z0-9][a-z0-9-]{1,54}[a-z0-9]\z", RegexOptions.None, 1000)]
    private static partial Regex QueueName();
}
