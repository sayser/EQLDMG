using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EQLDamageMeter.Services;

internal sealed record ReincarnationProgress(int? ManualRank = null, ReincarnationRank? LoggedRank = null)
{
    [JsonIgnore]
    public int? Rank => LoggedRank is { } logged && logged.Rank >= (ManualRank ?? 0) ? logged.Rank : ManualRank;
}

internal sealed record ReincarnationEdit(bool SetManual = false, int? ManualRank = null, ReincarnationRank? LoggedRank = null)
{
    public ReincarnationProgress Apply(ReincarnationProgress? previous) => new(
        SetManual ? ManualRank : previous?.ManualRank,
        LoggedRank is { } logged && logged.IsBetterThan(previous?.LoggedRank) ? logged : previous?.LoggedRank);
}

internal sealed class ReincarnationStore(string? path)
{
    private readonly string _path = Path.GetFullPath(path ?? AppPaths.Combine("reincarnation.json"));

    public static string ProfileKey(LogIdentity identity) =>
        $"{identity.Server}/{identity.Character}".ToUpperInvariant();

    public Dictionary<string, ReincarnationProgress> Load(string profile) =>
        Read().GetValueOrDefault(profile) ?? [];

    public void Save(Dictionary<string, Dictionary<string, ReincarnationEdit>> pending)
    {
        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_path.ToUpperInvariant())));
        using var mutex = new Mutex(false, $"EQDM-Reincarnation-{id}");
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromMilliseconds(500)))
                throw new IOException("The reincarnation tracker is busy.");
        }
        catch (AbandonedMutexException) { }
        var temp = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            // Merge only changed rows, preserving other profiles and progress saved by another instance.
            var profiles = Read();
            foreach (var (profile, updates) in pending)
            {
                if (!profiles.TryGetValue(profile, out var rows))
                    profiles[profile] = rows = [];
                foreach (var (key, edit) in updates)
                {
                    var value = edit.Apply(rows.GetValueOrDefault(key));
                    if (value is { ManualRank: null, LoggedRank: null }) rows.Remove(key);
                    else rows[key] = value;
                }
                if (rows.Count == 0) profiles.Remove(profile);
            }
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                JsonSerializer.Serialize(stream, profiles);
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            mutex.ReleaseMutex();
            try { File.Delete(temp); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private Dictionary<string, Dictionary<string, ReincarnationProgress>> Read()
    {
        try
        {
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var profiles = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, ReincarnationProgress>>>(stream);
            if (profiles is null || profiles.Values.Any(rows => rows is null || rows.Values.Any(row =>
                    row is null || row.ManualRank is < 0 or > ReincarnationCatalog.MaxRank ||
                    row.LoggedRank?.Rank is < 1 or > ReincarnationCatalog.MaxRank)))
                throw new InvalidDataException("Invalid reincarnation tracker data.");
            return profiles;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (JsonException ex) { throw new InvalidDataException("Invalid reincarnation tracker data.", ex); }
    }
}
