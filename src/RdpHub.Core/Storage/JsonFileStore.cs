using System.Text.Json;
using System.Text.Json.Serialization;

namespace RdpHub.Core.Storage;

/// <summary>Loads and saves one JSON document, writing atomically so a crash never leaves a half-written file.</summary>
public sealed class JsonFileStore<T> where T : class
{
    private static JsonSerializerOptions Options => JsonDefaults.Options;

    private readonly string _path;
    private readonly Func<T> _defaultFactory;

    public JsonFileStore(string path, Func<T> defaultFactory)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        _defaultFactory = defaultFactory ?? throw new ArgumentNullException(nameof(defaultFactory));
    }

    public string FilePath => _path;

    public bool Exists => File.Exists(_path);

    public string BackupPath => _path + ".bak";

    /// <summary>Returns the stored value, or the default when the file does not exist yet.</summary>
    /// <exception cref="InvalidDataException">The file exists but is not valid JSON for <typeparamref name="T"/>.</exception>
    public T Load()
    {
        if (!File.Exists(_path))
        {
            return _defaultFactory();
        }

        try
        {
            using var stream = File.OpenRead(_path);
            return JsonSerializer.Deserialize<T>(stream, Options) ?? _defaultFactory();
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"{Path.GetFileName(_path)} is corrupt: {ex.Message}", ex);
        }
    }

    public void Save(T value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var directory = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = _path + ".tmp";
        try
        {
            using (var stream = File.Create(temp))
            {
                JsonSerializer.Serialize(stream, value, Options);
                stream.Flush(flushToDisk: true); // Survive a power cut right after saving.
            }

            if (File.Exists(_path))
            {
                // Keep the previous version as .bak in case the new one is ever damaged. Copy + move rather
                // than File.Replace: ReplaceFile is refused with "access denied" in EFS-encrypted folders.
                File.Copy(_path, BackupPath, overwrite: true);
            }
            File.Move(temp, _path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A leftover temp file is harmless; the next save overwrites it.
        }
    }

    /// <summary>Copies a corrupt file aside so the user's data is kept while the app starts fresh.</summary>
    public string Quarantine()
    {
        var target = $"{_path}.corrupt-{DateTime.Now:yyyyMMdd-HHmmss}";
        File.Move(_path, target);
        return target;
    }
}
