using System.Collections.ObjectModel;

namespace NMSL.Server;

/// <summary>One row of the Matches history grid (preformatted strings).</summary>
public sealed class MatchItem
{
    public required string Ended { get; init; }
    public required string Player1 { get; init; }
    public required string Player2 { get; init; }
    public required string Winner { get; init; }
    public required string Outcome { get; init; }
    public required string Duration { get; init; }
    public required string EloDelta { get; init; }
    public required string Times { get; init; }
}

/// <summary>Matches tab: global recent match history from the db, paged 100 at a time.</summary>
public sealed class MatchesViewModel : ObservableObject
{
    public const int PageSize = 100;

    private readonly UiDb _db;
    private readonly Action<string> _log;
    private int _offset;
    private int _total;

    public MatchesViewModel(UiDb db, Action<string> log)
    {
        _db = db;
        _log = log;
        RefreshCommand = new RelayCommand(_ => Refresh());
        PrevPageCommand = new RelayCommand(
            _ => { _offset = Math.Max(0, _offset - PageSize); Refresh(); },
            _ => _offset > 0);
        NextPageCommand = new RelayCommand(
            _ => { _offset += PageSize; Refresh(); },
            _ => _offset + PageSize < _total);
    }

    public ObservableCollection<MatchItem> Items { get; } = new();

    public RelayCommand RefreshCommand { get; }
    public RelayCommand PrevPageCommand { get; }
    public RelayCommand NextPageCommand { get; }

    public string PageText => _total == 0
        ? "No recorded matches"
        : $"{_offset + 1}–{Math.Min(_offset + PageSize, _total)} of {_total}";

    public void Refresh()
    {
        try
        {
            var (rows, total) = _db.RecentMatches(_offset, PageSize);
            _total = total;
            if (rows.Count == 0 && _offset > 0)
            {
                // The page vanished (e.g. offset beyond the end after a reset): clamp to the last page.
                _offset = Math.Max(0, (Math.Max(1, total) - 1) / PageSize * PageSize);
                (rows, _total) = _db.RecentMatches(_offset, PageSize);
            }

            Items.Clear();
            foreach (var m in rows)
            {
                Items.Add(new MatchItem
                {
                    Ended = Fmt.LocalTime(m.EndedUnixMs),
                    Player1 = m.Player1,
                    Player2 = m.Player2,
                    Winner = m.WinnerName ?? (m.Outcome == "draw" ? "(draw)" : "—"),
                    Outcome = m.Outcome,
                    Duration = m.StartedUnixMs > 0 && m.EndedUnixMs >= m.StartedUnixMs
                        ? Fmt.Span(m.EndedUnixMs - m.StartedUnixMs)
                        : "—",
                    EloDelta = $"{Fmt.Delta(m.P1EloDelta)} / {Fmt.Delta(m.P2EloDelta)}",
                    Times = $"{Fmt.RunTime(m.P1TimeMs)} / {Fmt.RunTime(m.P2TimeMs)}",
                });
            }
            OnPropertyChanged(nameof(PageText));
        }
        catch (Exception ex)
        {
            _log("[ui] match history refresh failed: " + ex.Message);
        }
    }
}
