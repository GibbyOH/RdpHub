using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using ModelContextProtocol;
using RdpHub.Agent;
using RdpHub.Core.Input;
using RdpHub.Core.Models;
using RdpHub.Core.Storage;
using RdpHub.Platform;
using RdpHub.Sessions;

namespace RdpHub.BackgroundSessionTest;

/// <summary>
/// Opens RDP Hub's real window with two real RDP sessions to small servers inside this program, and checks that agents
/// can work in one while the user stays in the other. Never touches the user's RDP Hub data or any other PC.
/// </summary>
internal static class Program
{
    private const string Agent1 = "agent one";
    private const string Agent2 = "agent two";
    private const string GoneAgent = "this PC, ended (999999)"; // No such process.
    private const int UserColor = 0x204080;
    private const int AgentColor = 0xC06020;
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(15);
    private static int _failures;
    private static bool _wasActive;

    [STAThread]
    private static int Main()
    {
        ApplicationConfiguration.Initialize();
        var work = Path.Combine(Path.GetTempPath(), "rdphub-background-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        using var userServer = new TinyRdpServer();
        using var agentServer = new TinyRdpServer();
        var userPc = new Connection { DisplayName = "USER", Host = "127.0.0.1", Port = userServer.Port, SignInAtPc = true };
        var agentPc = new Connection { DisplayName = "AGENT", Host = "127.0.0.1", Port = agentServer.Port, SignInAtPc = true };
        using var lateServer = new TinyRdpServer();
        using var silentServer = new TcpListener(IPAddress.Loopback, 0); // Accepts, then says nothing: a session that stays connecting.
        silentServer.Start();
        var latePc = new Connection { DisplayName = "LATE", Host = "127.0.0.1", Port = lateServer.Port, SignInAtPc = true };
        var silentPc = new Connection { DisplayName = "SILENT", Host = "127.0.0.1", Port = ((IPEndPoint)silentServer.LocalEndpoint).Port, SignInAtPc = true };
        var data = new[] { userPc, agentPc, latePc, silentPc }.Aggregate(HubData.Empty, (d, c) => d.WithConnection(c));
        var library = new JsonFileStore<HubData>(Path.Combine(work, "library.json"), () => HubData.Empty);
        library.Save(data); // Exists, so the app doesn't run its first-start import.
        var settings = new AppSettings { ScanOnStartup = false, StatusRefreshSeconds = 3600 };
        var main = new MainForm(library, new JsonFileStore<AppSettings>(Path.Combine(work, "settings.json"), () => new AppSettings()), data, settings)
        {
            StartPosition = FormStartPosition.Manual, Location = new Point(60, 60), Size = new Size(1000, 700),
        };
        main.Shown += async (_, _) =>
        {
            try
            {
                await Run(main, userPc, agentPc, userServer, agentServer, work);
                await Minimized(main, userPc, agentPc, latePc, silentPc, lateServer, work);
            }
            catch (Exception ex)
            {
                Check("the test ran to the end", false, ex.ToString());
            }
            // As if the user had already answered "Disconnect all" to the question about open sessions.
            typeof(MainForm).GetField("_quitConfirmed", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, true);
            await Drive(main, agentPc, Agent1, d => Task.FromResult(d.DesktopSize), SessionUse.Look); // One session is off screen as it closes.
            main.Close();
        };
        using var prompts = new PromptClicker();
        Application.Run(main);
        main.Dispose();
        Console.WriteLine($"      RDP Hub was the active window: {_wasActive}");
        Check("closing RDP Hub leaves no window behind", Application.OpenForms.Count == 0, $"{Application.OpenForms.Count} left");
        try { Directory.Delete(work, recursive: true); } catch (IOException) { }
        Console.WriteLine(_failures == 0 ? "ALL PASSED" : $"{_failures} FAILED");
        return _failures == 0 ? 0 : 1;
    }

    private static async Task Run(MainForm main, Connection userPc, Connection agentPc, TinyRdpServer userServer, TinyRdpServer agentServer, string work)
    {
        IAgentHost host = main;
        Invoke(main, "ConnectTo", userPc, false, false);
        await Until("the user's session signs in", () => View(main, userPc)?.State == SessionState.Connected && userServer.IsActive, userServer);
        var userView = View(main, userPc)!;
        await Task.Delay(1000);
        // No focus at all means another program is in front, for example because someone is using this PC during the test.
        bool UserHasKeyboard() => GetFocus() == IntPtr.Zero || IsChild(userView.Handle, GetFocus());
        var wasForeground = GetForegroundWindow() == main.Handle;
        void Undisturbed(string when)
        {
            var isForeground = GetForegroundWindow() == main.Handle;
            Check($"the user's tab and keyboard are untouched {when}",
                Active(main) == userView && userView.Visible && !userView.IsInBackground && UserHasKeyboard() && (wasForeground || !isForeground),
                $"focus is on {Control.FromChildHandle(GetFocus())}, in front {wasForeground} -> {isForeground}");
            wasForeground = isForeground;
        }
        _wasActive = GetFocus() != IntPtr.Zero;
        Undisturbed("to begin with");

        await Off(() => host.OpenSessionAsync(agentPc));
        await Until("a session an agent opens signs in", () => View(main, agentPc)?.State == SessionState.Connected && agentServer.IsActive, agentServer);
        var agentView = View(main, agentPc)!;
        await Task.Delay(1000);
        Undisturbed("while an agent opens a session");

        userServer.Paint(UserColor);
        agentServer.Paint(AgentColor);
        await Task.Delay(500);
        userServer.TakeInput();
        agentServer.TakeInput();
        CheckColor("the agent's screenshot shows its own session", await Color(host, agentPc, Agent1), AgentColor);
        Undisturbed("after a screenshot");

        var at = new Point(200, 150);
        await Drive(host, agentPc, Agent1, d => d.ClickAsync(at, MouseButton.Left, 2, default));
        await Drive(host, agentPc, Agent1, d => d.ScrollAsync(at, 2, default));
        await Task.Delay(300);
        var mouse = agentServer.TakeInput();
        Check("a double-click arrives as two clicks in the right place", mouse.Count(i => i == "down1 200,150") == 2 && mouse.Count(i => i == "up1 200,150") == 2, string.Join(' ', mouse));
        Check("scrolling arrives", mouse.Any(i => i.StartsWith("wheel")), string.Join(' ', mouse));
        Undisturbed("after mouse input");

        await Drive(host, agentPc, Agent1, d => d.PressAsync(KeyChord.Parse("ctrl+shift+esc"), default));
        await Drive(host, agentPc, Agent1, d => d.TypeAsync(Letters, default));
        await Task.Delay(300);
        var keys = agentServer.TakeInput();
        Check("a key combination arrives whole", Contains(keys, "+1D", "+2A", "+01", "-01", "-2A", "-1D"), string.Join(' ', keys));
        Check("typed text arrives complete and in order", Presses(keys).EndsWith(LetterCodes), Presses(keys));
        // The real mouse may pass over this window while the test runs; an agent's input has other positions, clicks or keys.
        var stray = userServer.TakeInput();
        Check("none of it reached the user's session", stray.All(i => i.StartsWith("move ") && i != "move 200,150"), string.Join(' ', stray));
        if (stray.Length > 0) Console.WriteLine($"      the user's session saw: {string.Join(' ', stray.Take(12))}");
        Undisturbed("after typing");

        await TwoAgents(host, userPc, agentPc, work);

        Invoke(main, "ToggleSidebar");
        Check("no picture is taken while the session list covers the session", (await Refusal(() => Color(host, userPc, Agent1))).Contains("session list") && Picture(userView) == -1);
        Invoke(main, "HideSidebar");
        CheckColor("and it works again once that's closed", await Color(host, userPc, Agent1), UserColor);

        var folder = Path.Combine(work, "video");
        await Drive(host, agentPc, Agent1, d => d.StartRecordingAsync(folder), SessionUse.Record);
        await Task.Delay(1000);
        Check("a background session can be recorded", Picture(agentView) == AgentColor);
        var tabs = Field<SessionTabStrip>(main, "_tabStrip");
        Check("its tab says it's being recorded", tabs.TitleOf(agentView) == "● AGENT", tabs.TitleOf(agentView) ?? "");
        var video = await Drive(host, agentPc, Agent1, d => d.StopRecordingAsync("test"), SessionUse.StopRecording);
        await Task.Delay(200);
        Check("the recording is saved and the mark goes", video.Bytes > 0 && File.Exists(video.Path) && tabs.TitleOf(agentView) == "AGENT");

        agentServer.TakeInput();
        Invoke(main, "ShowTab", agentView);
        await Task.Delay(700);
        Check("showing the agent's tab brings it back with the keyboard", !agentView.IsInBackground && agentView.Visible
            && (GetFocus() == IntPtr.Zero || IsChild(agentView.Handle, GetFocus())));
        Check("it still draws there", Picture(agentView) == AgentColor);
        var typing = Drive(host, agentPc, Agent1, d => d.TypeAsync(string.Concat(Enumerable.Repeat(Letters, 12)), default));
        await Task.Delay(300);
        Check("(the agent is still typing)", !typing.IsCompleted);
        Invoke(main, "ShowTab", userView);
        await typing;
        await Task.Delay(300);
        var across = Presses(agentServer.TakeInput());
        Check("typing survives the user switching tabs in the middle", across.EndsWith(string.Concat(Enumerable.Repeat(LetterCodes, 12))), across);
        wasForeground = GetForegroundWindow() == main.Handle; // The user switched tabs, so RDP Hub may be in front now.
        Undisturbed("after switching back");

        main.WindowState = FormWindowState.Minimized;
        await Task.Delay(500);
        CheckColor("the agent can work while RDP Hub is minimized", await Color(host, agentPc, Agent1), AgentColor);
        CheckColor("so can one in the tab that was in front", await Color(host, userPc, Agent2), UserColor);
        Check("and RDP Hub stays minimized", main.WindowState == FormWindowState.Minimized);
        main.WindowState = FormWindowState.Normal;
        await Task.Delay(1200);
        Check("restoring it brings the user's tab back", Active(main) == userView && userView.Visible && !userView.IsInBackground && Picture(userView) == UserColor);
    }

    private static async Task TwoAgents(IAgentHost host, Connection userPc, Connection agentPc, string work)
    {
        var refused = await Refusal(() => Drive(host, agentPc, Agent2, d => d.TypeAsync("x", default)));
        Check("a second agent can't control the same session", refused.Contains("Another agent is working"), refused);
        Check("nor record it", (await Refusal(() => Drive(host, agentPc, Agent2, d => d.StartRecordingAsync(work), SessionUse.Record))).Contains("Another agent is working"));
        Check("one agent's screenshot doesn't count as another's", await Drive(host, agentPc, Agent2, d => Task.FromResult(d.PicturedSize(Agent2) is null && d.PicturedSize(Agent1) is not null), SessionUse.Look));
        Check("it can still look", await Color(host, agentPc, Agent2) == AgentColor);
        Check("it can see the session is taken", await Off(() => Task.FromResult(host.IsUsedByAnotherAgent(agentPc, Agent2) && !host.IsUsedByAnotherAgent(agentPc, Agent1))));
        await Refusal(() => Drive(host, userPc, Agent1, d => d.StopRecordingAsync("test"), SessionUse.StopRecording));
        Check("a failed stop_recording doesn't take a session", await Off(() => Task.FromResult(!host.IsUsedByAnotherAgent(userPc, Agent2))));

        await Drive(host, userPc, GoneAgent, d => d.MoveMouseAsync(new Point(9, 9), default));
        Check("an agent that has quit doesn't hold a session", await Off(() => Task.FromResult(!host.IsUsedByAnotherAgent(userPc, Agent2))));
        Check("but the next one has to look first", (await Refusal(() => Drive(host, userPc, Agent2, d => d.TypeAsync("x", default)))).Contains("Take a new screenshot"));
        await Color(host, userPc, Agent2);
        var both = Task.WhenAll(Drive(host, agentPc, Agent1, d => d.MoveMouseAsync(new Point(5, 5), default)),
            Drive(host, userPc, Agent2, d => d.MoveMouseAsync(new Point(6, 6), default)));
        await both;
        Check("two agents can work in different sessions at once", both.IsCompletedSuccessfully);
    }

    private static async Task Minimized(MainForm main, Connection userPc, Connection agentPc, Connection latePc, Connection silentPc, TinyRdpServer lateServer, string work)
    {
        IAgentHost host = main;
        var (userView, agentView) = (View(main, userPc)!, View(main, agentPc)!);
        main.WindowState = FormWindowState.Minimized;
        await Task.Delay(500);
        await Color(host, userPc, Agent2); // Moves the user's session off screen.
        await Off(() => host.OpenSessionAsync(latePc));
        await Until("an agent can open a session while RDP Hub is minimized", () => View(main, latePc)?.State == SessionState.Connected && lateServer.IsActive, lateServer);
        Check("at the size sessions have in the window", Math.Abs(lateServer.Width - userView.Width) < 8, $"{lateServer.Width}, not {userView.Width}");
        await Off(() => host.OpenSessionAsync(silentPc));
        main.WindowState = FormWindowState.Normal;
        await Task.Delay(1200);
        Check("the other session is still connecting", View(main, silentPc)?.State == SessionState.Connecting);
        CheckColor("and doesn't cover the user's tab", Picture(userView), UserColor);
        Invoke(main, "RemoveSession", View(main, silentPc)!);

        await Drive(host, agentPc, Agent1, d => d.StartRecordingAsync(Path.Combine(work, "video2")), SessionUse.Record);
        main.WindowState = FormWindowState.Minimized;
        await Task.Delay(500);
        Invoke(main, "RemoveSession", View(main, latePc)!);
        Invoke(main, "RemoveSession", userView);
        Check("closing the front tab while minimized makes the recorded one the front tab", Active(main) == agentView);
        CheckColor("and it keeps recording", Picture(agentView), AgentColor);
        main.WindowState = FormWindowState.Normal;
        await Task.Delay(1200);
        Check("restoring shows it", !agentView.IsInBackground && agentView.Visible && Picture(agentView) == AgentColor);
        await Drive(host, agentPc, Agent1, d => d.StopRecordingAsync("test"), SessionUse.StopRecording);
        Invoke(main, "ShowTab", typeof(MainForm).GetField("HomeKey", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!);
    }

    private static async Task<string> Refusal(Func<Task> call)
    {
        try
        {
            await call();
            return "";
        }
        catch (McpException ex)
        {
            return ex.Message;
        }
    }

    private const string Letters = "thequickbrownfox";
    private const string LetterCodes = "14 23 12 10 16 17 2E 25 30 13 18 11 31 21 18 2D ";

    private static string Presses(IEnumerable<string> input) =>
        string.Concat(input.Where(i => i.StartsWith('+')).Select(i => i[1..] + " "));

    private static bool Contains(string[] input, params string[] run) =>
        Enumerable.Range(0, Math.Max(0, input.Length - run.Length + 1)).Any(i => input.Skip(i).Take(run.Length).SequenceEqual(run));

    private static async Task<int> Color(IAgentHost host, Connection pc, string agent)
    {
        var shot = await Drive(host, pc, agent, d => Task.FromResult(d.Screenshot(agent)), SessionUse.Look);
        using var image = new Bitmap(new MemoryStream(shot.Png));
        return image.GetPixel(image.Width / 2, image.Height / 2).ToArgb() & 0xFFFFFF;
    }

    /// <summary>What a recording would picture now; -1 when nothing.</summary>
    private static int Picture(SessionView view)
    {
        using var image = (Bitmap?)typeof(SessionView).GetMethod("CaptureForRecording", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(view, null);
        return image is null ? -1 : image.GetPixel(image.Width / 2, image.Height / 2).ToArgb() & 0xFFFFFF;
    }

    private static Task<T> Drive<T>(IAgentHost host, Connection pc, string agent, Func<ISessionDriver, Task<T>> action, SessionUse use = SessionUse.Control) =>
        Off(() => host.DriveSessionAsync(pc, agent, use, action, CancellationToken.None));

    private static Task Drive(IAgentHost host, Connection pc, string agent, Func<ISessionDriver, Task> action) =>
        Drive(host, pc, agent, async d => { await action(d); return true; });

    /// <summary>Calls the host as the agent server does, from another thread.</summary>
    private static Task<T> Off<T>(Func<Task<T>> call) => Task.Run(call);

    private static SessionView? View(MainForm main, Connection pc) => Field<List<SessionView>>(main, "_sessions").FirstOrDefault(s => s.Connection.Id == pc.Id);

    private static object Active(MainForm main) => Field<object>(main, "_activeKey");

    private static T Field<T>(MainForm main, string name) =>
        (T)typeof(MainForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(main)!;

    private static void Invoke(MainForm main, string method, params object[] args) =>
        typeof(MainForm).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, args);

    private static async Task Until(string what, Func<bool> done, TinyRdpServer server)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done() && clock.Elapsed < Patience)
        {
            await Task.Delay(100);
        }
        Check(what, done(), string.Join(" | ", server.Notes));
        if (!done()) throw new TimeoutException(what);
    }

    private static void CheckColor(string name, int seen, int expected) => Check(name, seen == expected, $"{seen:X6}, not {expected:X6}");

    private static void Check(string name, bool ok, string detail = "")
    {
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {name}{(ok || detail.Length == 0 ? "" : "  -> " + detail)}");
        if (!ok) _failures++;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool IsChild(IntPtr parent, IntPtr window);
}
