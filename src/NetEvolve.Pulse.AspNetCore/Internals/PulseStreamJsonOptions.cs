namespace NetEvolve.Pulse.Internals;

using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Options;
using HttpJsonOptions = Microsoft.AspNetCore.Http.Json.JsonOptions;

/// <summary>
/// Serializes the items streamed by <c>MapStreamQuery</c> with the application's <see cref="HttpJsonOptions"/>.
/// </summary>
/// <remarks>
/// The application's <see cref="JsonSerializerOptions"/> are copied once per instance with
/// <see cref="JsonSerializerOptions.WriteIndented"/> set to <see langword="false"/>, so every item is a single-line
/// JSON text that fits one NDJSON line or one SSE <c>data:</c> line. Contracts are resolved through
/// <see cref="JsonSerializerOptions.TypeInfoResolverChain"/>. The configured instance is never mutated.
/// </remarks>
internal static class PulseStreamJsonOptions
{
    private static readonly ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> DerivedOptions = new();

    /// <summary>
    /// Writes <paramref name="item"/> as single-line UTF-8 JSON text to <paramref name="stream"/>.
    /// </summary>
    /// <typeparam name="T">The declared item type.</typeparam>
    /// <param name="stream">The stream to write to.</param>
    /// <param name="item">The item to serialize.</param>
    /// <param name="jsonOptions">The application's HTTP JSON options.</param>
    /// <param name="cancellationToken">A token to cancel the write.</param>
    /// <returns>A task representing the asynchronous write.</returns>
    public static Task SerializeAsync<T>(
        Stream stream,
        T item,
        IOptions<HttpJsonOptions> jsonOptions,
        CancellationToken cancellationToken
    )
    {
        cancellationToken.ThrowIfCancellationRequested();

        return JsonSerializer.SerializeAsync(stream, item, ResolveTypeInfo(item, jsonOptions), cancellationToken);
    }

    /// <summary>
    /// Serializes <paramref name="item"/> to a single-line JSON text.
    /// </summary>
    /// <typeparam name="T">The declared item type.</typeparam>
    /// <param name="item">The item to serialize.</param>
    /// <param name="jsonOptions">The application's HTTP JSON options.</param>
    /// <returns>The JSON text, without line breaks.</returns>
    public static string Serialize<T>(T item, IOptions<HttpJsonOptions> jsonOptions) =>
        JsonSerializer.Serialize(item, ResolveTypeInfo(item, jsonOptions));

    private static JsonTypeInfo ResolveTypeInfo<T>(T item, IOptions<HttpJsonOptions> jsonOptions)
    {
        var options = DerivedOptions.GetValue(jsonOptions.Value.SerializerOptions, Create);
#if NET11_0_OR_GREATER
        JsonTypeInfo typeInfo = options.GetTypeInfo<T>();
#else
        var typeInfo = options.GetTypeInfo(typeof(T));
#endif

        // Same rule as TypedResults.Ok and ServerSentEventsResult: fall back to the runtime type unless the
        // declared contract already covers every possible runtime type.
        if (item is not null && !CoversRuntimeType(typeInfo, item.GetType()))
        {
            typeInfo = options.GetTypeInfo(item.GetType());
        }

        return typeInfo;
    }

    private static bool CoversRuntimeType(JsonTypeInfo typeInfo, Type runtimeType) =>
        typeInfo.Type == runtimeType
        || typeInfo.Type.IsSealed
        || typeInfo.Type.IsValueType
        || typeInfo.PolymorphismOptions is not null;

    private static JsonSerializerOptions Create(JsonSerializerOptions configured) =>
        // Copy instead of mutating, the configured instance is shared and may already be read-only.
        new(configured) { WriteIndented = false };
}
