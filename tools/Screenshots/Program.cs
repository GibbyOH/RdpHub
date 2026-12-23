using System.Drawing.Imaging;
using System.Reflection;
using System.Runtime.InteropServices;
using RdpHub;
using RdpHub.Core.Models;
using RdpHub.Core.Networking;
using RdpHub.Core.Storage;
using RdpHub.UI;
using RdpHub.UI.Fluent;

namespace RdpHub.Screenshots;

/// <summary>
/// Opens RDP Hub's real windows filled with demo data (contoso.com names, never the user's library), captures each
/// window as it is drawn on screen, and saves PNGs. Nothing is read from or written to the user's RDP Hub data.
/// </summary>
internal static class Program
{
    private static string _outDir = "";

    [STAThread]
    private static void Main(string[] args)
    {
        _outDir = Path.GetFullPath(args.Length > 0 ? args[0] : "screenshots");
        Directory.CreateDirectory(_outDir);
        ApplicationConfiguration.Initialize();

        var work = Path.Combine(Path.GetTempPath(), "rdphub-screenshots-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        var data = Demo.Library();
        var libraryStore = new JsonFileStore<HubData>(Path.Combine(work, "library.json"), () => HubData.Empty);
        var settingsStore = new JsonFileStore<AppSettings>(Path.Combine(work, "settings.json"), () => new AppSettings());
        libraryStore.Save(data); // Exists, so the app doesn't run its first-start import.
        var settings = new AppSettings
        {
            Theme = ThemeMode.Dark,
            ScanOnStartup = false,
            StatusRefreshSeconds = 3600, // One real check at start (the demo hosts don't exist), then quiet.
            CommandSnippets = Demo.Snippets,
        };
        settingsStore.Save(settings);

        var main = new MainForm(libraryStore, settingsStore, data, settings)
        {
            StartPosition = FormStartPosition.Manual,
            Location = new Point(40, 40),
            Size = new Size(1360, 820),
        };
        main.Shown += async (_, _) =>
        {
            try
            {
                await Capture(main, data);
            }
            finally
            {
                main.Close();
                try { Directory.Delete(work, recursive: true); } catch (IOException) { }
            }
        };
        Application.Run(main);
    }

    private static async Task Capture(MainForm main, HubData data)
    {
        // Let the start-up status check finish, then show the demo PCs as online.
        await Task.Delay(2500);
        Seed(main, Demo.Status(data));
        await Settle();
        Save(main, "home-tiles-dark.png");

        Invoke(main, "SetViewMode", LibraryViewMode.Details);
        await Settle();
        Save(main, "home-details-dark.png");

        ThemeManager.SetMode(ThemeMode.Light);
        ThemeManager.ApplyWindowChrome(main);
        Invoke(main, "SetViewMode", LibraryViewMode.Tiles);
        await Settle();
        Save(main, "home-tiles-light.png");
        ThemeManager.SetMode(ThemeMode.Dark);
        ThemeManager.ApplyWindowChrome(main);
        await Settle();

        await Window(new ScriptLibraryWindow(() => Demo.Snippets, _ => { }, _ => { }), "script-library.png");

        var iis = data.Connections.First(c => c.DisplayName == "Web 01");
        await Window(new ConnectionEditorDialog(iis, data.Groups, isNew: false, new[] { "hvhost-01.corp.contoso.com", "hvhost-02.corp.contoso.com" },
            data.CredentialProfiles),
            "edit-pc.png");

        await Window(new PcPickerDialog(data.Connections, data.Groups, data.Connections.Where(c => c.Host.StartsWith("web", StringComparison.Ordinal)).Select(c => c.Id)),
            "pick-pcs.png");

        await Window(new NewBackupPasswordDialog(), "backup-password.png");

        await Window(new AgentSettingsDialog(new AppSettings { AgentServerEnabled = true }, Path.Combine(Path.GetTempPath(), "none.txt")), "agent-access.png");

        await Window(new AgentApprovalDialog("127.0.0.1", "Run any PowerShell it writes", "Run PowerShell on Web 01 (web01.corp.contoso.com), Web 02 (web02.corp.contoso.com)",
            "web01.corp.contoso.com (Web 01)\nweb02.corp.contoso.com (Web 02)",
            "Get-Service W3SVC, WAS | Select-Object Name, Status\nRestart-Service W3SVC -Force", "2 lines, 79 characters", Array.Empty<string>()), "agent-approval.png");

        var lab = string.Join("\n", Enumerable.Range(1, 12).Select(i => $"lab{i:00}.corp.contoso.com (Lab {i:00})"));
        await Window(new AgentApprovalDialog("127.0.0.1", "Restart and shut down PCs", "Restart now, closing apps with unsaved work: 12 PCs (Lab 01 (lab01.corp.contoso.com), …)",
            lab, null, null, Array.Empty<string>()), "agent-approval-many.png");

        await Window(new AgentApprovalDialog("127.0.0.1", "Run any PowerShell it writes", "Run PowerShell on 12 PCs (Lab 01 (lab01.corp.contoso.com), …)",
            lab, string.Join("\n", Enumerable.Range(1, 40).Select(i => $"Write-Output 'line {i}'")), "40 lines, 911 characters",
            Array.Empty<string>()), "agent-approval-script.png");
    }

    /// <summary>Shows a window next to the main one, captures it and closes it.</summary>
    private static async Task Window(Form form, string file)
    {
        form.StartPosition = FormStartPosition.Manual;
        form.Location = new Point(120, 90);
        form.Show();
        await Settle();
        Save(form, file);
        form.Close();
        form.Dispose();
    }

    private static async Task Settle()
    {
        await Task.Delay(700);
        Application.DoEvents();
    }

    private static void Seed(MainForm main, IReadOnlyDictionary<Guid, Reachability> status)
    {
        typeof(MainForm).GetField("_status", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(main, status);
        Invoke(main, "RefreshGroups");
        Invoke(main, "RefreshConnections");
    }

    private static void Invoke(MainForm main, string method, params object[] args) =>
        typeof(MainForm).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(main, args);

    /// <summary>Text fields select their contents when a window opens; clear that so screenshots show plain text.</summary>
    private static void ClearSelections(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is TextBox box)
            {
                box.Select(0, 0);
            }
            ClearSelections(child);
        }
    }

    /// <summary>Captures the window as Windows composes it (title bar included), cropped to its visible frame.</summary>
    private static void Save(Form form, string file)
    {
        ClearSelections(form);
        form.Refresh();
        if (DwmGetWindowAttribute(form.Handle, DwmwaExtendedFrameBounds, out var frame, Marshal.SizeOf<Rect>()) != 0)
        {
            GetWindowRect(form.Handle, out frame);
        }
        GetWindowRect(form.Handle, out var window);
        using var full = new Bitmap(window.Right - window.Left, window.Bottom - window.Top, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(full))
        {
            var hdc = g.GetHdc();
            PrintWindow(form.Handle, hdc, PwRenderFullContent);
            g.ReleaseHdc(hdc);
        }
        var crop = new Rectangle(frame.Left - window.Left, frame.Top - window.Top, frame.Right - frame.Left, frame.Bottom - frame.Top);
        using var visible = full.Clone(crop, full.PixelFormat);
        visible.Save(Path.Combine(_outDir, file), ImageFormat.Png);
        Console.WriteLine($"saved {file} ({visible.Width}x{visible.Height})");
    }

    private const int PwRenderFullContent = 2;
    private const int DwmwaExtendedFrameBounds = 9;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr hdc, int flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rect rect);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect value, int size);
}
