using System.Windows;
using Forms = System.Windows.Forms;

namespace Lantern;

/// <summary>The icon next to the clock. Shown while Lantern can run without its window.</summary>
internal sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon _icon;

    public Tray(Action open, Action toggleMap, Action quit)
    {
        using var picture = Application.GetResourceStream(new Uri("pack://application:,,,/lantern.ico")).Stream;
        _icon = new Forms.NotifyIcon { Text = "Lantern", Icon = new System.Drawing.Icon(picture, Forms.SystemInformation.SmallIconSize), ContextMenuStrip = new Forms.ContextMenuStrip() };
        _icon.ContextMenuStrip.Items.Add("Open Lantern", null, (_, _) => open());
        _icon.ContextMenuStrip.Items.Add("Show or hide the map", null, (_, _) => toggleMap());
        _icon.ContextMenuStrip.Items.Add(new Forms.ToolStripSeparator());
        _icon.ContextMenuStrip.Items.Add("Quit", null, (_, _) => quit());
        _icon.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) open(); };
        _icon.BalloonTipClicked += (_, _) => open();
    }

    public bool Visible { get => _icon.Visible; set => _icon.Visible = value; }

    public void Say(string text) { if (_icon.Visible) _icon.ShowBalloonTip(6000, "Lantern", text, Forms.ToolTipIcon.None); }

    public void Dispose()
    {
        _icon.Visible = false;                                  // otherwise Windows leaves a dead icon behind
        _icon.ContextMenuStrip?.Dispose();
        _icon.Dispose();
    }
}
