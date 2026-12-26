namespace RetouchStudio.Core.Workspace;

/// <summary>How long a toast stays, which is the only difference the host cares about.</summary>
public enum ToastKind
{
    /// <summary>Leaves on its own; a person may dismiss it sooner.</summary>
    Information,
    /// <summary>Leaves on its own, but reads as a problem.</summary>
    Warning,
    /// <summary>
    /// Stays until it is dismissed. An error that vanished behind a status line
    /// would be the same as never being said, so this one cannot expire.
    /// </summary>
    Error,
}

/// <summary>
/// One message on the non-modal surface: what to say, whether it can expire on
/// its own, and when it was raised.
/// </summary>
public sealed record ToastMessage(string Text, ToastKind Kind, DateTimeOffset RaisedAt)
{
    /// <summary>A short headline the card shows above the detail.</summary>
    public string? Headline { get; init; }

    public bool IsSticky => Kind == ToastKind.Error;

    /// <summary>The stable id the host uses to remove exactly this card.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>The line the toast shows, headline and detail joined as one sentence.</summary>
    public string DisplayLine => Join(Headline, Text);

    /// <summary>
    /// The one way a headline and a detail become a sentence. The detail is dropped
    /// when there is none: a failure can carry an empty message, and "The photo could
    /// not be opened: " with nothing after the colon reads as a truncated string
    /// rather than a complete one. Queue dedup and the card both go through here so
    /// the text the card shows and the text a repeat is matched against cannot drift.
    /// </summary>
    public static string Join(string? headline, string text)
    {
        if (headline is not { Length: > 0 } title)
        {
            return text;
        }
        return text is { Length: > 0 } detail ? $"{title}: {detail}" : title;
    }
}

/// <summary>
/// The queue behind the toast surface - the macOS equivalent of
/// <c>CompareCanvas.swift:145-215</c>, where the status pill floats over the
/// stage instead of stopping the app.
///
/// <see cref="Report"/> on Windows used to raise a modal box for every failed
/// open, save and export. That made an ordinary failure block the window and made
/// the harness answer a dialog to get on with the next check. This queue is the
/// non-modal half of that change: nothing here is on screen, and the clock is
/// passed in, so the expiry rule is testable without a dispatcher.
///
/// The rules: an information toast expires, an error does not, a repeat of the
/// same text moves the existing card to the front rather than stacking copies,
/// and the stack is capped so a failing loop cannot bury the window.
/// </summary>
public sealed class ToastQueue
{
    /// <summary>How many cards are on screen at once.</summary>
    public const int MaxStack = 4;

    /// <summary>How long a non-error card waits before it leaves.</summary>
    public static readonly TimeSpan AutoDismiss = TimeSpan.FromSeconds(6);

    private readonly List<ToastMessage> _items = new();

    /// <summary>Oldest first, so the newest card is the last item.</summary>
    public IReadOnlyList<ToastMessage> Items => _items;

    public bool IsEmpty => _items.Count == 0;

    /// <summary>An error is waiting, which is what a test asserts after a failed step.</summary>
    public bool HasError => _items.Any(item => item.IsSticky);

    /// <summary>
    /// Raises a card. A second report of the same text renews the first one
    /// instead of adding another, so an error that fires on every keystroke stays
    /// one card.
    /// </summary>
    public ToastMessage Report(string text, ToastKind kind = ToastKind.Information,
                               string? headline = null, DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var line = ToastMessage.Join(headline, text);
        var existing = _items.FirstOrDefault(item =>
            string.Equals(item.DisplayLine, line, StringComparison.Ordinal));
        if (existing is not null)
        {
            _items.Remove(existing);
            var renewed = existing with { RaisedAt = at };
            return Push(renewed);
        }
        return Push(new ToastMessage(text, kind, at) { Headline = headline });
    }

    /// <summary>Drops one card by id. False when it had already expired.</summary>
    public bool Dismiss(Guid id) => _items.RemoveAll(item => item.Id == id) > 0;

    public void Clear() => _items.Clear();

    /// <summary>
    /// Removes the cards that have been on screen longer than the auto-dismiss
    /// window. Errors never expire. The host calls this from its own timer and
    /// then mirrors the result into the visible collection.
    /// </summary>
    public IReadOnlyList<ToastMessage> Expire(DateTimeOffset now)
    {
        var stale = _items.Where(item => !item.IsSticky && now - item.RaisedAt >= AutoDismiss)
                          .ToArray();
        foreach (var item in stale)
        {
            _items.Remove(item);
        }
        return stale;
    }

    private ToastMessage Push(ToastMessage message)
    {
        _items.Add(message);
        // The oldest cards go first: the newest report is the one a person is
        // looking for, and a cap keeps a failing batch off the canvas.
        while (_items.Count > MaxStack)
        {
            _items.RemoveAt(0);
        }
        return message;
    }
}
