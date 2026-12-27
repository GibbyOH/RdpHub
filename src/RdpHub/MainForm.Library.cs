using RdpHub.Core.Import;
using RdpHub.Core.Library;
using RdpHub.Core.Models;
using RdpHub.Platform;
using RdpHub.UI;
using RdpHub.UI.Fluent;

namespace RdpHub;

/// <summary>Library actions: add, edit, move, favorite, delete, groups, drag and drop, and import.</summary>
public sealed partial class MainForm
{
    private enum ImportSource
    {
        WindowsApp,
        Legacy,
    }

    /// <summary>What actions apply to: the open session's PC when a session tab is in front, otherwise the selection on Home.</summary>
    private IReadOnlyList<Connection> SelectedConnections() =>
        _activeKey is RdpHub.Sessions.SessionView view ? new[] { Current(view.Connection) ?? view.Connection } : _view.SelectedConnections;

    private Connection? Current(Connection stale) => _data.Connections.FirstOrDefault(c => c.Id == stale.Id);

    private ContextMenuStrip BuildConnectionMenu()
    {
        var menu = FluentMenu.Create();
        var connect = FluentMenu.Item("Connect", Glyph.Play, (_, _) => ConnectSelected(), "Enter");
        connect.Font = Ui.BodyStrong;
        var connectAs = FluentMenu.Item("Connect as…", Glyph.People, (_, _) => ConnectSelected(chooseAccount: true));
        var external = FluentMenu.Item("Open in a separate window", Glyph.FullScreen, (_, _) => OpenExternally());
        var edit = FluentMenu.Item("Edit…", Glyph.Edit, (_, _) => EditSelected(), "F2");
        var move = FluentMenu.Item("Move to group", Glyph.Folder, (_, _) => { });
        var favorite = FluentMenu.Item("Add to favorites", Glyph.Star, (_, _) => ToggleFavorite());
        var forget = FluentMenu.Item("Forget saved password", Glyph.Keyboard, (_, _) => ForgetPasswords());
        var delete = FluentMenu.Item("Delete", Glyph.Delete, (_, _) => DeleteSelected(), "Del");
        var remote = BuildRemoteMenu();
        menu.Items.AddRange(new ToolStripItem[] { connect, connectAs, external, remote, new ToolStripSeparator(), edit, move, favorite, forget, new ToolStripSeparator(), delete });
        FluentMenu.Style(move.DropDown);

        menu.Opening += (_, e) =>
        {
            var selection = SelectedConnections();
            if (selection.Count == 0)
            {
                e.Cancel = true;
                return;
            }
            edit.Enabled = selection.Count == 1;
            // Session lists are per PC; everything else in Remote works on the whole selection.
            foreach (ToolStripItem item in remote.DropDownItems)
            {
                if (item.Text == "Signed-in users…") item.Enabled = selection.Count == 1;
            }
            var allFavorite = selection.All(c => c.IsFavorite);
            favorite.Text = allFavorite ? "Remove from favorites" : "Add to favorites";
            favorite.Tag = allFavorite ? Glyph.StarFilled : Glyph.Star;
            move.DropDownItems.Clear();
            move.DropDownItems.Add(FluentMenu.Item("Ungrouped", Glyph.Ungrouped, (_, _) => MoveSelected(null)));
            foreach (var group in _data.Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase))
            {
                move.DropDownItems.Add(FluentMenu.Item(group.Name, Glyph.Folder, (_, _) => MoveSelected(group.Id)));
            }
            move.DropDownItems.Add(new ToolStripSeparator());
            move.DropDownItems.Add(FluentMenu.Item("New group…", Glyph.NewFolder, (_, _) =>
            {
                var created = CreateGroup();
                if (created is not null) MoveSelected(created.Id);
            }));
        };
        return menu;
    }

    private ContextMenuStrip BuildGroupMenu()
    {
        var menu = FluentMenu.Create();
        var rename = FluentMenu.Item("Rename…", Glyph.Edit, (_, _) => RenameSelectedGroup());
        var delete = FluentMenu.Item("Delete group (keeps its PCs)", Glyph.Delete, (_, _) => DeleteSelectedGroup());
        menu.Items.Add(FluentMenu.Item("New group…", Glyph.NewFolder, (_, _) => CreateGroup()));
        menu.Items.Add(rename);
        menu.Items.Add(delete);
        menu.Opening += (_, _) =>
        {
            var isGroup = _filter.Kind == GroupFilterKind.Group;
            rename.Enabled = isGroup;
            delete.Enabled = isGroup;
        };
        return menu;
    }

    private void AddConnection()
    {
        var groupId = _filter.Kind == GroupFilterKind.Group ? _filter.GroupId : null;
        using var dialog = new ConnectionEditorDialog(
            new Connection { GroupId = groupId, IsFavorite = _filter.Kind == GroupFilterKind.Favorites }, _data.Groups, isNew: true,
            Core.Remote.HyperVHosts.ForConnection(_data, _settings, null), _data.CredentialProfiles);
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            SaveLibrary(_data.WithConnection(dialog.Result));
            CheckStatusSoon();
        }
    }

    private void EditSelected()
    {
        var selection = SelectedConnections();
        if (selection.Count != 1 || Current(selection[0]) is not { } connection)
        {
            return;
        }
        using var dialog = new ConnectionEditorDialog(connection, _data.Groups, isNew: false,
            Core.Remote.HyperVHosts.ForConnection(_data, _settings, null), _data.CredentialProfiles);
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }
        var edited = Core.Remote.WakeDetails.AfterEdit(connection, dialog.Result);
        if (!Core.Remote.WakeDetails.IsSameMachine(connection.Host, edited.Host))
        {
            _macLearnAttempted.Remove(edited.Id); // It's another machine now, so learn its MAC address afresh.
        }
        SaveLibrary(_data.WithConnection(edited));
        CheckStatusSoon();
        if (edited != dialog.Result)
        {
            SetStatus($"{edited.Title} has a new address, so the old MAC address and Hyper-V host were cleared. They're learned again while it's online.");
        }
    }

    private void MoveSelected(Guid? groupId) => UpdateSelected(c => c with { GroupId = groupId });

    private void ToggleFavorite()
    {
        var makeFavorite = !SelectedConnections().All(c => c.IsFavorite);
        UpdateSelected(c => c with { IsFavorite = makeFavorite });
    }

    private void UpdateSelected(Func<Connection, Connection> change) =>
        SaveLibrary(SelectedConnections().Select(Current).OfType<Connection>().Aggregate(_data, (data, c) => data.WithConnection(change(c))));

    private void DeleteSelected()
    {
        var selection = SelectedConnections();
        if (selection.Count == 0)
        {
            return;
        }
        var what = selection.Count == 1 ? $"“{selection[0].Title}”" : $"{selection.Count} PCs";
        var passwords = selection.Count == 1 ? "A password saved just for this PC is deleted too." : "Passwords saved just for these PCs are deleted too.";
        if (MessageBox.Show(this, $"Delete {what} from RDP Hub?\n\n{passwords}", "Delete", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
            MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }
        var remaining = selection.Aggregate(_data, (data, c) => data.WithoutConnection(c.Id));
        if (!SaveLibrary(remaining))
        {
            // Not deleted after all: put them back, or the next save would drop them and leave their passwords behind.
            _data = selection.Aggregate(_data, (data, c) => data.WithConnection(c));
            RefreshGroups();
            RefreshConnections();
            RefreshCredentialsWindow();
            return;
        }
        DeletePasswords(SavedPasswords.Orphaned(selection, remaining));
    }

    private void DeletePasswords(IReadOnlyList<string> keys)
    {
        var failed = new List<string>();
        foreach (var key in keys)
        {
            try
            {
                CredentialStore.Delete(key);
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                failed.Add($"{key}: {ex.Message}");
            }
        }
        if (failed.Count > 0)
        {
            MessageBox.Show(this, "The PCs were deleted, but these saved passwords weren't. You can remove them in Windows Credential Manager " +
                $"(their names start with “RdpHub:”).\n\n{string.Join("\n", failed)}", "Delete", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private void ForgetPasswords()
    {
        int removed;
        try
        {
            // Both RDP Hub's own copy and the one Windows' Remote Desktop Connection saved: the control would still sign in
            // with Windows' one, without asking.
            removed = SelectedConnections().Sum(c => (CredentialStore.Delete(CredentialKey(c)) ? 1 : 0) + (CredentialStore.DeleteWindowsSaved(c.Host) ? 1 : 0));
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            SetStatus($"Couldn't remove saved password: {ex.Message}");
            return;
        }
        SetStatus(removed == 0 ? "No saved passwords for the selected PCs." : $"Removed {removed} saved password(s).");
    }

    private Group? CreateGroup()
    {
        using var dialog = new TextPromptDialog("New group", "Group name", "", "Create");
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return null;
        }
        var existing = _data.FindGroupByName(dialog.Value);
        if (existing is not null)
        {
            return existing;
        }
        var group = Group.Create(dialog.Value);
        _filter = GroupFilter.ForGroup(group.Id);
        SaveLibrary(_data.WithGroup(group));
        return group;
    }

    private void RenameSelectedGroup()
    {
        if (_data.FindGroup(_filter.GroupId) is not { } group)
        {
            return;
        }
        using var dialog = new TextPromptDialog("Rename group", "Group name", group.Name, "Rename");
        if (dialog.ShowDialog(this) == DialogResult.OK)
        {
            SaveLibrary(_data.WithGroup(group with { Name = dialog.Value }));
        }
    }

    private void DeleteSelectedGroup()
    {
        if (_data.FindGroup(_filter.GroupId) is not { } group)
        {
            return;
        }
        var prompt = $"Delete the group “{group.Name}”? Its PCs move to Ungrouped; nothing else is deleted.";
        if (MessageBox.Show(this, prompt, "Delete group", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
        {
            SaveLibrary(_data.WithoutGroup(group.Id));
        }
    }

    private void OnNavDragOver(object? sender, DragEventArgs e)
    {
        var target = NavDropTarget(e);
        _nav.SetDropTarget(target?.Serialize());
        e.Effect = target is not null && e.Data?.GetDataPresent(typeof(Guid[])) == true ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void OnNavDragDrop(object? sender, DragEventArgs e)
    {
        _nav.SetDropTarget(null);
        if (NavDropTarget(e) is not { } target || e.Data?.GetData(typeof(Guid[])) is not Guid[] ids)
        {
            return;
        }
        Func<Connection, Connection> change = target.Kind switch
        {
            GroupFilterKind.Group => c => c with { GroupId = target.GroupId },
            GroupFilterKind.Ungrouped => c => c with { GroupId = null },
            _ => c => c with { IsFavorite = true },
        };
        SaveLibrary(ids.Select(id => _data.Connections.FirstOrDefault(c => c.Id == id)).OfType<Connection>()
            .Aggregate(_data, (d, c) => d.WithConnection(change(c))));
        var name = target.Kind == GroupFilterKind.Group ? _data.FindGroup(target.GroupId)?.Name : target.Kind.ToString();
        SetStatus($"Moved {ids.Length} PC(s) to {name}.");
    }

    /// <summary>Groups, Ungrouped and Favorites accept dropped PCs; the other entries do not.</summary>
    private GroupFilter? NavDropTarget(DragEventArgs e)
    {
        var entry = _nav.EntryAt(_nav.PointToClient(new Point(e.X, e.Y)));
        return entry is { AcceptsDrop: true } ? GroupFilter.Deserialize(entry.Key) : null;
    }

    private void ImportFrom(ImportSource source)
    {
        var result = source == ImportSource.WindowsApp
            ? WindowsAppImporter.Import(KnownLocations.WindowsAppPackage)
            : LegacyRemoteDesktopImporter.Import(KnownLocations.LegacyRemoteDesktopData);
        var (data, summary) = LibraryMerger.MergeImport(_data, result);
        SaveLibrary(data);
        ReportImport(summary, result.Warnings, showSummary: true);
        CheckStatusSoon();
    }

    private void ImportAll(bool showSummary)
    {
        // Old app first so its groups exist before Windows App entries for the same PCs merge in.
        var legacy = LegacyRemoteDesktopImporter.Import(KnownLocations.LegacyRemoteDesktopData);
        var windowsApp = WindowsAppImporter.Import(KnownLocations.WindowsAppPackage);
        var (afterLegacy, first) = LibraryMerger.MergeImport(_data, legacy);
        var (data, second) = LibraryMerger.MergeImport(afterLegacy, windowsApp);
        SaveLibrary(data);
        var total = new MergeSummary(first.GroupsAdded + second.GroupsAdded, first.ConnectionsAdded + second.ConnectionsAdded,
            first.ConnectionsUpdated + second.ConnectionsUpdated);
        ReportImport(total, legacy.Warnings.Concat(windowsApp.Warnings).ToArray(), showSummary);
    }

    private void ReportImport(MergeSummary summary, IReadOnlyList<string> warnings, bool showSummary)
    {
        var text = summary.HasChanges
            ? $"Imported {summary.ConnectionsAdded} PC(s) and {summary.GroupsAdded} group(s); updated {summary.ConnectionsUpdated}."
            : "Nothing new to import.";
        if (warnings.Count > 0)
        {
            text += $" {warnings.Count} file(s) couldn't be read.";
        }
        SetStatus(text);
        if (showSummary)
        {
            var details = warnings.Count > 0 ? "\n\n" + string.Join("\n", warnings.Take(10)) : "";
            MessageBox.Show(this, text + details, "Import", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
