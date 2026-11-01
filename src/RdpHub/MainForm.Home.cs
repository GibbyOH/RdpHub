using RdpHub.Core.Layout;
using RdpHub.Core.Library;
using RdpHub.Core.Models;
using RdpHub.UI;
using RdpHub.UI.Fluent;

namespace RdpHub;

/// <summary>The Home tab: navigation pane, command bar and the PC view.</summary>
public sealed partial class MainForm
{
    private const string GroupsHeaderKey = "header:groups";
    private const string SettingsKey = "settings";
    private const string CredentialsKey = "credentials";

    private static readonly (SortField Field, string Label)[] SortChoices =
    {
        (SortField.Name, "Name"),
        (SortField.Host, "PC name / IP"),
        (SortField.Group, "Group"),
        (SortField.LastConnected, "Last connected"),
        (SortField.DateAdded, "Date added"),
    };

    private NavPane _nav = null!;
    private Panel _homeRight = null!;
    private CommandBar _commandBar = null!;
    private ConnectionsView _view = null!;
    private FluentTextBox _search = null!;
    private FluentButton _scanButton = null!;
    private FluentButton _sortButton = null!;
    private readonly Dictionary<LibraryViewMode, FluentButton> _viewButtons = new();

    private Panel BuildHome()
    {
        var home = new Panel { Dock = DockStyle.Fill };

        _nav = new NavPane { Dock = DockStyle.Left, Width = Ui.Scale(this, 264), HeaderWithAction = GroupsHeaderKey };
        _nav.SelectionChanged += (_, key) => OnNavSelected(key);
        _nav.HeaderActionClicked += (_, _) => CreateGroup();
        _nav.ContextMenuStrip = BuildGroupMenu();
        _nav.DragOver += OnNavDragOver;
        _nav.DragLeave += (_, _) => _nav.SetDropTarget(null);
        _nav.DragDrop += OnNavDragDrop;

        _homeRight = new Panel { Dock = DockStyle.Fill };
        _commandBar = BuildCommandBar();
        _view = new ConnectionsView { Dock = DockStyle.Fill };
        _view.ItemActivated += (_, connection) => ConnectTo(connection);
        _view.DeleteRequested += (_, _) => DeleteSelected();
        _view.EditRequested += (_, _) => EditSelected();
        _view.SortRequested += (_, field) => SetSort(field,
            field == _settings.SortField && _settings.SortDirection == SortDirection.Ascending ? SortDirection.Descending : SortDirection.Ascending);
        _view.SelectionChanged += (_, _) => UpdateSelectionStatus();
        _view.ContextMenuStrip = BuildConnectionMenu();

        _homeRight.Controls.Add(_view);
        _homeRight.Controls.Add(_commandBar);
        home.Controls.Add(_homeRight);
        home.Controls.Add(_nav);
        ApplyViewSettings();
        return home;
    }

    private CommandBar BuildCommandBar()
    {
        var bar = new CommandBar();

        _search = new FluentTextBox { Glyph = Glyph.Search, PlaceholderText = "Search PCs", Width = Ui.Scale(this, 260) };
        _search.TextChanged += (_, _) => RefreshConnections();
        _search.Inner.KeyDown += (_, e) =>
        {
            if (e.KeyCode is Keys.Enter or Keys.Down && _view.ItemCount > 0)
            {
                _view.Focus();
                _view.SelectFirst();
                e.SuppressKeyPress = true;
            }
            if (e.KeyCode == Keys.Escape)
            {
                _search.Text = "";
                e.SuppressKeyPress = true;
            }
        };
        bar.AddAction(_search);

        bar.AddAction(FluentButton.Create("Add PC", Glyph.Add, (_, _) => AddConnection(), ButtonKind.Accent));
        _scanButton = FluentButton.Create("Scan", Glyph.Network, (_, _) => _ = ScanNetworkAsync(interactive: true), tooltip: "Find PCs on your network that accept Remote Desktop");
        bar.AddAction(_scanButton);

        var first = true;
        foreach (var (mode, glyph, tip) in new[]
        {
            (LibraryViewMode.Tiles, Glyph.Tiles, "Cards"),
            (LibraryViewMode.List, Glyph.ListView, "List"),
            (LibraryViewMode.Details, Glyph.Details, "Details"),
        })
        {
            var button = FluentButton.Create("", glyph, (_, _) => SetViewMode(mode), ButtonKind.Subtle, tip);
            _viewButtons[mode] = button;
            bar.AddAction(button, first ? 16 : 2);
            first = false;
        }

        _sortButton = FluentButton.Create("", Glyph.Sort, (_, _) => ShowSortMenu(), ButtonKind.Subtle);
        _sortButton.TrailingGlyph = Glyph.ChevronDown;
        bar.AddAction(_sortButton, 12);

        FluentButton? more = null;
        more = FluentButton.Create("", Glyph.More, (_, _) => ShowMoreMenu(more!), ButtonKind.Subtle, "More");
        bar.AddAction(more, 2);
        return bar;
    }

    private void SetSort(SortField field, SortDirection direction)
    {
        SaveSettings(_settings with { SortField = field, SortDirection = direction });
        ApplyViewSettings();
        RefreshConnections();
    }

    private void SetViewMode(LibraryViewMode mode)
    {
        SaveSettings(_settings with { ViewMode = mode });
        ApplyViewSettings();
        RefreshConnections();
    }

    private void ApplyViewSettings()
    {
        _view.Mode = _settings.ViewMode switch
        {
            LibraryViewMode.List => ItemLayoutMode.List,
            LibraryViewMode.Details => ItemLayoutMode.Details,
            _ => ItemLayoutMode.Cards,
        };
        _view.SortField = _settings.SortField;
        _view.SortDirection = _settings.SortDirection;
        foreach (var (mode, button) in _viewButtons)
        {
            button.IsToggled = mode == _settings.ViewMode;
        }
        var label = SortChoices.First(c => c.Field == _settings.SortField).Label;
        _sortButton.Text = label + (_settings.SortDirection == SortDirection.Ascending ? " ↑" : " ↓");
    }

    private void ShowSortMenu()
    {
        var menu = FluentMenu.Create();
        foreach (var (field, label) in SortChoices)
        {
            var item = new ToolStripMenuItem(label) { Checked = field == _settings.SortField };
            item.Click += (_, _) => SetSort(field, _settings.SortDirection);
            menu.Items.Add(item);
        }
        menu.Items.Add(new ToolStripSeparator());
        var ascending = _settings.SortField is SortField.LastConnected or SortField.DateAdded ? "Oldest first" : "A to Z";
        var descending = _settings.SortField is SortField.LastConnected or SortField.DateAdded ? "Newest first" : "Z to A";
        menu.Items.Add(new ToolStripMenuItem(ascending, null, (_, _) => SetSort(_settings.SortField, SortDirection.Ascending))
            { Checked = _settings.SortDirection == SortDirection.Ascending });
        menu.Items.Add(new ToolStripMenuItem(descending, null, (_, _) => SetSort(_settings.SortField, SortDirection.Descending))
            { Checked = _settings.SortDirection == SortDirection.Descending });
        ShowMenu(menu, _sortButton);
    }

    private void ShowMoreMenu(Control anchor)
    {
        var menu = FluentMenu.Create();
        menu.Items.Add(FluentMenu.Item("Import from Windows App", Glyph.Import, (_, _) => ImportFrom(ImportSource.WindowsApp)));
        menu.Items.Add(FluentMenu.Item("Import from Remote Desktop (with groups)", Glyph.Import, (_, _) => ImportFrom(ImportSource.Legacy)));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Show group headings", null, (_, _) =>
        {
            SaveSettings(_settings with { GroupHeadersInList = !_settings.GroupHeadersInList });
            RefreshConnections();
        }) { Checked = _settings.GroupHeadersInList });
        menu.Items.Add(FluentMenu.Item("Network scan settings…", Glyph.Network, (_, _) => EditScanSettings()));
        menu.Items.Add(FluentMenu.Item("Settings…", Glyph.Settings, (_, _) => OpenSettings()));
        ShowMenu(menu, anchor);
    }

    private static void ShowMenu(ContextMenuStrip menu, Control anchor)
    {
        menu.Closed += (_, _) => anchor.BeginInvoke(menu.Dispose);
        menu.Show(anchor, new Point(anchor.Width - menu.PreferredSize.Width, anchor.Height + 4));
    }

    private void RefreshGroups()
    {
        var now = DateTimeOffset.UtcNow;
        int Count(GroupFilter f) => LibraryQuery.Count(_data, f, now, IsOnline);

        var entries = new List<NavEntry>
        {
            Entry(GroupFilter.All, "All PCs", Glyph.AllPcs),
            Entry(GroupFilter.Favorites, "Favorites", Glyph.Star, acceptsDrop: true),
            Entry(GroupFilter.Recent, "Recent", Glyph.Recent),
        };
        if (StatusChecksEnabled)
        {
            entries.Add(Entry(GroupFilter.Online, "Online", Glyph.Online));
        }
        entries.Add(NavEntry.Separator("sep:groups"));
        entries.Add(NavEntry.Header(GroupsHeaderKey, "Groups"));
        entries.AddRange(_data.Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => Entry(GroupFilter.ForGroup(g.Id), g.Name, Glyph.Folder, acceptsDrop: true)));
        entries.Add(Entry(GroupFilter.Ungrouped, "Ungrouped", Glyph.Ungrouped, acceptsDrop: true));

        // A deleted group (or Online with checks turned off) can't stay selected.
        if (entries.All(e => e.Key != _filter.Serialize()))
        {
            _filter = GroupFilter.All;
        }
        var footer = new[]
        {
            new NavEntry(CredentialsKey, NavEntryKind.Item, "Credentials", Glyph.Key, _data.CredentialProfiles.Count),
            new NavEntry(SettingsKey, NavEntryKind.Item, "Settings", Glyph.Settings),
        };
        _nav.SetEntries(entries, footer, _filter.Serialize());

        NavEntry Entry(GroupFilter filter, string text, string glyph, bool acceptsDrop = false) =>
            new(filter.Serialize(), NavEntryKind.Item, text, glyph, Count(filter), acceptsDrop);
    }

    private void OnNavSelected(string key)
    {
        if (key is SettingsKey or CredentialsKey)
        {
            // Settings and Credentials are actions, not pages: open them and keep the current filter selected.
            BeginInvoke(() =>
            {
                RefreshGroups();
                if (key == SettingsKey) OpenSettings(); else ShowCredentials();
            });
            return;
        }
        _filter = GroupFilter.Deserialize(key);
        RefreshConnections();
    }

    private void RefreshConnections()
    {
        var now = DateTimeOffset.UtcNow;
        var items = LibraryQuery.Apply(_data, _filter, _search.Text, _settings.SortField, _settings.SortDirection, now, IsOnline);
        var open = _sessions.Where(s => s.State != Sessions.SessionState.Disconnected).Select(s => s.Connection.Id).ToHashSet();
        ConnectionCard Card(Connection c) => new(c, LibraryQuery.GroupName(_data, c), StatusOf(c.Id), open.Contains(c.Id));

        var grouped = _settings.GroupHeadersInList && _filter.Kind is not GroupFilterKind.Group and not GroupFilterKind.Ungrouped;
        IReadOnlyList<ConnectionSection> sections = grouped
            ? items.GroupBy(c => LibraryQuery.GroupName(_data, c))
                .OrderBy(g => g.Key == "Ungrouped" ? 1 : 0).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                .Select(g => new ConnectionSection(g.Key, g.Select(Card).ToArray())).ToArray()
            : new[] { new ConnectionSection(null, items.Select(Card).ToArray()) };

        _view.ShowSectionHeaders = grouped;
        _view.ShowStatus = StatusChecksEnabled;
        _view.EmptyTitle = _data.Connections.Count == 0 ? "No PCs yet" : string.IsNullOrWhiteSpace(_search.Text) ? "Nothing here yet" : "No matches";
        _view.EmptyDetail = _data.Connections.Count == 0
            ? "Add a PC, scan your network, or import from Windows App with the … menu."
            : string.IsNullOrWhiteSpace(_search.Text) ? "Drag PCs onto this group in the left pane to add them." : $"Nothing matches \"{_search.Text}\".";
        _view.SetSections(sections);

        _commandBar.SetTitle(FilterTitle(), items.Count == 1 ? "1 PC" : $"{items.Count} PCs");
        UpdateSelectionStatus();
    }

    private string FilterTitle() => _filter.Kind switch
    {
        GroupFilterKind.Favorites => "Favorites",
        GroupFilterKind.Recent => "Recent",
        GroupFilterKind.Online => "Online",
        GroupFilterKind.Ungrouped => "Ungrouped",
        GroupFilterKind.Group => _data.FindGroup(_filter.GroupId)?.Name ?? "Group",
        _ => "All PCs",
    };

    private void UpdateSelectionStatus()
    {
        var selected = _view.SelectedConnections;
        var online = _data.Connections.Count(c => IsOnline(c.Id));
        var summary = $"{_data.Connections.Count} PCs · {_data.Groups.Count} groups" + (StatusChecksEnabled ? $" · {online} online" : "");
        if (_scanCancellation is null)
        {
            SetStatus(selected.Count switch
            {
                0 => summary,
                1 => $"{selected[0].Title} — {selected[0].Address} · Enter to connect, F2 to edit",
                _ => $"{selected.Count} selected · drag onto a group to move them",
            });
        }
    }
}
