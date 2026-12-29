using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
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
    public string Killer { get; private set; } = "";
    public string Survivor { get; private set; } = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    internal void Say(string ping) { Ping = ping; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Ping))); }
    internal void Say(QueueTimes? t)
    {
        (Killer, Survivor) = t is null ? ("", "") : t.Online ? (ServerQueues.Text(t.Killer), ServerQueues.Text(t.Survivor)) : ("offline", "offline");
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Killer)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Survivor)));
    }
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
        (ServersFirewallBox.IsChecked, ServersRelaysBox.IsChecked, ServersSayBox.IsChecked) = (_engine.Settings.ServersFirewall, _engine.Settings.ServersRelays, _engine.Settings.ServersSay);
        ServersRelaysBox.IsEnabled = _engine.Settings.ServersFirewall;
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
        (_engine.Settings.ServersFirewall, _engine.Settings.ServersRelays, _engine.Settings.ServersSay) = (ServersFirewallBox.IsChecked == true, ServersRelaysBox.IsChecked == true, ServersSayBox.IsChecked == true);
        ServersRelaysBox.IsEnabled = _engine.Settings.ServersFirewall;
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
                await File.WriteAllTextAsync(file, JsonSerializer.Serialize(new ServerJob(allowed, programs, ranges, programs.Length > 0 && _engine.Settings.ServersRelays ? Relays.Others(allowed) : null)));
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
                5 => "Windows did not start the tracker. Another program for tracing may be in the way.",
                _ => "That did not work. Nothing more is known about it.",
            };
        }
        catch (Win32Exception x) { return x.NativeErrorCode == 1223 ? "You did not allow it, so nothing was changed." : "Windows did not start Lantern.Servers.exe."; }
    }

    private async void ServersPingClicked(object sender, RoutedEventArgs e) => await WhileBusy(async () =>
    {
        foreach (var r in _regions) r.Say("…");
        var queues = ShowQueues();
        var found = await Task.WhenAll(_regions.Select(async r => { var ms = await ServerPing.Measure(_engine.Http, r.Code, CancellationToken.None); r.Say(ms is null ? "no answer" : $"{ms} ms"); return (r.Name, ms); }));
        var times = await queues ? "" : " The queue times could not be loaded.";
        return (found.Where(f => f.ms is not null).OrderBy(f => f.ms).Select(f => f.Name).FirstOrDefault() is { } near ? $"{near} is the nearest one. The ping in the game can be a little different." : "No region answered. Is there a connection to the internet?") + times;
    });

    private DateTime _queuesAsked;

    private async Task<bool> ShowQueues()
    {
        _queuesAsked = DateTime.UtcNow;
        try
        {
            var times = await ServerQueues.Ask(_engine.Http, CancellationToken.None);
            foreach (var r in _regions) r.Say(times.GetValueOrDefault(r.Code));
            return true;
        }
        catch (HttpRequestException) { foreach (var r in _regions) r.Say((QueueTimes?)null); return false; }
    }

    /// <summary>Asked for once, they stay fresh while the page is open.</summary>
    internal void KeepQueues()
    {
        if (_queuesAsked != default && !_serversBusy && ServersPage.IsVisible && DateTime.UtcNow - _queuesAsked > ServerQueues.GoodFor) _ = ShowQueues();
    }

    // ---------------------------------------------------------------- the tracker

    private NamedPipeServerStream? _watch;
    private ServerSeen? _seen;

    private async void ServersWatchClicked(object sender, RoutedEventArgs e)
    {
        if (_watch is { } running) { running.Dispose(); return; }                       // the small program ends by itself then
        ServersWatchButton.IsEnabled = false;
        SayWatch("Getting the addresses of the regions from Amazon…");
        string said;
        try { said = await Track(new ServerWatch(await ServerPing.Addresses(_engine.Http, CancellationToken.None))); }
        catch (Exception x) when (x is HttpRequestException or OperationCanceledException or JsonException or KeyNotFoundException or InvalidOperationException) { said = "The addresses of the regions could not be loaded from Amazon. Try again."; }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { said = "Windows did not start the tracker."; }
        (_watch, _seen) = (null, null);
        (ServersWatchButton.Content, ServersWatchButton.IsEnabled, WatchDot.Fill) = ("Show my server", true, Look.Quiet);
        SayWatch(said);
    }

    private void SayWatch(string text) => WatchText.Text = text;

    /// <returns>Why it is over.</returns>
    private async Task<string> Track(ServerWatch watch)
    {
        const string Off = "Off";
        var name = ServerTraffic.PipeStart + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        SayWatch("Windows asks whether Lantern.Servers.exe may start…");
        var helper = RunServers("watch", name);
        var there = pipe.WaitForConnectionAsync();
        _ = there.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);      // nobody came: that is said below
        if (await Task.WhenAny(there, helper) == helper) return await helper ?? Off;
        await there;
        _watch = pipe;
        (ServersWatchButton.Content, ServersWatchButton.IsEnabled) = ("Stop", true);
        try
        {
            using var from = new StreamReader(pipe, Encoding.ASCII, false, 4096, leaveOpen: true);
            var game = 0u;
            ShowSeen(null, game);
            while (await from.ReadLineAsync() is { } line)
            {
                var now = GameWindow.Number();
                if (now != game)
                {
                    game = now;
                    watch.Forget();
                    await pipe.WriteAsync(Encoding.ASCII.GetBytes(game + "\n"));
                }
                ShowSeen(game == 0 ? null : watch.Tell(ServerTraffic.Parse(line)), game);
            }
        }
        catch (Exception x) when (x is IOException or ObjectDisposedException or OperationCanceledException) { }
        pipe.Dispose();
        return await helper ?? Off;
    }

    /// <summary>For the self-test: the page as it looks with everything on it, without asking anybody.</summary>
    internal void ShowServersSample()
    {
        foreach (var (i, r) in _regions.Index()) { r.Say($"{12 + 17 * i} ms"); r.Say(new QueueTimes(i != 7, 20 + 31 * i, i == 3 ? null : 10 * i)); }
        ShowSeen(new ServerSeen(System.Net.IPAddress.Parse("15.177.33.1"), 40000, "eu-west-1", true), 1);
    }

    private void ShowSeen(ServerSeen? seen, uint game)
    {
        var allowed = Hosts() is { } hosts ? ServerBlock.Read(hosts)?.Allowed : null;
        var blocked = ServerWatch.Blocked(seen, allowed);
        WatchDot.Fill = seen is null ? Look.Quiet : blocked ? Look.Bad : Look.Good;
        var text = game == 0 ? "On, waiting for Dead by Daylight" : ServerWatch.Say(seen, allowed);
        SayWatch(seen is null ? text : $"{text}  ({seen.Address}:{seen.Port})");
        if (seen is not null && (seen.Code, seen.Relay) != (_seen?.Code, _seen?.Relay) && _engine.Settings.ServersSay) _engine.SayOverGame("Server: " + text);
        _seen = seen;
    }
}
