using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AIplayer.Tests;

public sealed class LocalizationTests
{
    private static readonly string[] Cultures = ["en-US", "ko-KR", "ja-JP", "zh-CN"];

    // BatchSubtitleWindow maps BatchSubtitleStage enum names directly: L("Batch" + update.Stage).
    private static readonly HashSet<string> DynamicResourceKeys = new(StringComparer.Ordinal)
    {
        "BatchLoading", "BatchGenerating", "BatchTranslating", "BatchCompleted", "BatchFailed", "BatchCancelled"
    };

    [Fact]
    public void EveryCultureContainsTheSameUniqueResourceKeys()
    {
        var strings = Path.Combine(FindRepositoryRoot(), "AIplayer", "Strings");
        var keySets = Cultures.Select(culture => ReadKeys(Path.Combine(strings, culture, "Resources.resw"))).ToArray();

        Assert.NotEmpty(keySets[0]);
        foreach (var keySet in keySets.Skip(1))
            Assert.Equal(keySets[0].ToArray(), keySet.ToArray());
    }

    [Fact]
    public void EveryXamlUidHasMatchingResourceKeys()
    {
        var root = FindRepositoryRoot();
        var strings = Path.Combine(root, "AIplayer", "Strings");
        var keySets = Cultures.ToDictionary(culture => culture, culture => ReadKeys(Path.Combine(strings, culture, "Resources.resw")));
        var xamlFiles = EnumerateSourceFiles(Path.Combine(root, "AIplayer"), "*.xaml").ToArray();
        var uids = xamlFiles
            .SelectMany(path => Regex.Matches(File.ReadAllText(path), "x:Uid=\"([^\"]+)\"").Select(match => match.Groups[1].Value))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.NotEmpty(uids);

        var missing = new List<string>();
        foreach (var uid in uids)
        {
            foreach (var culture in Cultures)
            {
                if (!keySets[culture].Any(key => key.StartsWith(uid + ".", StringComparison.Ordinal)))
                    missing.Add($"{culture}: {uid}");
            }
        }
        Assert.True(missing.Count == 0, "XAML x:Uid values without matching resources:\n" + string.Join('\n', missing));
    }

    [Fact]
    public void EveryResourceKeyIsReferenced()
    {
        var root = FindRepositoryRoot();
        var strings = Path.Combine(root, "AIplayer", "Strings");
        var keys = ReadKeys(Path.Combine(strings, Cultures[0], "Resources.resw"));
        var xamlFiles = EnumerateSourceFiles(Path.Combine(root, "AIplayer"), "*.xaml").ToArray();
        var xamlText = string.Join('\n', xamlFiles.Select(File.ReadAllText));
        var uidPrefixes = Regex.Matches(xamlText, "x:Uid=\"([^\"]+)\"")
            .Select(match => match.Groups[1].Value + ".")
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var sourceText = string.Join('\n', EnumerateSourceFiles(Path.Combine(root, "AIplayer"), "*.cs")
            .Concat(EnumerateSourceFiles(Path.Combine(root, "AIplayer.Core"), "*.cs"))
            .Select(File.ReadAllText));

        var unreferenced = keys
            .Where(key => !DynamicResourceKeys.Contains(key))
            .Where(key => !uidPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.Ordinal)))
            .Where(key => !sourceText.Contains("\"" + key + "\"", StringComparison.Ordinal))
            .Where(key => !xamlText.Contains(key, StringComparison.Ordinal))
            .ToArray();
        Assert.True(unreferenced.Length == 0, "Unreferenced resource keys:\n" + string.Join('\n', unreferenced));
    }

    private static IEnumerable<string> EnumerateSourceFiles(string directory, string pattern) =>
        Directory.EnumerateFiles(directory, pattern, SearchOption.AllDirectories)
            .Where(path => !path.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"));

    private static SortedSet<string> ReadKeys(string path)
    {
        var keys = XDocument.Load(path).Root!.Elements("data").Select(element => (string?)element.Attribute("name")).Where(name => name is not null).Cast<string>().ToArray();
        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
        return new SortedSet<string>(keys, StringComparer.Ordinal);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "AIplayer.slnx"))) directory = directory.Parent;
        return directory?.FullName ?? AppContext.BaseDirectory;
    }
}