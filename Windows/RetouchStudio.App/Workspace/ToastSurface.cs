using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using RetouchStudio.Core.Workspace;

namespace RetouchStudio.App.Workspace;

/// <summary>
/// The visible half of the toast surface: a <see cref="ToastQueue"/> for the rules
/// and an <see cref="ObservableCollection{T}"/> for the screen.
///
/// The split matters for checking. Everything that decides - what shows, how long
/// it stays, whether a repeat stacks - lives in the queue, which has no clock and
/// no dispatcher, so the headless tests run it with their own time. This class only
/// mirrors the queue into a collection the XAML binds, and asks the dispatcher to
/// expire the queue on a timer.
///
/// The mirror is deliberately quiet: it touches the collection only when the set of
/// cards or their order actually changed. A timer that repainted the stack four
/// times a second would move pixels on the canvas while nobody was doing anything,
/// and the canvas is what the UI checks compare.
/// </summary>
public sealed class ToastSurface
{
    /// <summary>How often the surface checks for cards that have earned their leave.</summary>
    private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(250);

    private readonly ToastQueue _queue = new();
    private readonly DispatcherTimer _timer;
    private readonly Func<DateTimeOffset>? _clock;
    private Guid[] _mirrored = Array.Empty<Guid>();

    /// <summary>
    /// <paramref name="clock"/> is for tests: with one, no timer is created and the
    /// caller decides what "now" is. Without one the surface reads the real clock
    /// and drives itself from the dispatcher.
    /// </summary>
    public ToastSurface(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock;
        _timer = new DispatcherTimer { Interval = TickInterval };
        _timer.Tick += (_, _) => Expire();
        DismissCommand = new RelayCommand(message =>
        {
            if (message is ToastMessage card)
            {
                Dismiss(card.Id);
            }
        });
    }

    /// <summary>
    /// Drops one card. The card itself is the parameter, so the template binds the
    /// item to it and no code in the window has to know which card was clicked.
    /// </summary>
    public ICommand DismissCommand { get; }

    /// <summary>What the host binds. Oldest first, so the newest card is last.</summary>
    public ObservableCollection<ToastMessage> Items { get; } = new();

    public bool IsEmpty => Items.Count == 0;

    /// <summary>An error card is on screen, which is what a check asserts after a failure.</summary>
    public bool HasError => _queue.HasError;

    public IReadOnlyList<ToastMessage> Queue => _queue.Items;

    /// <summary>
    /// Raises a card. A repeat of the same headline and text renews the card that is
    /// already there, so a failure that fires on every keystroke stays one card.
    /// </summary>
    public ToastMessage Report(string text, ToastKind kind = ToastKind.Information,
                               string? headline = null)
    {
        var message = _queue.Report(text, kind, headline, _clock?.Invoke());
        Mirror();
        if (kind != ToastKind.Error && _clock is null && !_timer.IsEnabled)
        {
            // Only a card that can leave is worth a timer, and an error that must
            // stay does not need one either.
            _timer.Start();
        }
        return message;
    }

    public bool Dismiss(Guid id)
    {
        var removed = _queue.Dismiss(id);
        if (removed)
        {
            Mirror();
            StopIfIdle();
        }
        return removed;
    }

    /// <summary>Drops every card. The host uses it when a window is being closed.</summary>
    public void Clear()
    {
        _queue.Clear();
        Mirror();
        StopIfIdle();
    }

    /// <summary>Removes the cards whose time is up. Errors never are.</summary>
    public void Expire()
    {
        if (_queue.IsEmpty)
        {
            StopIfIdle();
            return;
        }
        var stale = _queue.Expire(_clock?.Invoke() ?? DateTimeOffset.UtcNow);
        if (stale.Count > 0)
        {
            Mirror();
        }
        StopIfIdle();
    }

    /// <summary>
    /// Rebuilds the visible collection only when the queue's identity changed, so a
    /// steady state costs nothing and repaints nothing.
    /// </summary>
    private void Mirror()
    {
        var ids = _queue.Items.Select(item => item.Id).ToArray();
        if (ids.Length == _mirrored.Length && ids.SequenceEqual(_mirrored))
        {
            return;
        }
        _mirrored = ids;
        Items.Clear();
        foreach (var item in _queue.Items)
        {
            Items.Add(item);
        }
    }

    private void StopIfIdle()
    {
        if (_queue.IsEmpty && _timer.IsEnabled)
        {
            _timer.Stop();
        }
    }
}
