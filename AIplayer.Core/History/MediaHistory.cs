using AIplayer.Media;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIplayer.History;

public sealed record RecentMediaItem(MediaSourceKind SourceType, string DisplayName, string Location, DateTimeOffset LastOpened, long LastPlaybackPositionMicroseconds);
public sealed record FavoriteItem(MediaSourceKind SourceType, string DisplayName, string Location, bool IsFolder, DateTimeOffset Added);

public sealed class MediaHistoryService
{
    private const int MaximumRecentItems = 20;
    private readonly string[] _recentPaths;
    private readonly string[] _favoritePaths;
    private readonly SemaphoreSlim _recentLock = new(1, 1);
    private readonly SemaphoreSlim _favoritesLock = new(1, 1);
    // UI mutations run on the dispatcher while saves snapshot on a worker thread;
    // guard the in-memory lists so a concurrent save never enumerates a changing list.
    private readonly object _recentSync = new();
    private readonly object _favoritesSync = new();
    private readonly Lazy<Task> _recentLoadTask;
    private readonly Lazy<Task> _favoritesLoadTask;
    private long _recentChangeVersion;
    private long _recentSavedVersion;
    private long _favoritesChangeVersion;
    private long _favoritesSavedVersion;
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public MediaHistoryService(string recentPath, string favoritesPath)
        : this([recentPath], [favoritesPath]) { }

    internal MediaHistoryService(IReadOnlyList<string> recentPaths, IReadOnlyList<string> favoritePaths)
    {
        if (recentPaths.Count == 0 || favoritePaths.Count == 0)
            throw new ArgumentException("At least one history path is required.");
        _recentPaths = recentPaths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _favoritePaths = favoritePaths.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _recentLoadTask = new Lazy<Task>(LoadRecentCoreAsync, LazyThreadSafetyMode.ExecutionAndPublication);
        _favoritesLoadTask = new Lazy<Task>(LoadFavoritesCoreAsync, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>
    /// Portable builds keep recent/favorite history beside the executable so opening media
    /// never touches protected AppData folders; read-only installs fall back to LocalAppData.
    /// </summary>
    public static MediaHistoryService CreateDefault()
    {
        var portable = AppContext.BaseDirectory;
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIplayer");
        return new MediaHistoryService(
            [Path.Combine(portable, "recent.json"), Path.Combine(local, "recent.json")],
            [Path.Combine(portable, "favorites.json"), Path.Combine(local, "favorites.json")]);
    }

    public List<RecentMediaItem> Recent { get; private set; } = [];
    public List<FavoriteItem> Favorites { get; private set; } = [];

    public Task LoadRecentAsync(CancellationToken cancellationToken = default) =>
        cancellationToken.CanBeCanceled ? _recentLoadTask.Value.WaitAsync(cancellationToken) : _recentLoadTask.Value;

    public Task LoadFavoritesAsync(CancellationToken cancellationToken = default) =>
        cancellationToken.CanBeCanceled ? _favoritesLoadTask.Value.WaitAsync(cancellationToken) : _favoritesLoadTask.Value;

    public void AddRecent(IMediaSource source, long positionMicroseconds, int limit)
    {
        var key = Normalize(source.Location);
        lock (_recentSync)
        {
            Recent.RemoveAll(item => Normalize(item.Location) == key);
            Recent.Insert(0, new RecentMediaItem(source.Kind, source.DisplayName, source.Location, DateTimeOffset.UtcNow, Math.Max(0, positionMicroseconds)));
            var effectiveLimit = Math.Clamp(limit, 1, MaximumRecentItems);
            if (Recent.Count > effectiveLimit) Recent.RemoveRange(effectiveLimit, Recent.Count - effectiveLimit);
        }
        Interlocked.Increment(ref _recentChangeVersion);
    }

    public bool AddFavorite(IMediaSource source, bool isFolder = false)
    {
        var key = Normalize(source.Location);
        lock (_favoritesSync)
        {
            if (Favorites.Any(item => Normalize(item.Location) == key)) return false;
            var favorite = new FavoriteItem(source.Kind, source.DisplayName, source.Location, isFolder, DateTimeOffset.UtcNow);
            var insertionIndex = isFolder ? Favorites.FindIndex(item => !item.IsFolder) : -1;
            if (insertionIndex < 0) Favorites.Add(favorite);
            else Favorites.Insert(insertionIndex, favorite);
        }
        Interlocked.Increment(ref _favoritesChangeVersion);
        return true;
    }

    public bool RemoveFavorite(string location)
    {
        bool removed;
        lock (_favoritesSync) removed = Favorites.RemoveAll(item => Normalize(item.Location) == Normalize(location)) > 0;
        if (removed) Interlocked.Increment(ref _favoritesChangeVersion);
        return removed;
    }

    public bool ReorderFavorites(IEnumerable<string> orderedLocations)
    {
        lock (_favoritesSync)
        {
            var favoritesByLocation = new Dictionary<string, FavoriteItem>();
            foreach (var item in Favorites) favoritesByLocation[Normalize(item.Location)] = item;
            var reordered = new List<FavoriteItem>(Favorites.Count);

            foreach (var location in orderedLocations)
            {
                if (favoritesByLocation.Remove(Normalize(location), out var favorite)) reordered.Add(favorite);
            }

            reordered.AddRange(Favorites.Where(item => favoritesByLocation.ContainsKey(Normalize(item.Location))));
            reordered = PutFoldersFirst(reordered);
            if (Favorites.SequenceEqual(reordered)) return false;
            Favorites = reordered;
        }
        Interlocked.Increment(ref _favoritesChangeVersion);
        return true;
    }

    public async Task ClearRecentAsync(CancellationToken cancellationToken = default)
    {
        await LoadRecentAsync(cancellationToken).ConfigureAwait(false);
        await _recentLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_recentSync) Recent = [];
            Interlocked.Increment(ref _recentChangeVersion);
            var clearedVersion = Volatile.Read(ref _recentChangeVersion);
            var empty = new RecentHistoryData([]);
            Exception? failure = null;
            foreach (var path in _recentPaths)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!File.Exists(path)) continue;
                try
                {
                    await WriteAsync([path], empty, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
                {
                    failure ??= exception;
                }
            }
            if (failure is not null) throw failure;
            Volatile.Write(ref _recentSavedVersion, clearedVersion);
        }
        finally { _recentLock.Release(); }
    }

    public async Task SaveRecentAsync(CancellationToken cancellationToken = default)
    {
        await LoadRecentAsync(cancellationToken).ConfigureAwait(false);
        if (Volatile.Read(ref _recentChangeVersion) == Volatile.Read(ref _recentSavedVersion)) return;
        await _recentLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var versionToSave = Volatile.Read(ref _recentChangeVersion);
            if (versionToSave == Volatile.Read(ref _recentSavedVersion)) return;
            RecentHistoryData snapshot;
            lock (_recentSync) snapshot = new RecentHistoryData(Recent.ToList());
            await WriteAsync(_recentPaths, snapshot, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _recentSavedVersion, versionToSave);
        }
        finally { _recentLock.Release(); }
    }

    public async Task SaveFavoritesAsync(CancellationToken cancellationToken = default)
    {
        await LoadFavoritesAsync(cancellationToken).ConfigureAwait(false);
        if (Volatile.Read(ref _favoritesChangeVersion) == Volatile.Read(ref _favoritesSavedVersion)) return;
        await _favoritesLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var versionToSave = Volatile.Read(ref _favoritesChangeVersion);
            if (versionToSave == Volatile.Read(ref _favoritesSavedVersion)) return;
            FavoritesData snapshot;
            lock (_favoritesSync) snapshot = new FavoritesData(Favorites.ToList());
            await WriteAsync(_favoritePaths, snapshot, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _favoritesSavedVersion, versionToSave);
        }
        finally { _favoritesLock.Release(); }
    }

    private async Task LoadRecentCoreAsync()
    {
        await _recentLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (SelectLoadPath(_recentPaths) is { } recentPath)
            {
                var data = await ReadAsync<RecentHistoryData>(recentPath).ConfigureAwait(false);
                lock (_recentSync) Recent = (data?.Recent ?? []).Take(MaximumRecentItems).ToList();
            }
            Interlocked.Exchange(ref _recentChangeVersion, 0);
            Interlocked.Exchange(ref _recentSavedVersion, 0);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            lock (_recentSync) Recent = [];
        }
        finally { _recentLock.Release(); }
    }

    private async Task LoadFavoritesCoreAsync()
    {
        await _favoritesLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (SelectLoadPath(_favoritePaths) is { } favoritePath)
            {
                var data = await ReadAsync<FavoritesData>(favoritePath).ConfigureAwait(false);
                lock (_favoritesSync) Favorites = PutFoldersFirst(data?.Favorites ?? []);
            }
            Interlocked.Exchange(ref _favoritesChangeVersion, 0);
            Interlocked.Exchange(ref _favoritesSavedVersion, 0);
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            lock (_favoritesSync) Favorites = [];
        }
        finally { _favoritesLock.Release(); }
    }

    private static async Task<T?> ReadAsync<T>(string path)
    {
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return await JsonSerializer.DeserializeAsync<T>(stream, JsonOptions).ConfigureAwait(false);
    }

    private static string? SelectLoadPath(IReadOnlyList<string> paths)
    {
        foreach (var path in paths)
        {
            if (File.Exists(path)) return path;
        }
        return null;
    }

    private static async Task WriteAsync<T>(IReadOnlyList<string> paths, T data, CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(path)!;
            string? temporaryPath = null;
            try
            {
                Directory.CreateDirectory(directory);
                temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
                await using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 16 * 1024, FileOptions.Asynchronous | FileOptions.WriteThrough))
                {
                    await JsonSerializer.SerializeAsync(stream, data, JsonOptions, cancellationToken).ConfigureAwait(false);
                    await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                }
                File.Move(temporaryPath, path, true);
                return;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException)
            {
                lastError = exception;
            }
            finally
            {
                try { if (temporaryPath is not null && File.Exists(temporaryPath)) File.Delete(temporaryPath); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            }
        }
        throw lastError ?? new IOException("No writable history path was found.");
    }

    private static List<FavoriteItem> PutFoldersFirst(IEnumerable<FavoriteItem> favorites)
    {
        var items = favorites.ToList();
        return items.Where(item => item.IsFolder).Concat(items.Where(item => !item.IsFolder)).ToList();
    }

    private static string Normalize(string? location)
    {
        var value = location?.Trim() ?? string.Empty;
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && !uri.IsFile)
            return uri.GetComponents(UriComponents.HttpRequestUrl, UriFormat.UriEscaped).TrimEnd('/').ToUpperInvariant();
        try
        {
            return Path.GetFullPath(value).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).ToUpperInvariant();
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException or System.Security.SecurityException)
        {
            // A hand-edited or corrupt history entry must never crash opening the player.
            return value.Replace('\\', '/').TrimEnd('/').ToUpperInvariant();
        }
    }
    private sealed record RecentHistoryData(List<RecentMediaItem> Recent);
    private sealed record FavoritesData(List<FavoriteItem> Favorites);
}
