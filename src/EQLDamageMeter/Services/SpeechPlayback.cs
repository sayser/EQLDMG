namespace EQLDamageMeter.Services;

public static class SpeechPlayback
{
    public static VoiceSettings Settings { get; set; } = new();

    public static bool Speak(string text, int volumePercent)
    {
        var settings = Settings;
        return Speak(text, volumePercent, settings.Engine,
            settings.Engine == VoiceEngineKind.Natural ? settings.NaturalVoiceId : settings.WindowsVoiceId);
    }

    public static bool Speak(string text, int volumePercent, VoiceEngineKind engine, string voiceId)
    {
        if (string.IsNullOrWhiteSpace(text) || volumePercent <= 0) return false;
        if (engine == VoiceEngineKind.Natural && NaturalTts.IsDownloaded)
            return NaturalTts.Speak(text, voiceId, volumePercent);
        return WindowsTts.Speak(text, engine == VoiceEngineKind.Windows ? voiceId : "", volumePercent);
    }

    public static bool Preview()
    {
        var name = Settings.Engine == VoiceEngineKind.Natural
            ? NaturalTts.Voices.FirstOrDefault(voice =>
                  voice.Id.Equals(Settings.NaturalVoiceId, StringComparison.OrdinalIgnoreCase))?.Label
              ?? "the natural voice"
            : string.IsNullOrWhiteSpace(Settings.WindowsVoiceId)
                ? "the default Windows voice"
                : Settings.WindowsVoiceId;
        return Speak($"This is {name}.", BuffAlertService.VolumePercent);
    }
}
