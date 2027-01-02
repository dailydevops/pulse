namespace NetEvolve.Pulse.Internals;

using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using NetEvolve.Pulse.Dispatchers;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Outbox;

/// <summary>
/// Internal implementation of <see cref="IMediator"/> that coordinates dispatching requests and events to their handlers.
/// This class implements the mediator pattern, providing decoupled communication between components.
/// It supports interceptor pipelines for cross-cutting concerns and configurable event dispatch strategies.
/// </summary>
internal sealed partial class PulseMediator : IMediator
{
    private static readonly SequentialEventDispatcher _postHandlerDispatcher = new();

    /// <summary>
    /// Logger for capturing errors and diagnostic information.
    /// </summary>
    private readonly ILogger<PulseMediator> _logger;

    /// <summary>
    /// Service provider for resolving handlers and interceptors from the DI container.
    /// </summary>
    private readonly IServiceProvider _serviceProvider;

    /// <summary>
    /// Time provider for consistent timestamp generation, supporting testability.
    /// </summary>
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Event dispatcher for controlling how events are dispatched to handlers.
    /// Falls back to parallel dispatch when no custom dispatcher is registered.
    /// </summary>
    private readonly IEventDispatcher _eventDispatcher;

    /// <summary>
    /// Initializes a new instance of the <see cref="PulseMediator"/> class.
    /// </summary>
    /// <param name="logger">The logger for diagnostic output.</param>
    /// <param name="serviceProvider">The service provider for dependency resolution.</param>
    /// <param name="timeProvider">The time provider for timestamp generation.</param>
    /// <param name="eventDispatcher">
    /// Optional event dispatcher for custom dispatch strategies. If null, uses <see cref="ParallelEventDispatcher"/>.
    /// </param>
    /// <exception cref="ArgumentNullException">Thrown if required parameters are null.</exception>
    public PulseMediator(
        ILogger<PulseMediator> logger,
        IServiceProvider serviceProvider,
        TimeProvider timeProvider,
        IEventDispatcher? eventDispatcher = null
    )
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _logger = logger;
        _serviceProvider = serviceProvider;
        _timeProvider = timeProvider;
        _eventDispatcher = eventDispatcher ?? new ParallelEventDispatcher();
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="PulseMediator"/> class for containers without logging.
    /// </summary>
    /// <param name="serviceProvider">The service provider for dependency resolution.</param>
    /// <param name="timeProvider">The time provider for timestamp generation.</param>
    /// <param name="eventDispatcher">
    /// Optional event dispatcher for custom dispatch strategies. If null, uses <see cref="ParallelEventDispatcher"/>.
    /// </param>
    /// <exception cref="ArgumentNullException">Thrown if required parameters are null.</exception>
    public PulseMediator(
        IServiceProvider serviceProvider,
        TimeProvider timeProvider,
        IEventDispatcher? eventDispatcher = null
    )
        : this(NullLogger<PulseMediator>.Instance, serviceProvider, timeProvider, eventDispatcher) { }

    /// <inheritdoc />
    /// <remarks>
    /// This method executes all registered event handlers using the configured <see cref="IEventDispatcher"/>.
    /// The event's <see cref="IEvent.PublishedAt"/> property is automatically set before handlers execute.
    /// If any handler throws an exception, it is logged but does not prevent other handlers from executing.
    /// Event interceptors are applied in registration order (the first registered is outermost), allowing pre- and post-processing.
    /// Handlers are resolved from the same service provider the mediator was resolved from, so scoped
    /// handlers share the caller's scoped services (e.g. the same DbContext) and can participate in the
    /// caller's transaction — a prerequisite for atomic outbox writes. When the mediator is resolved from
    /// the root provider, scoped handler dependencies live in the root scope for the provider's lifetime.
    /// Because the outbox handler registered by <c>AddOutbox()</c> writes through those shared services, it is
    /// invoked first and on its own. Only the remaining handlers go to the dispatcher, so the outbox write never
    /// runs concurrently with another handler. User handlers that share a scoped <c>DbContext</c> or connection
    /// with each other need <see cref="SequentialEventDispatcher"/>, because the default
    /// <see cref="ParallelEventDispatcher"/> runs them concurrently.
    /// </remarks>
    public Task PublishAsync<TEvent>([NotNull] TEvent message, CancellationToken cancellationToken = default)
        where TEvent : IEvent
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(message);

        // Set the publication timestamp for tracking purposes
        message.PublishedAt = _timeProvider.GetUtcNow();

        // Resolve handlers from the caller's provider so scoped services (e.g. DbContext)
        // are shared with the publishing code and ambient transactions remain effective.
        // The copy keeps dispatchers and interceptors from mutating an array cached by the container.
        var handlers = _serviceProvider.GetServices<IEventHandler<TEvent>>().ToArray();

        // Post handlers without work for this event type count as not registered
        if (Array.Exists(handlers, static h => h is IPostEventHandler<TEvent> { IsApplicable: false }))
        {
            handlers = Array.FindAll(handlers, static h => h is not IPostEventHandler<TEvent> { IsApplicable: false });
        }

        // If there are no handlers, simply return
        if (handlers.Length == 0)
        {
            return Task.CompletedTask;
        }

        // Resolve dispatcher: keyed by event type first, then global, then default
        var dispatcher = _serviceProvider.GetKeyedService<IEventDispatcher>(typeof(TEvent)) ?? _eventDispatcher;

        // Retrieve all registered event interceptors, keeping registration order
        var interceptors = _serviceProvider.GetServices<IEventInterceptor<TEvent>>().ToArray();

        // Fast path: without interceptors, outbox handler and post handlers there is no pipeline to build
        if (
            interceptors.Length == 0
            && Array.TrueForAll(handlers, static h =>
                h is not (IPostEventHandler<TEvent> or OutboxEventHandler<TEvent>)
            )
        )
        {
            return dispatcher.DispatchAsync(message, handlers, InvokeHandlerAsync, cancellationToken);
        }

        // Execute handlers through the interceptor pipeline and dispatcher using the caller's services
        return ExecutePipelineAsync(message, handlers, dispatcher, interceptors, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// This method resolves a single query handler from the service provider and executes it through any registered interceptors.
    /// Query interceptors are applied in registration order (the first registered is outermost), forming a pipeline for cross-cutting concerns like caching or logging.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown if no handler is registered for the query type.</exception>
    public Task<TResponse> QueryAsync<TQuery, TResponse>(
        [NotNull] TQuery query,
        CancellationToken cancellationToken = default
    )
        where TQuery : IQuery<TResponse>
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(query);

        // Resolve the appropriate handler for the query
        var handler = GetSingleHandler<IQueryHandler<TQuery, TResponse>>();

        var interceptors = GetInterceptors<IRequestInterceptor<TQuery, TResponse>>(
            typeof(TQuery).IsValueType || typeof(TResponse).IsValueType
        );

        // Without interceptors the handler is called directly, which saves the delegate allocation
        return interceptors.Length == 0
            ? handler.HandleAsync(query, cancellationToken)
            : ExecuteAsync(query, handler.HandleAsync, interceptors, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// This method resolves a single streaming query handler from the service provider and executes it through any registered interceptors.
    /// Streaming query interceptors are applied in registration order (the first registered is outermost), forming a pipeline for cross-cutting concerns.
    /// Items are yielded incrementally; the caller must enumerate the result to trigger execution.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown if no handler is registered for the streaming query type.</exception>
    public IAsyncEnumerable<TResponse> StreamQueryAsync<TQuery, TResponse>(
        [NotNull] TQuery query,
        CancellationToken cancellationToken = default
    )
        where TQuery : IStreamQuery<TResponse>
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(query);

        // Resolve the appropriate handler for the streaming query
        var handler = GetSingleHandler<IStreamQueryHandler<TQuery, TResponse>>();

        var interceptors = GetInterceptors<IStreamQueryInterceptor<TQuery, TResponse>>(
            typeof(TQuery).IsValueType || typeof(TResponse).IsValueType
        );

        // Without interceptors the handler is called directly, which saves the delegate allocation
        return interceptors.Length == 0
            ? handler.HandleAsync(query, cancellationToken)
            : ExecuteStreamAsync(query, handler.HandleAsync, interceptors, cancellationToken);
    }

    /// <inheritdoc />
    /// <remarks>
    /// This method resolves a single command handler from the service provider and executes it through any registered interceptors.
    /// Command interceptors are applied in registration order (the first registered is outermost), forming a pipeline for cross-cutting concerns like validation or auditing.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown if no handler is registered for the command type.</exception>
    public Task<TResponse> SendAsync<TCommand, TResponse>(
        [NotNull] TCommand command,
        CancellationToken cancellationToken = default
    )
        where TCommand : ICommand<TResponse>
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(command);

        // Resolve the appropriate handler for the command
        var handler = GetSingleHandler<ICommandHandler<TCommand, TResponse>>();

        var interceptors = GetInterceptors<IRequestInterceptor<TCommand, TResponse>>(
            typeof(TCommand).IsValueType || typeof(TResponse).IsValueType
        );

        // Without interceptors the handler is called directly, which saves the delegate allocation
        return interceptors.Length == 0
            ? handler.HandleAsync(command, cancellationToken)
            : ExecuteAsync(command, handler.HandleAsync, interceptors, cancellationToken);
    }

    /// <summary>
    /// Builds and executes an interceptor pipeline for event handling with dispatcher integration.
    /// Interceptors are applied in registration order (the first registered is outermost), forming a chain where each interceptor
    /// can perform actions before and after calling the next interceptor or final handler.
    /// </summary>
    /// <typeparam name="TEvent">The type of event being processed.</typeparam>
    /// <param name="msg">The event to process.</param>
    /// <param name="handlers">The collection of handlers to dispatch the event to.</param>
    /// <param name="dispatcher">The dispatcher resolved for this event type.</param>
    /// <param name="interceptors">The event interceptors in registration order.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous execution of the event through the interceptor pipeline.</returns>
    private Task ExecutePipelineAsync<TEvent>(
        TEvent msg,
        IEventHandler<TEvent>[] handlers,
        IEventDispatcher dispatcher,
        IEventInterceptor<TEvent>[] interceptors,
        CancellationToken cancellationToken
    )
        where TEvent : IEvent
    {
        cancellationToken.ThrowIfCancellationRequested();

        // The outbox handler writes through the caller's scoped services (e.g. the same DbContext), so it
        // must never run concurrently with other handlers. It runs first and sequentially; only the
        // remaining handlers go through the dispatcher.
        var outboxHandlers = Array.FindAll(handlers, static h => h is OutboxEventHandler<TEvent>);

        // Post handlers bypass the dispatcher and run once all other handlers have succeeded.
        var postHandlers = Array.FindAll(handlers, static h => h is IPostEventHandler<TEvent>);
        var dispatchedHandlers =
            postHandlers.Length == 0
                ? handlers
                : Array.FindAll(handlers, static h => h is not IPostEventHandler<TEvent>);
        var otherHandlers =
            outboxHandlers.Length == 0
                ? dispatchedHandlers
                : Array.FindAll(dispatchedHandlers, static h => h is not OutboxEventHandler<TEvent>);

        // Create the dispatch action that uses the resolved dispatcher
        Task DispatchRegularAsync(TEvent message, CancellationToken token) =>
            outboxHandlers.Length == 0
                ? dispatcher.DispatchAsync(message, dispatchedHandlers, InvokeHandlerAsync, token)
                : DispatchOutboxFirstAsync(message, outboxHandlers, otherHandlers, dispatcher, token);

        async Task DispatchWithPostHandlersAsync(TEvent message, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();

            if (dispatchedHandlers.Length > 0)
            {
                await DispatchRegularAsync(message, token).ConfigureAwait(false);
            }

            await _postHandlerDispatcher
                .DispatchAsync(message, postHandlers, InvokeHandlerAsync, token)
                .ConfigureAwait(false);
        }

        // Build the interceptor chain from innermost (dispatcher) to outermost (first interceptor)
        Func<TEvent, CancellationToken, Task> next =
            postHandlers.Length == 0 ? DispatchRegularAsync : DispatchWithPostHandlersAsync;

        // Walk the interceptors from last-registered to first-registered so the first-registered
        // interceptor ends up outermost, without allocating a separate reversed sequence.
        for (var i = interceptors.Length - 1; i >= 0; i--)
        {
            var currentInterceptor = interceptors[i];
            var currentNext = next;
            // Wrap the next action with the current interceptor
            next = (req, token) => currentInterceptor.HandleAsync(req, currentNext, token);
        }

        return next(msg, cancellationToken);
    }

    /// <summary>
    /// Builds and executes an interceptor pipeline for request handling (commands and queries).
    /// Interceptors are applied in registration order (the first registered is outermost), forming a chain where each interceptor
    /// can perform actions before and after calling the next interceptor or final handler.
    /// This enables cross-cutting concerns like validation, logging, caching, and metrics without modifying handlers.
    /// </summary>
    /// <typeparam name="TRequest">The type of request being processed.</typeparam>
    /// <typeparam name="TResponse">The type of response produced.</typeparam>
    /// <param name="request">The request to process.</param>
    /// <param name="handler">The final handler to execute after all interceptors.</param>
    /// <param name="interceptors">The interceptors in registration order; not empty.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous execution of the request through the interceptor pipeline.</returns>
    private static Task<TResponse> ExecuteAsync<TRequest, TResponse>(
        TRequest request,
        Func<TRequest, CancellationToken, Task<TResponse>> handler,
        IRequestInterceptor<TRequest, TResponse>[] interceptors,
        CancellationToken cancellationToken
    )
        where TRequest : IRequest<TResponse>
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Build the interceptor chain from innermost (handler) to outermost (first interceptor)
        var next = handler;

        // Walk the interceptors from last-registered to first-registered so the first-registered
        // interceptor ends up outermost, without allocating a separate reversed sequence.
        for (var i = interceptors.Length - 1; i >= 0; i--)
        {
            var currentInterceptor = interceptors[i];
            var nextCopy = next;
            // Wrap the next action with the current interceptor
            next = (req, token) => currentInterceptor.HandleAsync(req, nextCopy, token);
        }

        return next(request, cancellationToken);
    }

    /// <summary>
    /// Builds and executes an interceptor pipeline for streaming query handling.
    /// Interceptors are applied in registration order (the first registered is outermost), forming a chain where each interceptor
    /// can perform actions before iterating the next interceptor or final handler.
    /// </summary>
    /// <typeparam name="TQuery">The type of streaming query being processed.</typeparam>
    /// <typeparam name="TResponse">The type of each item yielded.</typeparam>
    /// <param name="query">The streaming query to process.</param>
    /// <param name="handler">The final handler to execute after all interceptors.</param>
    /// <param name="interceptors">The interceptors in registration order; not empty.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>An asynchronous sequence of result items produced by the pipeline.</returns>
    private static IAsyncEnumerable<TResponse> ExecuteStreamAsync<TQuery, TResponse>(
        TQuery query,
        Func<TQuery, CancellationToken, IAsyncEnumerable<TResponse>> handler,
        IStreamQueryInterceptor<TQuery, TResponse>[] interceptors,
        CancellationToken cancellationToken
    )
        where TQuery : IStreamQuery<TResponse>
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Build the interceptor chain from innermost (handler) to outermost (first interceptor)
        var next = handler;

        // Walk the interceptors from last-registered to first-registered so the first-registered
        // interceptor ends up outermost, without allocating a separate reversed sequence.
        for (var i = interceptors.Length - 1; i >= 0; i--)
        {
            var currentInterceptor = interceptors[i];
            var nextCopy = next;
            // Wrap the next action with the current interceptor
            next = (req, token) => currentInterceptor.HandleAsync(req, nextCopy, token);
        }

        return next(query, cancellationToken);
    }

    /// <summary>
    /// Resolves the one handler of a command, query or stream query.
    /// </summary>
    /// <exception cref="InvalidOperationException">No handler or more than one handler is registered.</exception>
    private THandler GetSingleHandler<THandler>()
        where THandler : class
    {
        var services = _serviceProvider.GetServices<THandler>();
        var handlers = services as THandler[] ?? [.. services];

        if (handlers.Length == 0)
        {
            // Keeps the exception of the container for a missing handler
            return _serviceProvider.GetRequiredService<THandler>();
        }

        // Any second registration counts, also one of the same type (e.g. scanning plus explicit registration)
        if (handlers.Length > 1)
        {
            throw new InvalidOperationException(
                $"{handlers.Length} handlers are registered for '{typeof(THandler)}': {string.Join(", ", handlers.Select(h => $"'{h.GetType()}'"))}. Register exactly one."
            );
        }

        return handlers[0];
    }

    /// <summary>
    /// Resolves the registered interceptors in registration order. For requests with a value-type request or response,
    /// the closed keyed interceptors registered by <see cref="NativeAotInterceptorExtensions"/> are used when present,
    /// because the DI container cannot close open-generic interceptors over value types under NativeAOT.
    /// </summary>
    /// <typeparam name="TInterceptor">The closed interceptor service type.</typeparam>
    /// <param name="hasValueTypeArgument">Whether the request or response type is a value type.</param>
    /// <returns>The resolved interceptors.</returns>
    private TInterceptor[] GetInterceptors<TInterceptor>(bool hasValueTypeArgument)
        where TInterceptor : notnull
    {
        if (
            hasValueTypeArgument
            && _serviceProvider is IKeyedServiceProvider keyedServiceProvider
            && keyedServiceProvider.GetKeyedService(typeof(NativeAotInterceptorExtensions.Marker), typeof(TInterceptor))
                is NativeAotInterceptorExtensions.Marker marker
        )
        {
            marker.EnsureRegistrationsUnchanged();
            return [.. keyedServiceProvider.GetKeyedServices<TInterceptor>(NativeAotInterceptorExtensions.ServiceKey)];
        }

        return [.. _serviceProvider.GetServices<TInterceptor>()];
    }

    /// <summary>
    /// Invokes the outbox handlers sequentially and then dispatches the remaining handlers, so the outbox
    /// write never overlaps another handler that shares the caller's scoped services.
    /// </summary>
    /// <typeparam name="TEvent">The type of event being processed.</typeparam>
    /// <param name="message">The event to process.</param>
    /// <param name="outboxHandlers">The outbox handlers, invoked first and one after another.</param>
    /// <param name="otherHandlers">The remaining handlers, passed to <paramref name="dispatcher"/>.</param>
    /// <param name="dispatcher">The dispatcher for the remaining handlers.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous dispatch.</returns>
    /// <exception cref="AggregateException">
    /// Thrown after all handlers have run when an outbox handler failed; it also carries the failures of
    /// the remaining handlers, flattened from the dispatcher's <see cref="AggregateException"/>.
    /// </exception>
    private async Task DispatchOutboxFirstAsync<TEvent>(
        TEvent message,
        IEventHandler<TEvent>[] outboxHandlers,
        IEventHandler<TEvent>[] otherHandlers,
        IEventDispatcher dispatcher,
        CancellationToken cancellationToken
    )
        where TEvent : IEvent
    {
        cancellationToken.ThrowIfCancellationRequested();

        var exceptions = new List<Exception>();

        foreach (var handler in outboxHandlers)
        {
            try
            {
                await InvokeHandlerAsync(handler, message, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                exceptions.Add(ex);
            }
        }

        if (otherHandlers.Length > 0)
        {
            try
            {
                await dispatcher
                    .DispatchAsync(message, otherHandlers, InvokeHandlerAsync, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (AggregateException ex) when (exceptions.Count > 0)
            {
                exceptions.AddRange(ex.InnerExceptions);
            }
            catch (Exception ex) when (exceptions.Count > 0 && !cancellationToken.IsCancellationRequested)
            {
                exceptions.Add(ex);
            }
        }

        if (exceptions.Count > 0)
        {
            throw new AggregateException("One or more event handlers failed.", exceptions);
        }
    }

    /// <summary>
    /// Invokes a single event handler and logs any exception that occurs during execution.
    /// This wrapper ensures errors are captured before being re-thrown to the dispatcher.
    /// </summary>
    /// <typeparam name="TEvent">The type of event being handled.</typeparam>
    /// <param name="handler">The event handler to invoke.</param>
    /// <param name="message">The event message to pass to the handler.</param>
    /// <param name="cancellationToken">A token to monitor for cancellation requests.</param>
    /// <returns>A task representing the asynchronous handler execution.</returns>
    private async Task InvokeHandlerAsync<TEvent>(
        IEventHandler<TEvent> handler,
        TEvent message,
        CancellationToken cancellationToken
    )
        where TEvent : IEvent
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            await handler.HandleAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LogErrorPublish(message.Id, ex);
            throw;
        }
    }

    /// <summary>
    /// Logs errors that occur during event handler execution.
    /// Uses source-generated logging for optimal performance.
    /// </summary>
    /// <param name="eventId">The ID of the event that caused the error.</param>
    /// <param name="exception">The exception that occurred.</param>
    [LoggerMessage(
        Level = LogLevel.Error,
        Message = $"{nameof(PublishAsync)}: Unexpected error occurred. EventId: {{EventId}}",
        SkipEnabledCheck = true
    )]
    private partial void LogErrorPublish(string eventId, Exception exception);
}
