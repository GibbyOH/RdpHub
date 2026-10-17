using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>Page header for the library: big title and count on the left, actions on the right.</summary>
public sealed class CommandBar : Control
{
    private const int HeightDip = 72;
    private readonly List<(Control Control, int GapDip)> _actions = new();
    private string _title = "";
    private string _subtitle = "";

    public CommandBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Top;
        Height = Ui.Scale(this, HeightDip);
    }

    /// <param name="gapDip">Space before this control; small values group controls (like a segmented switch).</param>
    public void AddAction(Control control, int gapDip = 8)
    {
        _actions.Add((control, gapDip));
        Controls.Add(control);
        control.SizeChanged += (_, _) => PerformLayout();
        PerformLayout();
    }

    private int ActionsLeft { get; set; }

    // Windows rescales child controls when the window moves to a monitor with different scaling, after
    // our layout ran; lay out again whenever size or DPI changes so the actions never end up off-screen.
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        PerformLayout();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Height = Ui.Scale(this, HeightDip);
        PerformLayout();
    }

    public void SetTitle(string title, string subtitle)
    {
        if (title == _title && subtitle == _subtitle) return;
        _title = title;
        _subtitle = subtitle;
        Invalidate();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (_actions is null)
        {
            return; // Setting the height in the constructor lays out before the actions list exists.
        }
        var x = Width - Ui.Scale(this, 24);
        var centre = Height / 2 + Ui.Scale(this, 4);
        for (var i = _actions.Count - 1; i >= 0; i--)
        {
            var (control, gap) = _actions[i];
            x -= control.Width;
            control.Location = new Point(x, centre - control.Height / 2);
            x -= Ui.Scale(this, gap);
        }
        ActionsLeft = x;
        Invalidate(); // The title's room depends on where the actions ended up.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Ui.P;
        var g = e.Graphics;
        g.Clear(p.Layer);
        var left = Ui.Scale(this, 24);
        var subtitleWidth = TextRenderer.MeasureText(_subtitle, Ui.Body).Width + Ui.Scale(this, 16);
        var room = (ActionsLeft > left ? ActionsLeft : Width) - left - subtitleWidth - Ui.Scale(this, 16);
        var titleWidth = Math.Max(0, Math.Min(TextRenderer.MeasureText(_title, Ui.Title).Width + Ui.Scale(this, 6), room));
        var baseline = Height / 2 + Ui.Scale(this, 4);
        Ui.DrawText(g, _title, Ui.Title, new Rectangle(left, baseline - Ui.Scale(this, 22), titleWidth, Ui.Scale(this, 40)), p.Text);
        Ui.DrawText(g, _subtitle, Ui.Body, new Rectangle(left + titleWidth + Ui.Scale(this, 10), baseline - Ui.Scale(this, 12), Ui.Scale(this, 160), Ui.Scale(this, 28)),
            p.TextSecondary);
    }
}

/// <summary>Slim status line at the bottom of the window.</summary>
public sealed class StatusBar : Control
{
    private string _message = "";
    private string _hint = "";

    public StatusBar()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw, true);
        Dock = DockStyle.Bottom;
        Height = Ui.Scale(this, 28);
    }

    public string Message
    {
        get => _message;
        set { _message = value; Invalidate(); }
    }

    public string Hint
    {
        get => _hint;
        set { _hint = value; Invalidate(); }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Ui.P;
        var g = e.Graphics;
        g.Clear(p.Base);
        var hintWidth = TextRenderer.MeasureText(_hint, Ui.Caption).Width;
        var pad = Ui.Scale(this, 14);
        Ui.DrawText(g, _hint, Ui.Caption, new Rectangle(Width - hintWidth - pad, 0, hintWidth, Height), p.TextTertiary);
        Ui.DrawText(g, _message, Ui.Caption, new Rectangle(pad, 0, Width - hintWidth - pad * 3, Height), p.TextSecondary);
    }
}
