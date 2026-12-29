using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RetouchStudio.AI.Models;

namespace RetouchStudio.App;

/// <summary>
/// The model manager: catalog entries, installed versions, the active version,
/// verification, update/rollback, disk use, and a download that starts only
/// after the owner sees the version, size, licences, source and checksum.
/// </summary>
public partial class ModelManagerWindow : Window
{
    private ModelStore? _store;
    private CancellationTokenSource? _installCancel;
    private long _transferGeneration;
    private long _activeTransferGeneration;
    private long _refreshGeneration;
    // W3 F-2: per-entry integrity of the ACTIVE version, re-evaluated on every
    // refresh. A row is absent here until a snapshot with an active version is
    // probed; the presenter treats absent like Checking, so readiness is never
    // shown on the strength of the passive pointer alone.
    private readonly Dictionary<string, ModelIntegrity> _integrity = new();
    private bool _busy;

    public ModelManagerWindow()
    {
        InitializeComponent();
        try
        {
            _store = ModelStore.CreateProduction();
        }
        catch (Exception error)
        {
            NoticeText.Text = $"The model catalog could not be loaded: {error.Message}";
        }
        Loaded += async (_, _) => await RefreshAsync();
        Closed += (_, _) => _installCancel?.Cancel();
    }

    private async Task RefreshAsync()
    {
        if (_store is null) return;
        var generation = ++_refreshGeneration;
        try
        {
            var records = await Task.Run(() => _store.Records());
            var used = await Task.Run(() => _store.DiskUsage());
            var free = _store.AvailableBytes();
            if (generation != _refreshGeneration) return;
            DiskText.Text = $"On disk: {Bytes(used)} · Free: {Bytes(free)}";
            // W3 F-2: Records() is passive by design — pointers and manifests,
            // never model bytes — so it alone must not claim a model is ready.
            // Every active row first paints as "Checking…", then a full
            // SHA-256 re-verification on a pool thread (the same store.Verify
            // the manual chip runs; hundreds of ms for 50 MB, never on the UI
            // thread) replaces the state. A superseded refresh stops here, so
            // a slow probe can never overwrite the newer snapshot's rows.
            _integrity.Clear();
            foreach (var record in records)
                if (record.ActiveVersion is not null)
                    _integrity[record.Id] = new ModelIntegrity(ModelIntegrityState.Checking);
            RenderRows(records);
            var store = _store;
            var probes = await Task.Run(() =>
            {
                var map = new Dictionary<string, ModelIntegrity>();
                foreach (var record in records)
                    if (record.ActiveVersion is not null)
                        map[record.Id] = ModelIntegrityProbe.Evaluate(store, record);
                return map;
            });
            if (generation != _refreshGeneration) return;
            foreach (var (id, probe) in probes) _integrity[id] = probe;
            RenderRows(records);
        }
        catch (Exception error)
        {
            NoticeText.Text = Describe(error);
        }
    }

    private void RenderRows(List<ModelRecord> records)
    {
        RowsPanel.Children.Clear();
        foreach (var record in records) RowsPanel.Children.Add(BuildRecord(record));
        RowsPanel.IsEnabled = !_busy;
    }

    private Border BuildRecord(ModelRecord record)
    {
        var entry = record.Entry;
        var panel = new StackPanel();
        var header = new DockPanel { LastChildFill = false };
        var name = new TextBlock
        {
            Text = entry.Name,
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        header.Children.Add(name);
        // W3 F-2: the chip speaks only after the byte-level truth. Absent (a
        // row that never ran a probe) renders like Checking, never like ready.
        var integrity = _integrity.TryGetValue(record.Id, out var cached) ? cached : null;
        var accent = ModelStatusPresenter.HeaderAccent(record, integrity);
        var status = new Border
        {
            Background = accent
                ? (Brush)FindResource("AccentBrush")
                : (Brush)FindResource("PanelBrush"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 2, 7, 2),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = ModelStatusPresenter.HeaderChipText(record, integrity),
                FontSize = 10,
                Foreground = accent
                    ? new SolidColorBrush(Color.FromRgb(16, 18, 20))
                    : (Brush)FindResource("MutedBrush"),
            },
        };
        header.Children.Add(status);
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        if (record.Availability == ModelAvailability.Ready &&
            !record.Versions.Any(v => v.Version == entry.Version))
        {
            var verb = record.Versions.Count == 0 ? "Install…" : "Update…";
            var button = Chip(verb, (_, _) => BeginInstall(entry));
            button.IsEnabled = !_busy;
            actions.Children.Add(button);
        }
        panel.Children.Add(header);

        panel.Children.Add(Line(
            $"{Capabilities(entry)} · Version {entry.Version} · {Bytes(entry.SizeBytes)} · {entry.WeightsLicense}",
            "MutedBrush", 11));
        var source = Uri.TryCreate(entry.SourceUrl, UriKind.Absolute, out var uri)
            ? uri.Host : "—";
        var sha = (entry.Sha256 ?? "").Length > 16 ? entry.Sha256![..16] : "—";
        panel.Children.Add(Line(
            $"{source} · {entry.CodeLicense} / {entry.WeightsLicense} · SHA-256 {sha}…",
            "MutedBrush", 10.5));
        if (record.Availability == ModelAvailability.Unverifiable)
            panel.Children.Add(Line($"Not installable: {record.UnverifiableReason}",
                "SkyBrush", 10.5));
        else if (record.Availability == ModelAvailability.UnsupportedPlatform)
            panel.Children.Add(Line("Not available on this platform", "SkyBrush", 10.5));
        var note = ModelStatusPresenter.IntegrityNote(record, integrity);
        if (note is not null)
            panel.Children.Add(Line(note, "SkyBrush", 10.5));

        foreach (var version in record.Versions)
            panel.Children.Add(BuildVersion(record, version));

        if (_store is not null && _store.LegacyBytes(entry) is { } legacy)
        {
            var legacyRow = new DockPanel
            {
                Margin = new Thickness(0, 4, 0, 0),
                LastChildFill = false,
            };
            legacyRow.Children.Add(Line(
                $"An older installation is on disk ({Bytes(legacy)}).", "MutedBrush", 10.5));
            var adopt = Chip("Adopt…", (_, _) => BeginAdopt(entry, legacy));
            adopt.IsEnabled = !_busy && entry.IsVerifiable;
            DockPanel.SetDock(adopt, Dock.Right);
            legacyRow.Children.Add(adopt);
            panel.Children.Add(legacyRow);
        }

        return new Border
        {
            Background = (Brush)FindResource("PanelBrush"),
            BorderBrush = (Brush)FindResource("LineBrush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = panel,
        };
    }

    private DockPanel BuildVersion(ModelRecord record, ModelVersionState version)
    {
        var row = new DockPanel { Margin = new Thickness(2, 4, 0, 0), LastChildFill = false };
        var label = new TextBlock
        {
            Text = $"Version {version.Version}",
            FontSize = 10.5,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = version.Active
                ? (Brush)FindResource("TextBrush")
                : (Brush)FindResource("MutedBrush"),
        };
        row.Children.Add(label);
        // W3 F-2: the pointer naming this version is truthful, readiness is not.
        // The "Active" badge only shows while the record's active version is
        // byte-verified, so a checksum-failing install never reads as ready on
        // the version row either.
        var integrity = _integrity.TryGetValue(record.Id, out var cached) ? cached : null;
        if (ModelStatusPresenter.ShowsActiveBadge(version, integrity))
        {
            var active = new TextBlock
            {
                Text = "Active",
                FontSize = 9.5,
                Margin = new Thickness(8, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource("AccentBrush"),
            };
            row.Children.Add(active);
        }
        if (!version.ManifestOk)
            row.Children.Add(Line(" · manifest is damaged", "SkyBrush", 9.5));

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        DockPanel.SetDock(actions, Dock.Right);
        var verify = Chip("Verify", (_, _) => BeginVerify(record.Entry, version.Version));
        verify.IsEnabled = !_busy;
        actions.Children.Add(verify);
        if (!version.Active)
        {
            var use = Chip("Use", (_, _) => BeginActivate(record.Entry, version.Version));
            use.IsEnabled = !_busy && record.IsVerifiable;
            actions.Children.Add(use);
        }
        var remove = Chip("Remove…", (_, _) => BeginRemove(record, version.Version));
        remove.IsEnabled = !_busy;
        actions.Children.Add(remove);
        row.Children.Add(actions);
        return row;
    }

    private async void BeginInstall(ModelCatalogEntry entry)
    {
        if (_store is null || _busy) return;
        var host = Uri.TryCreate(entry.SourceUrl, UriKind.Absolute, out var uri)
            ? uri.Host : entry.SourceUrl;
        var sha = (entry.Sha256 ?? "").Length > 16 ? entry.Sha256![..16] : "—";
        // The redirect destinations are catalog data, named here so the approval
        // covers where the bytes can actually come from. Only host and path class
        // are ever shown — a signed query never reaches this text.
        var destinations = _store.Catalog.RedirectAllowList
            .Select(rule => rule.Host + rule.PathPrefix).ToList();
        var redirectLine = destinations.Count == 0
            ? "No other host may supply these bytes; a redirect is refused."
            : "If the source redirects, the only allowed destinations are: " +
              string.Join(", ", destinations) + ".";
        var text = $"{entry.Files.Count} file(s), {Bytes(entry.SizeBytes)}, from {host}.\n\n" +
                   $"{redirectLine}\n" +
                   $"Code licence: {entry.CodeLicense}\nWeights licence: {entry.WeightsLicense}\n" +
                   $"SHA-256 (manifest): {sha}…\n\n" +
                   "This is the only step that uses the internet. Nothing is installed unless every file matches its size and checksum.";
        if (MessageBox.Show(this, text, $"Install {entry.Name}, version {entry.Version}?",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        await RunTransfer(entry,
            (progress, token) => _store.InstallAsync(entry, progress, token), null);
    }

    private async void BeginAdopt(ModelCatalogEntry entry, long legacy)
    {
        if (_store is null || _busy) return;
        var text = $"The app will hash the {Bytes(legacy)} already on this PC against the catalog. " +
                   "If every file matches, they are moved into the versioned store, with no download and no network use. " +
                   "If anything differs, nothing is moved.";
        if (MessageBox.Show(this, text, $"Adopt the existing {entry.Name} files?",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
            return;
        await RunTransfer(entry,
            (progress, token) => _store.MigrateLegacyAsync(entry, progress, token), "adopted");
    }

    private async Task RunTransfer(ModelCatalogEntry entry,
        Func<IProgress<ModelTransferProgress>, CancellationToken, Task<ModelVersionState>> work,
        string? verb)
    {
        _busy = true;
        RowsPanel.IsEnabled = false;
        _installCancel = new CancellationTokenSource();
        var generation = ++_transferGeneration;
        _activeTransferGeneration = generation;
        ProgressPanel.Visibility = Visibility.Visible;
        ProgressLabel.Text = $"{entry.Name} · version {entry.Version}";
        TransferBar.IsIndeterminate = entry.SizeBytes is null;
        TransferBar.Value = 0;
        NoticeText.Text = "";
        try
        {
            // Build Progress<T> on the UI thread; inside Task.Run it would capture
            // no synchronization context and update the bar from a pool thread.
            var progress = TransferProgress(entry, generation);
            await Task.Run(() => work(progress, _installCancel!.Token));
            NoticeText.Text = verb == "adopted"
                ? $"{entry.Name} was moved into the versioned store."
                : $"{entry.Name} is installed.";
        }
        catch (Exception error)
        {
            NoticeText.Text = Describe(error);
        }
        finally
        {
            _activeTransferGeneration = 0;
            _busy = false;
            _installCancel.Dispose();
            _installCancel = null;
            ProgressPanel.Visibility = Visibility.Collapsed;
            await RefreshAsync();
        }
    }

    private IProgress<ModelTransferProgress> TransferProgress(ModelCatalogEntry entry,
        long generation) =>
        new Progress<ModelTransferProgress>(update =>
        {
            // Progress<T> queues on the WPF synchronization context. A callback
            // reported by a cancelled install can therefore arrive after a retry
            // has reset the bar; only the active generation may mutate it.
            if (generation != _activeTransferGeneration || !_busy) return;
            var total = update.TotalBytes ?? entry.SizeBytes;
            if (total is > 0)
            {
                TransferBar.IsIndeterminate = false;
                TransferBar.Value = Math.Min(100,
                    update.ReceivedBytes * 100.0 / total.Value);
                ProgressLabel.Text =
                    $"{entry.Name} · {Bytes(update.ReceivedBytes)} / {Bytes(total)}";
            }
            else
            {
                TransferBar.IsIndeterminate = true;
                ProgressLabel.Text = $"{entry.Name} · {Bytes(update.ReceivedBytes)}";
            }
        });

    private async void BeginVerify(ModelCatalogEntry entry, string version)
    {
        if (_store is null || _busy) return;
        _busy = true;
        RowsPanel.IsEnabled = false;
        try
        {
            var report = await Task.Run(() => _store.Verify(entry, version, true));
            NoticeText.Text = report.Ok
                ? $"{entry.Name} {version}: checksums match."
                : $"Verification failed: {report.Problems.FirstOrDefault()?.File} " +
                  $"({report.Problems.FirstOrDefault()?.Reason})";
        }
        catch (Exception error)
        {
            NoticeText.Text = Describe(error);
        }
        finally
        {
            _busy = false;
            await RefreshAsync();
        }
    }

    private async void BeginActivate(ModelCatalogEntry entry, string version)
    {
        if (_store is null || _busy) return;
        _busy = true;
        RowsPanel.IsEnabled = false;
        try
        {
            await Task.Run(() => _store.Activate(entry, version));
            NoticeText.Text = $"{entry.Name} now uses version {version}.";
        }
        catch (Exception error)
        {
            NoticeText.Text = Describe(error);
        }
        finally
        {
            _busy = false;
            await RefreshAsync();
        }
    }

    private async void BeginRemove(ModelRecord record, string version)
    {
        if (_store is null || _busy) return;
        var only = record.Versions.Count <= 1;
        if (MessageBox.Show(this,
                $"Version {version} is deleted from this PC. You can download it again later.",
                $"Remove {record.Entry.Name}?", MessageBoxButton.OKCancel,
                MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;
        _busy = true;
        RowsPanel.IsEnabled = false;
        try
        {
            await Task.Run(() =>
            {
                if (only) _store.DeleteAll(record.Entry);
                else _store.Delete(record.Entry, version);
            });
            NoticeText.Text = $"{record.Entry.Name} was removed.";
        }
        catch (Exception error)
        {
            NoticeText.Text = Describe(error);
        }
        finally
        {
            _busy = false;
            await RefreshAsync();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _installCancel?.Cancel();

    private void Done_Click(object sender, RoutedEventArgs e) => Close();

    private static string Describe(Exception error) =>
        error is OperationCanceledException
            ? "Cancelled. Nothing was installed."
            : error is ModelStoreError model
                ? model.Code switch
                {
                    "E_CANCELLED" => "Download cancelled. Nothing was installed.",
                    "E_MODEL_LEASED" =>
                        "This version is in use by a running job or another window.",
                    _ => model.Message,
                }
                : error.Message;

    private string Capabilities(ModelCatalogEntry entry) =>
        string.Join(" · ", entry.Capabilities.Select(capability => capability switch
        {
            "mask.click" => "Selection",
            "upscale.2x" or "upscale.4x" => "Upscaling",
            "inpaint.spot" or "inpaint.object" => "Healing",
            "generative.edit" or "generative.reimagine" => "Generative editing",
            _ => capability,
        }).Distinct());

    private static TextBlock Line(string text, string brush, double size) => new()
    {
        Text = text,
        FontSize = size,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 2, 0, 0),
        Foreground = (Brush)Application.Current.FindResource(brush),
    };

    private static Button Chip(string text, RoutedEventHandler click)
    {
        var button = new Button
        {
            Content = text,
            Style = (Style)Application.Current.FindResource("ToolButton"),
            Margin = new Thickness(6, 0, 0, 0),
        };
        button.Click += click;
        return button;
    }

    private static string Bytes(long? bytes)
    {
        if (bytes is not > 0) return "size unknown";
        string[] units = { "B", "KB", "MB", "GB", "TB" };
        var value = (double)bytes.Value;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{value:0} {units[unit]}" : $"{value:0.0} {units[unit]}";
    }
}
