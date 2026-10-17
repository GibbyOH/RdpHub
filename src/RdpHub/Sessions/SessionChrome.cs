using RdpHub.UI.Fluent;

namespace RdpHub.Sessions;

/// <summary>
/// Shown over a session while it connects or after it drops: a status message, and when disconnected,
/// buttons to reconnect or close the tab.
/// </summary>
public sealed class SessionOverlay : Control
{
    private readonly FluentButton _reconnect;
    private readonly FluentButton _close;
    private string _title = "";
    private string _detail = "";
    private bool _busy;

    public SessionOverlay()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Fill;
        _reconnect = FluentButton.Create("Reconnect", Glyph.Refresh, (_, _) => ReconnectClicked?.Invoke(this, EventArgs.Empty), ButtonKind.Accent);
        _close = FluentButton.Create("Close tab", Glyph.Close, (_, _) => CloseClicked?.Invoke(this, EventArgs.Empty));
        Controls.Add(_reconnect);
        Controls.Add(_close);
    }

    public event EventHandler? ReconnectClicked;
    public event EventHandler? CloseClicked;

    public void ShowBusy(string title)
    {
        _busy = true;
        _title = title;
        _detail = "";
        _reconnect.Visible = _close.Visible = false;
        Invalidate();
    }

    public void ShowEnded(string title, string detail)
    {
        _busy = false;
        _title = title;
        _detail = detail;
        _reconnect.Visible = _close.Visible = true;
        PerformLayout();
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_reconnect is null || _close is null)
        {
            return;
        }
        var y = Height / 2 + Ui.Scale(this, 70);
        var total = _reconnect.Width + _close.Width + Ui.Scale(this, 8);
        _reconnect.Location = new Point((Width - total) / 2, y);
        _close.Location = new Point(_reconnect.Right + Ui.Scale(this, 8), y);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Ui.P;
        var g = e.Graphics;
        if (BackColor != p.Layer) BackColor = p.Layer; // Child buttons paint their corners with this.
        g.Clear(p.Layer);
        var mid = Height / 2;
        Ui.DrawGlyph(g, _busy ? Glyph.Monitor : Glyph.Disconnect, new Rectangle(0, mid - Ui.Scale(this, 90), Width, Ui.Scale(this, 64)),
            _busy ? p.Accent : p.TextTertiary, 34f);
        Ui.DrawText(g, _title, Ui.Subtitle, new Rectangle(0, mid - Ui.Scale(this, 16), Width, Ui.Scale(this, 34)), p.Text, TextFormatFlags.HorizontalCenter);
        if (_detail.Length > 0)
        {
            var box = new Rectangle(Ui.Scale(this, 40), mid + Ui.Scale(this, 20), Width - Ui.Scale(this, 80), Ui.Scale(this, 44));
            TextRenderer.DrawText(g, _detail, Ui.Body, box, p.TextSecondary,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
        else if (_busy)
        {
            Ui.DrawText(g, "Hang tight — signing in can take a few seconds.", Ui.Body,
                new Rectangle(0, mid + Ui.Scale(this, 20), Width, Ui.Scale(this, 24)), p.TextSecondary, TextFormatFlags.HorizontalCenter);
        }
    }
}
