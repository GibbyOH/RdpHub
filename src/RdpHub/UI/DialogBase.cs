using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>
/// Windows 11 content dialog: title, stacked label-above-field rows, and a footer strip with the primary
/// (accent) and Cancel buttons.
/// </summary>
public abstract class DialogBase : Form
{
    private const int FieldWidthDip = 440;

    private readonly TableLayoutPanel _fields;
    private readonly Label _error;
    private readonly Panel _footer;
    private readonly TableLayoutPanel _body;
    private readonly Panel _scroller;
    private readonly FlowLayoutPanel _buttons;

    protected DialogBase(string title, string okText = "Save")
    {
        var p = Ui.P;
        Text = title;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = p.Layer;
        ForeColor = p.Text;
        Font = Ui.Body;
        ThemeManager.ApplyWindowChrome(this);

        var heading = new Label
        {
            Text = title,
            Font = Ui.Subtitle,
            ForeColor = p.Text,
            AutoSize = true,
            Margin = new Padding(0, 0, 0, Ui.Scale(this, 12)),
        };
        _fields = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty };
        _fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.Scale(this, FieldWidthDip)));
        _error = new Label { AutoSize = true, ForeColor = p.Critical, Visible = false, MaximumSize = new Size(Ui.Scale(this, FieldWidthDip), 0), Margin = new Padding(0, 8, 0, 0) };

        var body = _body = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(Ui.Scale(this, 24), Ui.Scale(this, 20), Ui.Scale(this, 24), Ui.Scale(this, 20)),
            Margin = Padding.Empty,
            BackColor = p.Layer,
        };
        body.Controls.Add(heading);
        body.Controls.Add(_fields);
        body.Controls.Add(_error);

        var ok = FluentButton.Create(okText, null, (_, _) => TryAccept(), ButtonKind.Accent);
        var cancel = FluentButton.Create("Cancel", null, (_, _) => { DialogResult = DialogResult.Cancel; Close(); });
        foreach (var button in new[] { ok, cancel })
        {
            SizeFooterButton(button);
        }
        var buttons = _buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            WrapContents = false,
            BackColor = p.Base,
            Margin = Padding.Empty,
        };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);
        cancel.Margin = new Padding(Ui.Scale(this, 8), 0, 0, 0);
        ok.Margin = Padding.Empty;

        _footer = new Panel { BackColor = p.Base, Height = Ui.Scale(this, 80), Margin = Padding.Empty };
        _footer.Controls.Add(buttons);
        _footer.Paint += (_, e) =>
        {
            using var pen = new Pen(Ui.P.Divider);
            e.Graphics.DrawLine(pen, 0, 0, _footer.Width, 0);
        };

        // Scrolls the fields when the dialog is taller than the screen, so the footer buttons stay reachable.
        _scroller = new Panel { AutoScroll = true, BackColor = p.Layer, Margin = Padding.Empty };
        _scroller.Controls.Add(body);
        ThemeManager.ApplyControlTheme(_scroller);

        Controls.Add(_scroller);
        Controls.Add(_footer);

        AcceptButton = ok;
        CancelButton = cancel;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitToContent();
        CenterOnOwner();
    }

    /// <summary>
    /// Sizes the window to the body plus the footer strip, scrolling the body when that's taller than the screen.
    /// Done by hand: Form auto-sizing doesn't account for a full-width footer, which clipped the buttons.
    /// </summary>
    private void FitToContent()
    {
        var screen = Screen.FromRectangle(OwnerBounds() ?? Bounds).WorkingArea;
        var frameHeight = Height - ClientSize.Height;
        var footerHeight = Ui.Scale(this, 72);

        var size = _body.GetPreferredSize(Size.Empty);
        _body.Bounds = new Rectangle(0, 0, size.Width, size.Height);
        var visibleHeight = Math.Min(size.Height, screen.Height - frameHeight - footerHeight);
        var width = size.Width + (visibleHeight < size.Height ? SystemInformation.VerticalScrollBarWidth : 0);
        _scroller.Bounds = new Rectangle(0, 0, width, visibleHeight);

        _footer.Bounds = new Rectangle(0, visibleHeight, width, footerHeight);
        var buttonsSize = _buttons.GetPreferredSize(Size.Empty);
        _buttons.Size = buttonsSize;
        _buttons.Location = new Point(_footer.Width - buttonsSize.Width - Ui.Scale(this, 24), (_footer.Height - buttonsSize.Height) / 2);
        ClientSize = new Size(width, visibleHeight + footerHeight);
    }

    /// <summary>
    /// Centers the dialog on its owner, kept inside the screen. CenterParent alone isn't enough: the form is centered
    /// at its default size, before <see cref="FitToContent"/> has grown it.
    /// </summary>
    private void CenterOnOwner()
    {
        var owner = OwnerBounds();
        var screen = Screen.FromRectangle(owner ?? Bounds).WorkingArea;
        var anchor = owner ?? screen;
        var x = anchor.Left + (anchor.Width - Width) / 2;
        var y = anchor.Top + (anchor.Height - Height) / 2;
        Location = new Point(
            Math.Clamp(x, screen.Left, Math.Max(screen.Left, screen.Right - Width)),
            Math.Clamp(y, screen.Top, Math.Max(screen.Top, screen.Bottom - Height)));
    }

    /// <summary>The owner window's screen bounds (the window passed to ShowDialog), or null when there is none.</summary>
    private Rectangle? OwnerBounds()
    {
        const uint owner = 4; // GW_OWNER
        var handle = IsHandleCreated ? GetWindow(Handle, owner) : IntPtr.Zero;
        return handle != IntPtr.Zero && GetWindowRect(handle, out var r) ? Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom) : null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    protected T AddField<T>(string label, T control) where T : Control
    {
        if (label.Length > 0)
        {
            _fields.Controls.Add(new Label
            {
                Text = label,
                AutoSize = true,
                ForeColor = Ui.P.Text,
                Margin = new Padding(0, Ui.Scale(this, 8), 0, Ui.Scale(this, 6)),
            });
        }
        control.Margin = new Padding(0, label.Length > 0 ? 0 : Ui.Scale(this, 6), 0, Ui.Scale(this, 4));
        if (control is FluentTextBox or FluentDropDown)
        {
            control.Width = Ui.Scale(this, FieldWidthDip);
        }
        _fields.Controls.Add(control);
        return control;
    }

    protected void AddNote(string text)
    {
        _fields.Controls.Add(new Label
        {
            Text = text,
            AutoSize = true,
            ForeColor = Ui.P.TextSecondary,
            Font = Ui.Caption,
            MaximumSize = new Size(Ui.Scale(this, FieldWidthDip), 0),
            Margin = new Padding(0, Ui.Scale(this, 2), 0, Ui.Scale(this, 6)),
        });
    }

    protected void AddSection(string text)
    {
        _fields.Controls.Add(new Label
        {
            Text = text,
            AutoSize = true,
            ForeColor = Ui.P.Text,
            Font = Ui.BodyStrong,
            Margin = new Padding(0, Ui.Scale(this, 16), 0, Ui.Scale(this, 2)),
        });
    }

    /// <summary>Adds a button left of the primary one that closes the dialog with <paramref name="result"/>.</summary>
    protected void AddFooterButton(string text, DialogResult result)
    {
        var button = FluentButton.Create(text, null, (_, _) => { DialogResult = result; Close(); });
        SizeFooterButton(button);
        button.Margin = new Padding(0, 0, Ui.Scale(this, 8), 0);
        _buttons.Controls.Add(button);
    }

    /// <summary>At least 120 px wide so the footer looks even, but wider when the text needs it (e.g. "Encrypt and save").</summary>
    private void SizeFooterButton(FluentButton button)
    {
        var natural = button.GetPreferredSize(Size.Empty).Width;
        button.AutoSize = false;
        button.Size = new Size(Math.Max(Ui.Scale(this, 120), natural), Ui.Scale(this, 32));
    }

    /// <summary>Returns an error message to keep the dialog open, or null to accept.</summary>
    protected abstract string? ValidateInput();

    private void TryAccept()
    {
        var error = ValidateInput();
        _error.Text = error ?? "";
        _error.Visible = error is not null;
        FitToContent(); // The error line changes the height.
        if (error is null)
        {
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
