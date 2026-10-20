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

        Controls.Add(body);
        Controls.Add(_footer);

        AcceptButton = ok;
        CancelButton = cancel;
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        FitToContent();
    }

    /// <summary>
    /// Sizes the window to the body plus the footer strip. Done by hand: Form auto-sizing doesn't account for
    /// a full-width footer, which clipped the buttons.
    /// </summary>
    private void FitToContent()
    {
        _body.Location = Point.Empty;
        var size = _body.GetPreferredSize(Size.Empty);
        _body.Size = size;
        _footer.Bounds = new Rectangle(0, size.Height, size.Width, Ui.Scale(this, 72));
        var buttonsSize = _buttons.GetPreferredSize(Size.Empty);
        _buttons.Size = buttonsSize;
        _buttons.Location = new Point(_footer.Width - buttonsSize.Width - Ui.Scale(this, 24), (_footer.Height - buttonsSize.Height) / 2);
        ClientSize = new Size(size.Width, size.Height + _footer.Height);
        // Keep the buttons reachable on small screens.
        var screen = Screen.FromControl(this).WorkingArea;
        if (Height > screen.Height)
        {
            Height = screen.Height;
        }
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
