using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace EQLDamageMeter.Services;

internal sealed record ReincarnationRank(int Rank, DateTime SeenAt)
{
    public bool IsBetterThan(ReincarnationRank? previous) =>
        previous is null || Rank > previous.Rank || Rank == previous.Rank && SeenAt < previous.SeenAt;
}

internal static partial class ReincarnationLog
{
    // Match the AA gain/upgrade message shapes present in EQL logs, using the
    // exact known AA title. Token drops, character levels and chat aren't evidence.
    [GeneratedRegex("""\AYou have (?:gained the ability "(?<gain>(?:Class|Race) Reincarnation: [A-Za-z ]+)"|improved (?<upgrade>(?:Class|Race) Reincarnation: [A-Za-z ]+) (?<rank>[23])) at a cost of [0-9]+ ability points?\.\z""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RankMessage();

    public static bool TryParse(DateTime at, string message, out string key, out ReincarnationRank? evidence)
    {
        key = "";
        evidence = null;
        if (!message.StartsWith("You have ", StringComparison.OrdinalIgnoreCase) ||
            !message.Contains(" Reincarnation: ", StringComparison.OrdinalIgnoreCase))
            return false;

        var match = RankMessage().Match(message);
        if (!match.Success) return false;
        var upgrade = match.Groups["rank"];
        var ability = match.Groups[upgrade.Success ? "upgrade" : "gain"].Value;
        if (!ReincarnationCatalog.TryGetKey(ability, out key)) return false;
        evidence = new ReincarnationRank(upgrade.Success ? upgrade.ValueSpan[0] - '0' : 1, at);
        return true;
    }

    public static Dictionary<string, ReincarnationRank> ReadHistory(string path, long end, string character,
        CancellationToken token)
    {
        var ranks = new Dictionary<string, ReincarnationRank>();
        var parser = new LogLineParser(character);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            64 * 1024, FileOptions.SequentialScan);
        var buffer = new byte[64 * 1024];
        var pending = new byte[512]; // An AA message with its timestamp is well under this.
        var pendingLength = 0;
        var oversize = false;
        while (end > 0)
        {
            token.ThrowIfCancellationRequested();
            var count = stream.Read(buffer, 0, (int)Math.Min(end, buffer.Length));
            if (count == 0) throw new EndOfStreamException("The log shrank during reincarnation history scan.");
            end -= count;
            var remaining = buffer.AsSpan(0, count);
            while (!remaining.IsEmpty)
            {
                var newline = remaining.IndexOf((byte)'\n');
                var line = newline < 0 ? remaining : remaining[..newline];
                if (line.Length > pending.Length - pendingLength) oversize = true;
                if (!oversize)
                {
                    if (newline >= 0 && pendingLength == 0) Observe(line);
                    else
                    {
                        line.CopyTo(pending.AsSpan(pendingLength));
                        pendingLength += line.Length;
                        if (newline >= 0) Observe(pending.AsSpan(0, pendingLength));
                    }
                }
                if (newline < 0) break;
                pendingLength = 0;
                oversize = false;
                remaining = remaining[(newline + 1)..];
            }
        }
        return ranks;

        void Observe(ReadOnlySpan<byte> raw)
        {
            var envelope = raw.IndexOf("] "u8);
            if (envelope < 0) return;
            var messageBytes = raw[(envelope + 2)..];
            if (!StartsWithAscii(messageBytes, "you have gained the ability \""u8) &&
                !StartsWithAscii(messageBytes, "you have improved "u8)) return;
            var line = Encoding.UTF8.GetString(raw).TrimStart('\uFEFF').TrimEnd('\r');
            if (parser.TryParseEnvelope(line, out var at, out var message) &&
                TryParse(at, message, out var key, out var evidence) && evidence!.IsBetterThan(ranks.GetValueOrDefault(key)))
                ranks[key] = evidence;
        }
    }

    private static bool StartsWithAscii(ReadOnlySpan<byte> text, ReadOnlySpan<byte> lowerPrefix)
    {
        if (text.Length < lowerPrefix.Length) return false;
        for (var i = 0; i < lowerPrefix.Length; i++)
        {
            var value = text[i];
            if (value is >= (byte)'A' and <= (byte)'Z') value += 32;
            if (value != lowerPrefix[i]) return false;
        }
        return true;
    }
}
