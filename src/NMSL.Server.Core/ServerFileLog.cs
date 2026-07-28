using System.Text;

namespace NMSL.Server.Core;

/// <summary>
/// Durable daily log under <c>{DataDir}/logs/server-yyyy-MM-dd.log</c>.
/// Thread-safe, flush-after-write so a hard crash still leaves the last lines on disk.
/// UI log panes are not a substitute — this exists so post-mortem diagnosis works
/// after the WPF process dies.
/// </summary>
public sealed class ServerFileLog : IDisposable
{
    private readonly object _gate = new();
    private readonly string _logDir;
    private readonly int _retainDays;
    private StreamWriter? _writer;
    private string _openDate = "";
    private bool _disposed;

    public ServerFileLog(string logDir, int retainDays = 14)
    {
        _logDir = logDir ?? throw new ArgumentNullException(nameof(logDir));
        _retainDays = Math.Max(1, retainDays);
        Directory.CreateDirectory(_logDir);
    }

    /// <summary>Absolute path of today's log file (created on first write).</summary>
    public string TodayPath
    {
        get
        {
            string date = DateTime.Now.ToString("yyyy-MM-dd");
            return Path.Combine(_logDir, "server-" + date + ".log");
        }
    }

    public string LogDir => _logDir;

    public void Write(string line)
    {
        if (_disposed || string.IsNullOrEmpty(line))
            return;
        lock (_gate)
        {
            if (_disposed)
                return;
            try
            {
                EnsureWriter_NoLock();
                string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
                _writer!.Write('[');
                _writer.Write(stamp);
                _writer.Write("] ");
                _writer.WriteLine(line);
                _writer.Flush();
            }
            catch
            {
                // Logging must never take down the server.
            }
        }
    }

    public void WriteException(string context, Exception ex)
    {
        var sb = new StringBuilder();
        sb.Append(context ?? "exception");
        sb.Append(": ");
        sb.Append(ex.GetType().FullName);
        sb.Append(": ");
        sb.Append(ex.Message);
        sb.AppendLine();
        sb.Append(ex.ToString());
        if (ex.InnerException != null)
        {
            sb.AppendLine();
            sb.Append("--- inner ---");
            sb.AppendLine();
            sb.Append(ex.InnerException);
        }
        Write(sb.ToString());
    }

    private void EnsureWriter_NoLock()
    {
        string date = DateTime.Now.ToString("yyyy-MM-dd");
        if (_writer != null && _openDate == date)
            return;

        _writer?.Dispose();
        _writer = null;
        _openDate = date;

        string path = Path.Combine(_logDir, "server-" + date + ".log");
        var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        _writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = false };

        // Opportunistic cleanup once per day-roll / first open.
        TryPruneOldLogs_NoLock();
    }

    private void TryPruneOldLogs_NoLock()
    {
        try
        {
            var cutoff = DateTime.Now.Date.AddDays(-_retainDays);
            foreach (var file in Directory.EnumerateFiles(_logDir, "server-*.log"))
            {
                try
                {
                    var name = Path.GetFileNameWithoutExtension(file); // server-yyyy-MM-dd
                    if (name.Length < 17 || !name.StartsWith("server-", StringComparison.Ordinal))
                        continue;
                    if (!DateTime.TryParse(name.AsSpan(7), out var day))
                        continue;
                    if (day.Date < cutoff)
                        File.Delete(file);
                }
                catch
                {
                    // ignore individual file failures
                }
            }
        }
        catch
        {
            // ignore
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            try
            {
                _writer?.Flush();
                _writer?.Dispose();
            }
            catch
            {
                // ignore
            }
            _writer = null;
        }
    }
}
