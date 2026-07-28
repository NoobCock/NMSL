using System.Collections.ObjectModel;
using NMSL.Server.Core;

namespace NMSL.Server;

/// <summary>One row of the Audit grid (preformatted strings).</summary>
public sealed class AuditItem
{
    public required string Time { get; init; }
    public required string Action { get; init; }
    public required string Target { get; init; }
    public required string Detail { get; init; }
}

/// <summary>
/// Audit tab: the read-only admin/system mutation trail (newest first, paged). Entries are
/// written by AdminService mutations plus the hub's set-elo/ban/kick/broadcast paths.
/// </summary>
public sealed class AuditViewModel : ObservableObject
{
    public const int PageSize = 200;

    private readonly NmslServer _server;
    private readonly Action<string> _log;
    private int _offset;
    private int _total;

    public AuditViewModel(NmslServer server, Action<string> log)
    {
        _server = server;
        _log = log;
        RefreshCommand = new RelayCommand(_ => { _offset = 0; Refresh(); });
        PrevPageCommand = new RelayCommand(
            _ => { _offset = Math.Max(0, _offset - PageSize); Refresh(); },
            _ => _offset > 0);
        NextPageCommand = new RelayCommand(
            _ => { _offset += PageSize; Refresh(); },
            _ => _offset + PageSize < _total);
    }

    public ObservableCollection<AuditItem> Items { get; } = new();

    public RelayCommand RefreshCommand { get; }
    public RelayCommand PrevPageCommand { get; }
    public RelayCommand NextPageCommand { get; }

    public string PageText => _total == 0
        ? "No audit entries"
        : $"{_offset + 1}–{Math.Min(_offset + PageSize, _total)} of {_total}";

    public void Refresh()
    {
        try
        {
            var (rows, total) = _server.Admin.ListAudit(_offset, PageSize);
            _total = total;
            if (rows.Count == 0 && _offset > 0)
            {
                _offset = Math.Max(0, (Math.Max(1, total) - 1) / PageSize * PageSize);
                (rows, _total) = _server.Admin.ListAudit(_offset, PageSize);
            }

            Items.Clear();
            foreach (var row in rows)
            {
                Items.Add(new AuditItem
                {
                    Time = Fmt.LocalTime(row.UnixMs),
                    Action = row.Action,
                    Target = row.Target,
                    Detail = row.Detail,
                });
            }
            OnPropertyChanged(nameof(PageText));
        }
        catch (Exception ex)
        {
            _log("[ui] audit refresh failed: " + ex.Message);
        }
    }
}
