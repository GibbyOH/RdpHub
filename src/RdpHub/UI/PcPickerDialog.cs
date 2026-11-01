using RdpHub.Core.Models;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>
/// Picks the PCs to run a script on: filter by group or search, tick PCs. Ticks survive filtering, so PCs from
/// several groups can be combined. Starts with the PCs selected on Home (or the open session's PC) ticked.
/// </summary>
public sealed class PcPickerDialog : DialogBase
{
    private const int ListWidthDip = 440;
    private const int ListHeightDip = 260;

    private readonly IReadOnlyList<Connection> _all;
    private readonly IReadOnlyList<Group> _groups;
    private readonly Dictionary<Guid, string> _groupNames;
    private readonly HashSet<Guid> _checked;
    private readonly FluentDropDown _group;
    private readonly FluentTextBox _search;
    private readonly CheckedListBox _list;
    private readonly Label _count;
    private readonly bool _allowNone;
    private List<Connection> _shown = new();
    private bool _filling;

    /// <param name="allowNone">Accept an empty choice (for example to stop every PC using a credential profile).</param>
    public PcPickerDialog(IReadOnlyList<Connection> all, IReadOnlyList<Group> groups, IEnumerable<Guid> preselected,
        string title = "Run on which PCs?", string okText = "Continue", bool allowNone = false)
        : base(title, okText)
    {
        _allowNone = allowNone;
        _all = all.OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase).ToArray();
        _groups = groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        _groupNames = _groups.ToDictionary(g => g.Id, g => g.Name);
        _checked = preselected.Where(id => all.Any(c => c.Id == id)).ToHashSet();

        _group = AddField("Group", new FluentDropDown());
        _group.SetItems(_groups.Select(g => g.Name).Prepend("All PCs"), 0);
        _group.SelectedIndexChanged += (_, _) => Fill();
        _search = AddField("Search", new FluentTextBox { PlaceholderText = "Name or address", Glyph = Glyph.Search });
        _search.TextChanged += (_, _) => Fill();

        _list = AddField("", new CheckedListBox
        {
            CheckOnClick = true,
            BorderStyle = BorderStyle.None,
            IntegralHeight = false,
            BackColor = Ui.P.Card,
            ForeColor = Ui.P.Text,
            Size = new Size(Ui.Scale(this, ListWidthDip), Ui.Scale(this, ListHeightDip)),
        });
        ThemeManager.ApplyControlTheme(_list);
        _list.ItemCheck += (_, e) =>
        {
            if (_filling) return;
            var id = _shown[e.Index].Id;
            if (e.NewValue == CheckState.Checked) _checked.Add(id); else _checked.Remove(id);
            UpdateCount(_checked.Count);
        };

        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, BackColor = Ui.P.Layer, Margin = Padding.Empty };
        row.Controls.Add(FluentButton.Create("Tick all shown", Glyph.CheckMark, (_, _) => SetShown(true), ButtonKind.Subtle));
        row.Controls.Add(FluentButton.Create("Untick all", null, (_, _) => { _checked.Clear(); Fill(); }, ButtonKind.Subtle));
        AddField("", row);
        _count = AddField("", new Label { AutoSize = true, ForeColor = Ui.P.TextSecondary });

        Fill();
        ActiveControl = _search;
    }

    /// <summary>The ticked PCs, in name order.</summary>
    public IReadOnlyList<Connection> Selected => _all.Where(c => _checked.Contains(c.Id)).ToArray();

    protected override string? ValidateInput() => _checked.Count == 0 && !_allowNone ? "Tick at least one PC." : null;

    private void Fill()
    {
        var groupId = _group.SelectedIndex > 0 ? _groups[_group.SelectedIndex - 1].Id : (Guid?)null;
        var terms = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        _shown = _all.Where(c => (groupId is null || c.GroupId == groupId)
            && terms.All(t => c.Title.Contains(t, StringComparison.OrdinalIgnoreCase) || c.Host.Contains(t, StringComparison.OrdinalIgnoreCase)))
            .ToList();

        _filling = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        foreach (var c in _shown)
        {
            var group = c.GroupId is { } id && _groupNames.TryGetValue(id, out var name) ? $"   ({name})" : "";
            _list.Items.Add($"{c.Title}  ·  {c.Address}{group}", _checked.Contains(c.Id));
        }
        _list.EndUpdate();
        _filling = false;
        UpdateCount(_checked.Count);
    }

    private void SetShown(bool check)
    {
        foreach (var c in _shown)
        {
            if (check) _checked.Add(c.Id); else _checked.Remove(c.Id);
        }
        Fill();
    }

    private void UpdateCount(int count) =>
        _count.Text = count == 0 ? "No PCs ticked." : count == 1 ? "1 PC ticked." : $"{count} PCs ticked.";
}
