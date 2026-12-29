using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Dispatching;
using System.Diagnostics;
using System.Text;
using System.Collections.ObjectModel;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace Roboflow;

public sealed partial class MainWindow : Window
{
    private const int MaxPendingLogLines = 2048;
    private const int MaxPendingLogCharacters = 1_048_576;
    private const int MaxLogLineCharacters = 4096;
    private readonly ObservableCollection<TransferItem> _sources = [];
    private readonly RobocopyService _copyService = new();
    private readonly FileSizeScanner _sizeScanner = new();
    private readonly object _logLock = new();
    private readonly Queue<string> _pendingLogLines = new();
    private readonly List<string> _visibleLogLines = [];
    private readonly List<TransferItem> _retryItems = [];
    private readonly SolidColorBrush _sourceBorderBrush = new(Windows.UI.Color.FromArgb(255, 36, 42, 51));
    private readonly SolidColorBrush _sourceDropBorderBrush = new(Windows.UI.Color.FromArgb(255, 227, 75, 75));
    private int _pendingLogCharacters;
    private long _droppedLogLines;
    private ScrollViewer? _logScrollViewer;
    private bool _logFlushScheduled;
    private bool _logDisplayStale;
    private bool _isRefreshingLogDisplay;
    private CancellationTokenSource? _transferCts;
    private CancellationTokenSource? _scanCts;
    private DispatcherQueueTimer? _transferProgressTimer;
    private string? _destination;
    private bool _isTransferring;
    private bool _sourceDropHighlighted;
    private int _latestRobocopyPercent = -1;
    private int _activeProgressItem = -1;
    private int _activeProgressTotal;
    private int _activeProgressCompleted;
    private Stopwatch? _activeTransferClock;
    private string _activeProgressName = string.Empty;

    public MainWindow()
    {
        InitializeComponent();
        SourcesList.ItemsSource = _sources;
        _transferProgressTimer = DispatcherQueue.CreateTimer();
        _transferProgressTimer.Interval = TimeSpan.FromMilliseconds(150);
        _transferProgressTimer.IsRepeating = true;
        _transferProgressTimer.Tick += TransferProgressTimer_Tick;
        UpdateSourceCount();
        Log("Ready. Add source files or folders to begin.");
    }

    private async void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add("*");
        InitializePicker(picker);
        var files = await picker.PickMultipleFilesAsync();
        if (files is null) return;

        foreach (var file in files)
            AddSource(file.Path, false);
        if (files.Count > 0)
            _ = RunSizeScanAsync();
    }

    private async void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializePicker(picker);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is not null)
        {
            AddSource(folder.Path, true);
            _ = RunSizeScanAsync();
        }
    }

    private void InitializePicker(object picker)
    {
        var hwnd = WindowNative.GetWindowHandle(this);
        if (picker is FileOpenPicker filePicker)
            InitializeWithWindow.Initialize(filePicker, hwnd);
        else if (picker is FolderPicker folderPicker)
            InitializeWithWindow.Initialize(folderPicker, hwnd);
    }

    private bool AddSource(string path, bool isDirectory)
    {
        if (_sources.Any(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase)))
            return false;

        _sources.Add(new TransferItem { Path = path, IsDirectory = isDirectory });
        UpdateSourceCount();
        return true;
    }

    private void SourcesList_DragOver(object sender, DragEventArgs e)
    {
        if (!_isTransferring)
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Add files and folders to ROBOFLOW";
            SetSourceDropHighlight(true);
        }
        else
        {
            e.AcceptedOperation = DataPackageOperation.None;
        }
        e.Handled = true;
    }

    private void SourcesList_DragLeave(object sender, DragEventArgs e) =>
        SetSourceDropHighlight(false);

    private void SetSourceDropHighlight(bool highlighted)
    {
        if (_sourceDropHighlighted == highlighted)
            return;

        _sourceDropHighlighted = highlighted;
        SourcesList.BorderBrush = highlighted ? _sourceDropBorderBrush : _sourceBorderBrush;
        SourcesList.BorderThickness = highlighted ? new Thickness(2) : new Thickness(1);
    }

    private async void SourcesList_Drop(object sender, DragEventArgs e)
    {
        SetSourceDropHighlight(false);
        e.Handled = true;
        if (_isTransferring)
            return;

        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var added = false;
            foreach (var item in items)
            {
                if (item is StorageFolder folder)
                    added |= AddSource(folder.Path, isDirectory: true);
                else if (item is StorageFile file)
                    added |= AddSource(file.Path, isDirectory: false);
            }

            if (added)
                _ = RunSizeScanAsync();
        }
        catch (Exception ex)
        {
            Log($"Could not add dropped items: {ex.Message}");
        }
    }

    private void UpdateSourceCount()
    {
        SourceCountText.Text = $"{_sources.Count} ITEM{(_sources.Count == 1 ? "" : "S")}";
        EmptySourcesHint.Visibility = _sources.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SourcesList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        RemoveSelectedButton.IsEnabled = !_isTransferring && SourcesList.SelectedItems.Count > 0;

    private void RemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = SourcesList.SelectedItems.Cast<TransferItem>().ToList();
        foreach (var item in selected)
        {
            _sources.Remove(item);
            _retryItems.Remove(item);
        }
        UpdateSourceCount();
        RetryButton.Content = _retryItems.Count == 0
            ? "RETRY INCOMPLETE"
            : $"RETRY INCOMPLETE ({_retryItems.Count:N0})";
        RetryButton.IsEnabled = !_isTransferring && _retryItems.Count > 0;
        _ = RunSizeScanAsync();
    }

    private async void ChooseDestination_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        InitializePicker(picker);
        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        _destination = folder.Path;
        DestinationText.Text = _destination;
    }

    private async void CalculateSize_Click(object sender, RoutedEventArgs e)
    {
        if (_scanCts is not null)
        {
            _scanCts.Cancel();
            return;
        }

        await RunSizeScanAsync();
    }

    private async Task RunSizeScanAsync()
    {
        if (_sources.Count == 0)
        {
            _scanCts?.Cancel();
            _scanCts = null;
            ScanStatusText.Text = "0 B · 0 files · 0 folders";
            ScanProgressBar.Visibility = Visibility.Collapsed;
            CalculateSizeButton.Content = "Calculate size";
            return;
        }

        _scanCts?.Cancel();
        var scanCts = new CancellationTokenSource();
        _scanCts = scanCts;
        CalculateSizeButton.Content = "Cancel scan";
        ScanProgressBar.Visibility = Visibility.Visible;
        ScanProgressBar.IsIndeterminate = true;
        StartButton.IsEnabled = false;
        ScanStatusText.Text = "Scanning selected items…";

        try
        {
            var snapshot = _sources.ToList();
            var result = await _sizeScanner.ScanAsync(snapshot, progress =>
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!ReferenceEquals(_scanCts, scanCts) || scanCts.IsCancellationRequested)
                        return;
                    ScanStatusText.Text = $"Scanning: {progress.Files:N0} files, {progress.Folders:N0} folders · {FormatBytes(progress.Bytes)}";
                });
            }, scanCts.Token);

            if (!ReferenceEquals(_scanCts, scanCts))
                return;

            ScanProgressBar.IsIndeterminate = false;
            ScanProgressBar.Value = 100;
            ScanStatusText.Text = $"{FormatBytes(result.TotalBytes)} · {result.FileCount:N0} files · {result.FolderCount:N0} folders" +
                (result.ErrorCount > 0 ? $" · {result.ErrorCount:N0} items could not be read" : "");
            Log($"Size scan complete: {FormatBytes(result.TotalBytes)}, {result.FileCount:N0} files, {result.FolderCount:N0} folders.");
            foreach (var file in result.LargestFiles)
                Log($"Largest: {FormatBytes(file.Bytes)} · {file.Path}");
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_scanCts, scanCts))
            {
                ScanStatusText.Text = "Size scan cancelled.";
                ScanProgressBar.Value = 0;
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_scanCts, scanCts))
            {
                ScanStatusText.Text = "Size scan failed.";
                Log($"SIZE SCAN ERROR: {ex.Message}");
            }
        }
        finally
        {
            if (ReferenceEquals(_scanCts, scanCts))
            {
                _scanCts = null;
                ScanProgressBar.IsIndeterminate = false;
                ScanProgressBar.Visibility = Visibility.Collapsed;
                CalculateSizeButton.Content = "Calculate size";
                StartButton.IsEnabled = !_isTransferring;
            }
            scanCts.Dispose();
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{value:N0} {units[unit]}" : $"{value:N2} {units[unit]}";
    }

    private async void StartTransfer_Click(object sender, RoutedEventArgs e) =>
        await RunTransferAsync(_sources.ToList());

    private async void RetryIncomplete_Click(object sender, RoutedEventArgs e) =>
        await RunTransferAsync(_retryItems.ToList());

    private async Task RunTransferAsync(List<TransferItem> transferSnapshot)
    {
        if (_isTransferring) return;
        if (transferSnapshot.Count == 0)
        {
            Log("There are no incomplete items to transfer.");
            return;
        }
        if (string.IsNullOrWhiteSpace(_destination))
        {
            Log("Choose a destination first.");
            return;
        }

        List<string> blockingIssues;
        List<string> overwriteConflicts;
        try
        {
            (blockingIssues, overwriteConflicts) = CheckTransferTargets(_destination, transferSnapshot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Log("Transfer not started because paths could not be validated safely.");
            await ShowTransferNoticeAsync("Path validation failed", ex.Message, "OK");
            return;
        }
        if (blockingIssues.Count > 0)
        {
            var details = string.Join(Environment.NewLine, blockingIssues.Take(8));
            if (blockingIssues.Count > 8)
                details += $"{Environment.NewLine}…and {blockingIssues.Count - 8} more.";
            Log("Transfer not started: source and destination paths overlap or target paths collide.");
            await ShowTransferNoticeAsync("Transfer blocked", details, "OK");
            return;
        }

        if (overwriteConflicts.Count > 0)
        {
            var details = string.Join(Environment.NewLine, overwriteConflicts.Take(8));
            if (overwriteConflicts.Count > 8)
                details += $"{Environment.NewLine}…and {overwriteConflicts.Count - 8} more.";
            var choice = await ShowTransferNoticeAsync(
                "Destination files already exist",
                $"Some destination targets already exist. Existing folders will be merged, and matching files may be replaced:{Environment.NewLine}{details}{Environment.NewLine}{Environment.NewLine}Continue only if this is intended.",
                "Continue",
                "Cancel");
            if (choice != ContentDialogResult.Primary)
            {
                Log("Transfer cancelled before starting because destination conflicts were not approved.");
                return;
            }
        }

        var transferCts = new CancellationTokenSource();
        _transferCts = transferCts;
        _retryItems.Clear();
        RetryButton.IsEnabled = false;
        RetryButton.Content = "RETRY INCOMPLETE";
        foreach (var item in transferSnapshot)
            item.SetTransferStatus("QUEUED");
        SetRunningState(true);
        TransferProgress.IsIndeterminate = false;
        TransferProgress.Value = 0;
        TransferDetailText.Text = $"Preparing {transferSnapshot.Count:N0} item{(transferSnapshot.Count == 1 ? "" : "s")}…";
        Log("----- TRANSFER STARTED -----");

        int completed = 0;
        int failed = 0;
        var snapshot = transferSnapshot;
        var threads = (int)Math.Clamp(ThreadCountBox.Value, 1, 128);
        var transferClock = Stopwatch.StartNew();
        var itemIndex = 0;
        _activeProgressTotal = snapshot.Count;
        _activeTransferClock = transferClock;
        _activeProgressItem = -1;
        _transferProgressTimer?.Start();

        try
        {
            for (; itemIndex < snapshot.Count; itemIndex++)
            {
                transferCts.Token.ThrowIfCancellationRequested();
                var item = snapshot[itemIndex];
                item.SetTransferStatus("COPYING");
                var itemNumber = completed + failed + 1;
                var finishedBeforeCurrent = itemNumber - 1;
                var eta = FormatQueueEta(transferClock.Elapsed, finishedBeforeCurrent, snapshot.Count);
                TransferProgress.Value = finishedBeforeCurrent * 100d / snapshot.Count;
                TransferDetailText.Text = $"Item {itemNumber:N0} of {snapshot.Count:N0} · {eta} · {item.DisplayName}";
                Log($"[{itemNumber}/{snapshot.Count}] {item.Path}");
                _activeProgressName = item.DisplayName;
                _activeProgressItem = itemNumber;
                _activeProgressCompleted = finishedBeforeCurrent;
                Interlocked.Exchange(ref _latestRobocopyPercent, -1);
                try
                {
                    var exitCode = await _copyService.CopyAsync(
                        item, _destination, threads, line =>
                        {
                            LogFromWorker(line);
                            if (TryGetRobocopyPercent(line, out var percent))
                                Interlocked.Exchange(ref _latestRobocopyPercent, percent);
                        }, transferCts.Token);

                    if (exitCode is >= 0 and <= 7)
                    {
                        completed++;
                        item.SetTransferStatus($"COMPLETE · {exitCode}");
                        Log($"Completed with Robocopy exit code {exitCode}.");
                    }
                    else
                    {
                        failed++;
                        item.SetTransferStatus($"FAILED · {exitCode}");
                        _retryItems.Add(item);
                        Log($"FAILED with Robocopy exit code {exitCode}.");
                    }
                }
                catch (OperationCanceledException)
                {
                    _activeProgressItem = -1;
                    Interlocked.Exchange(ref _latestRobocopyPercent, -1);
                    throw;
                }
                catch (Exception ex)
                {
                    failed++;
                    item.SetTransferStatus("FAILED");
                    _retryItems.Add(item);
                    Log($"ERROR: {ex.Message}");
                }

                _activeProgressItem = -1;
                Interlocked.Exchange(ref _latestRobocopyPercent, -1);
                var finished = completed + failed;
                TransferProgress.Value = finished * 100d / snapshot.Count;
                TransferDetailText.Text = finished == snapshot.Count
                    ? $"Processed {finished:N0} of {snapshot.Count:N0} items · {FormatDuration(transferClock.Elapsed)} elapsed"
                    : $"Processed {finished:N0} of {snapshot.Count:N0} items · {FormatQueueEta(transferClock.Elapsed, finished, snapshot.Count)}";
            }

            Log($"----- FINISHED: {completed} successful, {failed} failed -----");
            StatusText.Text = failed == 0 ? "COMPLETE" : "COMPLETED WITH ERRORS";
            TransferProgress.Value = 100;
        }
        catch (OperationCanceledException)
        {
            for (var i = itemIndex; i < snapshot.Count; i++)
            {
                var item = snapshot[i];
                item.SetTransferStatus(i == itemIndex && item.TransferStatus == "COPYING"
                    ? "INTERRUPTED"
                    : "NOT STARTED");
                if (!_retryItems.Contains(item))
                    _retryItems.Add(item);
            }
            Log("Transfer cancelled. Files already copied remain at the destination.");
            StatusText.Text = "CANCELLED";
            TransferDetailText.Text = $"Cancelled · {completed + failed:N0} finished, {_retryItems.Count:N0} incomplete · {FormatDuration(transferClock.Elapsed)} elapsed. Copied files remain at destination.";
        }
        catch (Exception ex)
        {
            for (var i = itemIndex; i < snapshot.Count; i++)
            {
                snapshot[i].SetTransferStatus(i == itemIndex ? "FAILED" : "NOT STARTED");
                if (!_retryItems.Contains(snapshot[i]))
                    _retryItems.Add(snapshot[i]);
            }
            Log($"TRANSFER ERROR: {ex.Message}");
            StatusText.Text = "FAILED";
            TransferDetailText.Text = $"Stopped · {completed + failed:N0} finished, {_retryItems.Count:N0} incomplete";
        }
        finally
        {
            _activeProgressItem = -1;
            _activeTransferClock = null;
            _transferProgressTimer?.Stop();
            TransferProgress.IsIndeterminate = false;
            if (_retryItems.Count > 0)
            {
                RetryButton.Content = $"RETRY INCOMPLETE ({_retryItems.Count:N0})";
                RetryButton.IsEnabled = true;
            }
            transferCts.Dispose();
            if (ReferenceEquals(_transferCts, transferCts))
                _transferCts = null;
            SetRunningState(false);
        }
    }

    private void TransferProgressTimer_Tick(DispatcherQueueTimer sender, object args)
    {
        if (!_isTransferring || _activeProgressItem < 1)
            return;

        var percent = Volatile.Read(ref _latestRobocopyPercent);
        if (percent < 0)
            return;

        TransferProgress.Value = percent;
        var eta = _activeTransferClock is null
            ? "ETA calculating"
            : FormatQueueEta(_activeTransferClock.Elapsed, _activeProgressCompleted, _activeProgressTotal);
        TransferDetailText.Text = $"Item {_activeProgressItem:N0} of {_activeProgressTotal:N0} · {eta} · file {percent}% · {_activeProgressName}";
    }

    private static bool TryGetRobocopyPercent(string line, out int percent)
    {
        percent = 0;
        var value = line.AsSpan().Trim();
        var marker = value.IndexOf('%');
        if (marker is < 1 or > 3 || !value[(marker + 1)..].Trim().IsEmpty)
            return false;

        return int.TryParse(value[..marker], out percent) && percent is >= 0 and <= 100;
    }

    private static string FormatQueueEta(TimeSpan elapsed, int finishedItems, int totalItems)
    {
        if (finishedItems <= 0)
            return "ETA calculating";

        var averageTicks = elapsed.Ticks / (double)finishedItems;
        var remaining = TimeSpan.FromTicks((long)(averageTicks * Math.Max(0, totalItems - finishedItems)));
        return $"~{FormatDuration(remaining)} remaining";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
            duration = TimeSpan.Zero;
        if (duration.TotalHours >= 1)
            return $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}";
        return $"{duration.Minutes}:{duration.Seconds:00}";
    }

    private static (List<string> BlockingIssues, List<string> OverwriteConflicts) CheckTransferTargets(
        string destinationRoot,
        IReadOnlyList<TransferItem> sources)
    {
        var blockingIssues = new List<string>();
        var overwriteConflicts = new List<string>();
        var targetOwners = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var normalizedDestination = TransferPathSafety.Normalize(destinationRoot);

        foreach (var item in sources)
        {
            var sourcePath = TransferPathSafety.Normalize(item.Path);
            string targetPath;
            if (item.IsDirectory)
            {
                var folderName = Path.GetFileName(sourcePath);
                targetPath = TransferPathSafety.Normalize(Path.Combine(normalizedDestination, folderName));
                if (TransferPathSafety.PathsOverlap(sourcePath, targetPath))
                    blockingIssues.Add($"Folder source overlaps its destination: {item.Path}");
            }
            else
            {
                var fileName = Path.GetFileName(sourcePath);
                targetPath = TransferPathSafety.Normalize(Path.Combine(normalizedDestination, fileName));
                if (string.Equals(sourcePath, targetPath, StringComparison.OrdinalIgnoreCase))
                    blockingIssues.Add($"File source is already at its destination: {item.Path}");
            }

            if (targetOwners.TryGetValue(targetPath, out var previousSource))
                blockingIssues.Add($"Multiple sources target the same path: {previousSource} and {item.Path}");
            else
                targetOwners.Add(targetPath, item.Path);

            if (!item.IsDirectory && Directory.Exists(targetPath))
                blockingIssues.Add($"A folder already occupies the destination file path: {targetPath}");
            else if (!item.IsDirectory && File.Exists(targetPath))
                overwriteConflicts.Add($"{targetPath}  <-  {item.Path}");
            else if (item.IsDirectory && File.Exists(targetPath))
                blockingIssues.Add($"A file already occupies the destination folder path: {targetPath}");
            else if (item.IsDirectory && Directory.Exists(targetPath))
                overwriteConflicts.Add($"Existing folder will be merged: {targetPath}");
        }

        return (blockingIssues, overwriteConflicts);
    }

    private async Task<ContentDialogResult> ShowTransferNoticeAsync(
        string title,
        string message,
        string primaryButtonText,
        string? closeButtonText = null)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = ((FrameworkElement)Content).XamlRoot,
            Title = title,
            Content = message,
            PrimaryButtonText = primaryButtonText,
            CloseButtonText = closeButtonText,
            DefaultButton = closeButtonText is null ? ContentDialogButton.Primary : ContentDialogButton.Close
        };
        return await dialog.ShowAsync();
    }

    private void CancelTransfer_Click(object sender, RoutedEventArgs e) =>
        _transferCts?.Cancel();

    private void SetRunningState(bool running)
    {
        _isTransferring = running;
        StartButton.IsEnabled = !running;
        CancelButton.IsEnabled = running;
        AddFilesButton.IsEnabled = !running;
        AddFolderButton.IsEnabled = !running;
        RemoveSelectedButton.IsEnabled = !running && SourcesList.SelectedItems.Count > 0;
        ChooseDestinationButton.IsEnabled = !running;
        CalculateSizeButton.IsEnabled = !running;
        ThreadCountBox.IsEnabled = !running;
        RetryButton.IsEnabled = !running && _retryItems.Count > 0;
        if (running)
            StatusText.Text = "RUNNING";
    }

    private void LogFromWorker(string line)
    {
        if (line.Length > MaxLogLineCharacters)
            line = line[..(MaxLogLineCharacters - 1)] + "…";

        lock (_logLock)
        {
            while (_pendingLogLines.Count >= MaxPendingLogLines ||
                   _pendingLogCharacters + line.Length > MaxPendingLogCharacters)
            {
                var removed = _pendingLogLines.Dequeue();
                _pendingLogCharacters -= removed.Length;
                _droppedLogLines++;
            }
            _pendingLogLines.Enqueue(line);
            _pendingLogCharacters += line.Length;
            if (_logFlushScheduled)
                return;
            _logFlushScheduled = true;
        }

        if (!DispatcherQueue.TryEnqueue(FlushPendingLogs))
        {
            lock (_logLock)
                _logFlushScheduled = false;
        }
    }

    private void Log(string message)
    {
        LogFromWorker(message);
    }

    private void FlushPendingLogs()
    {
        List<string> batch;
        long droppedLogLines;
        lock (_logLock)
        {
            batch = new List<string>(_pendingLogLines.Count);
            while (_pendingLogLines.Count > 0)
                batch.Add($"[{DateTime.Now:HH:mm:ss}] {_pendingLogLines.Dequeue()}");
            _pendingLogCharacters = 0;
            droppedLogLines = _droppedLogLines;
            _droppedLogLines = 0;
            _logFlushScheduled = false;
        }

        if (droppedLogLines > 0)
            batch.Insert(0, $"[{DateTime.Now:HH:mm:ss}] {droppedLogLines:N0} earlier output lines omitted to keep the log responsive.");
        if (batch.Count == 0)
            return;

        _visibleLogLines.AddRange(batch);
        if (_visibleLogLines.Count > 500)
            _visibleLogLines.RemoveRange(0, _visibleLogLines.Count - 500);

        var scrollViewer = GetLogScrollViewer();
        var isAtBottom = scrollViewer is null ||
            scrollViewer.VerticalOffset >= scrollViewer.ScrollableHeight - 2;
        if (!isAtBottom)
        {
            _logDisplayStale = true;
            return;
        }

        RefreshLogDisplay(scrollToBottom: true);
    }

    private ScrollViewer? GetLogScrollViewer()
    {
        var scrollViewer = FindScrollViewer(LogTextBox);
        if (!ReferenceEquals(scrollViewer, _logScrollViewer))
        {
            if (_logScrollViewer is not null)
                _logScrollViewer.ViewChanged -= LogScrollViewer_ViewChanged;
            _logScrollViewer = scrollViewer;
            if (_logScrollViewer is not null)
                _logScrollViewer.ViewChanged += LogScrollViewer_ViewChanged;
        }
        return _logScrollViewer;
    }

    private void LogScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_isRefreshingLogDisplay || !_logDisplayStale || sender is not ScrollViewer scrollViewer)
            return;

        if (scrollViewer.VerticalOffset >= scrollViewer.ScrollableHeight - 2)
        {
            _logDisplayStale = false;
            RefreshLogDisplay(scrollToBottom: true);
        }
    }

    private void RefreshLogDisplay(bool scrollToBottom)
    {
        _isRefreshingLogDisplay = true;
        var text = new StringBuilder(_visibleLogLines.Count * 80);
        foreach (var line in _visibleLogLines)
            text.AppendLine(line);
        LogTextBox.Text = text.ToString();
        LogTextBox.UpdateLayout();

        if (scrollToBottom)
        {
            var scrollViewer = GetLogScrollViewer();
            if (scrollViewer is not null)
                scrollViewer.ChangeView(null, scrollViewer.ScrollableHeight, null, disableAnimation: true);
            if (_visibleLogLines.Count > 0)
            {
                LogTextBox.SelectionStart = LogTextBox.Text.Length;
                LogTextBox.SelectionLength = 0;
            }
        }
        _isRefreshingLogDisplay = false;
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        var childCount = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < childCount; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer scrollViewer)
                return scrollViewer;

            var descendant = FindScrollViewer(child);
            if (descendant is not null)
                return descendant;
        }

        return null;
    }
}
