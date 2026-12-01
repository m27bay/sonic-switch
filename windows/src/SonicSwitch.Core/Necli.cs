namespace SonicSwitch.Core;

public enum VpnState { Disconnected, Connected, Unknown }

public enum NecliEventKind { None, Connected, Failed, CodeRequested }

public sealed record NecliEvent(NecliEventKind Kind, string Message = "");

/// <summary>Pure parsing of NetExtender CLI (NECLI.exe) output. No process access here.</summary>
public static class Necli
{
    public static readonly string[] KnownPaths =
    [
        @"C:\Program Files\SonicWall\SSL-VPN\NetExtender\NECLI.exe",
        @"C:\Program Files (x86)\SonicWall\SSL-VPN\NetExtender\NECLI.exe",
    ];

    public static VpnState ParseStatus(string output)
    {
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("Status:", StringComparison.OrdinalIgnoreCase)) continue;
            var value = line["Status:".Length..].Trim();
            if (value.Equals("Connected", StringComparison.OrdinalIgnoreCase)) return VpnState.Connected;
            if (value.Equals("Disconnected", StringComparison.OrdinalIgnoreCase)) return VpnState.Disconnected;
        }
        return VpnState.Unknown;
    }

    /// <summary>
    /// Arguments for <c>NECLI connect</c>. shortcut: NECLI only takes the password as an argument,
    /// so it is visible to same-user processes while NECLI runs; switch to stdin if SonicWall adds it.
    /// </summary>
    public static IReadOnlyList<string> ConnectArguments(VpnProfile profile, string password) =>
        ["connect", "-s", profile.Server, "-u", profile.Username, "-p", password, "-d", profile.Domain];

    /// <summary>
    /// Reads the options of a <c>NECLI connect</c> command line, e.g. from a desktop shortcut.
    /// Returns option letter (s, u, p, d) to value. shortcut: no escaped quotes inside values, fine for NECLI shortcuts.
    /// </summary>
    public static Dictionary<string, string> ParseConnectArguments(string arguments)
    {
        var tokens = new List<string>();
        var quoted = false;
        var current = new System.Text.StringBuilder();
        foreach (var c in arguments + " ")
        {
            if (c == '"') quoted = !quoted;
            else if (char.IsWhiteSpace(c) && !quoted) { if (current.Length > 0) tokens.Add(current.ToString()); current.Clear(); }
            else current.Append(c);
        }
        var options = new Dictionary<string, string>();
        for (var i = 0; i + 1 < tokens.Count; i++)
            if (tokens[i] is ['-', var letter] && "sudp".Contains(letter)) options[letter.ToString()] = tokens[++i];
        return options;
    }

    // Prompts NECLI shows for MFA. Answer them only with a code typed by the user.
    static readonly string[] CodePrompts = ["one time password", "token code", "passcode", "verification code"];

    // Lines that mean the attempt is over. Certificate warnings are not auto-accepted.
    static readonly string[] Failures =
    [
        "not reachable", "unable to resolve", "incorrect user/password", "incorrect password",
        "authentication failed", "authentication type is not supported", "rejected the connection",
        "not authorized", "certificate", "connection failed", "failed to do otp", "must change your password",
        "epc check fail", "launch service failed", "unable to initialize", "ras error", "ip address conflict",
        "another instance", "failed!",
    ];

    /// <summary>Classifies the latest (possibly partial) output line from <c>NECLI connect</c>.</summary>
    public static NecliEvent Classify(string line)
    {
        var text = line.Trim();
        var lower = text.ToLowerInvariant();
        if (lower.Length == 0) return new(NecliEventKind.None);
        if (lower.Contains("connected successfully") || lower == "status: connected" || lower.Contains("already connected"))
            return new(NecliEventKind.Connected);
        if (CodePrompts.Any(lower.Contains)) return new(NecliEventKind.CodeRequested, text);
        if (Failures.Any(lower.Contains)) return new(NecliEventKind.Failed, text);
        return new(NecliEventKind.None);
    }

    /// <summary>
    /// Parses the table from <c>NECLI displayprofile</c>. Columns are right-aligned and end where
    /// their header ends. The Name column holds an internal ID, so the server names the profile.
    /// A value wider than its column runs into the next one: such rows are skipped, not guessed.
    /// </summary>
    public static IReadOnlyList<VpnProfile> ParseProfiles(string output)
    {
        var lines = output.Replace("\r", "").Split('\n');
        var headerIndex = Array.FindIndex(lines, l => l.Contains("Server") && l.Contains("Domain") && l.Contains("UserName"));
        if (headerIndex < 0) return [];
        var header = lines[headerIndex];
        int serverEnd = header.IndexOf("Server") + "Server".Length;
        int domainEnd = header.IndexOf("Domain") + "Domain".Length;
        int nameEnd = header.LastIndexOf("Name", header.IndexOf("Server")) + "Name".Length;
        var result = new List<VpnProfile>();
        foreach (var line in lines.Skip(headerIndex + 1))
        {
            if (line.Trim().Length == 0 || line.Length != header.Length) continue;
            var p = new VpnProfile
            {
                Server = line[nameEnd..serverEnd].Trim(),
                Domain = line[serverEnd..domainEnd].Trim(),
                Username = line[domainEnd..].Trim(),
            };
            if (p.Server.Length == 0) continue;
            result.Add(p with { Name = p.Username.Length > 0 ? $"{p.Server} ({p.Username})" : p.Server });
        }
        return result;
    }
}
