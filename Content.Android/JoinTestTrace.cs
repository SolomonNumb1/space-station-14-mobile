using System.Text.RegularExpressions;

namespace Content.Android;

internal static class JoinTestTrace
{
    private static readonly object Gate = new();
    private static readonly HashSet<string> Seen = new();
    private static readonly Regex EngineId = new("^[A-Za-z0-9][A-Za-z0-9._-]{0,95}$");
    private static readonly Regex LobbyState = new(@"Switching to state [\w.]+\.(LobbyState|GameplayState|GameScreen)\b");
    private static string? _path;

    public static void Start()
    {
        lock (Gate)
        {
            Seen.Clear();
            _path = Path.Combine(CrashReporter.FilesDir, "join-trace.log");
            try
            {
                File.WriteAllText(_path, "");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _path = null;
            }
        }
        Record("starting");
    }

    public static void RecordConsoleLine(string line)
    {
        if (line.Contains("Client completed serializer handshake", StringComparison.Ordinal))
            Record("serializer_handshake");
        else if (line.Contains("Switching to state ", StringComparison.Ordinal) && LobbyState.IsMatch(line))
            Record("lobby_entered");
        else if (line.Contains("Connect denied", StringComparison.OrdinalIgnoreCase))
            Record("server_denied");
        else if (line.Contains("Loading of server user data failed", StringComparison.Ordinal))
            Record("server_user_data_failed");
        else if (line.Contains("Status changed to Disconnected", StringComparison.Ordinal))
            Record("disconnected");
    }

    public static void Record(string stage, string? engine = null)
    {
        lock (Gate)
        {
            if (_path == null || !Seen.Add(stage))
                return;

            var suffix = engine != null && EngineId.IsMatch(engine) ? $" {engine}" : "";
            try
            {
                File.AppendAllText(_path, $"{DateTimeOffset.UtcNow.ToUnixTimeSeconds()} {stage}{suffix}\n");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _path = null;
            }
        }
    }
}
