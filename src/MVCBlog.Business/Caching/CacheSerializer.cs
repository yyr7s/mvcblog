using System.Text.Json;
using System.Text.Json.Serialization;

namespace MVCBlog.Business.Caching;

/// <summary>
/// Serialization settings shared by the cache implementations.
/// Both the Redis cache and the in-memory cache store JSON payloads, so they have
/// identical value semantics (a cache hit never hands out a shared mutable instance)
/// and identical serialization requirements.
/// </summary>
public static class CacheSerializer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        // EF navigation properties may form object graphs with back references
        // (e.g. BlogEntry -> Author -> BlogEntries). Back references are written as null.
        ReferenceHandler = ReferenceHandler.IgnoreCycles
    };

    /// <summary>
    /// Serializes a value for the cache.
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="value">The value.</param>
    /// <returns>The JSON payload, or <c>null</c> when the value cannot be serialized.</returns>
    public static string? TrySerialize<T>(T value)
    {
        try
        {
            return JsonSerializer.Serialize(value, Options);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// Deserializes a cached payload.
    /// </summary>
    /// <typeparam name="T">The value type.</typeparam>
    /// <param name="payload">The JSON payload.</param>
    /// <param name="value">The deserialized value when successful.</param>
    /// <returns><c>true</c> when the payload could be deserialized; otherwise <c>false</c>.</returns>
    public static bool TryDeserialize<T>(string payload, out T? value)
    {
        try
        {
            value = JsonSerializer.Deserialize<T>(payload, Options);
            return true;
        }
        catch (JsonException)
        {
            value = default;
            return false;
        }
    }
}
