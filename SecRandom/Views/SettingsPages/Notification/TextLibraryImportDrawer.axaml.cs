using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using FluentAvalonia.UI.Controls;
using MiniExcelLibs;
using SecRandom.Controls;
using SecRandom.Core.Abstraction;
using SecRandom.Core.Helpers.UI;
using SecRandom.Core.Models.Notification;
using SecRandom.Core.Services.Notification;
using SecRandom.Core.Services.Profiles;
using SecRandom.Services.RosterTransfer;
using SecRandom.Views;
using LR = SecRandom.Langs.SettingsPages.Notification.Texts.Resources;

namespace SecRandom.Views.SettingsPages.Notification;

/// <summary>
/// Imports fullscreen result templates from a spreadsheet column, pasted or file-based JSON, or another SecRandom device
/// through the shared roster transfer channels (quick QR, offline QR, session code).
/// </summary>
/// <remarks>
///     <para>
///         The three transfer channels are flat entries of the one source picker, exactly like the export
///         drawer's modes, so choosing "扫码快速导入 / 无网扫码导入 / 会话码导入" takes one click instead of
///         selecting a transfer category and then a second "传输方式" combo box inside it.
///     </para>
///     <para>
///         The spreadsheet source mirrors the roster import drawer: pick a file, choose the worksheet / header
///         row / data range through the shared <see cref="ListManagement.RosterImportRegionSelector" />, map the
///         文案 column, then review the preview. Reading the whole grid (instead of assuming column A) is what
///         lets a template table sit anywhere in the sheet, matching what users already learned in 名单管理.
///     </para>
/// </remarks>
public partial class TextLibraryImportDrawer : UserControl, INotifyPropertyChanged, IDrawerCloseAware
{
    private const string TableFileTypeName = "TextLibraryTable";
    private const int PreviewRowLimit = 20;

    /// <summary>表头行识别与文案列自动映射共用同一套关键字。</summary>
    private static readonly string[] HeaderCells = ["文案", "文本", "内容", "text", "template"];

    private readonly TextLibraryService _textLibraryService;
    private readonly RosterTransferService _transferService = IAppHost.GetService<RosterTransferService>();
    private readonly RosterSyncTransferService _syncTransferService = IAppHost.GetService<RosterSyncTransferService>();
    private readonly IRosterQrCameraCaptureFactory _qrCameraCaptureFactory =
        IAppHost.GetService<IRosterQrCameraCaptureFactory>();
    private readonly SettingsTransferQrService _settingsQrService = new();

    private TextLibraryImportModeOption _selectedImportModeOption;
    private TextLibraryJsonInputOption _selectedJsonInputOption;
    private IReadOnlyList<string> _pendingTemplates = [];
    private SettingsTransferQrService.SettingsTransferQrImportAccumulator? _offlineQrImport;
    private IRosterQrCameraCapture? _qrCameraCapture;
    private CancellationTokenSource? _qrScanCancellationTokenSource;
    private CancellationTokenSource? _sessionCodeCancellationTokenSource;
    private string? _temporaryFilePath;
    private string _statusText = string.Empty;
    private string _jsonText = string.Empty;
    private string _jsonFileText = string.Empty;
    private string _selectedJsonFileName = string.Empty;
    private string _jsonStatusText = string.Empty;
    private string _jsonErrorText = string.Empty;
    private bool _jsonStatusIsError;
    private bool _isScanning;
    private bool _isBusy;
    private bool _isDrawerClosed;

    // Spreadsheet state: the raw grid is the only source of column names and rows, exactly like the roster import.
    private IReadOnlyList<IReadOnlyList<string?>> _grid = [];
    private RosterImportTable _table = new([], []);
    private string[] _sheetNames = [];
    private string? _filePath;
    private string? _loadedSheetName;
    private string? _textColumn;
    private string _selectedFileName = LR.C_NoFileSelected;
    private string _previewErrorsText = string.Empty;

    public TextLibraryImportDrawer() : this(IAppHost.GetService<TextLibraryService>())
    {
    }

    public TextLibraryImportDrawer(TextLibraryService textLibraryService)
    {
        _textLibraryService = textLibraryService;
        ImportModes =
        [
            new TextLibraryImportModeOption(TextLibraryImportMode.Table, Text("M_SourceTable")),
            new TextLibraryImportModeOption(TextLibraryImportMode.Json, Text("M_SourceJson")),
            new TextLibraryImportModeOption(TextLibraryImportMode.QuickQr, Text("M_TransferQuickQr")),
            new TextLibraryImportModeOption(TextLibraryImportMode.OfflineQr, Text("M_TransferOfflineQr")),
            new TextLibraryImportModeOption(TextLibraryImportMode.SessionCode, Text("M_TransferSessionCode"))
        ];
        JsonInputOptions =
        [
            new TextLibraryJsonInputOption(TextLibraryJsonInputMode.Paste, Text("M_JsonPaste")),
            new TextLibraryJsonInputOption(TextLibraryJsonInputMode.File, Text("M_JsonFile"))
        ];
        _selectedImportModeOption = ImportModes[0];
        _selectedJsonInputOption = JsonInputOptions[0];
        _selectedJsonFileName = Text("C_NoFileSelected");
        DataContext = this;
        InitializeComponent();
        RegionSelector.RegionChanged += OnRegionChanged;
        RegionSelector.SheetSelectionChanged += OnSheetSelectionChanged;
    }

    private event PropertyChangedEventHandler? NotifyPropertyChanged;

    event PropertyChangedEventHandler? INotifyPropertyChanged.PropertyChanged
    {
        add => NotifyPropertyChanged += value;
        remove => NotifyPropertyChanged -= value;
    }

    public IReadOnlyList<TextLibraryImportModeOption> ImportModes { get; }

    public IReadOnlyList<TextLibraryJsonInputOption> JsonInputOptions { get; }

    public string JsonInputSourceLabel => Text("C_JsonInputSource");

    public string JsonFileSelectButtonText => Text("C_SelectJsonFile");

    public TextLibraryJsonInputOption SelectedJsonInputOption
    {
        get => _selectedJsonInputOption;
        set
        {
            if (value is null || value.Value == _selectedJsonInputOption.Value)
                return;
            _selectedJsonInputOption = value;
            OnPropertyChanged(nameof(SelectedJsonInputOption));
            OnPropertyChanged(nameof(IsJsonPasteSource));
            OnPropertyChanged(nameof(IsJsonFileSource));
            OnPropertyChanged(nameof(JsonCountText));
            ValidateJson();
        }
    }

    public TextLibraryImportModeOption SelectedImportModeOption
    {
        get => _selectedImportModeOption;
        set
        {
            if (value is null || ReferenceEquals(value, _selectedImportModeOption) ||
                value.Value == _selectedImportModeOption.Value)
                return;
            _selectedImportModeOption = value;
            OnPropertyChanged(nameof(SelectedImportModeOption));
            NotifyModeChanged();
            // Every source produces its own preview, so a leftover preview from the previous source must not
            // stay importable after switching (the 导入 button would otherwise import a source that is no longer
            // on screen). Transfer modes also own scan/session-code work that has to stop on the way out, and a
            // half-received offline QR session must not leak into the next attempt.
            ClearPendingTemplates();
            ResetTableState();
            CancelSessionCodeVerification();
            _offlineQrImport = null;
            NotifyOfflineQrStats();
            StatusText = string.Empty;
            _ = StopQrScannerAsync(keepStatus: true);
            if (IsJsonMode)
                ValidateJson();
        }
    }

    public bool IsTableMode => _selectedImportModeOption.Value == TextLibraryImportMode.Table;

    public bool IsJsonMode => _selectedImportModeOption.Value == TextLibraryImportMode.Json;

    public bool IsJsonPasteSource => _selectedJsonInputOption.Value == TextLibraryJsonInputMode.Paste;

    public bool IsJsonFileSource => _selectedJsonInputOption.Value == TextLibraryJsonInputMode.File;

    public bool IsQuickQrMode => _selectedImportModeOption.Value == TextLibraryImportMode.QuickQr;

    public bool IsOfflineQrMode => _selectedImportModeOption.Value == TextLibraryImportMode.OfflineQr;

    public bool IsSessionCodeMode => _selectedImportModeOption.Value == TextLibraryImportMode.SessionCode;

    /// <summary>Any of the three device-transfer sources, i.e. the whole QR/session-code panel.</summary>
    public bool IsQrMode => IsQuickQrMode || IsOfflineQrMode || IsSessionCodeMode;

    /// <summary>The two camera-based sources; a session code is typed, not scanned.</summary>
    public bool IsScannerMode => IsQuickQrMode || IsOfflineQrMode;

    public bool IsCameraPreviewSupported => _qrCameraCaptureFactory.IsPreviewSupported;

    public bool IsScanning
    {
        get => _isScanning;
        private set
        {
            if (_isScanning == value)
                return;
            _isScanning = value;
            OnPropertyChanged(nameof(IsScanning));
            OnPropertyChanged(nameof(ScanButtonText));
        }
    }

    public string ScanButtonText => IsScanning ? Text("C_StopScan") : Text("C_StartScan");

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (_isBusy == value)
                return;
            _isBusy = value;
            OnPropertyChanged(nameof(IsBusy));
            OnPropertyChanged(nameof(CanImport));
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (_statusText == value)
                return;
            _statusText = value;
            OnPropertyChanged(nameof(StatusText));
        }
    }

    /// <summary>Columns of the current import region; the 文案 column combo binds to this.</summary>
    public ObservableCollection<string> ColumnOptions { get; } = [];

    public string SelectedFileName
    {
        get => _selectedFileName;
        private set
        {
            if (_selectedFileName == value)
                return;
            _selectedFileName = value;
            OnPropertyChanged(nameof(SelectedFileName));
        }
    }

    public string? TextColumn
    {
        get => _textColumn;
        set
        {
            if (_textColumn == value)
                return;
            _textColumn = value;
            OnPropertyChanged(nameof(TextColumn));
            if (IsTableMode)
                RefreshTablePreview();
        }
    }

    public string JsonText
    {
        get => _jsonText;
        set
        {
            if (_jsonText == value)
                return;
            _jsonText = value ?? string.Empty;
            OnPropertyChanged(nameof(JsonText));
            OnPropertyChanged(nameof(JsonCountText));
            if (IsJsonPasteSource)
                ValidateJson();
        }
    }

    public string SelectedJsonFileName
    {
        get => _selectedJsonFileName;
        private set
        {
            if (_selectedJsonFileName == value)
                return;
            _selectedJsonFileName = value;
            OnPropertyChanged(nameof(SelectedJsonFileName));
        }
    }

    public string JsonCountText => string.Format(Text("C_JsonCountFormat"), ActiveJsonText.Length,
        TextLibraryImporter.MaxJsonImportChars);

    private string ActiveJsonText => IsJsonFileSource ? _jsonFileText : _jsonText;

    public string AiPromptText => TextLibraryPrompt.Build(LR.Culture ?? CultureInfo.CurrentUICulture);

    public string JsonStatusText
    {
        get => _jsonStatusText;
        private set
        {
            if (_jsonStatusText == value)
                return;
            _jsonStatusText = value;
            OnPropertyChanged(nameof(JsonStatusText));
        }
    }

    public string JsonErrorText
    {
        get => _jsonErrorText;
        private set
        {
            if (_jsonErrorText == value)
                return;
            _jsonErrorText = value;
            OnPropertyChanged(nameof(JsonErrorText));
        }
    }

    public bool JsonStatusIsError
    {
        get => _jsonStatusIsError;
        private set
        {
            if (_jsonStatusIsError == value)
                return;
            _jsonStatusIsError = value;
            OnPropertyChanged(nameof(JsonStatusIsError));
        }
    }

    public string SessionCode
    {
        get => this.FindControl<TextBox>("SessionCodeInput")?.Text ?? string.Empty;
        set
        {
            var textBox = this.FindControl<TextBox>("SessionCodeInput");
            if (textBox is not null && textBox.Text != value)
                textBox.Text = value;
        }
    }

    public string OfflineQrStatsText { get; private set; } = string.Empty;

    public ObservableCollection<TextLibraryImportPreviewRow> PreviewRows { get; } = [];

    public bool HasPreview => PreviewRows.Count > 0;

    public string PreviewSummary { get; private set; } = string.Empty;

    /// <summary>Row-level rejection reasons from the spreadsheet parse, one per line.</summary>
    public string PreviewErrorsText
    {
        get => _previewErrorsText;
        private set
        {
            if (_previewErrorsText == value)
                return;
            _previewErrorsText = value;
            OnPropertyChanged(nameof(PreviewErrorsText));
            OnPropertyChanged(nameof(PreviewHasErrors));
        }
    }

    public bool PreviewHasErrors => _previewErrorsText.Length > 0;

    public bool CanImport => _pendingTemplates.Count > 0 && !IsBusy;

    internal static string Text(string key) => LR.ResourceManager.GetString(key, LR.Culture) ?? key;

    private void OnPropertyChanged(string propertyName) =>
        NotifyPropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private void NotifyModeChanged()
    {
        OnPropertyChanged(nameof(IsTableMode));
        OnPropertyChanged(nameof(IsJsonMode));
        OnPropertyChanged(nameof(IsJsonPasteSource));
        OnPropertyChanged(nameof(IsJsonFileSource));
        OnPropertyChanged(nameof(IsQuickQrMode));
        OnPropertyChanged(nameof(IsOfflineQrMode));
        OnPropertyChanged(nameof(IsSessionCodeMode));
        OnPropertyChanged(nameof(IsQrMode));
        OnPropertyChanged(nameof(IsScannerMode));
    }

    private void NotifyPreviewChanged()
    {
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(PreviewSummary));
        OnPropertyChanged(nameof(CanImport));
    }

    private void SetPendingTemplates(IReadOnlyList<string> templates, string summary)
    {
        _pendingTemplates = templates;
        PreviewRows.Clear();
        foreach (var template in templates.Take(PreviewRowLimit))
            PreviewRows.Add(new TextLibraryImportPreviewRow(template));
        PreviewSummary = summary;
        PreviewErrorsText = string.Empty;
        NotifyPreviewChanged();
    }

    private void ClearPendingTemplates()
    {
        _pendingTemplates = [];
        PreviewRows.Clear();
        PreviewSummary = string.Empty;
        PreviewErrorsText = string.Empty;
        NotifyPreviewChanged();
    }

    // ---- Spreadsheet source: file → sheet/region → column mapping → preview ----

    private string[] ReadSheetNames(string path)
    {
        if (string.Equals(Path.GetExtension(path), ".csv", StringComparison.OrdinalIgnoreCase))
            return [];

        try
        {
            return MiniExcel.GetSheetNames(path).ToArray();
        }
        catch (Exception)
        {
            // Old .xls files can fail to enumerate sheets; fall back to the default sheet.
            return [];
        }
    }

    private void LoadSheet(string? sheetName)
    {
        if (string.IsNullOrEmpty(_filePath))
            return;

        _grid = MiniExcel.Query(_filePath, useHeaderRow: false, sheetName: sheetName)
            .Cast<IDictionary<string, object?>>()
            .Select(ToCells)
            .ToList();
        _loadedSheetName = sheetName;
        RegionSelector.Load(_sheetNames, sheetName, _grid, HeaderCells);
        ApplyRegion();
    }

    /// <summary>The region ("导入区域") is the only source of column names and rows; any change rebuilds the mapping.</summary>
    private void ApplyRegion()
    {
        _table = RosterImportRegionBuilder.Build(_grid, RegionSelector.CurrentRegion);
        RebuildColumnOptions(_table.Columns);
        AutoMapTextColumn();
    }

    private void OnRegionChanged(object? sender, EventArgs e) => ApplyRegion();

    private void OnSheetSelectionChanged(object? sender, string sheetName)
    {
        if (_isDrawerClosed || string.IsNullOrEmpty(_filePath) || _loadedSheetName == sheetName)
            return;

        try
        {
            LoadSheet(sheetName);
        }
        catch (Exception exception)
        {
            StatusText = Text("M_TableReadFailed");
            this.ShowErrorToast(Text("M_TableReadFailed"), exception);
            // Reading failed: fall back to the previous sheet so the dropdown never disagrees with the grid.
            if (_loadedSheetName is { } previous && previous != sheetName)
            {
                try
                {
                    LoadSheet(previous);
                }
                catch (Exception)
                {
                    // A sheet that failed once can fail again; the failed status is already on screen.
                }
            }
        }
    }

    private void RebuildColumnOptions(IEnumerable<string> columns)
    {
        ColumnOptions.Clear();
        foreach (var column in columns.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct())
            ColumnOptions.Add(column);

        _textColumn = null;
        OnPropertyChanged(nameof(TextColumn));
    }

    private void AutoMapTextColumn()
    {
        _textColumn = RosterImportParser.FindBestColumn(ColumnOptions, HeaderCells) ?? ColumnOptions.FirstOrDefault();
        OnPropertyChanged(nameof(TextColumn));
        RefreshTablePreview();
    }

    private List<string> GetMappedValues()
    {
        if (string.IsNullOrWhiteSpace(_textColumn))
            return [];

        return _table.Rows
            .Select(row => row.TryGetValue(_textColumn, out var value) ? value : string.Empty)
            .ToList();
    }

    private void RefreshTablePreview()
    {
        if (!IsTableMode)
            return;

        var values = GetMappedValues();
        var result = TextLibraryImporter.FromCells(values);
        _pendingTemplates = result.Templates;

        PreviewRows.Clear();
        foreach (var value in values.Take(PreviewRowLimit))
            PreviewRows.Add(new TextLibraryImportPreviewRow(value));
        PreviewSummary = string.Format(Text("M_PreviewCount"), Math.Min(values.Count, PreviewRowLimit));
        PreviewErrorsText = result.Errors.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, result.Errors.Take(6));

        StatusText = _grid.Count == 0
            ? Text("M_SelectFileFirst")
            : _table.Rows.Count == 0
                ? Text("M_RegionEmpty")
                : string.IsNullOrWhiteSpace(_textColumn)
                    ? Text("M_SelectTextColumn")
                    : string.Format(Text("M_TableLoaded"), SelectedFileName, result.Templates.Count);
        NotifyPreviewChanged();
    }

    private void ResetTableState()
    {
        ReleaseTemporaryFile();
        _grid = [];
        _table = new RosterImportTable([], []);
        _sheetNames = [];
        _filePath = null;
        _loadedSheetName = null;
        _textColumn = null;
        SelectedFileName = LR.C_NoFileSelected;
        ColumnOptions.Clear();
        OnPropertyChanged(nameof(TextColumn));
        RegionSelector.Clear();
    }

    private static string?[] ToCells(IDictionary<string, object?> row)
    {
        var cells = new string?[row.Count];
        foreach (var pair in row)
        {
            var index = RosterImportRegionBuilder.ColumnIndex(pair.Key);
            if (index < 1 || index > cells.Length)
                continue;

            cells[index - 1] = ConvertCell(pair.Value);
        }

        return cells;
    }

    private static string ConvertCell(object? value) => value switch
    {
        null => string.Empty,
        DateTime dateTime => dateTime.ToString(CultureInfo.CurrentCulture),
        _ => Convert.ToString(value, CultureInfo.CurrentCulture) ?? string.Empty
    };

    private void ValidateJson()
    {
        var jsonText = ActiveJsonText;
        if (string.IsNullOrWhiteSpace(jsonText))
        {
            JsonStatusText = string.Empty;
            JsonStatusIsError = false;
            JsonErrorText = string.Empty;
            ClearPendingTemplates();
            return;
        }

        if (jsonText.Length > TextLibraryImporter.MaxJsonImportChars)
        {
            JsonStatusText = string.Format(Text("M_JsonTooLong"), TextLibraryImporter.MaxJsonImportChars);
            JsonStatusIsError = true;
            JsonErrorText = string.Empty;
            ClearPendingTemplates();
            return;
        }

        var result = TextLibraryImporter.ParseJson(jsonText);
        if (!result.Success)
        {
            JsonStatusText = Text("M_JsonInvalid");
            JsonStatusIsError = true;
            JsonErrorText = string.Join(Environment.NewLine, result.Errors.Take(6));
            ClearPendingTemplates();
            return;
        }

        JsonStatusText = string.Format(Text("M_JsonValid"), result.Templates.Count);
        JsonStatusIsError = false;
        JsonErrorText = result.Errors.Count == 0
            ? string.Empty
            : string.Join(Environment.NewLine, result.Errors.Take(6));
        SetPendingTemplates(result.Templates, string.Format(Text("M_PreviewCount"), result.Templates.Count));
    }

    private async void CopyAiPromptButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.Clipboard is null)
            return;

        try
        {
            await topLevel.Clipboard.SetTextAsync(AiPromptText);
            this.ShowSuccessToast(Text("M_JsonAiCopied"));
        }
        catch (Exception exception)
        {
            this.ShowErrorToast(Text("M_OperationFailed"), exception);
        }
    }

    private async void JsonFileImportButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (IsBusy || _isDrawerClosed)
            return;

        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        IsBusy = true;
        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Text("M_SelectJsonFile"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(Text("M_JsonFile"))
                    {
                        Patterns = ["*.json"],
                        MimeTypes = ["application/json", "text/json"]
                    }
                ]
            });
            if (files.Count == 0)
                return;

            var json = await ReadJsonFileAsync(files[0]);
            _jsonFileText = json;
            SelectedJsonFileName = files[0].Name;
            OnPropertyChanged(nameof(JsonCountText));
            ValidateJson();
        }
        catch (Exception exception)
        {
            _jsonFileText = string.Empty;
            SelectedJsonFileName = Text("C_NoFileSelected");
            OnPropertyChanged(nameof(JsonCountText));
            JsonStatusText = Text("M_JsonFileReadFailed");
            JsonStatusIsError = true;
            JsonErrorText = exception.Message;
            ClearPendingTemplates();
            this.ShowErrorToast(Text("M_JsonFileReadFailed"), exception);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static async Task<string> ReadJsonFileAsync(IStorageFile file)
    {
        await using var source = await file.OpenReadAsync();
        using var reader = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: true,
            bufferSize: 1024, leaveOpen: true);
        var buffer = new char[TextLibraryImporter.MaxJsonImportChars + 1];
        var length = 0;
        while (length < buffer.Length)
        {
            var read = await reader.ReadAsync(buffer.AsMemory(length));
            if (read == 0)
                break;
            length += read;
        }

        return new string(buffer, 0, length);
    }

    private async void FileImportButton_OnClick(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        try
        {
            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Text("C_SelectFile"),
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType(TableFileTypeName)
                    {
                        Patterns = ["*.xlsx", "*.xls", "*.csv"],
                        MimeTypes =
                        [
                            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                            "application/vnd.ms-excel",
                            "text/csv"
                        ]
                    }
                ]
            });
            if (files.Count == 0)
                return;
            await LoadTableFileAsync(files[0]);
        }
        catch (Exception exception)
        {
            StatusText = Text("M_ImportFailed");
            this.ShowErrorToast(Text("M_ImportFailed"), exception);
        }
    }

    private async Task LoadTableFileAsync(IStorageFile file)
    {
        StatusText = Text("M_TableReading");
        var path = await CopyToTemporaryFileAsync(file);
        if (string.IsNullOrEmpty(path))
        {
            StatusText = Text("M_TableReadFailed");
            return;
        }

        try
        {
            _filePath = path;
            _sheetNames = ReadSheetNames(path);
            LoadSheet(_sheetNames.FirstOrDefault());
            SelectedFileName = file.Name;
        }
        catch (Exception exception)
        {
            StatusText = Text("M_TableReadFailed");
            this.ShowErrorToast(Text("M_TableReadFailed"), exception);
        }
    }

    private async Task<string?> CopyToTemporaryFileAsync(IStorageFile file)
    {
        var localPath = file.TryGetLocalPath();
        if (!string.IsNullOrWhiteSpace(localPath) && File.Exists(localPath))
            return localPath;

        try
        {
            ReleaseTemporaryFile();
            var temporaryPath = Path.Combine(Path.GetTempPath(),
                $"secrandom-text-library-{Guid.NewGuid():N}{Path.GetExtension(file.Name)}");
            await using var destination = File.Create(temporaryPath);
            await using var source = await file.OpenReadAsync();
            await source.CopyToAsync(destination);
            _temporaryFilePath = temporaryPath;
            return temporaryPath;
        }
        catch (Exception exception)
        {
            this.ShowErrorToast(Text("M_TableReadFailed"), exception);
            return null;
        }
    }

    private void ReleaseTemporaryFile()
    {
        if (_temporaryFilePath is not { } path)
            return;
        _temporaryFilePath = null;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
            // A locked temporary file is removed by the next import attempt.
        }
    }

    private async void ScanButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_isDrawerClosed || !IsScannerMode)
            return;
        if (IsScanning)
        {
            await StopQrScannerAsync();
            return;
        }

        try
        {
            _qrScanCancellationTokenSource = new CancellationTokenSource();
            IsScanning = true;
            var cameraCapture = _qrCameraCaptureFactory.Create(CameraControl, null);
            cameraCapture.CameraError += CameraCapture_OnCameraError;
            _qrCameraCapture = cameraCapture;
            var startResult = await cameraCapture.StartAsync(ProcessCameraFrameAsync,
                _qrScanCancellationTokenSource.Token);
            if (_isDrawerClosed)
            {
                await StopQrScannerAsync();
                return;
            }

            if (startResult == RosterQrCameraStartResult.PermissionDenied)
            {
                StatusText = Text("M_CameraPermissionDenied");
                await StopQrScannerAsync(keepStatus: true);
                return;
            }

            StatusText = Text("C_QrImportReady");
        }
        catch (Exception exception)
        {
            StatusText = string.Format(Text("M_CameraStartFailed"), exception.Message);
            await StopQrScannerAsync(keepStatus: true);
        }
    }

    private async Task ProcessCameraFrameAsync(byte[] imageBytes)
    {
        await CameraControl.ShowFrameAsync(imageBytes);
        if (!IsScanning || _qrScanCancellationTokenSource is null)
            return;

        try
        {
            await using var imageStream = new MemoryStream(imageBytes, writable: false);
            var text = await _transferService.DecodeQrTextAsync(imageStream, _qrScanCancellationTokenSource.Token);
            if (!string.IsNullOrWhiteSpace(text))
                await HandleQrTextAsync(text);
        }
        catch (OperationCanceledException)
        {
            // Stopping the scanner cancels the queued decode cycle.
        }
        catch (Exception exception)
        {
            StatusText = string.Format(Text("M_QrTransferFailed"), exception.Message);
            await StopQrScannerAsync(keepStatus: true);
        }
    }

    private async void CameraCapture_OnCameraError(object? sender, string error)
    {
        if (!IsScanning)
            return;
        StatusText = string.Format(Text("M_CameraStartFailed"), error);
        await StopQrScannerAsync(keepStatus: true);
    }

    private async Task HandleQrTextAsync(string text)
    {
        if (IsQuickQrMode)
        {
            await ImportQuickPackageAsync(text);
            return;
        }

        _offlineQrImport ??= _settingsQrService.CreateImportAccumulator();
        var result = _offlineQrImport.Add(text);
        if (result == SettingsTransferQrFrameImportResult.Rejected)
        {
            StatusText = string.Format(Text("M_OfflineFrameStats"), _offlineQrImport.AcceptedFrames,
                _offlineQrImport.TotalFrames);
            NotifyOfflineQrStats();
            return;
        }

        StatusText = Text("C_QrImporting");
        NotifyOfflineQrStats();
        if (!_offlineQrImport.IsComplete)
            return;

        try
        {
            var package = _offlineQrImport.GetCompletedPackage();
            if (await ApplyTransferPackageAsync(package))
                await StopQrScannerAsync(keepStatus: true);
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException)
        {
            StatusText = string.Format(Text("M_QrTransferFailed"), exception.Message);
            await StopQrScannerAsync(keepStatus: true);
        }
    }

    private void NotifyOfflineQrStats()
    {
        OfflineQrStatsText = _offlineQrImport is null
            ? string.Empty
            : string.Format(Text("M_OfflineFrameStats"), _offlineQrImport.AcceptedFrames,
                _offlineQrImport.TotalFrames);
        OnPropertyChanged(nameof(OfflineQrStatsText));
    }

    private async Task ImportQuickPackageAsync(string text)
    {
        try
        {
            var result = await _syncTransferService.ImportQuickPackageAsync(text,
                _qrScanCancellationTokenSource?.Token ?? default);
            if (await ApplyTransferPackageAsync(result.Package))
                await StopQrScannerAsync(keepStatus: true);
        }
        catch (Exception exception) when (exception is InvalidDataException or HttpRequestException or IOException)
        {
            StatusText = string.Format(Text("M_QuickQrInvalid"), exception.Message);
        }
    }

    private async Task<bool> ApplyTransferPackageAsync(SyncTransferPackage package)
    {
        if (package.ContentType != SyncTransferContentType.TextLibrary)
        {
            StatusText = Text("M_QrWrongType");
            return false;
        }

        try
        {
            var json = Encoding.UTF8.GetString(package.Content);
            var result = TextLibraryImporter.ParseJson(json);
            if (!result.Success)
            {
                StatusText = Text("M_QrWrongType");
                return false;
            }

            SetPendingTemplates(result.Templates,
                string.Format(Text("M_QrLoaded"), result.Templates.Count));
            StatusText = string.Format(Text("M_QrLoaded"), result.Templates.Count);
            return true;
        }
        catch (Exception exception)
        {
            StatusText = string.Format(Text("M_QrTransferFailed"), exception.Message);
            return false;
        }
    }

    private async void SessionCodeInput_OnTextChanged(object? sender, TextChangedEventArgs e)
    {
        if (sender is not TextBox textBox)
            return;

        var normalized = RosterSyncTransferService.NormalizeSessionCode(textBox.Text);
        if (textBox.Text != normalized)
        {
            textBox.Text = normalized;
            textBox.CaretIndex = normalized.Length;
        }

        CancelSessionCodeVerification();
        if (normalized.Length != 12 || _isDrawerClosed)
            return;

        _sessionCodeCancellationTokenSource = new CancellationTokenSource();
        await VerifySessionCodeAsync(normalized, _sessionCodeCancellationTokenSource.Token);
    }

    private async Task VerifySessionCodeAsync(string sessionCode, CancellationToken cancellationToken)
    {
        IsBusy = true;
        StatusText = Text("M_SessionCodeWait");
        try
        {
            var result = await _syncTransferService.ImportSessionPackageAsync(sessionCode, cancellationToken);
            if (cancellationToken.IsCancellationRequested || _isDrawerClosed)
                return;
            await ApplyTransferPackageAsync(result.Package);
        }
        catch (OperationCanceledException)
        {
            // A new code or a closing drawer superseded this lookup.
        }
        catch (Exception exception) when (exception is InvalidDataException or HttpRequestException or IOException)
        {
            StatusText = string.Format(Text("M_SessionCodeInvalid"), exception.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void CancelSessionCodeVerification()
    {
        var cancellation = Interlocked.Exchange(ref _sessionCodeCancellationTokenSource, null);
        cancellation?.Cancel();
        cancellation?.Dispose();
    }

    private async Task StopQrScannerAsync(bool keepStatus = false)
    {
        var cancellation = Interlocked.Exchange(ref _qrScanCancellationTokenSource, null);
        cancellation?.Cancel();
        cancellation?.Dispose();
        var wasScanning = IsScanning;
        IsScanning = false;
        try
        {
            if (_qrCameraCapture is { } cameraCapture)
            {
                _qrCameraCapture = null;
                cameraCapture.CameraError -= CameraCapture_OnCameraError;
                await cameraCapture.DisposeAsync();
            }
        }
        catch (Exception)
        {
            // A provider can already be stopped when the drawer closes.
        }

        if (!keepStatus && wasScanning)
            StatusText = Text("C_QrImportReady");
    }

    private async void ImportButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!CanImport)
            return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null)
            return;

        var result = await new FAContentDialog
        {
            Title = Text("M_ReplaceConfirmTitle"),
            Content = Text("M_ImportChoice"),
            PrimaryButtonText = Text("C_AppendImport"),
            SecondaryButtonText = Text("C_ReplaceImport"),
            CloseButtonText = Text("C_Cancel"),
            DefaultButton = FAContentDialogButton.Close
        }.ShowAsync(topLevel);
        if (result is not (FAContentDialogResult.Primary or FAContentDialogResult.Secondary))
            return;

        try
        {
            var before = _textLibraryService.Entries.Count;
            if (result == FAContentDialogResult.Primary) _textLibraryService.Append(_pendingTemplates);
            else _textLibraryService.ReplaceAll(_pendingTemplates);
            var imported = result == FAContentDialogResult.Primary ? _textLibraryService.Entries.Count - before : _textLibraryService.Entries.Count;
            this.ShowSuccessToast(string.Format(Text("M_ImportDone"), imported));
            SettingsView.Current?.CloseDrawer();
        }
        catch (Exception exception)
        {
            this.ShowErrorToast(Text("M_ImportFailed"), exception);
        }
    }

    private async void CancelButton_OnClick(object? sender, RoutedEventArgs e)
    {
        await ((IDrawerCloseAware)this).OnDrawerClosedAsync();
        SettingsView.Current?.CloseDrawer();
    }

    async Task IDrawerCloseAware.OnDrawerClosedAsync()
    {
        if (_isDrawerClosed)
            return;
        _isDrawerClosed = true;
        CancelSessionCodeVerification();
        await StopQrScannerAsync();
        ReleaseTemporaryFile();
    }
}

public enum TextLibraryImportMode
{
    Table,
    Json,
    QuickQr,
    OfflineQr,
    SessionCode
}

public sealed record TextLibraryImportModeOption(TextLibraryImportMode Value, string Label);

public enum TextLibraryJsonInputMode
{
    Paste,
    File
}

public sealed record TextLibraryJsonInputOption(TextLibraryJsonInputMode Value, string Label);

/// <summary>One preview line in the import drawer; a spreadsheet column, a JSON entry or a transferred template.</summary>
public sealed record TextLibraryImportPreviewRow(string Text);
