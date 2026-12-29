using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Windows;

namespace Lantern;

public sealed class RegionRow(ServerRegion region, bool allowed) : INotifyPropertyChanged
{
    public string Code => region.Code;
    public string Name => region.Name;
    public bool In { get; set; } = allowed;
    public string Ping { get; private set; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Say(string ping) { Ping = ping; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Ping))); }
    internal void Tick(bool on) { In = on; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(In))); }
}

public sealed record RegionPart(string Part, IReadOnlyList<RegionRow> Rows);

/// <summary>
/// The Servers page. Lantern itself only reads the hosts file. What needs administrator rights is done by
/// Lantern.Servers.exe, which Windows asks about each time.
/// </summary>
public partial class MainWindow
{
    private static readonly string HostsFile = Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");
    private readonly List<RegionRow> _regions = [];
    private bool _serversBusy;

    private void FillServers()
    {
        var picked = _engine.Settings.ServersAllowed;
        _regions.Clear();
        _regions.AddRange(ServerBlock.Regions.Select(r => new RegionRow(r, picked.Count == 0 || picked.Contains(r.Code))));
        RegionParts.ItemsSource = ServerBlock.Regions.Zip(_regions).GroupBy(x => x.First.Part).Select(g => new RegionPart(g.Key, [.. g.Select(x => x.Second)])).ToList();
        ServersFirewallBox.IsChecked = _engine.Settings.ServersFirewall;
        ShowServers();
    }

    private static string? Hosts()
    {
        try { return File.Exists(HostsFile) ? File.ReadAllText(HostsFile, Encoding.Latin1) : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>What is blocked right now, which is not always what is ticked.</summary>
    internal void ShowServers(string? note = null)
    {
        var hosts = Hosts();
        var state = hosts is null ? null : ServerBlock.Read(hosts);
        ServersDot.Fill = state is null ? Look.Quiet : Look.Good;
        ServersState.Text = hosts is null ? "The hosts file of Windows cannot be read" : state is null ? "Lantern blocks no region" : "The game plays only in: " + string.Join(", ", ServerBlock.Regions.Where(r => state.Allowed.Contains(r.Code)).Select(r => r.Name));
        ServersOffButton.IsEnabled = !_serversBusy && state is not null;
        ServersApplyButton.IsEnabled = ServersPingButton.IsEnabled = GamePlaceButton.IsEnabled = !_serversBusy;
        ServersNote.Text = note ?? (hosts is not null && ServerBlock.OthersBlock(hosts) ? OthersNote
            : state is null ? "Untick the regions you do not want, then press Apply."
            : (state.Firewall ? "In the hosts file and in the firewall." : "In the hosts file only, not in the firewall.") + (state.Allowed.SequenceEqual(Ticked) ? "" : " The ticks below are different: press Apply to use them."));
    }

    private const string OthersNote = "The hosts file already has lines for the servers of the game that are not from Lantern, most likely from another server blocker. Switch that one off first, or the two get in each other's way.";

    private string[] Ticked => [.. _regions.Where(r => r.In).Select(r => r.Code)];

    private void RegionClicked(object sender, RoutedEventArgs e) => KeepRegions();

    private void KeepRegions()
    {
        _engine.Settings.ServersAllowed = [.. Ticked];
        _engine.Save();
        ShowServers();
    }

    private void ServersFirewallClicked(object sender, RoutedEventArgs e)
    {
        _engine.Settings.ServersFirewall = ServersFirewallBox.IsChecked == true;
        _engine.Save();
    }

    private void GamePlaceClicked(object sender, RoutedEventArgs e)
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Folder of Dead by Daylight" };
        if (dialog.ShowDialog(this) != true) return;
        if (GameFolder.In(dialog.FolderName).Length == 0) { ShowServers("Dead by Daylight is not in that folder. In Steam: right-click the game, Manage, Browse local files."); return; }
        _engine.Settings.GamePlace = dialog.FolderName;
        _engine.Save();
        ShowServers("Found. Now press Apply.");
    }

    private string[] GamePrograms()
    {
        var picked = _engine.Settings.GamePlace is { Length: > 0 } place ? GameFolder.In(place) : [];
        if (picked.Length > 0) return picked;
        var drives = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).Select(d => d.Name);
        return GameFolder.Find(drives, Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
    }

    private async void ServersApplyClicked(object sender, RoutedEventArgs e)
    {
        var allowed = Ticked;
        if (allowed.Length == 0) { ShowServers("Tick at least one region."); return; }
        if (allowed.Length == _regions.Count) { ShowServers("All regions are ticked, so there is nothing to block. Untick those you do not want."); return; }
        if (Hosts() is { } hosts && ServerBlock.OthersBlock(hosts)) { ShowServers(OthersNote); return; }
        await WhileBusy(async () =>
        {
            string[] programs = [], ranges = [];
            if (_engine.Settings.ServersFirewall)
            {
                programs = [.. (await Task.Run(GamePrograms)).Where(ServerBlock.IsGame)];
                if (programs.Length == 0) return "Dead by Daylight was not found on this PC. Pick its folder, or untick the firewall.";
                ServersNote.Text = "Getting the addresses of the regions from Amazon…";
                try { ranges = ServerBlock.Ranges(await ServerPing.Addresses(_engine.Http, CancellationToken.None), allowed); }
                catch (Exception x) when (x is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { }
                if (ranges.Length == 0) return "The addresses of the regions could not be loaded from Amazon. Nothing was changed. Try again, or untick the firewall.";
            }
            var file = Path.Combine(_engine.Places.Home, "servers.json");
            try
            {
                Directory.CreateDirectory(_engine.Places.Home);
                await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new ServerJob(allowed, programs, ranges)));
                return await RunServers("apply", file) ?? "Done. If the game is open, start it again.";
            }
            catch (Exception x) when (x is IOException or UnauthorizedAccessException) { return "Lantern could not write into its own folder. Nothing was changed."; }
            finally { try { File.Delete(file); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { } }
        });
    }

    private async void ServersOffClicked(object sender, RoutedEventArgs e) =>
        await WhileBusy(async () => await RunServers("off") ?? "Done. The game can use every region again. If it is open, start it again.");

    private async Task WhileBusy(Func<Task<string>> what)
    {
        if (_serversBusy) return;
        _serversBusy = true;
        ShowServers("One moment…");
        var said = "";
        try { said = await what(); }
        finally { _serversBusy = false; ShowServers(said); }
    }

    /// <returns>What went wrong, or null.</returns>
    private static async Task<string?> RunServers(params string[] order)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Lantern.Servers.exe")) { UseShellExecute = true };
        foreach (var word in order) start.ArgumentList.Add(word);
        try
        {
            using var p = Process.Start(start);
            if (p is null) return "Windows did not start Lantern.Servers.exe.";
            await p.WaitForExitAsync();
            return p.ExitCode switch
            {
                0 => null,
                2 => "Windows did not let Lantern change the hosts file. A virus scanner may protect it.",
                3 => order[0] == "off" ? "The hosts file is as before, but the firewall rules could not be removed. They are called \"Lantern servers\"." : "The hosts file is done, but the Windows firewall did not take the rules. The game can still end up in another region now and then.",
                _ => "That did not work. Nothing more is known about it.",
            };
        }
        catch (Win32Exception x) { return x.NativeErrorCode == 1223 ? "You did not allow it, so nothing was changed." : "Windows did not start Lantern.Servers.exe."; }
    }

    private async void ServersPingClicked(object sender, RoutedEventArgs e) => await WhileBusy(async () =>
    {
        foreach (var r in _regions) r.Say("…");
        var found = await Task.WhenAll(_regions.Select(async r => { var ms = await ServerPing.Measure(_engine.Http, r.Code, CancellationToken.None); r.Say(ms is null ? "no answer" : $"{ms} ms"); return (r.Name, ms); }));
        return found.Where(f => f.ms is not null).OrderBy(f => f.ms).Select(f => f.Name).FirstOrDefault() is { } near ? $"{near} is the nearest one. The ping in the game can be a little different." : "No region answered. Is there a connection to the internet?";
    });
}
