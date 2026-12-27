using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol;
using RdpHub.Agent;
using RdpHub.Core.Agent;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;
using RdpHub.Core.Remote;

// Starts the real AgentServer with a fake host and drives it over HTTP like an MCP client does.
const int port = 47899;
const string token = "smoke-test-token-1234567890";
var host = new FakeHost();
var server = new AgentServer();
await server.StartAsync(new AgentServerOptions(port, AllowNetwork: false, Array.Empty<string>(), token), host);

var failures = 0;
void Check(string name, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok || detail.Length == 0 ? "" : "  -> " + detail)}");
    if (!ok) failures++;
}

using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
var id = 0;
async Task<(HttpStatusCode Status, JsonNode? Body)> Rpc(string method, object? parameters, string? bearer = token, string? origin = null)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp");
    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
    if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
    if (origin is not null) request.Headers.Add("Origin", origin);
    request.Headers.Add("MCP-Protocol-Version", "2025-06-18");
    var payload = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = method };
    if (parameters is not null) payload["params"] = JsonSerializer.SerializeToNode(parameters);
    request.Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json");
    using var response = await http.SendAsync(request);
    var text = await response.Content.ReadAsStringAsync();
    // Streamable HTTP may answer as JSON or as a server-sent event ("data: {...}").
    var json = text.TrimStart().StartsWith('{') ? text
        : string.Join("", text.Split('\n').Where(l => l.StartsWith("data:")).Select(l => l[5..].Trim()));
    return (response.StatusCode, json.Length == 0 ? null : JsonNode.Parse(json));
}
async Task<(bool IsError, string Text)> Call(string tool, object args)
{
    var (_, body) = await Rpc("tools/call", new { name = tool, arguments = args });
    var result = body?["result"];
    var text = string.Join("\n", result?["content"]?.AsArray().Select(c => c?["text"]?.GetValue<string>()) ?? Array.Empty<string?>());
    return (result?["isError"]?.GetValue<bool>() == true || body?["error"] is not null, text.Length > 0 ? text : body?.ToJsonString() ?? "");
}

async Task<bool> CallFromCurl(string tool)
{
    var start = new System.Diagnostics.ProcessStartInfo("curl.exe") { RedirectStandardInput = true, RedirectStandardOutput = true, CreateNoWindow = true };
    foreach (var arg in new[] { "-s", "-X", "POST", "-H", "Content-Type: application/json", "-H", "Accept: application/json, text/event-stream",
        "-H", $"Authorization: Bearer {token}", "--data", "@-", $"http://127.0.0.1:{port}/mcp" })
    {
        start.ArgumentList.Add(arg);
    }
    using var curl = System.Diagnostics.Process.Start(start)!;
    await curl.StandardInput.WriteAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = ++id, method = "tools/call", @params = new { name = tool, arguments = new { } } }));
    curl.StandardInput.Close();
    var answer = await curl.StandardOutput.ReadToEndAsync();
    await curl.WaitForExitAsync();
    return answer.Contains("\"result\"");
}

var init = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "smoke", version = "1" } };
Check("no token is refused (401)", (await Rpc("initialize", init, bearer: null)).Status == HttpStatusCode.Unauthorized);
Check("wrong token is refused (401)", (await Rpc("initialize", init, bearer: "nope")).Status == HttpStatusCode.Unauthorized);

Check("web page (Origin header) is refused (403)", (await Rpc("initialize", init, origin: "http://evil.example")).Status == HttpStatusCode.Forbidden);

var (status, initBody) = await Rpc("initialize", init);
Check("initialize succeeds", status == HttpStatusCode.OK && initBody?["result"]?["serverInfo"]?["name"]?.GetValue<string>() == "rdphub",
    initBody?.ToJsonString() ?? status.ToString());

var (_, tools) = await Rpc("tools/list", new { });
var names = tools?["result"]?["tools"]?.AsArray().Select(t => t?["name"]?.GetValue<string>()).ToArray() ?? Array.Empty<string?>();
Check($"tools/list returns the tools ({names.Length})", names.Contains("list_pcs") && names.Contains("run_powershell") && names.Contains("restart_pcs"),
    string.Join(", ", names));

var pcs = await Call("list_pcs", new { });
Check("list_pcs returns the demo PCs", !pcs.IsError && pcs.Text.Contains("web01.corp.contoso.com") && pcs.Text.Contains("\"online\": true"), pcs.Text);

var group = await Call("list_pcs", new { group = "Database" });
Check("list_pcs filters by group", !group.IsError && group.Text.Contains("sql01") && !group.Text.Contains("web01"), group.Text);

var unknown = await Call("run_powershell", new { pcs = new[] { "nope01" }, script = "hostname" });
Check("unknown PC gives a helpful error", unknown.IsError && unknown.Text.Contains("list_pcs"), unknown.Text);

host.Permissions = new AgentPermissions { RunPowerShell = AgentPermission.Off };
var off = await Call("run_powershell", new { pcs = new[] { "web01.corp.contoso.com" }, script = "hostname" });
Check("permission Off is refused with the reason", off.IsError && off.Text.Contains("don't allow agents") && host.Ran.Count == 0, off.Text);

host.Permissions = new AgentPermissions { RunPowerShell = AgentPermission.Ask };
host.Approve = false;
var denied = await Call("run_powershell", new { pcs = new[] { "web01.corp.contoso.com" }, script = "hostname" });
Check("Ask + deny is refused and nothing runs", denied.IsError && denied.Text.Contains("denied") && host.Ran.Count == 0, denied.Text);
Check("the approval prompt showed the script", host.LastDetails == "hostname", host.LastDetails ?? "(none)");
Check("the approval summary names the address, not just the name", host.LastSummary?.Contains("web01.corp.contoso.com") == true, host.LastSummary ?? "(none)");

host.Approve = true;
var approved = await Call("run_powershell", new { pcs = new[] { "web01.corp.contoso.com", "SQL01" }, script = "hostname" });
Check("Ask + approve runs on every PC", !approved.IsError && host.Ran.Count == 2 && approved.Text.Contains("WEB01-OUTPUT"), approved.Text);

host.Permissions = new AgentPermissions { RestartAndShutDown = AgentPermission.Allow };
var restart = await Call("restart_pcs", new { pcs = new[] { "SQL01" }, delaySeconds = 60, message = "Patching" });
Check("Allow runs without asking", !restart.IsError && host.Power.Single() == "sql01.corp.contoso.com:Restart:60" && restart.Text.Contains("accepted"), restart.Text);

var badDelay = await Call("restart_pcs", new { pcs = new[] { "SQL01" }, delaySeconds = 999999 });
Check("out-of-range delay is refused", badDelay.IsError && host.Power.Count == 1, badDelay.Text);

var add = await Call("add_pc", new { address = "bad host; calc" });
Check("add_pc refuses unsafe addresses", add.IsError, add.Text);

host.Permissions = new AgentPermissions { EditLibrary = AgentPermission.Allow };
var added = await Call("add_pc", new { address = "new01.corp.contoso.com" });
var listed = await Call("list_pcs", new { search = "new01" });
Check("add_pc marks the PC as added by an agent", !added.IsError && listed.Text.Contains("\"addedByAgent\": true")
    && host.Library.Connections.Single(c => c.Host == "new01.corp.contoso.com").Source == ConnectionSource.AddedByAgent, listed.Text);

host.Permissions = new AgentPermissions { ViewSessionScreens = AgentPermission.Ask, ControlSessions = AgentPermission.Ask };
host.Approve = true;
var (imageWidth, imageHeight) = AgentScreen.ImageSize(2560, 1440);
var (_, shotBody) = await Rpc("tools/call", new { name = "screenshot_session", arguments = new { pc = "WEB01" } });
var shotContent = shotBody?["result"]?["content"]?.AsArray();
var image = shotContent?.FirstOrDefault(c => c?["type"]?.GetValue<string>() == "image");
Check("screenshot_session returns a PNG scaled for the agent",
    image?["mimeType"]?.GetValue<string>() == "image/png" && imageWidth < 2560
    && shotContent![0]?["text"]?.GetValue<string>().Contains($"\"width\": {imageWidth}") == true,
    shotContent?[0]?.ToJsonString() ?? "(none)");

var click = await Call("click", new { pc = "WEB01", x = imageWidth / 2, y = imageHeight / 2 });
var (centerX, centerY) = AgentScreen.ToDesktop(imageWidth / 2, imageHeight / 2, 2560, 1440);
Check("click maps screenshot pixels to the desktop", !click.IsError && host.Session.Actions.LastOrDefault() == $"click Left x1 at {centerX},{centerY}"
    && Math.Abs(centerX - 1280) <= 2 && Math.Abs(centerY - 720) <= 2,
    string.Join(" | ", host.Session.Actions) + " " + click.Text);
Check("the control approval says what it allows", host.LastDetails?.Contains("keyboard and mouse") == true, host.LastDetails ?? "(none)");

var offImage = await Call("click", new { pc = "WEB01", x = 2000, y = 10 });
Check("a point outside the screenshot is refused", offImage.IsError && offImage.Text.Contains("outside"), offImage.Text);

var keys = await Call("press_keys", new { pc = "WEB01", keys = "ctrl+s" });
Check("press_keys sends the chord", !keys.IsError && host.Session.Actions.LastOrDefault() == "keys 17,83", keys.Text);
var badKeys = await Call("press_keys", new { pc = "WEB01", keys = "a+b" });
Check("press_keys refuses two plain keys", badKeys.IsError, badKeys.Text);

Check("the control prompt states the scope up front", host.LastSummary?.Contains("keyboard, mouse and screen") == true
    && host.LastSummary.Contains("10 minutes") && host.LastSummary.Contains("web01.corp.contoso.com"), host.LastSummary ?? "(none)");
var controlChars = await Call("type_text", new { pc = "WEB01", text = "ab" });
Check("type_text refuses control characters", controlChars.IsError && controlChars.Text.Contains("control characters"), controlChars.Text);
var badButton = await Call("click", new { pc = "WEB01", x = 1, y = 1, button = "thumb" });
Check("click refuses an unknown button", badButton.IsError && badButton.Text.Contains("mouse button"), badButton.Text);

var typed = await Call("type_text", new { pc = "WEB01", text = "Get-Date" });
Check("type_text types the text", !typed.IsError && host.Session.Actions.LastOrDefault() == "type Get-Date", typed.Text);

// Two agents on this PC share an address, so each is known by its program and process id as well.
var me = $"this PC, {System.Diagnostics.Process.GetCurrentProcess().ProcessName} ({Environment.ProcessId})";
Check("an agent on this PC is known by its program", host.LastUse == (me, SessionUse.Control), host.LastUse.ToString());
await Call("screenshot_session", new { pc = "WEB01" });
Check("a screenshot only counts as looking", host.LastUse == (me, SessionUse.Look), host.LastUse.ToString());
var otherProgram = await CallFromCurl("list_groups");
Check("another program on this PC is a different agent", otherProgram && host.LogLines.Last().StartsWith("this PC, curl ("), host.LogLines.Last());
host.UsedByAnother = host.Library.Connections[0];
var inUse = JsonNode.Parse((await Call("list_open_sessions", new { })).Text)!.AsArray();
Check("list_open_sessions says which sessions another agent is using",
    inUse[0]?["inUseByAnotherAgent"]?.GetValue<bool>() == true && inUse[1]?["inUseByAnotherAgent"] is null, inUse.ToJsonString());


var noSession = await Call("screenshot_session", new { pc = "SQL01" });
Check("a PC without an open session gives a helpful error", noSession.IsError && noSession.Text.Contains("open_session"), noSession.Text);

host.Permissions = new AgentPermissions { ControlSessions = AgentPermission.Off };
var controlOff = await Call("click", new { pc = "WEB01", x = 1, y = 1 });
Check("control Off is refused", controlOff.IsError && controlOff.Text.Contains("don't allow agents"), controlOff.Text);

host.Permissions = new AgentPermissions { RecordSessions = AgentPermission.Ask };
host.Approve = true;
var started = await Call("start_recording", new { pc = "WEB01" });
Check("start_recording asks, then records into the RDP Hub videos folder", !started.IsError && host.Session.IsRecording
    && (host.Session.RecordingFolder == RdpHub.Platform.RecordingFolders.Preferred || host.Session.RecordingFolder == RdpHub.Platform.RecordingFolders.Fallback) && host.LastSummary?.Contains("web01.corp.contoso.com") == true
    && host.LastDetails?.Contains("30 minutes") == true, started.Text);
var twice = await Call("start_recording", new { pc = "WEB01" });
Check("a second start_recording is refused", twice.IsError && twice.Text.Contains("already being recorded"), twice.Text);
host.Approve = false;
var stopped = await Call("stop_recording", new { pc = "WEB01" });
Check("stop_recording needs no approval and reports the file", !stopped.IsError && !host.Session.IsRecording
    && stopped.Text.Contains("RDP Hub - WEB01 - test.mp4") && stopped.Text.Contains("12.3"), stopped.Text);
var notRecording = await Call("stop_recording", new { pc = "WEB01" });
Check("stop_recording when nothing is recording explains", notRecording.IsError && notRecording.Text.Contains("isn't being recorded"), notRecording.Text);
host.Permissions = new AgentPermissions { RecordSessions = AgentPermission.Off };
var recordOff = await Call("start_recording", new { pc = "WEB01" });
Check("record Off is refused", recordOff.IsError && recordOff.Text.Contains("don't allow agents") && !host.Session.IsRecording, recordOff.Text);

host.Permissions = new AgentPermissions { RunPowerShell = AgentPermission.Ask, RestartAndShutDown = AgentPermission.Ask, EditLibrary = AgentPermission.Allow };
host.Approve = true;
await Call("run_powershell", new { pcs = new[] { "WEB01" }, script = "# list disks\rStop-Service W3SVC" });
Check("a lone carriage return is approved and run as the line break it is", host.LastDetails == "# list disks\nStop-Service W3SVC"
    && host.LastScript == host.LastDetails, $"{host.LastDetails} / {host.LastScript}");
Check("the log says what came of a script", host.LogLines.Any(l => l.Contains("result Run PowerShell | WEB01 (web01.corp.contoso.com): Succeeded")),
    string.Join(" | ", host.LogLines.TakeLast(2)));

var many = Enumerable.Range(1, 9).Select(i => $"lab{i}.corp.contoso.com").ToArray();
foreach (var address in many) await Call("add_pc", new { address });
await Call("restart_pcs", new { pcs = many, force = true });
Check("the prompt is given every PC, not just those the summary names", host.LastTargets.Select(t => t.Host).SequenceEqual(many), host.LastTargets.Count.ToString());
Check("closing apps comes before the PC names", host.LastSummary?.StartsWith("Restart now, closing apps with unsaved work: 9 PCs (") == true, host.LastSummary ?? "(none)");
Check("the log says what came of a restart on each PC", many.All(m => host.LogLines.Any(l => l.Contains("result Restart | " + m))), "");
var longName = await Call("add_pc", new { address = "x01.corp.contoso.com", name = new string('x', 101) });
Check("add_pc refuses a name long enough to hide the address", longName.IsError && longName.Text.Contains("too long"), longName.Text);

var trickName = await Call("add_pc", new { address = "x02.corp.contoso.com", name = "Lab\n\n\nprinter" });
Check("add_pc refuses a name with line breaks", trickName.IsError && trickName.Text.Contains("line breaks"), trickName.Text);

// The real approval window: whatever the text, the script and the buttons have to be in view together.
var wide = new string('W', 300);
var worst = new[] { wide, wide, wide };
foreach (var (name, summary, targets, details, warnings) in new (string, string, string?, string?, string[])[]
{
    ("a command after 150 spaces", "Run PowerShell on WEB01", null, "Get-Date" + new string(' ', 150) + ";Stop-Computer", Array.Empty<string>()),
    ("a command after 150 tabs", "Run PowerShell on WEB01", null, "Get-Date" + new string('\t', 150) + ";Stop-Computer", Array.Empty<string>()),
    ("a command just past the edge", "Run PowerShell on WEB01", null, new string('x', 66) + "         ;Stop-Computer", Array.Empty<string>()),
    ("an ordinary request", "Run PowerShell on WEB01", null, "hostname", Array.Empty<string>()),
    ("a long summary, a PC list and warnings", wide, string.Join("\n", many), "hostname", worst),
    ("warnings full of line breaks", "Run PowerShell on Lab", null, "hostname", new[] { "Lab" + new string('\n', 90) + "x" }),
    ("no text to show", wide, null, null, worst),
})
{
    var problem = "";
    var ui = new Thread(() =>
    {
        using var dialog = new RdpHub.UI.AgentApprovalDialog("127.0.0.1", "Run any PowerShell it writes", summary, targets, details, "1 line", warnings)
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), Opacity = 0,
        };
        dialog.Show();
        var area = Screen.FromControl(dialog).WorkingArea;
        if (!area.Contains(new Rectangle(area.Left, dialog.Top, 1, dialog.Height))) problem = $"window {dialog.Bounds} is off the screen {area}";
        var buttons = dialog.Controls.OfType<FlowLayoutPanel>().Single();
        if (buttons.Bottom > dialog.ClientSize.Height) problem = "the buttons are cut off";
        var box = dialog.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<TextBox>()).FirstOrDefault(b => b.Text == details);
        if (details is not null && (box is null || box.Height < 90 || box.Parent!.Bottom > buttons.Top)) problem = $"the script box is {box?.Height} high";
        if (box is not null && details is not null)
        {
            var past = Enumerable.Range(0, details.Length).Where(i => !char.IsWhiteSpace(details[i])).Any(i => box.GetPositionFromCharIndex(i).X >= box.ClientSize.Width);
            if (past) problem = "text runs past the right edge";
        }
        var header = dialog.Controls.OfType<Panel>().Single(p => p.AutoScroll && p is not FlowLayoutPanel);
        var labels = header.Controls.OfType<Label>().ToArray();
        var lastWarning = labels.Where(l => l.Text.StartsWith("⚠")).Select(l => l.Top).DefaultIfEmpty(0).Max();
        if (lastWarning > labels.Single(l => l.Text == summary).Top) problem = "a warning comes after the summary";
        dialog.Close();
    });
    ui.SetApartmentState(ApartmentState.STA);
    ui.Start();
    ui.Join();
    Check($"approval window fits: {name}", problem.Length == 0, problem);
}

Check("requests were logged", host.LogLines.Count >= 6, host.LogLines.Count.ToString());

// The real encoder: two seconds of a moving square should make a playable MP4 (an "ftyp" box, then data).
var videoPath = Path.Combine(Path.GetTempPath(), $"rdphub-smoke-{Guid.NewGuid():N}.mp4");
var videoError = "";
try
{
    var task = Task.Run(() =>
    {
        using var writer = new RdpHub.Platform.Mp4Writer(videoPath, new Size(640, 360));
        using var frame = new Bitmap(640, 360, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
        for (var i = 0; i < 30; i++)
        {
            using (var g = Graphics.FromImage(frame))
            {
                g.Clear(Color.SteelBlue);
                g.FillRectangle(Brushes.White, 20 * i, 150, 60, 60);
            }
            writer.Write(frame, TimeSpan.FromSeconds(i / 15.0), TimeSpan.FromSeconds(1 / 15.0));
        }
    });
    task.Wait(TimeSpan.FromSeconds(60));
}
catch (Exception ex)
{
    videoError = ex.GetBaseException().Message;
}
var header = File.Exists(videoPath) ? File.ReadAllBytes(videoPath).Skip(4).Take(4).ToArray() : Array.Empty<byte>();
var videoBytes = File.Exists(videoPath) ? new FileInfo(videoPath).Length : 0;
Check("Mp4Writer encodes a real MP4", videoError.Length == 0 && Encoding.ASCII.GetString(header) == "ftyp" && videoBytes > 1000,
    videoError.Length > 0 ? videoError : $"{videoBytes} bytes, header {Encoding.ASCII.GetString(header)}");
if (File.Exists(videoPath)) File.Delete(videoPath);

await server.StopAsync();
Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures == 0 ? 0 : 1;

internal sealed class FakeHost : IAgentHost
{
    private readonly Group _web = Group.Create("Web Servers");
    private readonly Group _db = Group.Create("Database");

    public FakeHost()
    {
        Library = HubData.Empty.WithGroup(_web).WithGroup(_db)
            .WithConnection(new Connection { DisplayName = "WEB01", Host = "web01.corp.contoso.com", GroupId = _web.Id })
            .WithConnection(new Connection { DisplayName = "SQL01", Host = "sql01.corp.contoso.com", GroupId = _db.Id });
        Status = Library.Connections.ToDictionary(c => c.Id, _ => new Reachability(true, 3, DateTimeOffset.UtcNow));
    }

    public HubData Library { get; private set; }
    public IReadOnlyDictionary<Guid, Reachability> Status { get; }
    public IReadOnlyList<CommandSnippet> Scripts { get; } = Array.Empty<CommandSnippet>();
    public IReadOnlyList<Connection> OpenSessions => Library.Connections.Take(2).ToArray();

    public AgentPermissions Permissions { get; set; } = new();
    public bool Approve { get; set; }
    public string? LastDetails { get; private set; }
    public string? LastSummary { get; private set; }
    public string? LastScript { get; private set; }
    public IReadOnlyList<Connection> LastTargets { get; private set; } = Array.Empty<Connection>();
    public List<string> Ran { get; } = new();
    public List<string> Power { get; } = new();
    public List<string> LogLines { get; } = new();

    public Task AuthorizeAsync(AgentCapability capability, string client, string summary, string? details, IReadOnlyList<Connection> targets, CancellationToken cancellationToken)
    {
        Log(client, capability.ToString(), summary);
        switch (Permissions.For(capability))
        {
            case AgentPermission.Off:
                throw new McpException($"RDP Hub's settings don't allow agents to {AgentPermissions.Describe(capability).ToLowerInvariant()}.");
            case AgentPermission.Ask:
                LastDetails = details;
                LastSummary = summary;
                LastTargets = targets;
                if (!Approve) throw new McpException("The user denied this request in RDP Hub.");
                break;
        }
        return Task.CompletedTask;
    }

    public Task<CommandResult> RunPowerShellAsync(Connection pc, string script, CancellationToken cancellationToken)
    {
        lock (Ran) Ran.Add(pc.Host);
        LastScript = script;
        return Task.FromResult(new CommandResult(CommandOutcome.Succeeded, pc.Title + "-OUTPUT", TimeSpan.FromSeconds(1)));
    }

    public Task<IReadOnlyList<RemoteSession>> ListSessionsAsync(Connection pc) =>
        Task.FromResult<IReadOnlyList<RemoteSession>>(new[] { new RemoteSession(2, "admin.user", "CONTOSO", "RDP-Tcp#0", SessionConnectState.Active, "MYPC") });

    public Task PowerAsync(Connection pc, PowerAction action) { Power.Add($"{pc.Host}:{action.Kind}:{action.DelaySeconds}"); return Task.CompletedTask; }
    public Task<bool> AbortPowerAsync(Connection pc) => Task.FromResult(true);
    public Task SignOutAsync(Connection pc, RemoteSession session) => Task.CompletedTask;
    public Task SendMessageAsync(Connection pc, RemoteSession session, string message) => Task.CompletedTask;
    public Task<string> WakeAsync(IReadOnlyList<Connection> pcs) => Task.FromResult("woken");
    public Task<string> OpenSessionAsync(Connection pc) => Task.FromResult("opened");
    public FakeSession Session { get; } = new();
    public (string Client, SessionUse Use) LastUse { get; private set; }
    public Connection? UsedByAnother { get; set; }
    public bool IsUsedByAnotherAgent(Connection pc, string client) => pc == UsedByAnother;
    public async Task<T> DriveSessionAsync<T>(Connection pc, string client, SessionUse use, Func<ISessionDriver, Task<T>> action,
        CancellationToken cancellationToken)
    {
        LastUse = (client, use);
        if (pc.Host != "web01.corp.contoso.com") throw new McpException($"There's no signed-in session to {pc.Title} open in RDP Hub. Use open_session.");
        try
        {
            return await action(Session);
        }
        catch (Exception ex) when (ex is not (McpException or OperationCanceledException)) // As the real host does.
        {
            throw new McpException(ex.Message, ex);
        }
    }
    public Task<HubData> UpdateLibraryAsync(Func<HubData, HubData> change) { Library = change(Library); return Task.FromResult(Library); }
    public void Log(string client, string tool, string detail) { lock (LogLines) LogLines.Add($"{client} {tool} {detail}"); }
}

/// <summary>A 2560×1440 session that records what it's asked to do.</summary>
internal sealed class FakeSession : ISessionDriver
{
    public List<string> Actions { get; } = new();
    public Size DesktopSize { get; } = new(2560, 1440);
    private readonly HashSet<string> _pictured = new();
    public Size? PicturedSize(string agent) => _pictured.Contains(agent) ? DesktopSize : null;

    public SessionScreenshot Screenshot(string agent)
    {
        var (w, h) = AgentScreen.ImageSize(DesktopSize.Width, DesktopSize.Height);
        using var bitmap = new Bitmap(w, h);
        using var stream = new MemoryStream();
        bitmap.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        _pictured.Add(agent);
        return new SessionScreenshot(stream.ToArray(), new Size(w, h), DesktopSize);
    }

    public Task MoveMouseAsync(Point to, CancellationToken ct) => Record($"move {to.X},{to.Y}");
    public Task ClickAsync(Point at, RdpHub.Platform.MouseButton button, int clicks, CancellationToken ct) => Record($"click {button} x{clicks} at {at.X},{at.Y}");
    public Task DragAsync(Point from, Point to, CancellationToken ct) => Record($"drag {from.X},{from.Y} {to.X},{to.Y}");
    public Task ScrollAsync(Point at, int notches, CancellationToken ct) => Record($"scroll {notches} at {at.X},{at.Y}");
    public Task TypeAsync(string text, CancellationToken ct) => Record($"type {text}");
    public Task PressAsync(RdpHub.Core.Input.KeyChord chord, CancellationToken ct) => Record($"keys {string.Join(",", chord.VirtualKeys)}");
    public bool IsRecording { get; private set; }
    public string? RecordingFolder { get; private set; }

    public async Task<string> StartRecordingAsync(string folder)
    {
        if (IsRecording) throw new InvalidOperationException("The session to WEB01 is already being recorded.");
        IsRecording = true;
        RecordingFolder = folder;
        await Record("start recording");
        return Path.Combine(folder, "RDP Hub - WEB01 - test.mp4");
    }

    public Task<RdpHub.Core.Recording.RecordingResult> StopRecordingAsync(string reason)
    {
        IsRecording = false;
        Record($"stop recording ({reason})");
        return Task.FromResult(new RdpHub.Core.Recording.RecordingResult(Path.Combine(RecordingFolder!, "RDP Hub - WEB01 - test.mp4"),
            TimeSpan.FromSeconds(12.3), 2_500_000, reason));
    }

    private Task Record(string action)
    {
        lock (Actions) Actions.Add(action);
        return Task.CompletedTask;
    }
}
