using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;
using Lantern.Core;

namespace Lantern.Tests;

/// <summary>
/// The promises on the Safety page, enforced. Anything that would let the program touch the game's process, read or
/// send input, or talk to another address makes the build fail, so no release can contain it by accident.
/// </summary>
public partial class SafetyTests
{
    /// <summary>The complete list of Windows functions the program may call directly.</summary>
    private static readonly string[] AllowedCalls =
    [
        "ClientToScreen", "FindWindowExW", "GetClientRect", "GetForegroundWindow", "GetWindowLongPtrW", "GetWindowTextW", "GetWindowThreadProcessId", "IsIconic",
        "RegisterHotKey", "SetWindowLongPtrW", "SetWindowPos", "UnregisterHotKey",
    ];

    /// <summary>And those of the small program with administrator rights: Windows' own counting of packets, on and off.</summary>
    private static readonly string[] AllowedForWatching = ["CloseTrace", "ControlTraceW", "EnableTraceEx2", "OpenTraceW", "ProcessTrace", "StartTraceW"];

    private static readonly string[] Forbidden =
    [
        "OpenProcess", "ReadProcessMemory", "WriteProcessMemory", "VirtualAllocEx", "CreateRemoteThread", "GetProcAddress", "LoadLibrary", "NativeLibrary",
        "SetWindowsHookEx", "SetWinEventHook", "GetAsyncKeyState", "GetKeyState", "GetKeyboardState", "RegisterRawInputDevices", "XInputGetState",
        "SendInput", "SendKeys", "keybd_event", "mouse_event", "SetCursorPos", "PostMessage", "SendMessage", "AttachThreadInput", "SetForegroundWindow",
        "GetProcessesByName", "GetProcessById", "GetProcesses", "SetWindowDisplayAffinity", "Registry", "runas", "schtasks", "powershell", "cmd.exe",
        "Assembly.Load", "LibraryImport", "GetDelegateForFunctionPointer", "TcpClient", "UdpClient", "Sockets.", "WebClient", "HttpListener",
    ];

    internal static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Directory.Build.props"))) d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("repository not found");
    }

    private static IEnumerable<(string Name, string Text)> Sources() =>
        Directory.EnumerateFiles(Path.Combine(Root(), "src"), "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".xaml", StringComparison.Ordinal))
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(p => p is "obj" or "bin"))
            .Select(f => (Path.GetFileName(f), File.ReadAllText(f)));

    [Fact]
    public void Direct_calls_into_Windows_are_exactly_the_known_ones()
    {
        var found = Sources().SelectMany(s => Import().Matches(s.Text).Select(m => (s.Name, Call: m.Groups[1].Value))).ToList();
        Assert.Equal(AllowedCalls, found.Where(f => f.Name == "Native.cs").Select(f => f.Call).Order(StringComparer.Ordinal));
        Assert.Equal(AllowedForWatching, found.Where(f => f.Name == "Watch.cs").Select(f => f.Call).Order(StringComparer.Ordinal));
        Assert.Equal(AllowedCalls.Length + AllowedForWatching.Length, found.Count);
        Assert.Equal(found.Count, Sources().Sum(s => s.Text.Split("[DllImport(").Length - 1));
    }

    [Fact]
    public void Nothing_that_touches_the_game_or_input_appears_in_the_source()
    {
        foreach (var (name, text) in Sources())
            foreach (var word in Forbidden)
                if (!(word == "Registry" && name == "Autostart.cs")) Assert.False(Comments().Replace(text, "").Contains(word, StringComparison.Ordinal), $"{name} contains {word}");
    }

    /// <summary>The one use of the registry: the start-with-Windows entry of this user, written only from the settings page.</summary>
    [Fact]
    public void The_registry_is_only_used_to_start_with_Windows()
    {
        var text = Comments().Replace(Sources().Single(s => s.Name == "Autostart.cs").Text, "");
        Assert.Equal(["Registry.CurrentUser.CreateSubKey(Key)", "Registry.CurrentUser.OpenSubKey(Key)"], Regex.Matches(text, @"Registry\.[\w.]+\([^)]*\)").Select(m => m.Value).Order(StringComparer.Ordinal));
        Assert.Equal(["MainWindow.xaml.cs", "SelfTest.cs"], Sources().Where(s => s.Text.Contains("Autostart.Write(", StringComparison.Ordinal)).Select(s => s.Name).Order(StringComparer.Ordinal));
    }

    /// <summary>The same on the finished program (its path in LANTERN_PROGRAM; the build sets it).</summary>
    [Fact]
    public void The_finished_program_imports_only_the_known_functions()
    {
        if (Environment.GetEnvironmentVariable("LANTERN_PROGRAM") is not { Length: > 0 } folder) return;
        foreach (var (file, allowed) in new[] { ("Lantern.dll", AllowedCalls), ("Lantern.Core.dll", []), ("Lantern.Servers.dll", AllowedForWatching) })
        {
            var imports = new List<string>();
            using var pe = new PEReader(File.OpenRead(Path.Combine(folder, file)));
            var md = pe.GetMetadataReader();
            foreach (var h in md.MethodDefinitions)
            {
                var import = md.GetMethodDefinition(h).GetImport();
                if (!import.Module.IsNil) imports.Add(md.GetString(import.Name) is { Length: > 0 } n ? n : md.GetString(md.GetMethodDefinition(h).Name));
            }
            foreach (var r in md.MemberReferences)
                Assert.DoesNotContain(md.GetString(md.GetMemberReference(r).Name), Forbidden);
            Assert.Equal(allowed, imports.Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Only_the_known_hosts_are_reachable()
    {
        Assert.Equal(["api.anthropic.com", "api.github.com", "api2.deadbyqueue.com", "dbd.tricky.lol", "deadbydaylight.wiki.gg", .. ServerBlock.Regions.Select(r => $"dynamodb.{r.Code}.amazonaws.com").Order(StringComparer.Ordinal), "generativelanguage.googleapis.com", "hens333.com", "ip-ranges.amazonaws.com", "ntfy.sh", "release-assets.githubusercontent.com", "www.ibemeowing.xyz"], GuardedHandler.Allowed.Keys.Order(StringComparer.Ordinal));
        // one HttpClient in the whole program, and it is the guarded one
        var clients = Sources().Where(s => s.Text.Contains("SocketsHttpHandler", StringComparison.Ordinal) || s.Text.Contains("new HttpClient(", StringComparison.Ordinal)).Select(s => s.Name);
        Assert.Equal(["Net.cs"], clients);
    }

    /// <summary>Whoever has such a link can write into the channel, so it stays on the site the reports go through.</summary>
    [Fact]
    public void No_webhook_link_is_in_the_source()
    {
        foreach (var (name, text) in Sources()) Assert.False(Regex.IsMatch(text, @"webhooks?/\d|hooks\.slack", RegexOptions.IgnoreCase), name);
    }

    [Fact]
    public void Programs_are_never_started_except_browser_folder_the_checked_update_and_the_server_blocker()
    {
        var starts = Sources().SelectMany(s => s.Text.Split('\n').Where(l => l.Contains("Process.Start", StringComparison.Ordinal)).Select(l => (s.Name, l.Trim()))).ToList();
        Assert.Equal(["MainWindow.xaml.cs", "MainWindow.xaml.cs", "Program.cs", "ServersPage.cs"], starts.Select(s => s.Name).Order(StringComparer.Ordinal));
        var servers = Sources().Single(s => s.Name == "ServersPage.cs").Text;
        Assert.Single(Regex.Matches(servers, @"new ProcessStartInfo\("));
        Assert.Contains("new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, \"Lantern.Servers.exe\"))", servers);
        Assert.Equal(["RunServers(\"apply\", file)", "RunServers(\"off\")", "RunServers(\"watch\", name)", "RunServers(params string[] order)"], Regex.Matches(servers, @"RunServers\([^)]*\)").Select(m => m.Value).Order(StringComparer.Ordinal));
        Assert.Single(starts, s => s.Item2 == "using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, \"ipconfig.exe\"), \"/flushdns\") { UseShellExecute = false, CreateNoWindow = true });");
        Assert.Single(starts, s => s.Item2 == "try { Process.Start(new ProcessStartInfo(what) { UseShellExecute = true }); }");
        var window = Sources().Single(s => s.Name == "MainWindow.xaml.cs").Text;
        Assert.Equal(["Open(address)", "Open(folder)", "Open(string what)"], Regex.Matches(window, @"(?<![\w.])Open\([^)]*\)").Select(m => m.Value).Order(StringComparer.Ordinal));
        Assert.Equal(["OpenInBrowser(Updater.Page)", "OpenInBrowser(_engine.Settings.Service == \"claude\" ? \"https://platform.claude.com/settings/keys\" : \"https://aistudio.google.com/apikey\")", "OpenInBrowser(string address)"],
            Regex.Matches(window, @"OpenInBrowser\([^)]*\)").Select(m => m.Value).Order(StringComparer.Ordinal));
        Assert.Single(starts, s => s.Item2 == "Process.Start(new ProcessStartInfo(setup, \"/S /UPDATE\") { UseShellExecute = false });");
    }

    /// <summary>A misspelt resource only shows up when the window opens, which this test cannot do.</summary>
    [Fact]
    public void Every_resource_the_window_names_exists()
    {
        var sources = Sources().ToDictionary(s => s.Name, s => s.Text);
        var known = Regex.Matches(sources["App.xaml"], "x:Key=\"(\\w+)\"").Select(m => m.Groups[1].Value).ToHashSet();
        var used = Regex.Matches(sources["MainWindow.xaml"], @"\{StaticResource (\w+)\}").Select(m => m.Groups[1].Value).Distinct();
        Assert.All(used, u => Assert.Contains(u, known));
    }

    [Fact]
    public void Only_the_server_blocker_asks_for_administrator_rights()
    {
        var manifests = Directory.GetFiles(Path.Combine(Root(), "src"), "app.manifest", SearchOption.AllDirectories).Where(f => File.ReadAllText(f).Contains("level=\"requireAdministrator\""));
        Assert.Equal(Path.Combine(Root(), "src", "Lantern.Servers", "app.manifest"), Assert.Single(manifests));
        // that one stays small enough to read: no network, no packages, nothing of Lantern but the list of regions and the reading of what Windows says about packets
        var project = File.ReadAllText(Path.Combine(Root(), "src", "Lantern.Servers", "Lantern.Servers.csproj"));
        Assert.DoesNotContain("PackageReference", project);
        Assert.DoesNotContain("ProjectReference", project);
        Assert.Equal(["../Lantern.Core/ServerBlock.cs", "../Lantern.Core/ServerTraffic.cs"], Regex.Matches(project, "Compile Include=\"([^\"]+)\"").Select(m => m.Groups[1].Value));
        Assert.All(new[] { "Program.cs", "Watch.cs", "ServerBlock.cs", "ServerTraffic.cs" }, f => Assert.DoesNotContain("Http", Sources().Single(s => s.Name == f).Text));
        Assert.Contains("level=\"asInvoker\" uiAccess=\"false\"", File.ReadAllText(Path.Combine(Root(), "src", "Lantern", "app.manifest")));
        Assert.Contains("RequestExecutionLevel user", File.ReadAllText(Path.Combine(Root(), "installer", "lantern.nsi")));
    }

    [GeneratedRegex(@"\[DllImport\([^\]]*\)\]\s*(?:\[return:[^\]]*\]\s*)?public static extern [\w?]+ (\w+)\(")]
    private static partial Regex Import();

    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();
}
