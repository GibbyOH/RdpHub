using System.Diagnostics;
using System.Text;
using RdpHub.Core.Vnc;

namespace RdpHub.Sessions;

/// <summary>
/// Timing for a slow VNC session, written every two seconds to %LocalAppData%\RdpHub\vnc-stats.log while the
/// RDPHUB_VNC_STATS environment variable is 1: how often the server sends updates, how big they are, how long it took
/// to start sending each, how long decoding and painting took, and how many pointer moves were sent.
/// </summary>
internal sealed class VncDiagnostics : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(2);

    private readonly object _lock = new();
    private readonly string _path;
    private readonly string _title;
    private readonly System.Threading.Timer _timer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly Dictionary<int, int> _encodings = new();
    private int _updates;
    private long _bytes;
    private double _waitMs;
    private double _waitMax;
    private double _decodeMs;
    private double _decodeMax;
    private int _paints;
    private double _paintMs;
    private double _paintMax;
    private int _pointerMoves;

    private VncDiagnostics(string title)
    {
        _title = title;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RdpHub");
        Directory.CreateDirectory(folder);
        _path = Path.Combine(folder, "vnc-stats.log");
        _timer = new System.Threading.Timer(_ => Flush(), null, Interval, Interval);
    }

    public static VncDiagnostics? StartIfEnabled(string title) =>
        Environment.GetEnvironmentVariable("RDPHUB_VNC_STATS") == "1" ? new VncDiagnostics(title) : null;

    public void Update(VncUpdateTiming timing)
    {
        lock (_lock)
        {
            _updates++;
            _bytes += timing.Bytes;
            _waitMs += timing.WaitMs;
            _waitMax = Math.Max(_waitMax, timing.WaitMs);
            _decodeMs += timing.ReadDecodeMs;
            _decodeMax = Math.Max(_decodeMax, timing.ReadDecodeMs);
            foreach (var (encoding, count) in timing.Encodings)
            {
                _encodings[encoding] = _encodings.GetValueOrDefault(encoding) + count;
            }
        }
    }

    public void Painted(double ms)
    {
        lock (_lock)
        {
            _paints++;
            _paintMs += ms;
            _paintMax = Math.Max(_paintMax, ms);
        }
    }

    public void PointerMoved()
    {
        lock (_lock)
        {
            _pointerMoves++;
        }
    }

    private void Flush()
    {
        string line;
        lock (_lock)
        {
            var seconds = _clock.Elapsed.TotalSeconds;
            _clock.Restart();
            var encodings = string.Join(" ", _encodings.Select(e => $"{Name(e.Key)}×{e.Value}"));
            line = new StringBuilder()
                .Append($"{DateTime.Now:HH:mm:ss} {_title}: ")
                .Append($"{_updates / seconds:0.0} updates/s, {_bytes / seconds / 1_048_576:0.00} MB/s, ")
                .Append($"wait avg {Avg(_waitMs, _updates):0} max {_waitMax:0} ms, ")
                .Append($"read+decode avg {Avg(_decodeMs, _updates):0} max {_decodeMax:0} ms, ")
                .Append($"{_paints / seconds:0.0} paints/s avg {Avg(_paintMs, _paints):0} max {_paintMax:0} ms, ")
                .Append($"{_pointerMoves / seconds:0} pointer moves/s, [{encodings}]")
                .ToString();
            _updates = _paints = _pointerMoves = 0;
            _bytes = 0;
            _waitMs = _waitMax = _decodeMs = _decodeMax = _paintMs = _paintMax = 0;
            _encodings.Clear();
        }
        try
        {
            File.AppendAllText(_path, line + Environment.NewLine);
        }
        catch (IOException)
        {
            // Diagnostics only: a locked or full disk shouldn't disturb the session.
        }
    }

    private static double Avg(double total, int count) => count == 0 ? 0 : total / count;

    private static string Name(int encoding) => encoding switch
    {
        RfbEncoding.Raw => "raw",
        RfbEncoding.CopyRect => "copyrect",
        RfbEncoding.Zrle => "zrle",
        _ => encoding.ToString(),
    };

    public void Dispose() => _timer.Dispose();
}
