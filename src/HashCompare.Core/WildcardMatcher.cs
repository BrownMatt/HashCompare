using System.Text.RegularExpressions;

namespace HashCompare.Core;

/// <summary>Compiles semicolon-delimited wildcard patterns (* and ?) into case-insensitive regexes.</summary>
public static class WildcardMatcher
{
    public static IReadOnlyList<Regex> Compile(string patterns)
    {
        if (string.IsNullOrWhiteSpace(patterns))
            return [];

        var compiled = new List<Regex>();
        foreach (var raw in patterns.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var pattern = "^" + Regex.Escape(raw).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            compiled.Add(new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled));
        }

        return compiled;
    }

    public static bool IsMatch(IReadOnlyList<Regex> patterns, string value) =>
        patterns.Any(r => r.IsMatch(value));

    /// <summary>
    /// Compiled folder-exclude patterns. A segment pattern matches one directory name anywhere in
    /// the tree. A path pattern (an entry that contains \ or /) matches the full relative
    /// directory path.
    /// </summary>
    public sealed record FolderPatternSet(
        IReadOnlyList<Regex> SegmentPatterns,
        IReadOnlyList<Regex> PathPatterns);

    /// <summary>Splits folder-exclude entries into segment patterns and full-path patterns.</summary>
    public static FolderPatternSet CompileFolderPatterns(string patterns)
    {
        if (string.IsNullOrWhiteSpace(patterns))
            return new FolderPatternSet([], []);

        var segments = new List<string>();
        var paths = new List<string>();
        foreach (var raw in patterns.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Contains('\\') || raw.Contains('/'))
                paths.Add(raw.Replace('/', '\\'));
            else
                segments.Add(raw);
        }

        return new FolderPatternSet(
            Compile(string.Join(';', segments)),
            Compile(string.Join(';', paths)));
    }

    /// <summary>True when the exclude patterns match the relative directory path of a file.</summary>
    public static bool IsFolderExcluded(FolderPatternSet patterns, string relativeDir)
    {
        if (string.IsNullOrEmpty(relativeDir))
            return false;

        var normalized = relativeDir.Replace('/', '\\');
        if (IsMatch(patterns.PathPatterns, normalized))
            return true;

        return normalized.Split('\\').Any(segment => IsMatch(patterns.SegmentPatterns, segment));
    }

    /// <summary>
    /// Normalises file-exclude entries into filename wildcards. Bare extensions (".tmp" or "tmp")
    /// become "*.tmp". Entries with wildcards, and exact file names such as "Thumbs.db", are
    /// left as-is.
    /// </summary>
    public static string ExpandFileExcludes(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var expanded = raw
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p =>
                p.Contains('*') || p.Contains('?') ? p // wildcard pattern: use as-is
                : p.StartsWith('.') ? "*" + p          // ".tmp" -> "*.tmp"
                : !p.Contains('.') ? "*." + p          // "tmp"  -> "*.tmp"
                : p);                                  // exact file name, e.g. "Thumbs.db"

        return string.Join(';', expanded);
    }

    /// <summary>Appends entries to a semicolon-delimited list, de-duplicating case-insensitively.</summary>
    public static string Append(string existing, IEnumerable<string> additions)
    {
        var parts = existing
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();

        foreach (var addition in additions)
        {
            if (!parts.Contains(addition, StringComparer.OrdinalIgnoreCase))
                parts.Add(addition);
        }

        return string.Join(";", parts);
    }
}