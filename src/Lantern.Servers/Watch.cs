using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Lantern.Core;

namespace Lantern.Servers;

/// <summary>
/// Lantern.Servers.exe watch: tells Lantern which addresses the game talks to, once a second, until Lantern hangs up.
/// Windows itself counts the packets and tells only administrators. Nothing here touches the game: Lantern says the
/// number of the program its window belongs to, and packets of other programs are dropped at once.
/// </summary>
internal sealed class Watch
{
    private const string Session = "Lantern servers";
    private readonly Dictionary<(System.Net.IPAddress, int), int> _packets = [];
    private readonly ManualResetEventSlim _over = new();
    private volatile uint _game;

    /// <returns>False when Windows did not start telling.</returns>
    public static bool Run(string pipe) => new Watch().Go(pipe);

    /// <summary>One that is left because the program was ended by force.</summary>
    public static void Stop() => _ = ControlTraceW(0, Session, Properties(), StopIt);

    private bool Go(string name)
    {
        // whoever listens there learns nothing about this program's rights and cannot use them
        using var pipe = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Anonymous);
        pipe.Connect(10_000);
        var session = 0ul;
        for (var attempt = 1; ; attempt++)                      // Windows may still be putting away the last one
        {
            Stop();
            if (StartTraceW(out session, Session, Properties()) == 0) break;
            if (attempt == 10) return false;
            Thread.Sleep(300);
        }
        OnEvent heard = Heard;
        var callback = Marshal.GetFunctionPointerForDelegate(heard);
        var title = Marshal.StringToHGlobalUni(Session);
        var trace = NoTrace;
        try
        {
            var provider = new Guid("7dd42a49-5329-4832-8dfd-43d979153a88");            // Microsoft-Windows-Kernel-Network
            if (EnableTraceEx2(session, ref provider, 1, 4, 0x30, 0, 0, 0) != 0) return false;
            var log = new byte[448];                            // EVENT_TRACE_LOGFILEW
            BitConverter.TryWriteBytes(log.AsSpan(8), title);
            BitConverter.TryWriteBytes(log.AsSpan(28), 0x10000100);                     // as it happens, in the newer form
            BitConverter.TryWriteBytes(log.AsSpan(424), callback);
            trace = OpenTraceW(log);
            if (trace == NoTrace) return false;
            new Thread(() => { _ = ProcessTrace([trace], 1, 0, 0); _over.Set(); }) { IsBackground = true }.Start();
            Talk(pipe);
            return true;
        }
        finally
        {
            Stop();
            if (trace != NoTrace) _ = CloseTrace(trace);
            Thread.Sleep(200);                                  // the last ones may still be on their way
            GC.KeepAlive(heard);
            Marshal.FreeHGlobal(title);
        }
    }

    private void Talk(NamedPipeClientStream pipe)
    {
        new Thread(() =>
        {
            try
            {
                using var from = new StreamReader(pipe, Encoding.ASCII, false, 256, leaveOpen: true);
                while (from.ReadLine() is { } line)
                    if (uint.TryParse(line, out var game)) { _game = game; lock (_packets) _packets.Clear(); }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
            _over.Set();
        }) { IsBackground = true }.Start();
        try
        {
            while (!_over.Wait(1000))
            {
                string line;
                lock (_packets) { line = ServerTraffic.Write(_packets.Select(p => new Remote(p.Key.Item1, p.Key.Item2, p.Value))); _packets.Clear(); }
                pipe.Write(Encoding.ASCII.GetBytes(line + "\n"));
            }
        }
        catch (IOException) { }                                 // Lantern hung up
    }

    private void Heard(nint e)
    {
        // EVENT_RECORD: its number at 40, the length of what it says at 86, and where that is at 96
        var length = (ushort)Marshal.ReadInt16(e, 86);
        var at = Marshal.ReadIntPtr(e, 96);
        if (at == 0 || length is < 20 or > 200) return;
        var data = new byte[length];
        Marshal.Copy(at, data, 0, length);
        if (ServerTraffic.Read((ushort)Marshal.ReadInt16(e, 40), data, _game) is not { } remote) return;
        lock (_packets)
            if (_packets.Count < 1000 || _packets.ContainsKey(remote)) _packets[remote] = _packets.GetValueOrDefault(remote) + 1;
    }

    /// <summary>EVENT_TRACE_PROPERTIES with room for the name behind it.</summary>
    private static byte[] Properties()
    {
        var p = new byte[120 + 2 * (Session.Length + 1)];
        void Put(int at, int value) => BitConverter.TryWriteBytes(p.AsSpan(at), value);
        Put(0, p.Length);
        Put(40, 1);                                             // the usual clock
        Put(44, 0x20000);
        Put(48, 64);                                            // KB
        Put(52, 4);
        Put(56, 32);
        Put(64, 0x100);                                         // no file
        Put(68, 1);                                             // told every second
        Put(116, 120);
        return p;
    }

    private const uint StopIt = 1;
    private const ulong NoTrace = ulong.MaxValue;

    private delegate void OnEvent(nint record);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern int StartTraceW(out ulong session, string name, byte[] properties);

    [DllImport("advapi32.dll")]
    public static extern int EnableTraceEx2(ulong session, ref Guid provider, uint what, byte level, ulong any, ulong all, uint timeout, nint more);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern ulong OpenTraceW(byte[] log);

    [DllImport("advapi32.dll")]
    public static extern int ProcessTrace(ulong[] traces, uint count, nint from, nint to);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    public static extern int ControlTraceW(ulong session, string name, [In, Out] byte[] properties, uint what);

    [DllImport("advapi32.dll")]
    public static extern int CloseTrace(ulong trace);
}
