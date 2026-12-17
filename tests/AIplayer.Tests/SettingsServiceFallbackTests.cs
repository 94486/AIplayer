using AIplayer.Settings;

namespace AIplayer.Tests;

public sealed class SettingsServiceFallbackTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "aiplayer-settings-fallback-" + Guid.NewGuid().ToString("N"));

    public SettingsServiceFallbackTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task SaveUsesPortablePrimaryWhenWritable()
    {
        var primary = Path.Combine(_root, "portable", "settings.json");
        var fallback = Path.Combine(_root, "local", "AIplayer", "settings.json");
        var service = new SettingsService([primary, fallback]);

        await service.SaveAsync(new AppSettings());

        Assert.True(File.Exists(primary));
        Assert.False(File.Exists(fallback));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(primary)!, "*.tmp"));
    }

    [Fact]
    public async Task SaveFallsBackToSecondCandidateWhenPrimaryDirectoryIsBlocked()
    {
        var blocker = Path.Combine(_root, "blocker");
        await File.WriteAllTextAsync(blocker, "not a directory");
        var primary = Path.Combine(blocker, "settings.json");
        var fallback = Path.Combine(_root, "local", "AIplayer", "settings.json");
        var service = new SettingsService([primary, fallback]);
        var settings = new AppSettings();
        settings.Subtitle.FontSize = 33;

        await service.SaveAsync(settings);

        Assert.True(File.Exists(fallback));
        var loaded = await new SettingsService(fallback).LoadAsync();
        Assert.Equal(33, loaded.Subtitle.FontSize);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(fallback)!, "*.tmp"));
    }

    [Fact]
    public async Task LoadFallsBackToExistingLegacyFileAndSaveRewritesPrimaryWhenPossible()
    {
        var primary = Path.Combine(_root, "portable", "settings.json");
        var fallback = Path.Combine(_root, "local", "AIplayer", "settings.json");
        var legacy = new AppSettings();
        legacy.Subtitle.FontSize = 34;
        await new SettingsService(fallback).SaveAsync(legacy);
        var service = new SettingsService([primary, fallback]);

        var loaded = await service.LoadAsync();
        Assert.Equal(34, loaded.Subtitle.FontSize);

        loaded.Subtitle.FontSize = 35;
        await service.SaveAsync(loaded);

        Assert.True(File.Exists(primary));
        Assert.Equal(35, (await new SettingsService(primary).LoadAsync()).Subtitle.FontSize);
    }

    [Fact]
    public async Task LoadPrefersPrimaryWhenBothCandidatesExist()
    {
        var primary = Path.Combine(_root, "portable", "settings.json");
        var fallback = Path.Combine(_root, "local", "AIplayer", "settings.json");
        var first = new AppSettings();
        first.Subtitle.FontSize = 31;
        var second = new AppSettings();
        second.Subtitle.FontSize = 22;
        await new SettingsService(primary).SaveAsync(first);
        await new SettingsService(fallback).SaveAsync(second);

        var loaded = await new SettingsService([primary, fallback]).LoadAsync();

        Assert.Equal(31, loaded.Subtitle.FontSize);
    }

    [Fact]
    public async Task SaveThrowsWhenEveryCandidateIsUnwritable()
    {
        var blocker = Path.Combine(_root, "blocker");
        await File.WriteAllTextAsync(blocker, "not a directory");
        var service = new SettingsService([Path.Combine(blocker, "a", "settings.json"), Path.Combine(blocker, "b", "settings.json")]);

        await Assert.ThrowsAnyAsync<IOException>(() => service.SaveAsync(new AppSettings()));
    }

    [Fact]
    public void DefaultCandidatesPreferPortableSettingsBesideExecutableThenLocalAppData()
    {
        var service = SettingsService.CreateDefault();

        Assert.Equal(2, service.CandidatePaths.Count);
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "settings.json"), service.CandidatePaths[0]);
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIplayer", "settings.json"), service.CandidatePaths[1]);
    }
}