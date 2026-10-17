using System.Diagnostics;
using System.Runtime.InteropServices;
using RdpHub.Core.Models;
using RdpHub.Core.Storage;

namespace RdpHub;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        // Two copies would overwrite each other's library.json, so a second launch just focuses the first.
        using var instance = new Mutex(initiallyOwned: true, $@"Local\RdpHub-{Environment.UserName}", out var isFirst);
        if (!isFirst)
        {
            FocusRunningInstance();
            return;
        }

        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => MessageBox.Show(
            $"Something went wrong, but RDP Hub is still running.\n\n{e.Exception.GetType().Name}: {e.Exception.Message}",
            "RDP Hub", MessageBoxButtons.OK, MessageBoxIcon.Warning);

        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RdpHub");
        var libraryStore = new JsonFileStore<HubData>(Path.Combine(folder, "library.json"), () => HubData.Empty);
        var settingsStore = new JsonFileStore<AppSettings>(Path.Combine(folder, "settings.json"), () => new AppSettings());

        HubData data;
        AppSettings settings;
        try
        {
            data = LoadOrRecover(libraryStore, HubData.Empty).Normalize();
            settings = LoadOrRecover(settingsStore, new AppSettings());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show($"RDP Hub can't open its data in {folder}:\n{ex.Message}", "RDP Hub", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return;
        }
        Application.Run(new MainForm(libraryStore, settingsStore, data, settings));
    }

    /// <summary>A corrupt file is moved aside (not deleted) and the app starts with defaults.</summary>
    private static T LoadOrRecover<T>(JsonFileStore<T> store, T fallback) where T : class
    {
        try
        {
            return store.Load();
        }
        catch (InvalidDataException ex)
        {
            var moved = store.Quarantine();
            var restored = File.Exists(store.BackupPath) ? TryRestoreBackup(store) : null;
            var outcome = restored is null ? "RDP Hub will start fresh." : "The previous saved copy was restored.";
            MessageBox.Show($"{ex.Message}\n\nThe damaged file was moved to:\n{moved}\n\n{outcome}", "RDP Hub",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return restored ?? fallback;
        }
    }

    private static T? TryRestoreBackup<T>(JsonFileStore<T> store) where T : class
    {
        try
        {
            File.Copy(store.BackupPath, store.FilePath, overwrite: false);
            return store.Load();
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException)
        {
            return null;
        }
    }

    private static void FocusRunningInstance()
    {
        using var current = Process.GetCurrentProcess();
        var other = Process.GetProcessesByName(current.ProcessName).FirstOrDefault(p => p.Id != current.Id && p.MainWindowHandle != IntPtr.Zero);
        if (other is null)
        {
            return;
        }
        const int restore = 9;
        ShowWindow(other.MainWindowHandle, restore);
        SetForegroundWindow(other.MainWindowHandle);
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr window, int command);
}
