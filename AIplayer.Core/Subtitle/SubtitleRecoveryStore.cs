using System.Text.Json;

namespace AIplayer.Subtitle;

/// <summary>
/// Crash-safe recovery snapshots for generated subtitles. The JSON file lives beside
/// local media with a non-subtitle extension so normal sidecar discovery never treats
/// an in-progress result as a finished subtitle file.
/// </summary>
public static class SubtitleRecoveryStore
{
    private const int CurrentVersion = 1;
    private const string Suffix = ".aiplayer.partial.json";
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false
    };

    public static string GetPath(string mediaPath)
    {
        var fullPath = Path.GetFullPath(mediaPath);
        return Path.Combine(
            Path.GetDirectoryName(fullPath)!,
            Path.GetFileNameWithoutExtension(fullPath) + Suffix);
    }

    public static bool IsLocalMediaPath(string? source)
    {
        if (string.IsNullOrWhiteSpace(source)) return false;
        var path = Uri.TryCreate(source, UriKind.Absolute, out var uri)
            ? uri.IsFile ? uri.LocalPath : null
            : source;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return false;
        return File.Exists(path);
    }

    public static SubtitleRecoverySnapshot? CreateSnapshot(string mediaPath, SubtitleTrack? track)
    {
        if (!IsLocalMediaPath(mediaPath) || track is null || track.Cues.Count == 0) return null;
        var file = new FileInfo(Path.GetFullPath(mediaPath));
        return new SubtitleRecoverySnapshot
        {
            Version = CurrentVersion,
            MediaFileName = file.Name,
            MediaLength = file.Length,
            MediaLastWriteUtcTicks = file.LastWriteTimeUtc.Ticks,
            TrackName = track.Name,
            TrackFormat = track.Format,
            Cues = track.Cues.Select(cue => new SubtitleRecoveryCue
            {
                StartMicroseconds = cue.StartMicroseconds,
                EndMicroseconds = cue.EndMicroseconds,
                Text = cue.Text,
                TranslatedText = cue.TranslatedText,
                Speaker = cue.Speaker,
                Confidence = cue.Confidence,
                Source = cue.Source.ToString()
            }).ToList()
        };
    }

    public static async Task<bool> SaveSnapshotAsync(string mediaPath, SubtitleRecoverySnapshot? snapshot,
        CancellationToken cancellationToken = default)
    {
        if (snapshot is null || snapshot.Cues.Count == 0 || !IsLocalMediaPath(mediaPath)) return false;
        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = GetPath(mediaPath);
            var directory = Path.GetDirectoryName(path)!;
            if (!Directory.Exists(directory)) return false;
            var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
            try
            {
                await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(snapshot, JsonOptions), cancellationToken)
                    .ConfigureAwait(false);
                File.Move(temporary, path, overwrite: true);
                return true;
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return false;
        }
        finally
        {
            Gate.Release();
        }
    }

    public static async Task SaveAsync(string mediaPath, SubtitleTrack? track, CancellationToken cancellationToken = default)
    {
        var snapshot = CreateSnapshot(mediaPath, track);
        if (snapshot is not null) await SaveSnapshotAsync(mediaPath, snapshot, cancellationToken).ConfigureAwait(false);
    }

    public static SubtitleDocument? TryLoad(string mediaPath)
    {
        var path = GetPath(mediaPath);
        if (!File.Exists(path)) return null;
        try
        {
            var snapshot = JsonSerializer.Deserialize<SubtitleRecoverySnapshot>(File.ReadAllText(path), JsonOptions);
            if (snapshot is null || snapshot.Version != CurrentVersion || snapshot.Cues.Count == 0) return null;
            var media = new FileInfo(Path.GetFullPath(mediaPath));
            if (media.Exists &&
                ((snapshot.MediaLength > 0 && snapshot.MediaLength != media.Length) ||
                 (snapshot.MediaLastWriteUtcTicks > 0 && snapshot.MediaLastWriteUtcTicks != media.LastWriteTimeUtc.Ticks)))
            {
                Delete(mediaPath);
                return null;
            }
            var document = new SubtitleDocument();
            var track = document.EnsureTrack(string.IsNullOrWhiteSpace(snapshot.TrackFormat) ? "srt" : snapshot.TrackFormat);
            track.Name = string.IsNullOrWhiteSpace(snapshot.TrackName) ? "Default" : snapshot.TrackName;
            foreach (var cue in snapshot.Cues.OrderBy(item => item.StartMicroseconds).ThenBy(item => item.EndMicroseconds))
            {
                if (cue.StartMicroseconds < 0 || cue.EndMicroseconds <= cue.StartMicroseconds) continue;
                if (string.IsNullOrWhiteSpace(cue.Text)) continue;
                track.Cues.Add(new SubtitleCue
                {
                    StartMicroseconds = cue.StartMicroseconds,
                    EndMicroseconds = cue.EndMicroseconds,
                    Text = cue.Text,
                    TranslatedText = cue.TranslatedText,
                    Speaker = cue.Speaker,
                    Confidence = cue.Confidence,
                    Source = Enum.TryParse<SubtitleCueSource>(cue.Source, out var source)
                        ? source : SubtitleCueSource.AutomaticSpeechRecognition
                });
            }
            if (track.Cues.Count == 0) return null;
            document.MarkRecovered();
            return document;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public static void Delete(string? mediaPath)
    {
        if (string.IsNullOrWhiteSpace(mediaPath)) return;
        try
        {
            if (!IsLocalMediaPath(mediaPath)) return;
            var path = GetPath(mediaPath);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }
}

public sealed class SubtitleRecoverySnapshot
{
    public int Version { get; set; }
    public string MediaFileName { get; set; } = string.Empty;
    public long MediaLength { get; set; }
    public long MediaLastWriteUtcTicks { get; set; }
    public string TrackName { get; set; } = "Default";
    public string TrackFormat { get; set; } = "srt";
    public List<SubtitleRecoveryCue> Cues { get; set; } = [];
}

public sealed class SubtitleRecoveryCue
{
    public long StartMicroseconds { get; set; }
    public long EndMicroseconds { get; set; }
    public string Text { get; set; } = string.Empty;
    public string? TranslatedText { get; set; }
    public string? Speaker { get; set; }
    public double? Confidence { get; set; }
    public string Source { get; set; } = "AutomaticSpeechRecognition";
}