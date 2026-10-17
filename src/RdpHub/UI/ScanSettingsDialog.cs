using RdpHub.Core.Models;
using RdpHub.Core.Networking;
using RdpHub.UI.Fluent;

namespace RdpHub.UI;

/// <summary>Edits which networks are scanned for RDP machines and what happens to the results.</summary>
public sealed class ScanSettingsDialog : DialogBase
{
    private readonly AppSettings _original;
    private readonly FluentToggle _local;
    private readonly FluentTextBox _ranges;
    private readonly FluentToggle _startup;
    private readonly FluentToggle _autoAdd;
    private readonly FluentTextBox _groupName;

    public ScanSettingsDialog(AppSettings settings)
        : base("Network scan", "Save and scan")
    {
        _original = settings;
        var detected = LocalSubnets.Detect();
        var localText = detected.Count == 0 ? "none found" : string.Join(", ", detected);

        _local = AddField("", new FluentToggle { Text = "Scan this PC's own subnets", Checked = settings.ScanLocalSubnets });
        AddNote($"Detected: {localText}");
        _ranges = AddField("Extra ranges", new FluentTextBox { Text = string.Join(Environment.NewLine, settings.ExtraScanRanges) });
        _ranges.MakeMultiline(110);
        AddNote("One per line: 192.168.0.0/24, 10.0.5.10-10.0.5.60 or a single address. Each range is limited to 4,096 addresses.");
        _startup = AddField("", new FluentToggle { Text = "Scan automatically when RDP Hub starts", Checked = settings.ScanOnStartup });
        _autoAdd = AddField("", new FluentToggle { Text = "Add new machines automatically", Checked = settings.AutoAddDiscovered });
        _groupName = AddField("Put new machines in this group", new FluentTextBox { Text = settings.DiscoveredGroupName });
    }

    public AppSettings Result { get; private set; } = new();

    protected override string? ValidateInput()
    {
        var lines = _ranges.Lines.Select(l => l.Trim()).Where(l => l.Length > 0).ToArray();
        foreach (var line in lines)
        {
            if (!Ipv4Range.TryParse(line, out _, out var error))
            {
                return error;
            }
        }
        if (!_local.Checked && lines.Length == 0)
        {
            return "Choose this PC's subnets, an extra range, or both.";
        }
        if (string.IsNullOrWhiteSpace(_groupName.Text))
        {
            return "Enter a group name for discovered machines.";
        }

        Result = _original with
        {
            ScanLocalSubnets = _local.Checked,
            ExtraScanRanges = lines,
            ScanOnStartup = _startup.Checked,
            AutoAddDiscovered = _autoAdd.Checked,
            DiscoveredGroupName = _groupName.Text.Trim(),
        };
        return null;
    }
}

/// <summary>Lets the user pick which scan results to add when automatic adding is off.</summary>
public sealed class DiscoveryResultsDialog : DialogBase
{
    private readonly List<(FluentCheckBox Box, DiscoveredHost Host)> _choices = new();

    public DiscoveryResultsDialog(IReadOnlyList<DiscoveredHost> hosts)
        : base($"Found {hosts.Count} new RDP machine(s)", "Add selected")
    {
        AddNote("Choose which machines to add to RDP Hub.");
        var list = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            Width = Ui.Scale(this, 440),
            Height = Ui.Scale(this, Math.Min(360, 40 * Math.Max(1, hosts.Count) + 8)),
            BackColor = Ui.P.Layer,
        };
        foreach (var host in hosts)
        {
            var name = host.Name is null ? host.Address.ToString() : $"{host.Name}  ({host.Address})";
            var box = new FluentCheckBox { Text = $"{name}  ·  {Describe(host.Security)}", Checked = true, Margin = new Padding(0, 2, 0, 2) };
            list.Controls.Add(box);
            _choices.Add((box, host));
        }
        AddField("", list);
    }

    public IReadOnlyList<DiscoveredHost> Selected { get; private set; } = Array.Empty<DiscoveredHost>();

    public static string Describe(RdpSecurity security) => security switch
    {
        RdpSecurity.Nla or RdpSecurity.NlaExtended => "NLA",
        RdpSecurity.Tls => "TLS",
        RdpSecurity.StandardRdp => "legacy RDP security",
        _ => "RDP",
    };

    protected override string? ValidateInput()
    {
        Selected = _choices.Where(c => c.Box.Checked).Select(c => c.Host).ToArray();
        return null;
    }
}
