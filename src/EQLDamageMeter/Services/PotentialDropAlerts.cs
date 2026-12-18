namespace EQLDamageMeter.Services;

public sealed class PotentialDropAlerts
{
    private static readonly Dictionary<string, string> Names = new[]
    {
        "Fragment of Ascendant Potential", "Fragment of Grand Potential", "Fragment of Greater Potential",
        "Fragment of Infinitesimal Potential", "Fragment of Infinite Potential", "Fragment of Lesser Potential",
        "Fragment of Major Potential", "Fragment of Minor Potential", "Fragment of Potential", "Fragment of Superior Potential",
        "Mote of Infinitesimal Potential", "Mote of Minor Potential", "Mote of Lesser Potential",
        "Mote of Potential", "Mote of Major Potential", "Mote of Greater Potential", "Mote of Superior Potential",
        "Mote of Grand Potential", "Mote of Ascendant Potential", "Mote of Infinite Potential"
    }.ToDictionary(name => name, StringComparer.OrdinalIgnoreCase);

    private Task _queue = Task.CompletedTask;

    // Called only for live log lines, on the UI thread. Keep speech off the
    // combat parser and play back-to-back alerts in log order.
    public void Observe(string message)
    {
        if (!SpeechPlayback.Settings.PotentialTrackingEnabled || BuffAlertService.VolumePercent <= 0 ||
            !TryReadDrop(message, out var item)) return;
        var preceding = _queue;
        _queue = Task.Run(async () =>
        {
            await preceding.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            var settings = SpeechPlayback.Settings;
            if (settings.PotentialTrackingEnabled)
                Speak(item + " dropped", settings, BuffAlertService.VolumePercent);
        });
    }

    public static bool Speak(string text, VoiceSettings settings, int volume) =>
        SpeechPlayback.Speak(text, volume,
            settings.PotentialVoiceEngine ?? settings.Engine,
            settings.PotentialVoiceEngine is not null ? settings.PotentialVoiceId :
            settings.Engine == VoiceEngineKind.Natural ? settings.NaturalVoiceId : settings.WindowsVoiceId);

    public static bool TryReadDrop(string message, out string name)
    {
        name = "";
        if (!message.StartsWith("--You have looted ", StringComparison.OrdinalIgnoreCase) &&
            !message.StartsWith("You looted ", StringComparison.OrdinalIgnoreCase) &&
            !message.StartsWith("You have looted ", StringComparison.OrdinalIgnoreCase)) return false;
        if (!message.Contains("Potential", StringComparison.OrdinalIgnoreCase)) return false;
        if (!SessionLootParser.TryReadLootedItemName(message, out var item)) return false;
        if (!Names.TryGetValue(item, out var canonical)) return false;
        name = canonical;
        return true;
    }
}
