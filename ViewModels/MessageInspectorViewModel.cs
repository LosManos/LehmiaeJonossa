using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LehmiaeJonossa.Models;
using LehmiaeJonossa.Services;

namespace LehmiaeJonossa.ViewModels;

public partial class MessageInspectorViewModel : ViewModelBase, IAsyncDisposable
{
    public const int DefaultBatchSize = 50;
    public const int MultiBatchSize = 100;
    public const int ScanBatchCap = 200;
    public const int DefaultMaxLoadedMessages = 500;
    public const int MaxCallsPerSingleBatch = 5;

    private readonly IServiceBusMonitorService _monitorService;
    private readonly HashSet<long> _loadedSequenceNumbers = new();
    private readonly HashSet<string> _expandedReasonGroups = new(StringComparer.Ordinal);

    private IDeadLetterPeekSession? _peekSession;
    private CancellationTokenSource? _activeLoadCts;
    private long? _nextSequenceNumber;
    private bool _wasUserCancelled;

    [ObservableProperty]
    private string _entityName = string.Empty;

    [ObservableProperty]
    private string _entityDisplayName = string.Empty;

    [ObservableProperty]
    private string _entityKind = string.Empty;

    [ObservableProperty]
    private string? _subscriptionName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LoadedSummaryDisplay))]
    private long _deadLetterCount;

    [ObservableProperty]
    private bool _isOpen = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMore))]
    [NotifyPropertyChangedFor(nameof(CanScanForMatch))]
    [NotifyPropertyChangedFor(nameof(CanJumpToSequence))]
    [NotifyPropertyChangedFor(nameof(CanExport))]
    [NotifyPropertyChangedFor(nameof(CanCancelLoad))]
    [NotifyPropertyChangedFor(nameof(LoadedSummaryDisplay))]
    private bool _isLoading = false;

    [ObservableProperty]
    private string _loadingProgressText = string.Empty;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewMessage))]
    [NotifyPropertyChangedFor(nameof(HasPreviewMessage))]
    private DeadLetterMessageDetail? _selectedMessage;

    [ObservableProperty]
    private string _copyStatusText = "Copy Body";

    [ObservableProperty]
    private int _batchSize = DefaultBatchSize;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMore))]
    [NotifyPropertyChangedFor(nameof(LoadedSummaryDisplay))]
    private int _maxLoadedMessages = DefaultMaxLoadedMessages;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMore))]
    private bool _hasMoreMessages = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMore))]
    [NotifyPropertyChangedFor(nameof(LoadedSummaryDisplay))]
    private bool _isEndReached = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanLoadMore))]
    [NotifyPropertyChangedFor(nameof(LoadedSummaryDisplay))]
    private bool _isCapReached = false;

    [ObservableProperty]
    private bool _showKeyboardHints = true;

    partial void OnShowKeyboardHintsChanged(bool value)
    {
        if (Messages.Count > 0)
        {
            RebuildTriageViews();
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveReasonFilter))]
    [NotifyPropertyChangedFor(nameof(HasAnyActiveFilter))]
    [NotifyPropertyChangedFor(nameof(LoadedSummaryDisplay))]
    private string? _selectedReasonFilter;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveSearchQuery))]
    [NotifyPropertyChangedFor(nameof(HasAnyActiveFilter))]
    [NotifyPropertyChangedFor(nameof(CanScanForMatch))]
    [NotifyPropertyChangedFor(nameof(LoadedSummaryDisplay))]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string? _scanStatusMessage;

    [ObservableProperty]
    private string _jumpSequenceInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveSequenceAnchor))]
    [NotifyPropertyChangedFor(nameof(LoadedSummaryDisplay))]
    private long? _activeFromSequenceNumber;

    partial void OnSearchQueryChanged(string value)
    {
        ScanStatusMessage = null;
        RebuildTriageViews();
        NotifyLoadStateChanged();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFlatView))]
    [NotifyPropertyChangedFor(nameof(PreviewMessage))]
    [NotifyPropertyChangedFor(nameof(HasPreviewMessage))]
    private bool _isGroupedByReason = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewMessage))]
    [NotifyPropertyChangedFor(nameof(HasPreviewMessage))]
    private DeadLetterReasonGroup? _selectedReasonGroup;

    [ObservableProperty]
    private bool _isPreviewPaneOpen = false;

    [ObservableProperty]
    private string? _exportStatusMessage;

    public bool IsFlatView => !IsGroupedByReason;

    public DeadLetterMessageDetail? PreviewMessage => IsGroupedByReason
        ? (SelectedReasonGroup?.SampleMessage ?? SelectedMessage)
        : SelectedMessage;

    public bool HasPreviewMessage => PreviewMessage != null;

    public int ExportTargetCount => HasAnyActiveFilter ? FilteredMessages.Count : Messages.Count;

    public bool CanExport => !IsLoading && ExportTargetCount > 0;

    public bool HasActiveReasonFilter => !string.IsNullOrEmpty(SelectedReasonFilter);

    public bool HasActiveSearchQuery => !string.IsNullOrWhiteSpace(SearchQuery);

    public bool HasActiveSequenceAnchor => ActiveFromSequenceNumber.HasValue;

    public bool HasAnyActiveFilter => HasActiveReasonFilter || HasActiveSearchQuery;

    public bool HasReasonSummaries => Messages.Count > 0;

    public bool CanJumpToSequence => !IsLoading && !string.IsNullOrEmpty(EntityName);

    public string LoadedSequenceRangeDisplay => Messages.Count > 0
        ? $"Loaded range: Seq #{Messages[0].SequenceNumber}–#{Messages[Messages.Count - 1].SequenceNumber}"
        : string.Empty;

    public bool CanLoadMore =>
        !IsLoading &&
        HasMoreMessages &&
        !IsEndReached &&
        !IsCapReached &&
        !string.IsNullOrEmpty(EntityName);

    public bool CanScanForMatch => CanLoadMore && HasActiveSearchQuery;

    public bool CanCancelLoad => IsLoading;

    public string LoadedSummaryDisplay
    {
        get
        {
            string anchorPrefix = ActiveFromSequenceNumber.HasValue
                ? $"From #{ActiveFromSequenceNumber.Value} • "
                : string.Empty;

            string baseSummary;
            if (HasAnyActiveFilter)
            {
                baseSummary = $"Showing {FilteredMessages.Count:N0} of {Messages.Count:N0} loaded";
            }
            else if (DeadLetterCount > 0 && !IsCapReached && !IsEndReached)
            {
                return $"{anchorPrefix}Loaded {Messages.Count:N0} of ~{DeadLetterCount:N0}";
            }
            else
            {
                baseSummary = $"Loaded {Messages.Count:N0} message{(Messages.Count == 1 ? "" : "s")}";
            }

            if (IsCapReached)
            {
                return HasAnyActiveFilter
                    ? $"{anchorPrefix}{baseSummary} (limit {MaxLoadedMessages:N0} reached)"
                    : $"{anchorPrefix}Loaded {Messages.Count:N0} (limit {MaxLoadedMessages:N0} reached)";
            }

            if (IsEndReached)
            {
                return HasAnyActiveFilter
                    ? $"{anchorPrefix}{baseSummary} (end of queue)"
                    : $"{anchorPrefix}Loaded {Messages.Count:N0} (end of queue)";
            }

            return $"{anchorPrefix}{baseSummary}";
        }
    }

    public ObservableCollection<DeadLetterMessageDetail> Messages { get; } = new();
    public ObservableCollection<DeadLetterMessageDetail> FilteredMessages { get; } = new();
    public ObservableCollection<DeadLetterReasonSummary> ReasonSummaries { get; } = new();
    public ObservableCollection<DeadLetterReasonGroup> ReasonGroups { get; } = new();

    public event Action? CloseRequested;
    public event Action<DeadLetterMessageDetail, IReadOnlyList<DeadLetterMessageDetail>, int>? OpenMessageDetailRequested;
    public event Action<string>? ExportRequested;

    public MessageInspectorViewModel(IServiceBusMonitorService monitorService)
    {
        _monitorService = monitorService;
    }

    public async Task OpenForEntityAsync(ServiceBusEntityMetric entity)
    {
        CancelLoad();
        await DisposeSessionAsync();

        EntityName = !string.IsNullOrWhiteSpace(entity.TopicName)
            ? entity.TopicName
            : (entity.Kind == Models.EntityKind.TopicSubscription && entity.Name.Contains('/')
                ? entity.Name.Split('/', 2)[0]
                : entity.Name);
        EntityDisplayName = entity.DisplayName;
        EntityKind = entity.KindDisplay;
        SubscriptionName = entity.SubscriptionName ?? (entity.Kind == Models.EntityKind.TopicSubscription && entity.Name.Contains('/')
            ? entity.Name.Split('/', 2)[1]
            : null);
        DeadLetterCount = entity.DeadLetterMessageCount;
        IsOpen = true;
        ErrorMessage = null;
        CopyStatusText = "Copy Body";
        SearchQuery = string.Empty;
        JumpSequenceInput = string.Empty;
        ActiveFromSequenceNumber = null;

        ResetAccumulatedState();
        _peekSession = _monitorService.CreateDeadLetterPeekSession(EntityName, SubscriptionName);

        await LoadBatchInternalAsync(BatchSize, isInitialLoad: true);
    }

    [RelayCommand]
    public async Task RefreshAsync()
    {
        if (IsLoading || string.IsNullOrEmpty(EntityName)) return;

        await DisposeSessionAsync();
        JumpSequenceInput = string.Empty;
        ActiveFromSequenceNumber = null;
        ResetAccumulatedState();
        _peekSession = _monitorService.CreateDeadLetterPeekSession(EntityName, SubscriptionName);

        await LoadBatchInternalAsync(BatchSize, isInitialLoad: true);
    }

    [RelayCommand]
    public async Task JumpToSequenceAsync()
    {
        if (IsLoading || string.IsNullOrEmpty(EntityName)) return;

        var trimmed = JumpSequenceInput?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            await ResetSequenceAnchorAsync();
            return;
        }

        // Allow optional leading '#' (e.g. "#600") for convenience when pasting from the UI
        if (trimmed.StartsWith('#'))
        {
            trimmed = trimmed.Substring(1).Trim();
        }

        if (!long.TryParse(trimmed, out long targetSequence) || targetSequence < 0)
        {
            ErrorMessage = "Enter a valid non-negative sequence number (e.g. 550).";
            return;
        }

        JumpSequenceInput = targetSequence.ToString();
        ActiveFromSequenceNumber = targetSequence;
        ResetAccumulatedState(preserveReasonFilter: false);
        _nextSequenceNumber = targetSequence;

        await LoadBatchInternalAsync(BatchSize, isInitialLoad: true);
    }

    [RelayCommand]
    public async Task ResetSequenceAnchorAsync()
    {
        if (IsLoading || string.IsNullOrEmpty(EntityName)) return;

        await DisposeSessionAsync();
        JumpSequenceInput = string.Empty;
        ActiveFromSequenceNumber = null;
        ResetAccumulatedState();
        _peekSession = _monitorService.CreateDeadLetterPeekSession(EntityName, SubscriptionName);

        await LoadBatchInternalAsync(BatchSize, isInitialLoad: true);
    }

    [RelayCommand]
    public async Task LoadNextBatchAsync()
    {
        await LoadMoreAsync(BatchSize);
    }

    [RelayCommand]
    public async Task LoadHundredAsync()
    {
        await LoadMoreAsync(MultiBatchSize);
    }

    [RelayCommand]
    public void ClearSearch()
    {
        SearchQuery = string.Empty;
        ScanStatusMessage = null;
    }

    [RelayCommand]
    public async Task ScanNextForMatchAsync()
    {
        if (!CanScanForMatch) return;

        int capacityLeft = MaxLoadedMessages - Messages.Count;
        if (capacityLeft <= 0)
        {
            IsCapReached = true;
            HasMoreMessages = false;
            NotifyLoadStateChanged();
            return;
        }

        string trimmedQuery = SearchQuery.Trim();
        int targetToScan = Math.Min(ScanBatchCap, capacityLeft);
        int effectiveCallLimit = Math.Clamp(BatchSize, 1, AzureServiceBusMonitorService.MaxMessagesPerPeekCall);
        int minExpectedCalls = (int)Math.Ceiling(targetToScan / (double)effectiveCallLimit);
        int maxCalls = Math.Max(MaxCallsPerSingleBatch, minExpectedCalls + 3);

        _peekSession ??= _monitorService.CreateDeadLetterPeekSession(EntityName, SubscriptionName);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _activeLoadCts = cts;
        _wasUserCancelled = false;

        IsLoading = true;
        ErrorMessage = null;
        ScanStatusMessage = null;
        LoadingProgressText = $"Scanning 0 / {targetToScan} for \"{trimmedQuery}\"...";
        NotifyLoadStateChanged();

        int scannedTotal = 0;
        int matchesFound = 0;
        DeadLetterMessageDetail? firstNewMatch = null;
        bool reachedEnd = false;

        try
        {
            for (int call = 0; call < maxCalls && scannedTotal < targetToScan; call++)
            {
                cts.Token.ThrowIfCancellationRequested();

                int remaining = targetToScan - scannedTotal;
                int callMax = Math.Min(remaining, effectiveCallLimit);

                var batch = await _peekSession.PeekNextAsync(
                    fromSequenceNumber: _nextSequenceNumber,
                    maxMessages: callMax,
                    ct: cts.Token);

                if (batch.Count == 0)
                {
                    reachedEnd = true;
                    break;
                }

                long highestSeq = long.MinValue;
                int addedInBatch = 0;

                foreach (var msg in batch)
                {
                    if (scannedTotal >= targetToScan) break;

                    if (_loadedSequenceNumbers.Add(msg.SequenceNumber))
                    {
                        Messages.Add(msg);
                        addedInBatch++;
                        scannedTotal++;
                        if (msg.SequenceNumber > highestSeq)
                        {
                            highestSeq = msg.SequenceNumber;
                        }

                        if (MatchesCurrentFilters(msg))
                        {
                            matchesFound++;
                            firstNewMatch ??= msg;
                        }
                    }
                }

                LoadingProgressText = $"Scanning {scannedTotal} / {targetToScan} for \"{trimmedQuery}\"...";

                if (addedInBatch == 0 || (_nextSequenceNumber.HasValue && highestSeq < _nextSequenceNumber.Value))
                {
                    break;
                }

                _nextSequenceNumber = highestSeq + 1;

                // Stop immediately once a matching chunk is found so we avoid unnecessary broker calls.
                if (matchesFound > 0)
                {
                    break;
                }
            }

            if (reachedEnd)
            {
                IsEndReached = true;
                HasMoreMessages = false;
            }
            else if (Messages.Count >= MaxLoadedMessages)
            {
                IsCapReached = true;
                HasMoreMessages = false;
            }
            else
            {
                HasMoreMessages = Messages.Count > 0;
            }

            if (matchesFound > 0)
            {
                SelectedMessage = firstNewMatch;
                ScanStatusMessage = $"Found {matchesFound:N0} match{(matchesFound == 1 ? "" : "es")} (scanned {scannedTotal:N0})";
            }
            else if (IsEndReached)
            {
                ScanStatusMessage = $"No match found — reached end of queue (scanned {scannedTotal:N0})";
            }
            else if (IsCapReached)
            {
                ScanStatusMessage = $"No match found — reached {MaxLoadedMessages:N0}-message limit (scanned {scannedTotal:N0})";
            }
            else
            {
                ScanStatusMessage = $"No match in next {scannedTotal:N0} messages — scan again to check more";
            }
        }
        catch (OperationCanceledException)
        {
            if (_wasUserCancelled)
            {
                HasMoreMessages = !IsEndReached && Messages.Count < MaxLoadedMessages;
                ScanStatusMessage = $"Scan cancelled after {scannedTotal:N0} message{(scannedTotal == 1 ? "" : "s")}";
            }
            else
            {
                ErrorMessage = "Operation timed out while scanning messages. Please verify broker connectivity.";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to scan messages: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_activeLoadCts, cts))
            {
                _activeLoadCts = null;
            }
            _wasUserCancelled = false;
            IsLoading = false;
            LoadingProgressText = string.Empty;
            RebuildTriageViews();
            if (firstNewMatch != null && FilteredMessages.Contains(firstNewMatch))
            {
                SelectedMessage = firstNewMatch;
            }
            NotifyLoadStateChanged();
        }
    }

    public async Task LoadMoreAsync(int count)
    {
        if (!CanLoadMore || count <= 0) return;
        await LoadBatchInternalAsync(count, isInitialLoad: false);
    }

    [RelayCommand]
    public void CancelLoad()
    {
        var cts = _activeLoadCts;
        if (cts != null && !cts.IsCancellationRequested)
        {
            _wasUserCancelled = true;
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already finished and disposed
            }
        }
    }

    private void ResetAccumulatedState(bool preserveReasonFilter = false)
    {
        Messages.Clear();
        FilteredMessages.Clear();
        ReasonSummaries.Clear();
        ReasonGroups.Clear();
        _loadedSequenceNumbers.Clear();
        _expandedReasonGroups.Clear();
        _nextSequenceNumber = null;
        SelectedMessage = null;
        if (!preserveReasonFilter)
        {
            SelectedReasonFilter = null;
        }
        SelectedReasonGroup = null;
        ScanStatusMessage = null;
        ExportStatusMessage = null;
        ErrorMessage = null;
        IsEndReached = false;
        IsCapReached = false;
        HasMoreMessages = true;
        NotifyLoadStateChanged();
    }

    private async Task LoadBatchInternalAsync(int requestedCount, bool isInitialLoad)
    {
        if (IsLoading || string.IsNullOrEmpty(EntityName)) return;

        int capacityLeft = MaxLoadedMessages - Messages.Count;
        if (capacityLeft <= 0)
        {
            IsCapReached = true;
            HasMoreMessages = false;
            NotifyLoadStateChanged();
            return;
        }

        if (IsEndReached) return;

        int targetToAdd = Math.Min(Math.Max(1, requestedCount), capacityLeft);
        int effectiveCallLimit = Math.Clamp(BatchSize, 1, AzureServiceBusMonitorService.MaxMessagesPerPeekCall);

        // Strictly bounded call budget: allows multi-batch actions (e.g., +100 as 2x50)
        // and short AMQP frame retries while guaranteeing we never loop unboundedly.
        int minExpectedCalls = (int)Math.Ceiling(targetToAdd / (double)effectiveCallLimit);
        int maxCalls = Math.Max(MaxCallsPerSingleBatch, minExpectedCalls + 3);

        _peekSession ??= _monitorService.CreateDeadLetterPeekSession(EntityName, SubscriptionName);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        _activeLoadCts = cts;
        _wasUserCancelled = false;

        IsLoading = true;
        ErrorMessage = null;
        LoadingProgressText = targetToAdd > effectiveCallLimit
            ? $"Loading 0 / {targetToAdd}..."
            : $"Loading up to {targetToAdd}...";
        NotifyLoadStateChanged();

        int addedTotal = 0;
        bool reachedEnd = false;

        try
        {
            for (int call = 0; call < maxCalls && addedTotal < targetToAdd; call++)
            {
                cts.Token.ThrowIfCancellationRequested();

                int remaining = targetToAdd - addedTotal;
                int callMax = Math.Min(remaining, effectiveCallLimit);

                var batch = await _peekSession.PeekNextAsync(
                    fromSequenceNumber: _nextSequenceNumber,
                    maxMessages: callMax,
                    ct: cts.Token);

                if (batch.Count == 0)
                {
                    reachedEnd = true;
                    break;
                }

                long highestSeq = long.MinValue;
                int addedInBatch = 0;

                foreach (var msg in batch)
                {
                    if (addedTotal >= targetToAdd) break;

                    if (_loadedSequenceNumbers.Add(msg.SequenceNumber))
                    {
                        Messages.Add(msg);
                        addedInBatch++;
                        addedTotal++;
                        if (msg.SequenceNumber > highestSeq)
                        {
                            highestSeq = msg.SequenceNumber;
                        }
                    }
                }

                if (targetToAdd > effectiveCallLimit)
                {
                    LoadingProgressText = $"Loading {addedTotal} / {targetToAdd}...";
                }

                if (addedInBatch == 0 || (_nextSequenceNumber.HasValue && highestSeq < _nextSequenceNumber.Value))
                {
                    break;
                }

                _nextSequenceNumber = highestSeq + 1;
            }

            if (isInitialLoad || SelectedMessage == null)
            {
                SelectedMessage = Messages.FirstOrDefault();
            }

            if (reachedEnd)
            {
                IsEndReached = true;
                HasMoreMessages = false;
            }
            else if (Messages.Count >= MaxLoadedMessages)
            {
                IsCapReached = true;
                HasMoreMessages = false;
            }
            else
            {
                HasMoreMessages = Messages.Count > 0;
            }
        }
        catch (OperationCanceledException)
        {
            // Keep everything already loaded on cancel or timeout.
            if (_wasUserCancelled)
            {
                HasMoreMessages = !IsEndReached && Messages.Count < MaxLoadedMessages;
            }
            else
            {
                ErrorMessage = "Operation timed out while peeking messages. Please verify broker connectivity.";
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Failed to peek messages: {ex.Message}";
        }
        finally
        {
            if (ReferenceEquals(_activeLoadCts, cts))
            {
                _activeLoadCts = null;
            }
            _wasUserCancelled = false;
            IsLoading = false;
            LoadingProgressText = string.Empty;
            RebuildTriageViews();
            NotifyLoadStateChanged();
        }
    }

    private void NotifyLoadStateChanged()
    {
        OnPropertyChanged(nameof(LoadedSummaryDisplay));
        OnPropertyChanged(nameof(LoadedSequenceRangeDisplay));
        OnPropertyChanged(nameof(CanLoadMore));
        OnPropertyChanged(nameof(CanScanForMatch));
        OnPropertyChanged(nameof(CanJumpToSequence));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(ExportTargetCount));
        OnPropertyChanged(nameof(CanCancelLoad));
        OnPropertyChanged(nameof(HasReasonSummaries));
        OnPropertyChanged(nameof(HasAnyActiveFilter));
        OnPropertyChanged(nameof(PreviewMessage));
        OnPropertyChanged(nameof(HasPreviewMessage));
    }

    [RelayCommand]
    public void TogglePreviewPane()
    {
        IsPreviewPaneOpen = !IsPreviewPaneOpen;
    }

    [RelayCommand]
    public void RequestExportJson()
    {
        if (!CanExport) return;
        ExportRequested?.Invoke("json");
    }

    [RelayCommand]
    public void RequestExportCsv()
    {
        if (!CanExport) return;
        ExportRequested?.Invoke("csv");
    }

    public IReadOnlyList<DeadLetterMessageDetail> GetExportTargetMessages()
    {
        return HasAnyActiveFilter ? FilteredMessages.ToList() : Messages.ToList();
    }

    public string BuildExportContent(string format)
    {
        var targets = GetExportTargetMessages();
        return string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase)
            ? DeadLetterExportService.FormatAsCsv(targets)
            : DeadLetterExportService.FormatAsJson(targets, EntityDisplayName);
    }

    public string GetSuggestedExportFileName(string format)
    {
        return DeadLetterExportService.BuildDefaultFileName(EntityDisplayName, format);
    }

    public void ReportExportSuccess(string fileName, int exportedCount)
    {
        ErrorMessage = null;
        string scope = HasAnyActiveFilter ? "filtered " : string.Empty;
        ExportStatusMessage = $"Exported {exportedCount:N0} {scope}message{(exportedCount == 1 ? "" : "s")} to {fileName}";
    }

    private bool MatchesCurrentFilters(DeadLetterMessageDetail msg)
    {
        if (SelectedReasonFilter != null &&
            !string.Equals(msg.FormattedDeadLetterReason, SelectedReasonFilter, StringComparison.Ordinal))
        {
            return false;
        }

        return msg.MatchesSearch(SearchQuery);
    }

    [RelayCommand]
    public void SelectReasonFilter(string? reasonKey)
    {
        // Clicking the currently active reason chip clears the filter back to "All"
        if (reasonKey != null && string.Equals(SelectedReasonFilter, reasonKey, StringComparison.Ordinal))
        {
            SelectedReasonFilter = null;
        }
        else
        {
            SelectedReasonFilter = reasonKey;
        }

        RebuildTriageViews();
        NotifyLoadStateChanged();
    }

    public bool SelectReasonFilterByShortcut(int shortcutNumber)
    {
        if (shortcutNumber == 0)
        {
            SelectReasonFilter(null);
            return true;
        }

        var summary = ReasonSummaries.FirstOrDefault(s => s.ShortcutNumber == shortcutNumber);
        if (summary == null) return false;

        SelectReasonFilter(summary.ReasonKey);
        return true;
    }

    [RelayCommand]
    public void ToggleGroupByReason()
    {
        IsGroupedByReason = !IsGroupedByReason;
        if (IsGroupedByReason && SelectedReasonGroup == null)
        {
            SelectedReasonGroup = ReasonGroups.FirstOrDefault();
        }
    }

    public void FilterToReasonAndShowList(string reason)
    {
        SelectedReasonFilter = reason;
        IsGroupedByReason = false;
        RebuildTriageViews();
        NotifyLoadStateChanged();
    }

    public void ToggleGroupExpanded(DeadLetterReasonGroup? group)
    {
        var target = group ?? SelectedReasonGroup;
        if (target == null) return;

        target.IsExpanded = !target.IsExpanded;
        if (target.IsExpanded)
        {
            _expandedReasonGroups.Add(target.Reason);
        }
        else
        {
            _expandedReasonGroups.Remove(target.Reason);
        }
    }

    public void OpenGroupDetail(DeadLetterReasonGroup? group, DeadLetterMessageDetail? specificMessage = null)
    {
        var targetGroup = group ?? SelectedReasonGroup;
        if (targetGroup == null || targetGroup.Messages.Count == 0) return;

        var targetMsg = specificMessage ?? targetGroup.SampleMessage;
        var index = targetGroup.Messages.IndexOf(targetMsg);
        if (index < 0) index = 0;

        SelectedMessage = targetMsg;
        OpenMessageDetailRequested?.Invoke(targetMsg, targetGroup.Messages, index);
    }

    private void RebuildTriageViews()
    {
        // 1. Group all loaded messages by normalized DeadLetterReason
        var groupedAll = Messages
            .GroupBy(m => m.FormattedDeadLetterReason, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Reset filter if the selected reason no longer exists in loaded messages
        if (SelectedReasonFilter != null &&
            !groupedAll.Any(g => string.Equals(g.Key, SelectedReasonFilter, StringComparison.Ordinal)))
        {
            SelectedReasonFilter = null;
        }

        // 2. Rebuild summary chips (All + each reason ordered by frequency)
        ReasonSummaries.Clear();
        if (Messages.Count > 0)
        {
            ReasonSummaries.Add(new DeadLetterReasonSummary
            {
                ReasonKey = null,
                Label = "All",
                Count = Messages.Count,
                IsSelected = SelectedReasonFilter == null,
                ShortcutNumber = 0,
                ShowShortcutHint = ShowKeyboardHints
            });

            int shortcut = 1;
            foreach (var group in groupedAll)
            {
                ReasonSummaries.Add(new DeadLetterReasonSummary
                {
                    ReasonKey = group.Key,
                    Label = group.Key,
                    Count = group.Count(),
                    IsSelected = string.Equals(SelectedReasonFilter, group.Key, StringComparison.Ordinal),
                    ShortcutNumber = shortcut++,
                    ShowShortcutHint = ShowKeyboardHints
                });
            }
        }

        // 3. Rebuild FilteredMessages while preserving existing selection when possible
        var previousSelection = SelectedMessage;
        FilteredMessages.Clear();
        foreach (var msg in Messages)
        {
            if (MatchesCurrentFilters(msg))
            {
                FilteredMessages.Add(msg);
            }
        }

        if (previousSelection != null && FilteredMessages.Contains(previousSelection))
        {
            SelectedMessage = previousSelection;
        }
        else
        {
            SelectedMessage = FilteredMessages.FirstOrDefault();
        }

        // 4. Rebuild collapsible ReasonGroups over the currently matching messages
        var previousGroupReason = SelectedReasonGroup?.Reason;
        ReasonGroups.Clear();
        int totalLoaded = Math.Max(1, Messages.Count);

        var groupedMatching = FilteredMessages
            .GroupBy(m => m.FormattedDeadLetterReason, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groupedMatching)
        {
            var groupMessages = group.ToList();
            var reasonGroup = new DeadLetterReasonGroup
            {
                Reason = group.Key,
                ShareOfLoaded = groupMessages.Count / (double)totalLoaded,
                SampleMessage = groupMessages[0],
                OldestEnqueuedTime = groupMessages.Min(m => m.EnqueuedTime),
                NewestEnqueuedTime = groupMessages.Max(m => m.EnqueuedTime),
                Messages = new ObservableCollection<DeadLetterMessageDetail>(groupMessages),
                IsExpanded = _expandedReasonGroups.Contains(group.Key)
            };
            ReasonGroups.Add(reasonGroup);
        }

        SelectedReasonGroup = previousGroupReason != null
            ? ReasonGroups.FirstOrDefault(g => string.Equals(g.Reason, previousGroupReason, StringComparison.Ordinal))
              ?? ReasonGroups.FirstOrDefault()
            : ReasonGroups.FirstOrDefault();
    }

    [RelayCommand]
    public void OpenDetail(DeadLetterMessageDetail? message)
    {
        if (IsGroupedByReason && message == null)
        {
            OpenGroupDetail(SelectedReasonGroup);
            return;
        }

        var targetMessage = message ?? SelectedMessage;
        if (targetMessage == null) return;

        var list = FilteredMessages.Count > 0 ? FilteredMessages : Messages;
        var index = list.IndexOf(targetMessage);
        if (index < 0)
        {
            list = Messages;
            index = list.IndexOf(targetMessage);
            if (index < 0) index = 0;
        }

        OpenMessageDetailRequested?.Invoke(targetMessage, list, index);
    }

    [RelayCommand]
    public void Close()
    {
        CancelLoad();
        _ = DisposeSessionAsync();
        IsOpen = false;
        CloseRequested?.Invoke();
    }

    public async ValueTask DisposeSessionAsync()
    {
        var session = Interlocked.Exchange(ref _peekSession, null);
        if (session != null)
        {
            try
            {
                await session.DisposeAsync();
            }
            catch
            {
                // Ignore disposal errors during cleanup
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        CancelLoad();
        await DisposeSessionAsync();
    }

    [RelayCommand]
    public async Task CopyBodyAsync()
    {
        var target = PreviewMessage;
        if (target == null || string.IsNullOrEmpty(target.FormattedBody)) return;

        try
        {
            var clipboard = App.GetClipboard();
            if (clipboard != null)
            {
                await clipboard.SetTextAsync(target.FormattedBody);
                CopyStatusText = "Copied!";
                await Task.Delay(1500);
                CopyStatusText = "Copy Body";
            }
        }
        catch
        {
            // Clipboard error fallback
        }
    }
}
