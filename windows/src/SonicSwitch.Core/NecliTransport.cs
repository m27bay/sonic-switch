using System.Diagnostics;
using System.Text;

namespace SonicSwitch.Core;

/// <summary>Drives NetExtender through NECLI.exe. Never logs the command line: it holds the password.</summary>
public sealed class NecliTransport(string? necliPath = null) : IVpnTransport
{
    string? path = necliPath;

    public Task EnsureClientAvailableAsync(CancellationToken ct)
    {
        path ??= Necli.KnownPaths.FirstOrDefault(File.Exists);
        if (path is null || !File.Exists(path))
            throw new VpnException("SonicWall NetExtender est introuvable. Installe NetExtender pour Windows.");
        return Task.CompletedTask;
    }

    /// <summary>Opens the NetExtender window (NEGui.exe, next to NECLI.exe).</summary>
    public void OpenClient()
    {
        EnsureClientAvailableAsync(CancellationToken.None);
        var gui = Path.Combine(Path.GetDirectoryName(path)!, "NEGui.exe");
        if (!File.Exists(gui)) throw new VpnException("SonicWall NetExtender est introuvable.");
        Process.Start(new ProcessStartInfo(gui) { UseShellExecute = true })?.Dispose();
    }

    public async Task<VpnState> StatusAsync(CancellationToken ct) => Necli.ParseStatus(await RunAsync(["showstatus"], ct));

    public Task DisconnectAsync(CancellationToken ct) => RunAsync(["disconnect", "15"], ct);

    public async Task<IReadOnlyList<VpnProfile>> SavedProfilesAsync(CancellationToken ct) =>
        Necli.ParseProfiles(await RunAsync(["displayprofile"], ct));

    async Task<string> RunAsync(string[] args, CancellationToken ct)
    {
        await EnsureClientAvailableAsync(ct);
        using var process = Start(args);
        // Close stdin: NECLI re-prompts forever on missing values otherwise.
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            if (ct.IsCancellationRequested) throw;
            throw new VpnException("NetExtender ne répond pas (NECLI).");
        }
        return await output;
    }

    public async Task ConnectAsync(VpnProfile profile, string password, Func<string, Task<string?>> askCode, CancellationToken ct)
    {
        await EnsureClientAvailableAsync(ct);
        using var process = Start(Necli.ConnectArguments(profile, password));
        var line = new StringBuilder();
        var buffer = new char[256];
        var tail = new List<string>();
        try
        {
            while (true)
            {
                // Read chunks, not lines: NECLI prompts do not always end with a newline.
                var count = await process.StandardOutput.ReadAsync(buffer, ct);
                if (count == 0) break;
                for (var i = 0; i < count; i++)
                {
                    var c = buffer[i];
                    if (c == '\n' || c == '\r')
                    {
                        if (await HandleAsync(line.ToString(), final: true)) return;
                        line.Clear();
                    }
                    else line.Append(c);
                }
                if (await HandleAsync(line.ToString(), final: false)) return;
            }
            if (await HandleAsync(line.ToString(), final: true)) return;
            await process.WaitForExitAsync(ct);
            throw new VpnException("NetExtender s’est arrêté sans établir le tunnel." +
                                   (tail.Count > 0 ? " Dernier message : " + tail[^1] : ""));
        }
        catch
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            // Stop any tunnel still being negotiated, so a failed attempt leaves nothing half-open.
            try { await RunAsync(["disconnect", "15"], CancellationToken.None); } catch (VpnException) { }
            throw;
        }

        async Task<bool> HandleAsync(string text, bool final)
        {
            var ev = Necli.Classify(text);
            switch (ev.Kind)
            {
                // The NetExtender service holds the tunnel; disposing our Process handle does not end NECLI.
                case NecliEventKind.Connected: return true;
                case NecliEventKind.Failed when final: throw new VpnException("NetExtender : " + ev.Message);
                case NecliEventKind.CodeRequested when !final || text.TrimEnd().EndsWith(':'):
                    line.Clear();
                    var code = await askCode(ev.Message);
                    if (string.IsNullOrWhiteSpace(code)) throw new VpnException("Code de vérification non saisi. Connexion annulée.");
                    await process.StandardInput.WriteLineAsync(code.Trim());
                    await process.StandardInput.FlushAsync(ct);
                    return false;
                default:
                    if (final && text.Trim().Length > 0) tail.Add(text.Trim());
                    return false;
            }
        }
    }

    Process Start(IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(path!)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = false,
        };
        foreach (var a in args) info.ArgumentList.Add(a);
        return Process.Start(info) ?? throw new VpnException("Impossible de lancer NECLI.");
    }
}
