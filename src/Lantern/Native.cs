using System.Runtime.InteropServices;
using System.Text;

namespace Lantern;

/// <summary>
/// Every direct call into Windows this program makes. There are no others: the test SafetyTests compares this list,
/// and the one inside the finished program, with the one allowed there and fails the build on any addition.
/// Nothing here opens a process, reads or writes another program's memory, installs a hook, reads the keyboard or
/// mouse, or sends input.
/// </summary>
internal static class Native
{
    // --- Looking at windows: the same facts the taskbar shows (title, position, which one is in front) ---

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern nint FindWindowExW(nint parent, nint after, string? className, string? title);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetWindowTextW(nint window, StringBuilder text, int max);

    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetClientRect(nint window, out Rect rect);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ClientToScreen(nint window, ref Point point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(nint window);

    /// <summary>The number of the program a window belongs to, for the server tracker. It says nothing else about it and opens nothing.</summary>
    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(nint window, out uint program);

    // --- Lantern's own windows: let clicks through, never take the focus, set the position ---

    [DllImport("user32.dll")]
    public static extern nint GetWindowLongPtrW(nint window, int index);

    [DllImport("user32.dll")]
    public static extern nint SetWindowLongPtrW(nint window, int index, nint value);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);

    // --- The shortcuts that Windows itself reports (no key logging: other keys are never seen) ---

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnregisterHotKey(nint window, int id);

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct Point { public int X, Y; }

    /// <summary>
    /// Moves one of Lantern's own windows. On the way to a screen with another scaling Windows resizes the window by
    /// itself, so it is put there again when the size is not the wanted one.
    /// </summary>
    public static void Put(nint window, PixelRect at, uint flags)
    {
        SetWindowPos(window, Topmost, at.X, at.Y, at.Width, at.Height, flags);
        if (GetClientRect(window, out var r) && (r.Right - r.Left != at.Width || r.Bottom - r.Top != at.Height))
            SetWindowPos(window, Topmost, at.X, at.Y, at.Width, at.Height, flags);
    }

    /// <summary>The same for an ordinary window: it does not come to the front.</summary>
    public static void Move(nint window, PixelRect to)
    {
        for (var i = 0; i < 2; i++) SetWindowPos(window, 0, to.X, to.Y, to.Width, to.Height, NoActivate | NoOrder);
    }

    public const int ExStyle = -20;
    public const int ExTransparent = 0x20, ExToolWindow = 0x80, ExNoActivate = 0x08000000;
    public const nint Topmost = -1;
    public const uint NoActivate = 0x10, NoOrder = 0x4, NoSize = 0x1;
    public const uint ModNoRepeat = 0x4000;
    public const int WmHotKey = 0x0312;
}
