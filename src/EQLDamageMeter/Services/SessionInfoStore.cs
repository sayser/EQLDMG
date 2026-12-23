using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EQLDamageMeter.Models;

namespace EQLDamageMeter.Services;

internal sealed class SessionInfoStore(string? path = null)
{
    private readonly string _path = Path.GetFullPath(path ?? AppPaths.Combine("session_info.json"));
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private const int MaxStoredSessions = 100;
    private bool _legacyCheckpointMerged;

    public IReadOnlyList<SessionRecord> TryLoadSessions()
    {
        try
        {
            return ReadWithLegacyCheckpoint()
                .Where(item => !SessionLogBackfill.IsBackfillId(item.Id))
                .OrderByDescending(item => item.StartedAt)
                .ToArray();
        }
        catch (IOException)
        {
            return [];
        }
        catch (UnauthorizedAccessException)
        {
            return [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public Task<bool> TrySaveSessionAsync(SessionRecord snapshot) =>
        Task.Run(() => TrySaveSession(snapshot));

    private bool TrySaveSession(SessionRecord snapshot)
    {
        try
        {
            // Read/merge/replace under one lock so other launches cannot overwrite this
            // session with a stale copy of the complete history they loaded at startup.
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_path.ToUpperInvariant())));
            using var mutex = new Mutex(false, $"EQDM-SessionHistory-{key}");
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(1))) return false;
            }
            catch (AbandonedMutexException) { } // The old JSON remains intact after an interrupted write.

            var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
            try
            {
                var sessions = _legacyCheckpointMerged ? Read(_path).Sessions : ReadWithLegacyCheckpoint();
                if (snapshot.EndedAt is null &&
                    sessions.Any(item => item.Id == snapshot.Id && item.EndedAt.HasValue))
                    return true;

                sessions.RemoveAll(item => item.Id == snapshot.Id || SessionLogBackfill.IsBackfillId(item.Id));
                sessions.Add(snapshot);
                var document = new SessionInfoDocument
                {
                    Sessions = sessions
                        .OrderByDescending(item => item.StartedAt)
                        .Take(MaxStoredSessions)
                        .ToList()
                };
                using (var stream = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    JsonSerializer.Serialize(stream, document, JsonOptions);
                File.Move(temporaryPath, _path, overwrite: true);
                _legacyCheckpointMerged = true;
                return true;
            }
            finally
            {
                mutex.ReleaseMutex();
                try { File.Delete(temporaryPath); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (JsonException)
        {
            // A read failure is not an empty history; leave the original file alone.
            return false;
        }
    }

    private List<SessionRecord> ReadWithLegacyCheckpoint()
    {
        var sessions = Read(_path).Sessions;
        try
        {
            // Older versions could exit after writing a complete .tmp but before
            // promoting it. Recover missing records and completed end times only.
            foreach (var legacy in Read(_path + ".tmp").Sessions)
            {
                if (SessionLogBackfill.IsBackfillId(legacy.Id)) continue;
                var index = sessions.FindIndex(item => item.Id == legacy.Id);
                if (index < 0) sessions.Add(legacy);
                else if (sessions[index].EndedAt is null && legacy.EndedAt.HasValue)
                    sessions[index] = legacy;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (JsonException) { } // An incomplete temporary write is not recoverable.
        return sessions;
    }

    private static SessionInfoDocument Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var document = JsonSerializer.Deserialize<SessionInfoDocument>(stream, JsonOptions);
            if (document?.Sessions is null || document.Sessions.Any(item => item is null))
                throw new JsonException("Invalid session history.");

            foreach (var session in document.Sessions)
            {
                session.MotesByName ??= new(StringComparer.OrdinalIgnoreCase);
                session.FragmentsByName ??= new(StringComparer.OrdinalIgnoreCase);
                session.Loot ??= new SessionLootData();
                session.Loot.Mobs ??= [];
                foreach (var mob in session.Loot.Mobs)
                {
                    mob.Items ??= [];
                    mob.Kills ??= [];
                }
            }

            return document;
        }
        catch (FileNotFoundException) { return new SessionInfoDocument(); }
        catch (DirectoryNotFoundException) { return new SessionInfoDocument(); }
    }
}
