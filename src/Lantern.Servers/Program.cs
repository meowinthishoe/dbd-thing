using System.Diagnostics;
using System.Text;
using Lantern.Core;

namespace Lantern.Servers;

/// <summary>
/// Lantern.Servers.exe apply job.json, off, or watch. Started by Lantern after a click on the Servers page, and by the setup when
/// Lantern is removed. It changes Lantern's own lines in the hosts file and Lantern's own firewall rules, and ends. For watch see there.
/// </summary>
internal static class Program
{
    private const int Done = 0, Failed = 1, NoHosts = 2, NoFirewall = 3, BadJob = 4, NoWatch = 5;      // Lantern says what they mean
    private static readonly string Hosts = Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts");

    private static int Main(string[] args)
    {
        try
        {
            switch (args)
            {
                case ["off"]:
                    var rulesGone = Try(Rules.Remove);
                    Try(Watch.Stop);
                    Change(null, false);
                    return rulesGone ? Done : NoFirewall;
                case ["watch", var pipe]:
                    if (!ServerTraffic.IsPipe(pipe)) return BadJob;
                    try { return Watch.Run(pipe) ? Done : NoWatch; }
                    catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException) { return NoWatch; }
                case ["apply", var file]:
                    if (new FileInfo(file) is not { Exists: true, Length: < 2_000_000 } || ServerBlock.Checked(File.ReadAllText(file)) is not { } job) return BadJob;
                    var programs = job.Programs.Where(File.Exists).ToArray();
                    Change(job.Allowed, programs.Length > 0);
                    if (Try(() => { Rules.Remove(); if (programs.Length > 0) Rules.Add(programs, job.Ranges, job.Relays ?? []); })) return Done;
                    Try(Rules.Remove);
                    Change(job.Allowed, false);                 // the hosts file must not promise rules that are not there
                    return NoFirewall;
                default: return BadJob;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return NoHosts; }
        catch (Exception) { return Failed; }
    }

    private static bool Try(Action what)
    {
        try { what(); return true; }
        catch (Exception) { return false; }                     // the firewall can be switched off or belong to another program
    }

    /// <summary>Written into the same file, so that its rights stay as they are, and cut to length only at the end.</summary>
    private static void Change(string[]? allowed, bool firewall)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var there = File.Exists(Hosts);
                var before = there ? File.ReadAllText(Hosts, Encoding.Latin1) : "";       // every byte is a letter, so all of them come back
                var after = ServerBlock.Write(before, allowed, firewall);
                if (after != before)
                {
                    var locked = there && File.GetAttributes(Hosts).HasFlag(FileAttributes.ReadOnly);
                    if (locked) File.SetAttributes(Hosts, File.GetAttributes(Hosts) & ~FileAttributes.ReadOnly);
                    try
                    {
                        using var f = new FileStream(Hosts, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
                        var bytes = Encoding.Latin1.GetBytes(after);
                        f.Write(bytes);
                        f.SetLength(bytes.Length);
                        f.Flush(true);
                    }
                    finally { if (locked) File.SetAttributes(Hosts, File.GetAttributes(Hosts) | FileAttributes.ReadOnly); }
                }
                break;
            }
            catch (IOException) when (attempt < 6) { Thread.Sleep(200); }               // a virus scanner holds it for a moment
        }
        Try(() =>
        {
            // Windows forgets the addresses it knows
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ipconfig.exe"), "/flushdns") { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit(5000);
        });
    }
}

/// <summary>Rules of Windows' own firewall: the game may not send to these addresses, on its own ports only, and to relays in other regions on all of them.</summary>
internal static class Rules
{
    private const int Udp = 17, Outwards = 2, Block = 0, AllNetworks = 0x7FFFFFFF;
    private const int AtOnce = 300, Fewest = 16;                // Windows refuses a rule with too many addresses

    private static dynamic All() => New("HNetCfg.FwPolicy2").Rules;

    private static dynamic New(string name) => Activator.CreateInstance(Type.GetTypeFromProgID(name, throwOnError: true)!)!;

    public static void Remove()
    {
        var rules = All();
        var mine = new List<string>();
        foreach (var rule in rules)
            if ((string?)rule.Grouping == ServerBlock.RulesName) mine.Add((string)rule.Name);
        foreach (var name in mine) rules.Remove(name);
    }

    public static void Add(string[] programs, string[] ranges, string[] relays)
    {
        var rules = All();
        var number = 0;
        foreach (var program in programs)
        {
            foreach (var some in ranges.Chunk(AtOnce)) Put(program, some, ServerBlock.Ports);
            foreach (var some in relays.Chunk(AtOnce)) Put(program, some, null);
        }

        void Put(string program, string[] some, string? ports)
        {
            var rule = New("HNetCfg.FWRule");
            rule.Name = $"{ServerBlock.RulesName} {number + 1}";
            rule.Description = "Keeps Dead by Daylight away from the regions you did not pick in Lantern.";
            rule.Grouping = ServerBlock.RulesName;
            rule.ApplicationName = program;
            rule.Protocol = Udp;
            if (ports is not null) rule.RemotePorts = ports;
            rule.RemoteAddresses = string.Join(',', some);
            rule.Direction = Outwards;
            rule.Action = Block;
            rule.Profiles = AllNetworks;
            rule.Enabled = true;
            try { rules.Add(rule); number++; }
            catch (Exception) when (some.Length > Fewest)
            {
                Put(program, some[..(some.Length / 2)], ports);
                Put(program, some[(some.Length / 2)..], ports);
            }
        }
    }
}
