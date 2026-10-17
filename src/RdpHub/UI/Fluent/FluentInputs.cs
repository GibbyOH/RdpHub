namespace RdpHub.UI.Fluent;

/// <summary>
/// Fluent text box: rounded field with an accent underline when focused and an optional leading icon.
/// Wraps a borderless <see cref="TextBox"/>, exposed as <see cref="Inner"/> for events.
/// </summary>
public sealed class FluentTextBox : Control
{
    private string? _glyph;

    public FluentTextBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer
            | ControlStyles.ResizeRedraw, true);
        // Only the inner TextBox takes part in Tab navigation; the wrapper just draws the frame.
        SetStyle(ControlStyles.Selectable, false);
        TabStop = false;
        Inner = new TextBox { BorderStyle = BorderStyle.None, Font = Ui.Body };
        Inner.GotFocus += (_, _) => Invalidate();
        Inner.LostFocus += (_, _) => Invalidate();
        Inner.TextChanged += (_, _) => OnTextChanged(EventArgs.Empty);
        Controls.Add(Inner);
        Height = Ui.Scale(this, 32);
        Cursor = Cursors.IBeam;
        MouseDown += (_, _) => Inner.Focus();
    }

    public TextBox Inner { get; }

    public string? Glyph { get => _glyph; set { _glyph = value; PerformLayout(); Invalidate(); } }

    [System.Diagnostics.CodeAnalysis.AllowNull]
    public override string Text { get => Inner.Text; set => Inner.Text = value ?? ""; }

    public string PlaceholderText { get => Inner.PlaceholderText; set => Inner.PlaceholderText = value; }

    public bool UseSystemPasswordChar { get => Inner.UseSystemPasswordChar; set => Inner.UseSystemPasswordChar = value; }

    public string[] Lines => Inner.Lines;

    /// <summary>Multi-line mode with Enter adding new lines (it would otherwise press the dialog's default button).</summary>
    public void MakeMultiline(int heightDip)
    {
        Inner.Multiline = true;
        Inner.AcceptsReturn = true;
        Inner.ScrollBars = ScrollBars.Vertical;
        Height = Ui.Scale(this, heightDip);
        ThemeManager.ApplyControlTheme(Inner);
    }

    public void SelectAll()
    {
        Inner.Focus();
        Inner.SelectAll();
    }

    protected override void OnGotFocus(EventArgs e)
    {
        base.OnGotFocus(e);
        Inner.Focus();
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        var left = Ui.Scale(this, _glyph is null ? 10 : 34);
        var right = Ui.Scale(this, 10);
        if (Inner.Multiline)
        {
            Inner.Bounds = new Rectangle(left, Ui.Scale(this, 6), Width - left - right / 2, Height - Ui.Scale(this, 12));
        }
        else
        {
            var h = Inner.PreferredHeight;
            Inner.Bounds = new Rectangle(left, (Height - h) / 2, Width - left - right, h);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Ui.P;
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? p.Layer);
        var focused = Inner.Focused;
        var fill = focused ? (p.IsDark ? Color.FromArgb(0x1F, 0x1F, 0x1F) : Color.White) : p.Control;
        if (Inner.BackColor != fill) Inner.BackColor = fill;
        if (Inner.ForeColor != p.Text) Inner.ForeColor = p.Text;

        var bounds = new Rectangle(0, 0, Width, Height);
        Ui.FillRounded(g, bounds, Ui.ControlRadius, fill, p.Stroke);
        // Fluent inputs mark focus with an accent bar along the bottom edge.
        var barHeight = focused ? Ui.Scale(this, 2) : 1;
        using (var bar = new SolidBrush(focused ? p.Accent : p.StrokeStrong))
        {
            g.FillRectangle(bar, Ui.ControlRadius, Height - barHeight, Width - Ui.ControlRadius * 2, barHeight);
        }
        if (_glyph is not null)
        {
            Ui.DrawGlyph(g, _glyph, new Rectangle(Ui.Scale(this, 6), 0, Ui.Scale(this, 24), Inner.Multiline ? Ui.Scale(this, 32) : Height), p.TextSecondary, 10f);
        }
    }
}

/// <summary>A drop-down picker: a button showing the current choice that opens a Fluent menu of options.</summary>
public sealed class FluentDropDown : FluentButton
{
    private readonly List<string> _items = new();
    private int _selectedIndex = -1;

    public FluentDropDown()
    {
        TrailingGlyph = Fluent.Glyph.ChevronDown;
        AutoSize = false;
        Height = Ui.Scale(this, 32);
        Click += (_, _) => ShowMenu();
    }

    public event EventHandler? SelectedIndexChanged;

    public IReadOnlyList<string> Items => _items;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (value == _selectedIndex || value < -1 || value >= _items.Count) return;
            _selectedIndex = value;
            Text = value < 0 ? "" : _items[value];
            SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public void SetItems(IEnumerable<string> items, int selected)
    {
        _items.Clear();
        _items.AddRange(items);
        _selectedIndex = -1;
        SelectedIndex = Math.Clamp(selected, -1, _items.Count - 1);
    }

    private void ShowMenu()
    {
        var menu = FluentMenu.Create();
        for (var i = 0; i < _items.Count; i++)
        {
            var index = i;
            var item = new ToolStripMenuItem(_items[i]) { Checked = i == _selectedIndex };
            item.Click += (_, _) => SelectedIndex = index;
            menu.Items.Add(item);
        }
        menu.MinimumSize = new Size(Width, 0);
        menu.Closed += (_, _) => BeginInvoke(menu.Dispose);
        menu.Show(this, new Point(0, Height + 2));
    }
}

/// <summary>Fluent check box: rounded square that fills with the accent colour when checked.</summary>
public sealed class FluentCheckBox : CheckBox
{
    public FluentCheckBox()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Font = Ui.Body;
        AutoSize = false;
        Cursor = Cursors.Hand;
        Height = Ui.Scale(this, 32);
    }

    public override Size GetPreferredSize(Size proposedSize) => new(
        Ui.Scale(this, 30) + TextRenderer.MeasureText(Text, Font).Width, Ui.Scale(this, 32));

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Width = GetPreferredSize(Size.Empty).Width;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Ui.P;
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? p.Layer);
        var size = Ui.Scale(this, 20);
        var box = new Rectangle(0, (Height - size) / 2, size, size);
        if (Checked)
        {
            Ui.FillRounded(g, box, Ui.ControlRadius, p.Accent);
            Ui.DrawGlyph(g, Fluent.Glyph.CheckMark, box, p.AccentText, 9f);
        }
        else
        {
            Ui.FillRounded(g, box, Ui.ControlRadius, p.Control, p.StrokeStrong);
        }
        Ui.DrawText(g, Text, Font, new Rectangle(size + Ui.Scale(this, 8), 0, Width - size, Height), Enabled ? p.Text : p.TextDisabled);
        if (Focused && ShowFocusCues)
        {
            Ui.FillRounded(g, Rectangle.Inflate(box, 2, 2), Ui.ControlRadius + 2, Color.Transparent, p.Text, 1.5f);
        }
    }
}

/// <summary>Fluent toggle switch, used for on/off settings.</summary>
public sealed class FluentToggle : CheckBox
{
    public FluentToggle()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        Font = Ui.Body;
        AutoSize = false;
        Cursor = Cursors.Hand;
        Height = Ui.Scale(this, 32);
    }

    public override Size GetPreferredSize(Size proposedSize) => new(
        Ui.Scale(this, 52) + TextRenderer.MeasureText(Text, Font).Width, Ui.Scale(this, 32));

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        Width = GetPreferredSize(Size.Empty).Width;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var p = Ui.P;
        var g = e.Graphics;
        g.Clear(Parent?.BackColor ?? p.Layer);
        var w = Ui.Scale(this, 40);
        var h = Ui.Scale(this, 20);
        var track = new Rectangle(0, (Height - h) / 2, w, h);
        Ui.FillRounded(g, track, h / 2, Checked ? p.Accent : Color.Transparent, Checked ? null : p.TextSecondary);
        var knob = Ui.Scale(this, Checked ? 14 : 12);
        var kx = Checked ? track.Right - knob - Ui.Scale(this, 3) : track.X + Ui.Scale(this, 4);
        Ui.FillCircle(g, new Rectangle(kx, track.Y + (h - knob) / 2, knob, knob), Checked ? p.AccentText : p.TextSecondary);
        Ui.DrawText(g, Text, Font, new Rectangle(w + Ui.Scale(this, 12), 0, Width - w, Height), Enabled ? p.Text : p.TextDisabled);
    }
}
