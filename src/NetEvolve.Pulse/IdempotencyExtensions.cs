namespace NetEvolve.Pulse;

using System;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Extensibility.Idempotency;
using NetEvolve.Pulse.Idempotency;
using NetEvolve.Pulse.Interceptors;

/// <summary>
/// Provides fluent extension methods for registering the idempotency interceptor
/// with the Pulse mediator.
/// </summary>
/// <remarks>
/// <para><strong>Purpose:</strong></para>
/// The idempotency interceptor automatically enforces at-most-once execution semantics
/// for commands that implement <see cref="IIdempotentCommand{TResponse}"/>.
/// Before delegating to the command handler, the interceptor reserves the idempotency key in the
/// registered <see cref="IIdempotencyStore"/>. If the key has already been reserved,
/// an <see cref="IdempotencyConflictException"/> is thrown. Otherwise the handler executes; because
/// the key is reserved before execution, concurrent duplicate submissions are rejected while the
/// handler is still running, and a failed execution keeps its key reserved.
/// <para><strong>Required Dependency:</strong></para>
/// <see cref="AddIdempotency"/> registers an <see cref="IIdempotencyStore"/> that needs an
/// <see cref="IIdempotencyKeyRepository"/>. Without a repository, sending an idempotent command throws
/// <see cref="InvalidOperationException"/>; it does not run unprotected.
/// <para><strong>Idempotency:</strong></para>
/// Calling <see cref="AddIdempotency"/> multiple times is safe — the interceptor is registered
/// via <c>TryAddEnumerable</c> and will not be duplicated.
/// </remarks>
public static class IdempotencyExtensions
{
    /// <summary>
    /// Registers the idempotency enforcement interceptor for all commands that implement
    /// <see cref="IIdempotentCommand{TResponse}"/>.
    /// </summary>
    /// <param name="configurator">The mediator configurator.</param>
    /// <returns>The configurator for method chaining.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="configurator"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para><strong>Required:</strong></para>
    /// An <see cref="IIdempotencyKeyRepository"/> implementation MUST be registered separately
    /// in the DI container for the store to function.
    /// Without a repository, <see cref="IIdempotencyStore"/> cannot be resolved and sending an
    /// <see cref="IIdempotentCommand{TResponse}"/> throws <see cref="InvalidOperationException"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// // Register the idempotency interceptor and central store
    /// services.AddPulse(c =&gt; c.AddIdempotency());
    ///
    /// // Register an IIdempotencyKeyRepository implementation (e.g. EF Core)
    /// services.AddScoped&lt;IIdempotencyKeyRepository, MyIdempotencyKeyRepository&gt;();
    /// </code>
    /// </example>
    public static IMediatorBuilder AddIdempotency(this IMediatorBuilder configurator)
    {
        ArgumentNullException.ThrowIfNull(configurator);

        var services = configurator.Services;

        services.TryAddEnumerable(
            ServiceDescriptor.Scoped(typeof(IRequestInterceptor<,>), typeof(IdempotencyCommandInterceptor<,>))
        );

        services.TryAddScoped<IIdempotencyStore, IdempotencyStore>();

        return configurator;
    }
}
