namespace MVCBlog.Business.Caching;

/// <summary>
/// Envelope stored in the cache. It distinguishes "nothing cached" from
/// "cached: the value does not exist" which is needed for negative caching
/// (e.g. an unknown permalink).
/// </summary>
/// <typeparam name="T">The cached value type.</typeparam>
public sealed class CacheEntry<T>
    where T : class
{
    /// <summary>
    /// Gets or sets a value indicating whether the entry holds a value.
    /// </summary>
    public bool HasValue { get; set; }

    /// <summary>
    /// Gets or sets the cached value; <c>null</c> when <see cref="HasValue"/> is <c>false</c>.
    /// </summary>
    public T? Value { get; set; }

    /// <summary>
    /// Creates an envelope for the given value.
    /// </summary>
    /// <param name="value">The value to wrap, may be <c>null</c>.</param>
    /// <returns>The envelope.</returns>
    public static CacheEntry<T> FromValue(T? value)
    {
        return new CacheEntry<T> { HasValue = value != null, Value = value };
    }
}
