namespace NetEvolve.Pulse.Tests.Unit.FluentValidation.Interceptors;

using System;
using System.Diagnostics.CodeAnalysis;
using System.Threading;
using System.Threading.Tasks;
using global::FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using NetEvolve.Extensions.TUnit;
using NetEvolve.Pulse.Extensibility;
using NetEvolve.Pulse.Interceptors;
using NetEvolve.Pulse.Tests.Unit.Internals;
using TUnit.Assertions;
using TUnit.Assertions.Extensions;
using TUnit.Core;

[TestGroup("FluentValidation")]
public sealed class FluentValidationRequestInterceptorTests
{
    private static readonly Task<string> Done = Task.FromResult("ok");

    [Test]
    public async Task HandleAsync_NullHandler_ThrowsArgumentNullException(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        var services = new ServiceCollection();
        var provider = services.BuildServiceProvider();
        await using (provider.ConfigureAwait(false))
        {
            var interceptor = new FluentValidationRequestInterceptor<TestCommand, string>(provider);

            // Act & Assert
#pragma warning disable S8969 // required to match the Func<..., Task<string?>> overload TUnit infers here
            _ = await Assert
                .That(() => interceptor.HandleAsync(new TestCommand("valid"), null!, cancellationToken)!)
                .Throws<ArgumentNullException>();
#pragma warning restore S8969
        }
    }

    [Test]
    public async Task HandleAsync_NoValidatorsRegistered_PassesThroughToHandler(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange — no IValidator<TestCommand> registered
        var services = new ServiceCollection();
        var provider = services.BuildServiceProvider();
        await using (provider.ConfigureAwait(false))
        {
            var interceptor = new FluentValidationRequestInterceptor<TestCommand, string>(provider);
            var handlerCalled = false;

            // Act
            var result = await interceptor
                .HandleAsync(
                    new TestCommand("input"),
                    (_, _) =>
                    {
                        handlerCalled = true;
                        return Task.FromResult("ok");
                    },
                    cancellationToken
                )
                .ConfigureAwait(false);

            // Assert
            using (Assert.Multiple())
            {
                _ = await Assert.That(handlerCalled).IsTrue();
                _ = await Assert.That(result).IsEqualTo("ok");
            }
        }
    }

    [Test]
    public async Task HandleAsync_ValidInput_PassesThroughToHandler(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        var services = new ServiceCollection();
        _ = services.AddScoped<IValidator<TestCommand>, AlwaysValidValidator>();
        var provider = services.BuildServiceProvider();
        await using (provider.ConfigureAwait(false))
        {
            var scope = provider.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var interceptor = new FluentValidationRequestInterceptor<TestCommand, string>(scope.ServiceProvider);
                var handlerCalled = false;

                // Act
                var result = await interceptor
                    .HandleAsync(
                        new TestCommand("valid"),
                        (_, _) =>
                        {
                            handlerCalled = true;
                            return Task.FromResult("success");
                        },
                        cancellationToken
                    )
                    .ConfigureAwait(false);

                // Assert
                using (Assert.Multiple())
                {
                    _ = await Assert.That(handlerCalled).IsTrue();
                    _ = await Assert.That(result).IsEqualTo("success");
                }
            }
        }
    }

    [Test]
    public async Task HandleAsync_InvalidInput_ThrowsValidationException(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        var services = new ServiceCollection();
        _ = services.AddScoped<IValidator<TestCommand>, AlwaysInvalidValidator>();
        var provider = services.BuildServiceProvider();
        await using (provider.ConfigureAwait(false))
        {
            var scope = provider.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var interceptor = new FluentValidationRequestInterceptor<TestCommand, string>(scope.ServiceProvider);
                var handlerCalled = false;

                // Act & Assert
#pragma warning disable S8969 // required to match the Func<..., Task<string?>> overload TUnit infers here
                _ = await Assert
                    .That(() =>
                        interceptor.HandleAsync(
                            new TestCommand("invalid"),
                            (_, _) =>
                            {
                                handlerCalled = true;
                                return Task.FromResult("should not reach");
                            },
                            cancellationToken
                        )!
                    )
                    .Throws<ValidationException>();
#pragma warning restore S8969

                _ = await Assert.That(handlerCalled).IsFalse();
            }
        }
    }

    [Test]
    public async Task HandleAsync_MultipleValidators_AggregatesAllFailures(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        var services = new ServiceCollection();
        _ = services.AddScoped<IValidator<TestCommand>, AlwaysInvalidValidator>();
        _ = services.AddScoped<IValidator<TestCommand>, AnotherInvalidValidator>();
        var provider = services.BuildServiceProvider();
        await using (provider.ConfigureAwait(false))
        {
            var scope = provider.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var interceptor = new FluentValidationRequestInterceptor<TestCommand, string>(scope.ServiceProvider);

                // Act
#pragma warning disable S8969 // required to match the Func<..., Task<string?>> overload TUnit infers here
                var exception = await Assert
                    .That(() =>
                        interceptor.HandleAsync(
                            new TestCommand("invalid"),
                            (_, _) => Task.FromResult("should not reach"),
                            cancellationToken
                        )!
                    )
                    .Throws<ValidationException>();
#pragma warning restore S8969

                // Assert — both validators contributed failures
                _ = await Assert.That(exception!.Errors.Count()).IsGreaterThanOrEqualTo(2);
            }
        }
    }

    [Test]
    public async Task HandleAsync_MultipleValidatorsOneInvalid_ThrowsValidationException(
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();
        // Arrange
        var services = new ServiceCollection();
        _ = services.AddScoped<IValidator<TestCommand>, AlwaysValidValidator>();
        _ = services.AddScoped<IValidator<TestCommand>, AlwaysInvalidValidator>();
        var provider = services.BuildServiceProvider();
        await using (provider.ConfigureAwait(false))
        {
            var scope = provider.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                var interceptor = new FluentValidationRequestInterceptor<TestCommand, string>(scope.ServiceProvider);

                // Act & Assert
#pragma warning disable S8969 // required to match the Func<..., Task<string?>> overload TUnit infers here
                _ = await Assert
                    .That(() =>
                        interceptor.HandleAsync(
                            new TestCommand("input"),
                            (_, _) => Task.FromResult("should not reach"),
                            cancellationToken
                        )!
                    )
                    .Throws<ValidationException>();
#pragma warning restore S8969
            }
        }
    }

    private sealed record TestCommand(string Value) : ICommand<string>
    {
        public string? CausationId { get; set; }
        public string? CorrelationId { get; set; }
    }

    private sealed class AlwaysValidValidator : AbstractValidator<TestCommand>
    {
        [SuppressMessage(
            "Major Code Smell",
            "S1144:Unused private types or members should be removed",
            Justification = "Validator is used by FluentValidation interceptor."
        )]
        public AlwaysValidValidator() => RuleFor(x => x.Value).NotEmpty();
    }

    private sealed class AlwaysInvalidValidator : AbstractValidator<TestCommand>
    {
        [SuppressMessage(
            "Major Code Smell",
            "S1144:Unused private types or members should be removed",
            Justification = "Validator is used by FluentValidation interceptor."
        )]
        public AlwaysInvalidValidator() =>
            RuleFor(x => x.Value).Must(_ => false).WithMessage("AlwaysInvalid: validation failed.");
    }

    private sealed class AnotherInvalidValidator : AbstractValidator<TestCommand>
    {
        [SuppressMessage(
            "Major Code Smell",
            "S1144:Unused private types or members should be removed",
            Justification = "Validator is used by FluentValidation interceptor."
        )]
        public AnotherInvalidValidator() =>
            RuleFor(x => x.Value).Must(_ => false).WithMessage("AnotherInvalid: another validation failed.");
    }

    [Test]
    public async Task HandleAsync_allocates_nothing_when_there_is_nothing_to_do(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var interceptor = new FluentValidationRequestInterceptor<TestCommand, string>(
            new ServiceCollection().BuildServiceProvider()
        );
        var request = new TestCommand("x");
        Func<TestCommand, CancellationToken, Task<string>> handler = (_, _) => Done;

        var bytes = Allocations.PerCall(() => _ = interceptor.HandleAsync(request, handler, cancellationToken));

        _ = await Assert.That(bytes).IsEqualTo(0);
    }

    [Test]
    public async Task HandleAsync_reports_a_synchronous_exception_through_the_task(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var interceptor = new FluentValidationRequestInterceptor<TestCommand, string>(
            new ServiceCollection().BuildServiceProvider()
        );

        var task = interceptor.HandleAsync(
            new TestCommand("x"),
            (_, _) => throw new InvalidOperationException("boom"),
            cancellationToken
        );

        _ = await Assert.That(task.IsFaulted).IsTrue();
        _ = await Assert.That(task.Exception!.InnerException).IsTypeOf<InvalidOperationException>();
    }

    [Test]
    public async Task HandleAsync_with_a_canceled_token_returns_a_canceled_task()
    {
        var interceptor = new FluentValidationRequestInterceptor<TestCommand, string>(
            new ServiceCollection().BuildServiceProvider()
        );

        var task = interceptor.HandleAsync(
            new TestCommand("x"),
            (_, _) => Task.FromResult("ok"),
            new CancellationToken(canceled: true)
        );

        _ = await Assert.That(task.IsCanceled).IsTrue();
    }
}
