using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text.Json.Nodes;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using RetouchStudio.Core.Imaging;
using RetouchStudio.Core.Project;
using RetouchStudio.Core.Render;
using RetouchStudio.Imaging;

namespace RetouchStudio.App;

/// <summary>One slider: the document key, the label and the -100…100 value.</summary>
public sealed class AdjustmentItem : INotifyPropertyChanged
{
    private static readonly Dictionary<string, string> Labels = new()
    {
        ["exposure"] = "Exposure",
        ["contrast"] = "Contrast",
        ["blacks"] = "Blacks",
        ["whites"] = "Whites",
        ["saturation"] = "Saturation",
        ["vibrance"] = "Vibrance",
        ["warmth"] = "Warmth",
        ["clarity"] = "Clarity",
        ["vignette"] = "Vignette",
    };

    private double _value;

    public AdjustmentItem(string key, Action<AdjustmentItem> changed)
    {
        Key = key;
        Label = Labels.TryGetValue(key, out var label) ? label : key;
        Changed = changed;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Key { get; }
    public string Label { get; }
    private Action<AdjustmentItem> Changed { get; }

    public double Value
    {
        get => _value;
        set
        {
            var rounded = Math.Round(value, 1);
            if (Math.Abs(_value - rounded) < 1e-9)
            {
                return;
            }
            _value = rounded;
            Raise(nameof(Value));
            Raise(nameof(ValueText));
            Changed(this);
        }
    }

    public string ValueText =>
        (_value > 0 ? "+" : "") + _value.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>Sets the value without reporting a change, for undo and load.</summary>
    public void SetSilently(double value)
    {
        _value = Math.Round(value, 1);
        Raise(nameof(Value));
        Raise(nameof(ValueText));
    }

    private void Raise(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// The window's state: the open session, the preview pixels and the debounced
/// edit→render→commit loop. Pixels live in the shared core; this class only
/// moves them between the document, the preview and the filesystem.
/// </summary>
public sealed class EditorViewModel : INotifyPropertyChanged
{
    private const int PreviewLongEdge = 1600;

    private readonly WindowsImageCodec _codec = new();
    private readonly DispatcherTimer _renderTimer;
    private readonly DispatcherTimer _commitTimer;
    private readonly RecoveryStore _recovery = new(RecoveryDirectory);
    private ProjectSession? _session;
    private PixelBuffer? _previewSource;
    private PixelBuffer16? _previewSource16;
    private int _sourceWidth;
    private int _sourceHeight;
    private int _renderToken;
    private bool _commitPending;
    private bool _loading;
    private BitmapSource? _preview;
    private BitmapSource? _originalPreview;
    private bool _isPeekingOriginal;
    private PointCollection? _histogramRed;
    private PointCollection? _histogramGreen;
    private PointCollection? _histogramBlue;
    private PointCollection? _histogramLuma;
    private string _status = "Open a photo to begin.";
    private string _dimensionText = "";
    private bool _canUndo;
    private bool _canRedo;
    private bool _isDirty;
    private double _straightenAngle;
    private string _exportFormat = "jpeg";
    private double _exportQuality = 0.92;
    private int _exportLongEdge;
    private bool _keepSourceMetadata;
    private bool _aiUpscaleRequested;
    private AiRuntimeService? _aiRuntime;
    private readonly object _aiRuntimeGate = new();
    private bool _aiRuntimeDisposed;
    // Set when a provisioning change arrives while an export or batch owns the
    // runtime; flushed the moment the operation releases it (both finallys).
    private bool _aiRebindPending;
    private string? _aiUpscaleActivity;
    private string _cropLabel = "Original";
    private bool _isCropping;
    private CancellationTokenSource? _batchCancellation;
    private bool _isBatchRunning;
    private CancellationTokenSource? _exportCancellation;
    private bool _isExportRunning;

    public EditorViewModel()
    {
        Adjustments = new ObservableCollection<AdjustmentItem>(
            DocumentModel.GlobalAdjustmentNames.Select(
                key => new AdjustmentItem(key, OnAdjustmentChanged)));

        _renderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        _renderTimer.Tick += async (_, _) =>
        {
            _renderTimer.Stop();
            await RenderPreviewAsync();
        };

        _commitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
        _commitTimer.Tick += (_, _) =>
        {
            _commitTimer.Stop();
            FlushCommit();
        };
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<AdjustmentItem> Adjustments { get; }

    /// <summary>
    /// The bitmap on the canvas: the edited preview, or the untouched photo
    /// while the owner holds the compare key.
    /// </summary>
    public BitmapSource? Preview =>
        _isPeekingOriginal && _originalPreview is not null ? _originalPreview : _preview;

    /// <summary>
    /// Hold-to-compare, as the macOS canvas does with the space bar. The
    /// original is the photo as decoded — no crop, no turn, no adjustments.
    /// </summary>
    public bool IsPeekingOriginal
    {
        get => _isPeekingOriginal;
        set
        {
            if (_isPeekingOriginal == value)
            {
                return;
            }
            if (value && _originalPreview is null)
            {
                return;
            }
            _isPeekingOriginal = value;
            Raise(nameof(Preview));
            Raise(nameof(IsPeekingOriginal));
        }
    }

    /// <summary>
    /// The untouched photo at preview size, for the hold-Space peek and the
    /// before/after split. Null until the first render of an opened photo.
    /// </summary>
    public BitmapSource? OriginalPreview => _originalPreview;

    /// <summary>Whether a compare peek is available right now.</summary>
    public bool CanPeekOriginal =>
        _session is not null && _originalPreview is not null && !_isCropping;
    /// <summary>
    /// The live histogram of the rendered preview, one normalized curve per
    /// channel plus luma, in a 256-wide 100-high drawing space the panel
    /// stretches to its own width.
    /// </summary>
    public PointCollection? HistogramRed
    {
        get => _histogramRed;
        private set => Set(ref _histogramRed, value);
    }

    public PointCollection? HistogramGreen
    {
        get => _histogramGreen;
        private set => Set(ref _histogramGreen, value);
    }

    public PointCollection? HistogramBlue
    {
        get => _histogramBlue;
        private set => Set(ref _histogramBlue, value);
    }

    public PointCollection? HistogramLuma
    {
        get => _histogramLuma;
        private set => Set(ref _histogramLuma, value);
    }

    public string Status
    {
        get => _status;
        private set => Set(ref _status, value);
    }

    /// <summary>
    /// Puts one sentence on the status line for an event the shell, not the document,
    /// noticed. macOS does the same: <c>EditorModel.statusToken</c> carries the text,
    /// and only the failures that need a decision leave the pill. The window needs the
    /// door open because a recent row can go missing between two launches, which is a
    /// fact about the folder rather than about the photo being edited.
    /// </summary>
    public void ReportStatus(string text) => Status = text;

    /// <summary>True while a batch export is running; enables its Cancel button.</summary>
    public bool IsBatchRunning
    {
        get => _isBatchRunning;
        private set
        {
            if (value == _isBatchRunning)
            {
                return;
            }
            Set(ref _isBatchRunning, value);
            Raise(nameof(CanStartExport));
            Raise(nameof(CanStartBatch));
        }
    }

    /// <summary>True while a single export is running; enables its Cancel button.</summary>
    public bool IsExportRunning
    {
        get => _isExportRunning;
        private set
        {
            if (value == _isExportRunning)
            {
                return;
            }
            Set(ref _isExportRunning, value);
            Raise(nameof(CanStartExport));
            Raise(nameof(CanStartBatch));
        }
    }

    /// <summary>
    /// An export and a batch never overlap, so each start button is enabled
    /// only while neither is running.
    ///
    /// Export additionally needs a photo. <c>TopBar.swift:164</c> carries
    /// <c>.disabled(!model.hasImage || model.isOperationBlocking)</c>, and the same line's fill
    /// (<c>:159</c>, accent only while <c>hasImage</c>) is the reason the reference's pill is dimmed
    /// in an empty window - which our <c>RsExportPill</c> template already reproduces through its
    /// <c>IsEnabled=False</c> trigger. Without this term the pill stood bright and clickable with
    /// nothing open, the one control in the empty shell that promised an action it did not have.
    /// Batch keeps no such term on purpose: it walks a folder, so it needs no open photo.
    /// </summary>
    public bool CanStartExport => HasDocument && !_isExportRunning && !_isBatchRunning;

    public bool CanStartBatch => !_isExportRunning && !_isBatchRunning;

    public string DimensionText
    {
        get => _dimensionText;
        private set
        {
            if (_dimensionText == value)
            {
                return;
            }

            _dimensionText = value;
            Raise(nameof(DimensionText));
            Raise(nameof(HasDimensions));
        }
    }

    /// <summary>
    /// Whether the canvas has a real size to show, which is what the status pill's dimension half
    /// answers. The pill is the reference's <c>ZoomStatusPill</c> (<c>CompareCanvas.swift:490-496</c>),
    /// where the secondary line is an <c>if let</c> over the dimensions rather than an always-present
    /// label, so an empty state shows only the word and not a stray separator. The host's converter
    /// reads a boolean (<c>Design/ShellControls.cs</c>, <c>ShellStateConverter</c>) and a string cannot
    /// drive it, so the emptiness is decided here where the value is written.
    /// </summary>
    public bool HasDimensions => _dimensionText.Length > 0;

    public bool CanUndo
    {
        get => _canUndo;
        private set => Set(ref _canUndo, value);
    }

    public bool CanRedo
    {
        get => _canRedo;
        private set => Set(ref _canRedo, value);
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set => Set(ref _isDirty, value);
    }

    public bool HasDocument => _session is not null;

    /// <summary>Edits from a macOS project that this host would drop on export.</summary>
    public IReadOnlyList<string> UnsupportedEdits =>
        _session?.Document.UnsupportedEdits ?? Array.Empty<string>();

    public string? ProjectPath => _session?.ProjectPath;

    /// <summary>File name without extension, for save and export defaults.</summary>
    public string ImageName =>
        _session is null ? "photo" : Path.GetFileNameWithoutExtension(_session.ImagePath);

    public string Title
    {
        get
        {
            var name = _session is null ? "" : Path.GetFileName(_session.ImagePath);
            var marker = IsDirty ? " •" : "";
            return (name.Length == 0 ? "Retouch Studio" : $"{name}{marker} — Retouch Studio");
        }
    }

    public double StraightenAngle
    {
        get => _straightenAngle;
        set
        {
            var rounded = Math.Round(value, 1);
            if (Math.Abs(_straightenAngle - rounded) < 1e-9 || _session is null)
            {
                return;
            }
            _straightenAngle = rounded;
            Raise(nameof(StraightenAngle));
            _session.Document.Orientation =
                _session.Document.Orientation.WithAngle(rounded);
            ScheduleCommit();
            ScheduleRender();
        }
    }

    public string ExportFormat
    {
        get => _exportFormat;
        set
        {
            var format = string.IsNullOrWhiteSpace(value) ? "jpeg" : value;
            if (_exportFormat == format)
            {
                return;
            }
            _exportFormat = format;
            Raise(nameof(ExportFormat));
            if (_session is not null)
            {
                _session.Document.ExportFormat = format;
                ScheduleCommit();
            }
        }
    }

    public double ExportQuality
    {
        get => _exportQuality;
        set
        {
            var quality = Math.Round(value, 2);
            if (Math.Abs(_exportQuality - quality) < 1e-9)
            {
                return;
            }
            _exportQuality = quality;
            Raise(nameof(ExportQuality));
            if (_session is not null)
            {
                _session.Document.ExportQuality = quality;
                ScheduleCommit();
            }
        }
    }

    public int ExportLongEdge
    {
        get => _exportLongEdge;
        set
        {
            if (_exportLongEdge == value)
            {
                return;
            }
            _exportLongEdge = value;
            Raise(nameof(ExportLongEdge));
            Raise(nameof(LongEdgeIndex));
            if (_session is not null)
            {
                _session.Document.ExportLongEdge = value > 0 ? value : null;
                ScheduleCommit();
            }
        }
    }

    /// <summary>
    /// The export long edge as the panel's four choices: 0 original, 1 4096,
    /// 2 2048, 3 1080. Binding the index, not just the value, is what makes an
    /// opened project show the setting it carries. Both apps write only these
    /// choices, so an off-list value from a hand-edited file shows Original
    /// while the export keeps the file's own value.
    /// </summary>
    public int LongEdgeIndex
    {
        get => _exportLongEdge switch
        {
            4096 => 1,
            2048 => 2,
            1080 => 3,
            _ => 0,
        };
        set => ExportLongEdge = value switch
        {
            1 => 4096,
            2 => 2048,
            3 => 1080,
            _ => 0,
        };
    }

    /// <summary>
    /// Off by default: an export carries only the resolution unless the owner
    /// asks for the camera, capture and GPS keys. It is a per-export choice,
    /// not a project field, so the shared document does not grow a key that
    /// macOS would have to preserve.
    /// </summary>
    public bool KeepSourceMetadata
    {
        get => _keepSourceMetadata;
        set
        {
            if (_keepSourceMetadata == value)
            {
                return;
            }
            _keepSourceMetadata = value;
            Raise(nameof(KeepSourceMetadata));
        }
    }

    /// <summary>
    /// The export panel's AI upscale request. Constructing the runtime service
    /// starts nothing; the panel state is refreshed once per adopted document
    /// (see <see cref="AdoptAsync"/>), and ticking the box refreshes again. The
    /// worker itself only starts inside the service once the model config
    /// verifies — a probe against an unverified setup launches nothing.
    /// </summary>
    public bool AiUpscaleRequested
    {
        get => _aiUpscaleRequested;
        set
        {
            if (_aiUpscaleRequested == value)
            {
                return;
            }
            _aiUpscaleRequested = value;
            Raise(nameof(AiUpscaleRequested));
            if (value)
            {
                _ = RefreshAiUpscaleAsync();
            }
        }
    }

    /// <summary>
    /// True only while the live capability report says upscale.4x is supported
    /// against a verified local model — the same source of truth as the status
    /// text, never a separate static table.
    /// </summary>
    public bool CanUseAiUpscale => AiRuntime.IsAvailable;

    /// <summary>
    /// One honest sentence about the AI upscale: the capability report's own
    /// reason when it cannot run, the model id when it can, and the live tile
    /// count while a pass runs. The ModelDownloading wording can never appear
    /// because the service has no download path and never enters that state.
    /// </summary>
    public string AiUpscaleStatus
    {
        get
        {
            if (_aiUpscaleActivity is not null)
            {
                return _aiUpscaleActivity;
            }
            var runtime = AiRuntime;
            var reason = runtime.StateReason;
            return runtime.State switch
            {
                AiRuntimeState.Available =>
                    "AI upscale 4× is ready" +
                    (runtime.UpscaleRecord?.ModelId is { } model
                        ? $" ({model}, {runtime.UpscaleRecord.ModelVersion})."
                        : "."),
                AiRuntimeState.ProviderMissing =>
                    $"This machine cannot run the local AI provider: {reason}",
                AiRuntimeState.RuntimeUnavailable =>
                    $"The local AI runtime is unavailable: {reason}",
                _ =>
                    $"AI upscale 4× is not available: {reason
                        ?? "the model is not installed."}",
            };
        }
    }

    private AiRuntimeService AiRuntime
    {
        get
        {
            var existing = Volatile.Read(ref _aiRuntime);
            if (existing is not null)
            {
                return existing;
            }
            // R4: ownership is race-free - the lock guarantees at most one
            // instance is ever created, and DisposeAiAsync parks the same
            // disposed sentinel under the same lock, so neither this getter
            // nor an interleaved dispose can create an instance that no one
            // would reclaim.
            lock (_aiRuntimeGate)
            {
                return _aiRuntime ??= CreateAiRuntime();
            }
        }
    }

    /// <summary>
    /// The one runtime construction site for a live view model: launch options
    /// come from <see cref="BuildAiOptions"/>, so an installed, hash-verified
    /// catalog artifact arms the model, and everything else keeps the service
    /// on its default "not installed" behaviour. Constructing the service
    /// starts nothing.
    /// </summary>
    private static AiRuntimeService CreateAiRuntime() =>
        new(BuildAiOptions());

    /// <summary>
    /// Launch options for the AI runtime, in precedence order: an explicit
    /// RETOUCH_AI_UPSCALE_MODEL environment override always wins (the
    /// documented configuration channel, unchanged), and only when no model is
    /// configured does the app resolve the catalog's windows-x64 artifact
    /// through <see cref="UpscaleProvisioning"/> — installed, active and fully
    /// re-verified, or nothing. The scratch and worker settings keep their
    /// environment defaults either way. Public as the headless seam for the
    /// wiring tests; the UI path reaches it through the lazy runtime.
    /// </summary>
    public static AiRuntimeService.Options BuildAiOptions()
    {
        var options = AiRuntimeService.Options.FromEnvironment();
        if (string.IsNullOrWhiteSpace(options.ModelPath))
        {
            var located = UpscaleProvisioning.Resolve();
            if (located is not null)
            {
                options = options with
                {
                    ModelPath = located.Path,
                    ModelSha256 = located.Sha256,
                };
            }
        }
        // The inpaint (MI-GAN) artifact follows the same precedence: an explicit
        // RETOUCH_AI_INPAINT_MODEL environment override already loaded above wins,
        // and only when no inpaint model is configured does the app resolve the
        // catalog's windows-x64 migan-onnx artifact through InpaintProvisioning
        // — installed, active and fully re-verified, or nothing. It never gates
        // the launch; it rides on the same worker when the upscale model arms it.
        if (string.IsNullOrWhiteSpace(options.InpaintModelPath))
        {
            var inpaint = InpaintProvisioning.Resolve();
            if (inpaint is not null)
            {
                options = options with
                {
                    InpaintModelPath = inpaint.Path,
                    InpaintModelSha256 = inpaint.Sha256,
                };
            }
        }
        return options;
    }

    /// <summary>
    /// Re-evaluate AI provisioning after the model set changed (an install or
    /// removal through the Model Manager). Drops the lazily-built runtime so
    /// the next read constructs one against the current store state, disposes
    /// the previous instance's worker if it had started one, and refreshes the
    /// panel. Deferred while an export or batch is running (the in-flight job
    /// owns the current runtime) and flushed when it finishes. Never throws
    /// into the UI: this runs fire-and-forget from the manager dialog.
    /// </summary>
    public async Task RebindAiRuntimeAsync()
    {
        try
        {
            if (Volatile.Read(ref _aiRuntimeDisposed))
            {
                return;
            }
            if (IsExportRunning || IsBatchRunning)
            {
                _aiRebindPending = true;
                return;
            }
            AiRuntimeService? stale;
            lock (_aiRuntimeGate)
            {
                if (Volatile.Read(ref _aiRuntimeDisposed))
                {
                    return;
                }
                stale = _aiRuntime;
                _aiRuntime = null;
            }
            if (stale is not null)
            {
                // Reclaim the old instance's worker and scratch outside the
                // lock; a failed teardown of a replaced runtime must not stop
                // the new one from being constructed on the next read.
                try
                {
                    await stale.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception)
                {
                }
            }
            await RefreshAiUpscaleAsync();
        }
        catch (Exception)
        {
            // Provisioning is advisory: worst case the panel keeps the last
            // honest answer until the next refresh.
        }
    }

    /// <summary>
    /// Flush a rebind deferred by a running export or batch. Called from both
    /// operation finallys, after the busy flag has already dropped.
    /// </summary>
    private void FlushAiRebindIfNeeded()
    {
        if (!_aiRebindPending)
        {
            return;
        }
        _aiRebindPending = false;
        _ = RebindAiRuntimeAsync();
    }

    /// <summary>
    /// Asks the runtime service for its current answer and republishes the
    /// panel state. Exceptions stay inside the service state machine: refresh
    /// itself never faults the UI.
    /// </summary>
    public async Task RefreshAiUpscaleAsync()
    {
        try
        {
            await AiRuntime.RefreshAsync();
        }
        catch (Exception)
        {
            // The service recorded the failure in State/StateReason already.
        }
        Raise(nameof(CanUseAiUpscale));
        Raise(nameof(AiUpscaleStatus));
    }

    /// <summary>
    /// Deterministically disposes the AI runtime this view model owns
    /// (MINOR-8): the contained worker is shut down and the owned scratch root
    /// under %TEMP% is removed. Idempotent, and safe when the runtime was never
    /// created — a disposed instance is kept in the lazy slot, so no property
    /// read after disposal can construct a new service; reads answer the
    /// unavailable state honestly (CanUseAiUpscale false, the status line says
    /// the runtime has been disposed, nothing throws). Callers must have
    /// cancelled and awaited any running export or batch first: the window's
    /// closing path already does.
    /// </summary>
    public async ValueTask DisposeAiAsync()
    {
        if (Volatile.Read(ref _aiRuntimeDisposed))
        {
            return;
        }
        Volatile.Write(ref _aiRuntimeDisposed, true);
        // The sentinel: when no instance exists yet, construct-then-dispose one
        // so the lazy getter below has a disposed instance to hand out for the
        // rest of the process's life. Construction starts nothing, so disposing
        // a never-started service is only a state reset. The same lock as the
        // getter serialises the two, so exactly one instance exists either way.
        AiRuntimeService runtime;
        lock (_aiRuntimeGate)
        {
            runtime = _aiRuntime ??= new AiRuntimeService();
        }
        // ConfigureAwait(false) is required here, not just inside the service:
        // MainWindow.OnClosed joins this task with a blocking Wait on the UI
        // thread, so a caller-frame continuation posted back to the WPF
        // dispatcher could never run and the wait would always burn its full
        // bound once a worker had been started (CR F1).
        await runtime.DisposeAsync().ConfigureAwait(false);
    }

    private void SetAiUpscaleActivity(string? text)
    {
        _aiUpscaleActivity = text;
        Raise(nameof(AiUpscaleStatus));
    }

    public string CropLabel
    {
        get => _cropLabel;
        private set => Set(ref _cropLabel, value);
    }

    /// <summary>
    /// While the crop overlay is open the preview shows the whole photo, so the
    /// frame the owner drags and the picture under it share coordinates.
    /// </summary>
    public bool IsCropping
    {
        get => _isCropping;
        set
        {
            if (_isCropping == value)
            {
                return;
            }
            _isCropping = value;
            if (value)
            {
                _isPeekingOriginal = false;
            }
            Raise(nameof(IsCropping));
            Raise(nameof(Preview));
            Raise(nameof(CanPeekOriginal));
            ScheduleRender();
        }
    }

    public CropValue? CurrentCrop => _session?.Document.Crop;

    /// <summary>Pixel size of a draft crop, for the overlay's live readout.</summary>
    public string CropPixelText(CropValue crop)
    {
        var size = CropGeometry.PixelSize(crop, _sourceWidth, _sourceHeight,
                             _session?.Document.Orientation.QuarterTurns ?? 0);
        return $"{size.Width:N0} × {size.Height:N0}";
    }

    /// <summary>Writes a crop the owner drew; the preview returns to it.</summary>
    public void ApplyCustomCrop(CropValue crop)
    {
        if (_session is null)
        {
            return;
        }
        _session.Document.Crop = CropGeometry.Clamp(crop);
        CropLabel = "Custom";
        ScheduleCommit();
        ScheduleRender();
    }

    public async Task OpenImageAsync(string imagePath)
    {
        var session = ProjectSession.Create(imagePath);
        await AdoptAsync(session);
        Status = $"{Path.GetFileName(imagePath)} opened.";
    }

    public async Task OpenProjectAsync(string projectPath)
    {
        var session = ProjectSession.Open(projectPath);
        var imagePath = session.ImagePath;
        if (string.IsNullOrEmpty(imagePath) || !File.Exists(imagePath))
        {
            session.Dispose();
            throw new FileNotFoundException(
                "the project's photo is not at the recorded path", imagePath);
        }
        await AdoptAsync(session);
        var unrendered = session.Document.UnsupportedEdits;
        Status = unrendered.Count == 0
            ? $"{Path.GetFileName(projectPath)} opened."
            : $"{Path.GetFileName(projectPath)} opened; this version cannot show " +
              $"{string.Join(", ", unrendered)}.";
    }

    public void Save(string projectPath)
    {
        FlushCommit();
        if (_session is not null)
        {
            _session.Save(projectPath);
            _recovery.RemoveWorking(_session.ImagePath);
        }
        RefreshState();
        Status = $"Saved {Path.GetFileName(projectPath)}.";
    }

    /// <summary>
    /// Where autosave copies live. The environment override exists so the QA
    /// driver can point a run at a scratch folder.
    /// </summary>
    public static string RecoveryDirectory
    {
        get
        {
            var overridden = Environment.GetEnvironmentVariable("RETOUCHSTUDIO_RECOVERY");
            return string.IsNullOrEmpty(overridden)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                               "Retouch Studio", "Recovery")
                : overridden;
        }
    }

    /// <summary>
    /// Lifts the crashed session into a candidate and lists every unresolved
    /// copy, oldest first. Called once at launch, before a document exists.
    /// </summary>
    public IReadOnlyList<RecoveryStore.Candidate> PrepareRecovery() =>
        _recovery.PrepareForLaunch();

    /// <summary>
    /// Opens the candidate's document. False when the copy could not be
    /// restored, in which case it stays offered for the next launch.
    /// </summary>
    public async Task<bool> RestoreRecoveryAsync(RecoveryStore.Candidate candidate)
    {
        CloseSession();
        if (!_recovery.Restore(candidate))
        {
            return false;
        }
        if (_recovery.ReadWorking() is not { } snapshot)
        {
            return false;
        }
        var session = ProjectSession.FromRecovery(snapshot.Project, snapshot.Context);
        await AdoptAsync(session);
        Status = $"Recovered the unsaved changes from " +
                 $"{candidate.Snapshot.SavedAt.ToLocalTime():g}.";
        return true;
    }

    public void DiscardRecovery(RecoveryStore.Candidate candidate) =>
        _recovery.Discard(candidate);

    public async Task<string> ExportAsync(string destination)
    {
        if (_session is null)
        {
            throw new InvalidOperationException("there is no open document");
        }
        if (IsBatchRunning)
        {
            throw new InvalidOperationException("a batch export is already running");
        }
        FlushCommit();
        using var cancellation = new CancellationTokenSource();
        _exportCancellation = cancellation;
        IsExportRunning = true;
        var aiRequested = _aiUpscaleRequested;
        try
        {
            if (aiRequested && !AiRuntime.IsAvailable)
            {
                // One refresh attempt so the refusal reason is current, not a
                // stale cached answer, before the export says no.
                await RefreshAiUpscaleAsync();
            }
            var progress = aiRequested
                ? new Progress<AiUpscaleProgress>(p => SetAiUpscaleActivity(
                    $"AI upscaling 4×: tile {p.Done} of {p.Tiles}."))
                : null;
            var plan = await ExportRunner.ExportAsync(_session, _codec, destination,
                                                     _exportFormat, _exportQuality,
                                                     _exportLongEdge,
                                                     stripPrivacyMetadata: !_keepSourceMetadata,
                                                     aiUpscale: aiRequested,
                                                     upscaler: aiRequested
                                                         ? AiRuntime : null,
                                                     upscaleProgress: progress,
                                                     cancellationToken: cancellation.Token);
            Status = $"Exported {Path.GetFileName(destination)} " +
                     $"({plan.Format}, {plan.BitsPerChannel}-bit)" +
                     (aiRequested
                         ? plan.Upscales ? " with a 4× AI upscale."
                             : "; the 4× AI pass does not apply at this size."
                         : ".");
            if (aiRequested)
            {
                SetAiUpscaleActivity(null);
            }
            return destination;
        }
        catch (OperationCanceledException)
        {
            Status = "Export cancelled.";
            if (aiRequested)
            {
                SetAiUpscaleActivity("AI upscaling 4× was cancelled.");
            }
            throw;
        }
        catch (AiUpscaleUnavailableException error)
        {
            Status = $"Export stopped: {error.Message}";
            if (aiRequested)
            {
                SetAiUpscaleActivity(null);
            }
            throw;
        }
        finally
        {
            IsExportRunning = false;
            _exportCancellation = null;
            FlushAiRebindIfNeeded();
        }
    }

    /// <summary>
    /// Exports a selection with the open document's edits. Every file takes the
    /// single-export path and the results are reported one by one, so a file
    /// that fails does not stop the rest. A cancel takes effect before the next
    /// file starts, because the file in flight is already being written.
    /// With the AI upscale requested the whole batch refuses by type before
    /// any file starts when the runtime cannot run; once running, each file's
    /// own size decides whether the pass applies, and the item results say so.
    /// </summary>
    public async Task<IReadOnlyList<BatchExportItem>> BatchExportAsync(
        IReadOnlyList<string> sources, string destinationDirectory)
    {
        if (_session is null)
        {
            throw new InvalidOperationException("there is no open document");
        }
        if (IsExportRunning)
        {
            throw new InvalidOperationException("an export is already running");
        }
        if (sources.Count == 0)
        {
            throw new InvalidOperationException("no photos were selected");
        }
        var aiRequested = _aiUpscaleRequested;
        if (aiRequested && !AiRuntime.IsAvailable)
        {
            // One refresh so the refusal is the current truth, then the whole
            // batch is refused before the first file starts: asking for model
            // pixels and silently getting none for photo number one would be
            // the dishonest half-batch the single export already refuses.
            await RefreshAiUpscaleAsync();
        }
        if (aiRequested && !AiRuntime.IsAvailable)
        {
            var reason = AiRuntime.UnavailableReason
                ?? "the AI runtime is not available";
            Status = $"Batch export stopped: {reason}";
            throw new AiUpscaleUnavailableException(reason);
        }
        FlushCommit();
        var total = sources.Count;
        var done = 0;
        using var cancellation = new CancellationTokenSource();
        _batchCancellation = cancellation;
        IsBatchRunning = true;
        try
        {
            var results = await BatchExporter.ExportAsync(
                _session.Document, _codec,
                new BatchExportRequest(sources, destinationDirectory, _exportFormat,
                                       _exportQuality, _exportLongEdge,
                                       !_keepSourceMetadata,
                                       aiRequested,
                                       aiRequested ? AiRuntime : null,
                                       aiRequested
                                           ? new Progress<AiUpscaleProgress>(p =>
                                               SetAiUpscaleActivity(
                                                   $"AI upscaling 4×: tile {p.Done} of "
                                                   + $"{p.Tiles}."))
                                           : null),
                new Progress<BatchExportItem>(_ =>
                {
                    done++;
                    Status = $"Exported {done} of {total}…";
                }),
                cancellation.Token);
            var exported = results.Count(item => item.Error is null);
            var upscaled = results.Count(item => item.AiUpscaled == true);
            var skippedBySize = results.Count(item => item.AiUpscaled == false);
            var folder = Path.GetFileName(destinationDirectory.TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            Status = results.Count < total
                ? $"Export cancelled after {results.Count} of {total} photos."
                : $"Exported {exported} of {results.Count} photos to {folder}."
                  + (aiRequested
                      ? $" The 4× AI pass ran for {upscaled} file(s); "
                        + $"{skippedBySize} file(s) were rendered without it "
                        + "because their requested size makes the pass pointless."
                      : string.Empty);
            return results;
        }
        finally
        {
            IsBatchRunning = false;
            _batchCancellation = null;
            if (aiRequested)
            {
                SetAiUpscaleActivity(null);
            }
            FlushAiRebindIfNeeded();
        }
    }

    /// <summary>Stops a running batch before its next file.</summary>
    public void CancelBatch() => _batchCancellation?.Cancel();

    /// <summary>
    /// Stops a running single export. The codec has no mid-write cancel point,
    /// so the current encode finishes; the export then stops before it
    /// publishes its file.
    /// </summary>
    public void CancelExport() => _exportCancellation?.Cancel();

    public void Undo()
    {
        if (_session is null)
        {
            return;
        }
        FlushCommit();
        if (_session.Undo())
        {
            LoadFromDocument();
            ScheduleRender();
        }
        RefreshState();
    }

    public void Redo()
    {
        if (_session is null)
        {
            return;
        }
        if (_session.Redo())
        {
            LoadFromDocument();
            ScheduleRender();
        }
        RefreshState();
    }

    public void Rotate(int quarterTurns)
    {
        if (_session is null)
        {
            return;
        }
        var document = _session.Document;
        document.Orientation = document.Orientation.WithQuarterTurn(quarterTurns);
        if (document.Crop is { } crop)
        {
            var turned = CropGeometry.Rotate(crop, quarterTurns);
            document.Crop = CropGeometry.IsFull(turned) ? null : turned;
            CropLabel = document.Crop is null ? "Original" : "Custom";
        }
        ScheduleCommit();
        ScheduleRender();
    }

    public void Flip()
    {
        if (_session is null)
        {
            return;
        }
        var document = _session.Document;
        document.Orientation = document.Orientation.WithFlip();
        if (document.Crop is { } crop)
        {
            document.Crop = CropGeometry.Mirror(crop);
            CropLabel = "Custom";
        }
        ScheduleCommit();
        ScheduleRender();
    }

    /// <summary>
    /// A centred crop at a fixed aspect; the freeform overlay is separate. The
    /// preset covers the common portrait and print ratios and writes the same
    /// normalized frame crop the macOS app reads. The preset names the finished
    /// frame's aspect, so where the frame is turned its aspect is the turned one.
    /// </summary>
    public void ApplyCrop(string preset)
    {
        if (_session is null || (_previewSource is null && _previewSource16 is null))
        {
            return;
        }
        var document = _session.Document;
        var crop = CropGeometry.Preset(preset, _sourceWidth, _sourceHeight,
                                       document.Orientation.QuarterTurns);
        document.Crop = crop;
        CropLabel = crop is null ? "Original" : preset;
        ScheduleCommit();
        ScheduleRender();
    }

    public void ResetAdjustments()
    {
        if (_session is null)
        {
            return;
        }
        foreach (var item in Adjustments)
        {
            item.SetSilently(0);
            _session.Document.SetAdjustment(item.Key, 0);
        }
        _session.Document.Orientation = _session.Document.Orientation.WithAngle(0);
        _straightenAngle = 0;
        Raise(nameof(StraightenAngle));
        ScheduleCommit();
        ScheduleRender();
    }

    public bool CanClose()
    {
        if (_session is null || !IsDirty)
        {
            return true;
        }
        var answer = System.Windows.MessageBox.Show(
            "The document has unsaved changes. Close anyway?",
            "Retouch Studio", System.Windows.MessageBoxButton.YesNo,
            System.Windows.MessageBoxImage.Warning);
        if (answer == System.Windows.MessageBoxResult.Yes && _session is not null)
        {
            // The owner chose to drop the edits, so the crash copy goes too;
            // otherwise the next launch would offer what was just refused.
            _recovery.RemoveWorking(_session.ImagePath);
        }
        return answer == System.Windows.MessageBoxResult.Yes;
    }

    private async Task AdoptAsync(ProjectSession session)
    {
        // Decode and resize before the old document is touched: a photo that
        // cannot be loaded must leave the open document, its recovery copy,
        // the sliders and the preview exactly as they were.
        PixelBuffer? previewSource = null;
        PixelBuffer16? previewSource16 = null;
        int width;
        int height;
        try
        {
            // A file that stores 16-bit samples previews through the 16-bit
            // pipeline, so the preview does not lose what the source has before
            // an adjustment can amplify it. Everything else stays 8-bit.
            if (await _codec.ReadBitDepthAsync(session.ImagePath) >= 16)
            {
                var wide = await _codec.Decode16Async(session.ImagePath);
                width = wide.Width;
                height = wide.Height;
                previewSource16 = await Task.Run(() => wide.ResizeLongEdge(PreviewLongEdge));
            }
            else
            {
                var narrow = await _codec.DecodeAsync(session.ImagePath);
                width = narrow.Width;
                height = narrow.Height;
                previewSource = await Task.Run(() => narrow.ResizeLongEdge(PreviewLongEdge));
            }
        }
        catch
        {
            // The window never adopted this session, so the failed load must
            // not leave its history handle open.
            session.Dispose();
            throw;
        }

        // The new document is ready to show, so the old one can go and the
        // slot can accept its successor.
        CloseSession();
        _sourceWidth = width;
        _sourceHeight = height;
        _previewSource = previewSource;
        _previewSource16 = previewSource16;

        _loading = true;
        try
        {
            _session = session;
            foreach (var item in Adjustments)
            {
                item.SetSilently(session.Document.Adjustment(item.Key));
            }
            _straightenAngle = Math.Round(session.Document.Orientation.Angle, 1);
            Raise(nameof(StraightenAngle));
            _exportFormat = session.Document.ExportFormat;
            _exportQuality = session.Document.ExportQuality;
            _exportLongEdge = session.Document.ExportLongEdge ?? 0;
            Raise(nameof(ExportFormat));
            Raise(nameof(ExportQuality));
            Raise(nameof(ExportLongEdge));
            Raise(nameof(LongEdgeIndex));
            CropLabel = session.Document.Crop is null ? "Original" : "Custom";
            Raise(nameof(HasDocument));
            // The export pill reads a photo's presence through CanStartExport, so the two are raised
            // together; one without the other leaves a live predicate showing a dead button.
            Raise(nameof(CanStartExport));
            Raise(nameof(Title));
        }
        finally
        {
            _loading = false;
        }

        await RenderPreviewAsync();
        await RenderOriginalPreviewAsync();
        RefreshState();
        // One bounded capability probe per adopted document. Without it the
        // panel's enablement could only change through the checkbox itself —
        // disabled until ticked, but tickable only after enabled, so a machine
        // that is ready would never show as ready. Never a timer: adoption is
        // the natural visibility point, and the service stays lazy.
        _ = RefreshAiUpscaleAsync();
    }

    private void CloseSession()
    {
        _renderTimer.Stop();
        _commitTimer.Stop();
        _commitPending = false;
        // Replacing the document drops its crash copy: the owner moved on
        // without restoring it, and the next document owns the slot.
        if (_session is not null)
        {
            _recovery.RemoveWorking(_session.ImagePath);
        }
        _session?.Dispose();
        _session = null;
        _previewSource = null;
        _previewSource16 = null;
        _sourceWidth = 0;
        _sourceHeight = 0;
        Set(ref _preview, null, nameof(Preview));
        _originalPreview = null;
        Raise(nameof(OriginalPreview));
        _isPeekingOriginal = false;
        SetHistogram(HistogramBins.Empty);
        DimensionText = "";
        Raise(nameof(HasDocument));
        Raise(nameof(CanStartExport));
        Raise(nameof(Title));
    }

    private void OnAdjustmentChanged(AdjustmentItem item)
    {
        if (_loading || _session is null)
        {
            return;
        }
        _session.Document.SetAdjustment(item.Key, item.Value);
        ScheduleCommit();
        ScheduleRender();
    }

    private void ScheduleRender()
    {
        _renderTimer.Stop();
        _renderTimer.Start();
    }

    private void ScheduleCommit()
    {
        _commitPending = true;
        IsDirty = true;
        Raise(nameof(Title));
        _commitTimer.Stop();
        _commitTimer.Start();
    }

    /// <summary>Records a pending slider or orientation edit as one undo step.</summary>
    public void FlushCommit()
    {
        _commitTimer.Stop();
        if (!_commitPending || _session is null)
        {
            return;
        }
        _session.Commit();
        _commitPending = false;
        RefreshState();
        Autosave();
    }

    /// <summary>Keeps a crash copy of the edits since the last save.</summary>
    private void Autosave()
    {
        if (_session is null || !IsDirty)
        {
            return;
        }
        _recovery.WriteWorking(_session.Recovery(DateTimeOffset.UtcNow), out _);
    }

    private async Task RenderPreviewAsync()
    {
        var source = _previewSource;
        var source16 = _previewSource16;
        if (_session is null || (source is null && source16 is null))
        {
            return;
        }
        var token = ++_renderToken;
        var document = _isCropping ? WithoutCrop(_session.Document) : _session.Document;

        var rendered = await Task.Run(() =>
        {
            var buffer = source16 is not null
                ? ExportRunner.RenderDocument16(source16, document).ToBgra8()
                : ExportRunner.RenderDocument(source!, document);
            return (Bitmap: ToBitmap(buffer), Bins: HistogramSampler.Sample(buffer));
        });

        if (token != _renderToken)
        {
            return;
        }
        Set(ref _preview, rendered.Bitmap, nameof(Preview));
        SetHistogram(rendered.Bins);
        var width = source?.Width ?? source16!.Width;
        var height = source?.Height ?? source16!.Height;
        DimensionText = $"{width}×{height} preview";
    }

    /// <summary>
    /// A copy of the document without its crop: the overlay drags a rectangle
    /// over the upright, uncropped frame the owner sees, exactly as macOS does,
    /// and the finished frame returns when the crop is applied.
    /// </summary>
    private static DocumentModel WithoutCrop(DocumentModel document)
    {
        var copy = new DocumentModel((JsonObject)document.Root.DeepClone());
        copy.Crop = null;
        return copy;
    }

    private void LoadFromDocument()
    {
        if (_session is null)
        {
            return;
        }
        _loading = true;
        try
        {
            foreach (var item in Adjustments)
            {
                item.SetSilently(_session.Document.Adjustment(item.Key));
            }
            _straightenAngle = Math.Round(_session.Document.Orientation.Angle, 1);
            Raise(nameof(StraightenAngle));
            CropLabel = _session.Document.Crop is null ? "Original" : "Custom";
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshState()
    {
        if (_session is null)
        {
            CanUndo = false;
            CanRedo = false;
            IsDirty = false;
            return;
        }
        var (canUndo, canRedo) = _session.HistoryFlags();
        CanUndo = canUndo;
        CanRedo = canRedo;
        IsDirty = _session.IsDirty();
        Raise(nameof(Title));
    }

    /// <summary>
    /// Renders the compare original once per open: the preview-sized source
    /// with no orientation, crop or adjustment, which is the photo as the
    /// decoder delivered it (EXIF rotation baked in).
    /// </summary>
    private async Task RenderOriginalPreviewAsync()
    {
        var source = _previewSource;
        var source16 = _previewSource16;
        var session = _session;
        if (session is null || (source is null && source16 is null))
        {
            _originalPreview = null;
            Raise(nameof(OriginalPreview));
            return;
        }
        var plain = new DocumentModel(new JsonObject());
        var bitmap = await Task.Run(() =>
        {
            if (source16 is not null)
            {
                return ToBitmap(ExportRunner.RenderDocument16(source16, plain).ToBgra8());
            }
            return ToBitmap(ExportRunner.RenderDocument(source!, plain));
        });
        if (!ReferenceEquals(_session, session))
        {
            return;
        }
        _originalPreview = bitmap;
        Raise(nameof(CanPeekOriginal));
        Raise(nameof(OriginalPreview));
    }

    /// <summary>
    /// Turns the sampled bins into curves for the panel. The drawing space is
    /// fixed at 256 wide by 100 high so the view only has to stretch it.
    /// </summary>
    private void SetHistogram(HistogramBins bins)
    {
        if (bins.IsEmpty)
        {
            HistogramRed = null;
            HistogramGreen = null;
            HistogramBlue = null;
            HistogramLuma = null;
            return;
        }
        HistogramRed = Curve(bins.Red);
        HistogramGreen = Curve(bins.Green);
        HistogramBlue = Curve(bins.Blue);
        HistogramLuma = Curve(bins.Luma);
    }

    private static PointCollection? Curve(double[] values)
    {
        if (values.Length < 2)
        {
            return null;
        }
        var step = 256.0 / (values.Length - 1);
        var points = new PointCollection(values.Length);
        for (var index = 0; index < values.Length; index++)
        {
            points.Add(new Point(index * step, 100 - values[index] * 100));
        }
        points.Freeze();
        return points;
    }

    private static BitmapSource ToBitmap(PixelBuffer buffer)
    {
        var bitmap = BitmapSource.Create(buffer.Width, buffer.Height, 96, 96,
                                         PixelFormats.Bgra32, null,
                                         buffer.Pixels, buffer.Width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return;
        }
        field = value;
        Raise(name);
    }

    private void Raise(string? name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
