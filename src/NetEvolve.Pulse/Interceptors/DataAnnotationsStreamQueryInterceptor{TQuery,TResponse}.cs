namespace NetEvolve.Pulse.Interceptors;

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using NetEvolve.Pulse.Extensibility;

/// <summary>
/// Stream query interceptor that validates incoming queries using <see cref="Validator"/> and
/// <see cref="System.ComponentModel.DataAnnotations"/> attributes before the first item is yielded.
/// </summary>
/// <typeparam name="TQuery">The type of stream query to intercept, which must implement <see cref="IStreamQuery{TResponse}"/>.</typeparam>
/// <typeparam name="TResponse">The type of each item yielded by the streaming query.</typeparam>
/// <remarks>
/// <para><strong>Behavior:</strong></para>
/// <list type="number">
/// <item><description>The query is validated using <see cref="Validator"/> with all properties validated.</description></item>
/// <item><description>If validation succeeds or the query has no validation attributes, the query is forwarded to the handler unchanged.</description></item>
/// <item><description>If any validation failures exist, a <see cref="ValidationException"/> is thrown before the first item is yielded.</description></item>
/// </list>
/// <para><strong>Registration:</strong></para>
/// Use <c>AddDataAnnotations()</c> on the <see cref="IMediatorBuilder"/> to register this interceptor.
/// </remarks>
/// <seealso cref="Validator"/>
/// <seealso cref="ValidationException"/>
internal sealed class DataAnnotationsStreamQueryInterceptor<TQuery, TResponse>
    : IStreamQueryInterceptor<TQuery, TResponse>
    where TQuery : IStreamQuery<TResponse>
{
    /// <inheritdoc />
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:RequiresUnreferencedCode",
        Justification = "Only registered through DataAnnotationsExtensions.AddDataAnnotations, which carries RequiresUnreferencedCode and surfaces the requirement to the caller. NativeAotInterceptorExtensions only closes this interceptor for an existing open-generic registration from AddDataAnnotations."
    )]
    public IAsyncEnumerable<TResponse> HandleAsync(
        TQuery request,
        Func<TQuery, CancellationToken, IAsyncEnumerable<TResponse>> handler,
        CancellationToken cancellationToken = default
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        ArgumentNullException.ThrowIfNull(handler);

#if !NET11_0_OR_GREATER
        var validationContext = new ValidationContext(request);
        var results = new List<ValidationResult>();

        if (!Validator.TryValidateObject(request, validationContext, results, validateAllProperties: true))
        {
            throw CreateException(request, results);
        }

#endif
        return HandleCoreAsync(request, handler, cancellationToken);
    }

    private static ValidationException CreateException(TQuery request, List<ValidationResult> results)
    {
        var memberNames = results.SelectMany(r => r.MemberNames).Distinct(StringComparer.Ordinal);
        var errorMessage = string.Join(Environment.NewLine, results.Select(r => r.ErrorMessage));
        return new ValidationException(new ValidationResult(errorMessage, memberNames), null, request);
    }

#if NET11_0_OR_GREATER
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026:RequiresUnreferencedCode",
        Justification = "Only registered through DataAnnotationsExtensions.AddDataAnnotations, which carries RequiresUnreferencedCode and surfaces the requirement to the caller. NativeAotInterceptorExtensions only closes this interceptor for an existing open-generic registration from AddDataAnnotations."
    )]
#endif
    private static async IAsyncEnumerable<TResponse> HandleCoreAsync(
        TQuery request,
        Func<TQuery, CancellationToken, IAsyncEnumerable<TResponse>> handler,
        [EnumeratorCancellation] CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

#if NET11_0_OR_GREATER
        // Asynchronous validation rules can only run once the stream is enumerated.
        var validationContext = new ValidationContext(request);
        var results = new List<ValidationResult>();

        if (
            !await Validator
                .TryValidateObjectAsync(
                    request,
                    validationContext,
                    results,
                    validateAllProperties: true,
                    cancellationToken
                )
                .ConfigureAwait(false)
        )
        {
            throw CreateException(request, results);
        }

#endif
        await foreach (
            var item in handler(request, cancellationToken).WithCancellation(cancellationToken).ConfigureAwait(false)
        )
        {
            yield return item;
        }
    }
}
