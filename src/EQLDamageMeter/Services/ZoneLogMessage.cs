namespace EQLDamageMeter.Services;

internal static class ZoneLogMessage
{
    public const string EnteredPrefix = "You have entered ";

    public static bool IsEntrance(string message) =>
        message.Length > EnteredPrefix.Length + 1 &&
        message.EndsWith('.') &&
        message.StartsWith(EnteredPrefix, StringComparison.OrdinalIgnoreCase) &&
        !message.AsSpan(EnteredPrefix.Length).StartsWith("an area where ", StringComparison.OrdinalIgnoreCase);
}
