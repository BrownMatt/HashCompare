using HashCompare.Core;
using Xunit;

namespace HashCompare.Core.Tests;

public sealed class WildcardMatcherTests
{
    [Fact]
    public void CompileNoPatternsReturnsEmptyList()
    {
        var patterns = WildcardMatcher.Compile("");
        Assert.Empty(patterns);
    }

    [Fact]
    public void CompileSinglePatternCompilesCorrectly()
    {
        var patterns = WildcardMatcher.Compile("*.txt");
        Assert.Single(patterns);
        Assert.True(WildcardMatcher.IsMatch(patterns, "test.txt"));
        Assert.False(WildcardMatcher.IsMatch(patterns, "test.pdf"));
    }

    [Fact]
    public void CompileMultiplePatternsReturnsMultipleRegexes()
    {
        var patterns = WildcardMatcher.Compile("*.txt;*.log");
        Assert.Equal(2, patterns.Count);
        Assert.True(WildcardMatcher.IsMatch(patterns, "file.txt"));
        Assert.True(WildcardMatcher.IsMatch(patterns, "file.log"));
    }

    [Fact]
    public void IsMatchWithNoPatternsReturnsFalse()
    {
        var patterns = WildcardMatcher.Compile("");
        Assert.False(WildcardMatcher.IsMatch(patterns, "anyfile.txt"));
    }

    [Theory]
    [InlineData("*.txt", "file.txt", true)]
    [InlineData("*.txt", "folder/file.txt", true)]
    [InlineData("*.txt", "file.log", false)]
    [InlineData("test*", "test", true)]
    [InlineData("test*", "testing", true)]
    [InlineData("test*", "stest", false)]
    [InlineData("file?.txt", "file1.txt", true)]
    [InlineData("file?.txt", "file10.txt", false)]
    [InlineData("file?.txt", "file.txt", false)]
    public void IsMatchHonorsWildcards(string pattern, string value, bool expected)
    {
        var patterns = WildcardMatcher.Compile(pattern);
        Assert.Equal(expected, WildcardMatcher.IsMatch(patterns, value));
    }

    [Fact]
    public void SemicolonListMatchesAnyEntry()
    {
        var patterns = WildcardMatcher.Compile("bin; obj ;*.tmp");
        Assert.True(WildcardMatcher.IsMatch(patterns, "bin"));
        Assert.True(WildcardMatcher.IsMatch(patterns, "obj"));
        Assert.True(WildcardMatcher.IsMatch(patterns, "x.tmp"));
        Assert.False(WildcardMatcher.IsMatch(patterns, "src"));
    }

    [Theory]
    [InlineData(".tmp", "*.tmp")]      // bare dotted extension
    [InlineData("tmp", "*.tmp")]       // bare extension without dot
    [InlineData("*.tmp", "*.tmp")]     // already a wildcard: unchanged
    [InlineData("thumbs.db?", "thumbs.db?")]
    [InlineData(".tmp;log", "*.tmp;*.log")]
    [InlineData("", "")]
    [InlineData("Thumbs.db", "Thumbs.db")]       // exact file name: unchanged
    [InlineData("report.tmp", "report.tmp")]     // exact file name: unchanged
    [InlineData(".tmp;Thumbs.db;log", "*.tmp;Thumbs.db;*.log")]
    public void ExpandFileExcludesNormalisesEntries(string raw, string expected)
    {
        Assert.Equal(expected, WildcardMatcher.ExpandFileExcludes(raw));
    }

    [Fact]
    public void ExactFileNameExcludeMatchesOnlyThatName()
    {
        var patterns = WildcardMatcher.Compile(WildcardMatcher.ExpandFileExcludes("Thumbs.db"));
        Assert.True(WildcardMatcher.IsMatch(patterns, "Thumbs.db"));
        Assert.False(WildcardMatcher.IsMatch(patterns, "a.Thumbs.db"));
    }

    // ----- Folder pattern sets (segment vs full relative path) -----

    [Fact]
    public void CompileFolderPatternsSplitsSegmentAndPathEntries()
    {
        var set = WildcardMatcher.CompileFolderPatterns(@"bin;docs\sub;logs/old");
        Assert.Single(set.SegmentPatterns);
        Assert.Equal(2, set.PathPatterns.Count);
    }

    [Theory]
    [InlineData(@"src\bin", true)]           // segment "bin" matches anywhere
    [InlineData("bin", true)]                // segment "bin" matches at the root
    [InlineData(@"docs\sub", true)]          // path pattern matches exactly
    [InlineData(@"other\sub", false)]        // same leaf name elsewhere stays visible
    [InlineData("sub", false)]               // bare leaf does not match a path pattern
    [InlineData(@"docs\sub2", false)]        // no prefix matching
    [InlineData(@"docs\sub\deeper", false)]  // subfolders of a hidden folder stay visible
    [InlineData("docs/sub", true)]           // forward slashes in the value
    [InlineData("", false)]                  // root files have no directory
    public void IsFolderExcludedHonorsBothPatternForms(string relativeDir, bool expected)
    {
        var set = WildcardMatcher.CompileFolderPatterns(@"bin;docs\sub");
        Assert.Equal(expected, WildcardMatcher.IsFolderExcluded(set, relativeDir));
    }

    [Fact]
    public void FolderPathPatternAcceptsForwardSlashes()
    {
        var set = WildcardMatcher.CompileFolderPatterns("docs/sub");
        Assert.True(WildcardMatcher.IsFolderExcluded(set, @"docs\sub"));
    }

    [Fact]
    public void FolderPathPatternSupportsWildcards()
    {
        var set = WildcardMatcher.CompileFolderPatterns(@"docs\*");
        Assert.True(WildcardMatcher.IsFolderExcluded(set, @"docs\sub"));
        Assert.False(WildcardMatcher.IsFolderExcluded(set, @"other\docs"));
    }

    [Fact]
    public void EmptyFolderPatternsExcludeNothing()
    {
        var set = WildcardMatcher.CompileFolderPatterns("");
        Assert.False(WildcardMatcher.IsFolderExcluded(set, @"docs\sub"));
    }

    // ----- Append -----

    [Theory]
    [InlineData("", "*.tmp", "*.tmp")]
    [InlineData("bin;obj", @"docs\sub", @"bin;obj;docs\sub")]
    [InlineData("bin;obj", "BIN", "bin;obj")] // duplicate (case-insensitive) skipped
    public void AppendDeDuplicatesCaseInsensitively(string existing, string addition, string expected)
    {
        Assert.Equal(expected, WildcardMatcher.Append(existing, [addition]));
    }
}