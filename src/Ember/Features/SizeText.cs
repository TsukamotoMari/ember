namespace Ember.Features;

/// <summary>Human-readable byte counts, e.g. "3.4 MB".</summary>
internal static class SizeText
{
    public static string Format(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.##} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.#} MB",
        >= 1L << 10 => $"{bytes / 1024.0:0} KB",
        _ => $"{Math.Max(0, bytes)} B",
    };
}
