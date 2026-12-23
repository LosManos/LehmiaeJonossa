using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Xunit;
using LehmiaeJonossa.Models;
using LehmiaeJonossa.Services;
using LehmiaeJonossa.ViewModels;

namespace LehmiaeJonossa.Tests;

public class MonitorTests
{
    [Fact]
    public void EntityMetric_DeadLetterFlag_IsTrueWhenCountGreaterThanZero()
    {
        var entityWithDlq = new ServiceBusEntityMetric
        {
            Name = "orders-queue",
            Kind = EntityKind.Queue,
            ActiveMessageCount = 10,
            DeadLetterMessageCount = 5,
            TotalMessageCount = 15,
            SizeInBytes = 2048
        };

        var entityHealthy = new ServiceBusEntityMetric
        {
            Name = "payments-queue",
            Kind = EntityKind.Queue,
            ActiveMessageCount = 10,
            DeadLetterMessageCount = 0,
            TotalMessageCount = 10,
            SizeInBytes = 1024
        };

        var entityZeroActive = new ServiceBusEntityMetric
        {
            Name = "empty-queue",
            Kind = EntityKind.Queue,
            ActiveMessageCount = 0,
            DeadLetterMessageCount = 0,
            TotalMessageCount = 0,
            SizeInBytes = 0
        };

        Assert.True(entityWithDlq.HasDeadLetters);
        Assert.True(entityWithDlq.HasActiveMessages);
        Assert.Equal("5", entityWithDlq.FormattedDeadLetterCount);
        Assert.Equal("orders-queue", entityWithDlq.DisplayName);
        Assert.Equal("Queue", entityWithDlq.KindDisplay);

        Assert.False(entityHealthy.HasDeadLetters);
        Assert.True(entityHealthy.HasActiveMessages);
        Assert.Equal("0", entityHealthy.FormattedDeadLetterCount);

        Assert.False(entityZeroActive.HasActiveMessages);
        Assert.Equal("0", entityZeroActive.FormattedActiveCount);
    }

    [Fact]
    public void EntityMetric_TopicSubscriptionDisplayName_FormatsNicely()
    {
        var sub = new ServiceBusEntityMetric
        {
            Name = "events/sub-audit",
            Kind = EntityKind.TopicSubscription,
            TopicName = "events",
            SubscriptionName = "sub-audit",
            ActiveMessageCount = 2,
            DeadLetterMessageCount = 3,
            TotalMessageCount = 5,
            SizeInBytes = 4096
        };

        Assert.Equal("events / sub-audit", sub.DisplayName);
        Assert.Equal("Topic Subscription", sub.KindDisplay);
        Assert.True(sub.HasDeadLetters);
    }

    [Fact]
    public void DeadLetterMessageDetail_JsonFormatting_IndentsValidJson()
    {
        var detail = new DeadLetterMessageDetail
        {
            MessageId = "msg-1",
            SequenceNumber = 1,
            EnqueuedTime = DateTimeOffset.UtcNow,
            DeliveryCount = 1,
            DeadLetterReason = "MaxDeliveryCountExceeded",
            BodyRaw = "{\"foo\":\"bar\",\"count\":42}"
        };

        Assert.Contains("\n", detail.FormattedBody);
        Assert.Contains("\"foo\": \"bar\"", detail.FormattedBody);
        Assert.Contains("\"count\": 42", detail.FormattedBody);
    }

    [Fact]
    public void DeadLetterMessageDetail_RawString_ReturnedWhenNotJson()
    {
        var detail = new DeadLetterMessageDetail
        {
            MessageId = "msg-2",
            SequenceNumber = 2,
            EnqueuedTime = DateTimeOffset.UtcNow,
            DeliveryCount = 1,
            DeadLetterReason = "BadEncoding",
            BodyRaw = "Plain text payload that is not JSON"
        };

        Assert.Equal("Plain text payload that is not JSON", detail.FormattedBody);
    }

    [Fact]
    public async Task ServiceBusMonitorService_DemoMode_ReturnsEntitiesSortedByDeadLetters()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);

        var metrics = await service.GetEntityMetricsAsync();

        Assert.NotEmpty(metrics);
        Assert.True(metrics.First().HasDeadLetters, "Entities with dead letters should appear first");
        Assert.True(metrics.First().DeadLetterMessageCount >= metrics.Last().DeadLetterMessageCount);

        var peeked = await service.PeekDeadLetterMessagesAsync("orders-processing");
        Assert.NotEmpty(peeked);
        Assert.All(peeked, p => Assert.False(string.IsNullOrEmpty(p.DeadLetterReason)));
    }

    [Fact]
    public void Themes_AllFourThemesAreAvailable()
    {
        var themes = Enum.GetValues<AppTheme>();
        Assert.Contains(AppTheme.Light, themes);
        Assert.Contains(AppTheme.Dark, themes);
        Assert.Contains(AppTheme.Lego, themes);
        Assert.Contains(AppTheme.Barbie, themes);
    }

    [Fact]
    public void AuthModes_AllThreeModesAreAvailable()
    {
        var modes = Enum.GetValues<AuthMode>();
        Assert.Contains(AuthMode.DefaultAzureCredential, modes);
        Assert.Contains(AuthMode.SystemAssignedManagedIdentity, modes);
        Assert.Contains(AuthMode.UserAssignedManagedIdentity, modes);
    }

    [Fact]
    public async Task ServiceBusMonitorService_DemoMode_SetsAccountIdentity()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        Assert.Equal("Mock Environment", service.CurrentAccountIdentity);
        Assert.Equal("Demo Mode (Mock Service Bus)", service.AuthStatusMessage);

        var namespaces = await service.DiscoverNamespacesAsync();
        Assert.NotNull(namespaces);
    }

    [Fact]
    public void DeadLetterMessageDetail_BodyPreview_TruncatesAndFlattensNewlines()
    {
        var longBody = "Line 1\r\nLine 2 with very long content that exceeds eighty characters in length so that we can verify truncation behavior in the DataGrid row presentation.";
        var detail = new DeadLetterMessageDetail
        {
            MessageId = "msg-prev-1",
            SequenceNumber = 100,
            EnqueuedTime = DateTimeOffset.UtcNow,
            DeliveryCount = 3,
            DeadLetterReason = "Failed",
            BodyRaw = longBody
        };

        Assert.DoesNotContain("\r", detail.BodyPreview);
        Assert.DoesNotContain("\n", detail.BodyPreview);
        Assert.EndsWith("...", detail.BodyPreview);
        Assert.True(detail.BodyPreview.Length <= 85);
    }

    [Fact]
    public async Task ServiceBusMonitorService_Pagination_ReturnsPagingSlicesCorrectly()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);

        // Page 1: 10 messages
        var page1 = await service.PeekDeadLetterMessagesAsync("orders-processing", maxMessages: 10);
        Assert.Equal(10, page1.Count);
        Assert.Equal(500, page1.First().SequenceNumber);

        // Page 2: starting after page 1
        var nextSeq = page1.Last().SequenceNumber + 1;
        var page2 = await service.PeekDeadLetterMessagesAsync("orders-processing", fromSequenceNumber: nextSeq, maxMessages: 10);
        Assert.Equal(10, page2.Count);
        Assert.Equal(page1.Last().SequenceNumber + 1, page2.First().SequenceNumber);
        Assert.NotEqual(page1.First().MessageId, page2.First().MessageId);
    }

    [Fact]
    public void MessageDetailViewModel_Navigation_StepsBackAndForthCorrectly()
    {
        var now = DateTimeOffset.UtcNow;
        var messages = new List<DeadLetterMessageDetail>
        {
            new() { MessageId = "id-1", SequenceNumber = 1, EnqueuedTime = now, DeliveryCount = 1, DeadLetterReason = "R1", BodyRaw = "b1" },
            new() { MessageId = "id-2", SequenceNumber = 2, EnqueuedTime = now, DeliveryCount = 2, DeadLetterReason = "R2", BodyRaw = "b2" },
            new() { MessageId = "id-3", SequenceNumber = 3, EnqueuedTime = now, DeliveryCount = 3, DeadLetterReason = "R3", BodyRaw = "b3" }
        };

        var vm = new MessageDetailViewModel(messages, initialIndex: 0);
        Assert.Equal("id-1", vm.CurrentMessage?.MessageId);
        Assert.False(vm.CanGoPrevious);
        Assert.True(vm.CanGoNext);
        Assert.Equal("Message 1 of 3", vm.PositionDisplay);

        // Advance to next
        vm.Next();
        Assert.Equal("id-2", vm.CurrentMessage?.MessageId);
        Assert.True(vm.CanGoPrevious);
        Assert.True(vm.CanGoNext);
        Assert.Equal("Message 2 of 3", vm.PositionDisplay);

        // Advance to last
        vm.Next();
        Assert.Equal("id-3", vm.CurrentMessage?.MessageId);
        Assert.True(vm.CanGoPrevious);
        Assert.False(vm.CanGoNext);

        // Cannot go past last
        vm.Next();
        Assert.Equal("id-3", vm.CurrentMessage?.MessageId);

        // Go back
        vm.Previous();
        Assert.Equal("id-2", vm.CurrentMessage?.MessageId);
    }

    [Fact]
    public async Task MessageInspectorViewModel_AccumulatingLoad_Appends_batches_and_preserves_selection()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);

        var vm = new MessageInspectorViewModel(service);

        var metric = new ServiceBusEntityMetric
        {
            Name = "orders-processing",
            Kind = EntityKind.Queue,
            DeadLetterMessageCount = 150
        };

        await vm.OpenForEntityAsync(metric);

        Assert.Equal(50, vm.Messages.Count);
        Assert.True(vm.CanLoadMore);
        Assert.False(vm.IsEndReached);
        Assert.Contains("50", vm.LoadedSummaryDisplay);

        // Remember user selection across append
        var pinnedSelection = vm.Messages[10];
        vm.SelectedMessage = pinnedSelection;

        // Load +100 appends cleanly to reach all 150 demo messages
        await vm.LoadHundredAsync();
        Assert.Equal(150, vm.Messages.Count);
        Assert.Equal(150, vm.Messages.Select(m => m.SequenceNumber).Distinct().Count());
        Assert.Equal(pinnedSelection, vm.SelectedMessage);

        // Next load detects the true end of queue without clearing loaded rows
        await vm.LoadNextBatchAsync();
        Assert.Equal(150, vm.Messages.Count);
        Assert.True(vm.IsEndReached);
        Assert.False(vm.CanLoadMore);
        Assert.Contains("end of queue", vm.LoadedSummaryDisplay);
    }

    private sealed class MockPeekMonitorService : IServiceBusMonitorService
    {
        private readonly List<DeadLetterMessageDetail> _messages;
        private readonly int _maxPerBrokerCall;
        private readonly Func<int, CancellationToken, Task>? _beforePeekAsync;

        public int PeekCallCount { get; private set; }
        public int SessionsCreated { get; private set; }
        public int SessionsDisposed { get; private set; }
        public List<int> RequestedBatchSizes { get; } = new();

        public bool IsConnected => true;
        public string? CurrentNamespace => "sb-test.servicebus.windows.net";
        public string AuthStatusMessage => "Connected";
        public string? CurrentAccountIdentity => "Test";
        public bool IsDemoMode => false;

        public MockPeekMonitorService(
            int totalMessages,
            int maxPerBrokerCall,
            Func<int, CancellationToken, Task>? beforePeekAsync = null)
        {
            _maxPerBrokerCall = maxPerBrokerCall;
            _beforePeekAsync = beforePeekAsync;
            var now = DateTimeOffset.UtcNow;
            _messages = Enumerable.Range(1, totalMessages).Select(i => new DeadLetterMessageDetail
            {
                MessageId = $"msg-{i}",
                SequenceNumber = 1000 + i,
                EnqueuedTime = now.AddMinutes(-totalMessages + i),
                DeliveryCount = 1,
                DeadLetterReason = "TestReason",
                BodyRaw = $"{{\"index\":{i}}}"
            }).ToList();
        }

        public Task ConnectAsync(string namespaceOrEndpoint, AuthMode authMode, string? clientId = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<ServiceBusEntityMetric>> GetEntityMetricsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ServiceBusEntityMetric>>(Array.Empty<ServiceBusEntityMetric>());
        public Task<IReadOnlyList<string>> DiscoverNamespacesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public void SetDemoMode(bool enabled) { }

        public Task<IReadOnlyList<DeadLetterMessageDetail>> PeekDeadLetterMessagesAsync(
            string entityName,
            string? subscriptionName = null,
            long? fromSequenceNumber = null,
            int maxMessages = 20,
            CancellationToken ct = default)
        {
            return PeekInternalAsync(fromSequenceNumber, maxMessages, ct);
        }

        public IDeadLetterPeekSession CreateDeadLetterPeekSession(string entityName, string? subscriptionName = null)
        {
            SessionsCreated++;
            return new MockPeekSession(this);
        }

        private async Task<IReadOnlyList<DeadLetterMessageDetail>> PeekInternalAsync(
            long? fromSequenceNumber,
            int maxMessages,
            CancellationToken ct)
        {
            PeekCallCount++;
            RequestedBatchSizes.Add(maxMessages);

            if (_beforePeekAsync != null)
            {
                await _beforePeekAsync(PeekCallCount, ct);
            }

            ct.ThrowIfCancellationRequested();

            var effectiveMax = Math.Min(maxMessages, _maxPerBrokerCall);
            var query = _messages.AsEnumerable();
            if (fromSequenceNumber.HasValue)
            {
                query = query.Where(m => m.SequenceNumber >= fromSequenceNumber.Value);
            }
            return query.Take(effectiveMax).ToList();
        }

        private sealed class MockPeekSession : IDeadLetterPeekSession
        {
            private readonly MockPeekMonitorService _owner;
            private bool _disposed;

            public MockPeekSession(MockPeekMonitorService owner) => _owner = owner;

            public Task<IReadOnlyList<DeadLetterMessageDetail>> PeekNextAsync(
                long? fromSequenceNumber = null,
                int maxMessages = 50,
                CancellationToken ct = default)
            {
                return _owner.PeekInternalAsync(fromSequenceNumber, maxMessages, ct);
            }

            public ValueTask DisposeAsync()
            {
                if (!_disposed)
                {
                    _disposed = true;
                    _owner.SessionsDisposed++;
                }
                return ValueTask.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task MessageInspectorViewModel_LoadHundred_Caps_each_broker_call_at_50_messages_and_reuses_session()
    {
        var service = new MockPeekMonitorService(totalMessages: 200, maxPerBrokerCall: 50);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-dlq", Kind = EntityKind.Queue, DeadLetterMessageCount = 200 };

        await vm.OpenForEntityAsync(metric);
        await vm.LoadHundredAsync();

        Assert.Equal(150, vm.Messages.Count);
        Assert.Equal(1, service.SessionsCreated);
        Assert.Equal(0, service.SessionsDisposed);
        Assert.All(service.RequestedBatchSizes, size => Assert.InRange(size, 1, AzureServiceBusMonitorService.MaxMessagesPerPeekCall));
    }

    [Fact]
    public async Task MessageInspectorViewModel_ShortBrokerBatch_Fills_batch_and_keeps_HasMoreMessages_true()
    {
        // Broker returns at most 4 messages per call even when 10 are requested
        var service = new MockPeekMonitorService(totalMessages: 25, maxPerBrokerCall: 4);
        var vm = new MessageInspectorViewModel(service) { BatchSize = 10 };
        var metric = new ServiceBusEntityMetric { Name = "large-payload-queue", Kind = EntityKind.Queue, DeadLetterMessageCount = 25 };

        await vm.OpenForEntityAsync(metric);

        Assert.Equal(10, vm.Messages.Count);
        Assert.Equal(1001, vm.Messages.First().SequenceNumber);
        Assert.Equal(1010, vm.Messages.Last().SequenceNumber);
        Assert.True(vm.HasMoreMessages);

        await vm.LoadNextBatchAsync();
        Assert.Equal(20, vm.Messages.Count);
        Assert.Equal(1020, vm.Messages.Last().SequenceNumber);
        Assert.True(vm.HasMoreMessages);

        await vm.LoadNextBatchAsync();
        Assert.Equal(25, vm.Messages.Count);
        Assert.Equal(1025, vm.Messages.Last().SequenceNumber);
        Assert.True(vm.IsEndReached);
        Assert.False(vm.HasMoreMessages);
    }

    [Fact]
    public async Task MessageInspectorViewModel_ShortBrokerBatch_Caps_calls_per_batch_without_disabling_HasMoreMessages()
    {
        // Broker returns only 2 messages per call; MaxCallsPerSingleBatch (5) yields 10 (< BatchSize 20),
        // yet HasMoreMessages must remain true because the broker never returned an empty batch.
        var service = new MockPeekMonitorService(totalMessages: 30, maxPerBrokerCall: 2);
        var vm = new MessageInspectorViewModel(service) { BatchSize = 20 };
        var metric = new ServiceBusEntityMetric { Name = "huge-payload-queue", Kind = EntityKind.Queue, DeadLetterMessageCount = 30 };

        await vm.OpenForEntityAsync(metric);

        Assert.Equal(MessageInspectorViewModel.MaxCallsPerSingleBatch, service.PeekCallCount);
        Assert.Equal(10, vm.Messages.Count);
        Assert.True(vm.HasMoreMessages);

        await vm.LoadNextBatchAsync();
        Assert.Equal(20, vm.Messages.Count);
        Assert.Equal(1020, vm.Messages.Last().SequenceNumber);
        Assert.True(vm.HasMoreMessages);
    }

    [Fact]
    public async Task MessageInspectorViewModel_HardCeiling_Stops_at_MaxLoadedMessages_and_disables_CanLoadMore()
    {
        var service = new MockPeekMonitorService(totalMessages: 200, maxPerBrokerCall: 50);
        var vm = new MessageInspectorViewModel(service)
        {
            BatchSize = 50,
            MaxLoadedMessages = 120
        };
        var metric = new ServiceBusEntityMetric { Name = "large-queue", Kind = EntityKind.Queue, DeadLetterMessageCount = 200 };

        await vm.OpenForEntityAsync(metric);
        Assert.Equal(50, vm.Messages.Count);
        Assert.False(vm.IsCapReached);

        // Requesting +100 when only 70 capacity remains stops cleanly at 120
        await vm.LoadHundredAsync();
        Assert.Equal(120, vm.Messages.Count);
        Assert.True(vm.IsCapReached);
        Assert.False(vm.CanLoadMore);
        Assert.Contains("limit 120 reached", vm.LoadedSummaryDisplay);
    }

    [Fact]
    public async Task MessageInspectorViewModel_CancelLoad_Preserves_already_loaded_messages_without_error()
    {
        MessageInspectorViewModel? vmRef = null;
        var service = new MockPeekMonitorService(
            totalMessages: 200,
            maxPerBrokerCall: 50,
            beforePeekAsync: (callNumber, ct) =>
            {
                // On the 3rd peek call (second chunk of LoadHundredAsync), user cancels
                if (callNumber == 3)
                {
                    vmRef?.CancelLoad();
                }
                return Task.CompletedTask;
            });

        var vm = new MessageInspectorViewModel(service) { BatchSize = 50 };
        vmRef = vm;
        var metric = new ServiceBusEntityMetric { Name = "cancel-queue", Kind = EntityKind.Queue, DeadLetterMessageCount = 200 };

        await vm.OpenForEntityAsync(metric);
        Assert.Equal(50, vm.Messages.Count);

        await vm.LoadHundredAsync();

        // First chunk (+50) of LoadHundredAsync succeeded before cancel on call #3
        Assert.Equal(100, vm.Messages.Count);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.IsLoading);
        Assert.True(vm.CanLoadMore);
    }

    [Fact]
    public async Task MessageInspectorViewModel_Refresh_and_Dispose_Disposes_previous_peek_session()
    {
        var service = new MockPeekMonitorService(totalMessages: 120, maxPerBrokerCall: 50);
        var vm = new MessageInspectorViewModel(service) { BatchSize = 50 };
        var metric = new ServiceBusEntityMetric { Name = "session-queue", Kind = EntityKind.Queue, DeadLetterMessageCount = 120 };

        await vm.OpenForEntityAsync(metric);
        await vm.LoadNextBatchAsync();
        Assert.Equal(100, vm.Messages.Count);
        Assert.Equal(1, service.SessionsCreated);
        Assert.Equal(0, service.SessionsDisposed);

        await vm.RefreshAsync();
        Assert.Equal(50, vm.Messages.Count);
        Assert.Equal(2, service.SessionsCreated);
        Assert.Equal(1, service.SessionsDisposed);

        await vm.DisposeAsync();
        Assert.Equal(2, service.SessionsDisposed);
    }

    [Fact]
    public void MessageDetailViewModel_NotifyMessagesUpdated_Updates_TotalCount_and_CanGoNext()
    {
        var now = DateTimeOffset.UtcNow;
        var messages = new System.Collections.ObjectModel.ObservableCollection<DeadLetterMessageDetail>
        {
            new() { MessageId = "id-1", SequenceNumber = 1, EnqueuedTime = now, DeliveryCount = 1, DeadLetterReason = "R1", BodyRaw = "b1" }
        };

        var detailVm = new MessageDetailViewModel(messages, initialIndex: 0);
        Assert.False(detailVm.CanGoNext);
        Assert.Equal("Message 1 of 1", detailVm.PositionDisplay);

        messages.Add(new DeadLetterMessageDetail { MessageId = "id-2", SequenceNumber = 2, EnqueuedTime = now, DeliveryCount = 1, DeadLetterReason = "R2", BodyRaw = "b2" });
        detailVm.NotifyMessagesUpdated();

        Assert.True(detailVm.CanGoNext);
        Assert.Equal(2, detailVm.TotalCount);
        Assert.Equal("Message 1 of 2", detailVm.PositionDisplay);
    }

    [Fact]
    public async Task MessageInspectorViewModel_ReasonSummaries_Orders_by_count_descending_with_All_chip_first()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-processing", Kind = EntityKind.Queue, DeadLetterMessageCount = 150 };

        await vm.OpenForEntityAsync(metric);
        await vm.LoadHundredAsync();

        Assert.True(vm.HasReasonSummaries);
        Assert.True(vm.ReasonSummaries.Count > 2);

        // First chip is always "All" with shortcut 0
        var allChip = vm.ReasonSummaries[0];
        Assert.Null(allChip.ReasonKey);
        Assert.Equal("All", allChip.Label);
        Assert.Equal(150, allChip.Count);
        Assert.Equal(0, allChip.ShortcutNumber);
        Assert.True(allChip.IsSelected);

        // Remaining chips are ordered by count descending and sum to total loaded
        var reasonChips = vm.ReasonSummaries.Skip(1).ToList();
        Assert.Equal(150, reasonChips.Sum(c => c.Count));
        for (int i = 1; i < reasonChips.Count; i++)
        {
            Assert.True(reasonChips[i - 1].Count >= reasonChips[i].Count);
        }
        Assert.Equal("MaxDeliveryCountExceeded", reasonChips[0].Label);
        Assert.Equal(1, reasonChips[0].ShortcutNumber);
    }

    [Fact]
    public async Task MessageInspectorViewModel_SelectReasonFilter_Filters_messages_and_toggles_back_to_All()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-processing", Kind = EntityKind.Queue, DeadLetterMessageCount = 150 };

        await vm.OpenForEntityAsync(metric);
        await vm.LoadHundredAsync();

        var targetChip = vm.ReasonSummaries.First(c => c.ReasonKey == "SchemaValidationFailed");
        vm.SelectReasonFilter(targetChip.ReasonKey);

        Assert.Equal("SchemaValidationFailed", vm.SelectedReasonFilter);
        Assert.True(vm.HasActiveReasonFilter);
        Assert.Equal(targetChip.Count, vm.FilteredMessages.Count);
        Assert.All(vm.FilteredMessages, m => Assert.Equal("SchemaValidationFailed", m.FormattedDeadLetterReason));
        Assert.Contains($"Showing {targetChip.Count}", vm.LoadedSummaryDisplay);

        // OpenDetail passes the filtered list when a reason filter is active
        IReadOnlyList<DeadLetterMessageDetail>? detailList = null;
        vm.OpenMessageDetailRequested += (_, list, _) => detailList = list;
        vm.OpenDetail(null);
        Assert.NotNull(detailList);
        Assert.Equal(targetChip.Count, detailList!.Count);

        // Clicking the active reason chip again toggles back to All
        vm.SelectReasonFilter(targetChip.ReasonKey);
        Assert.Null(vm.SelectedReasonFilter);
        Assert.Equal(150, vm.FilteredMessages.Count);

        // Keyboard shortcut Alt+1 selects top reason; Alt+0 resets to All
        Assert.True(vm.SelectReasonFilterByShortcut(1));
        Assert.Equal(vm.ReasonSummaries[1].ReasonKey, vm.SelectedReasonFilter);
        Assert.True(vm.SelectReasonFilterByShortcut(0));
        Assert.Null(vm.SelectedReasonFilter);
    }

    [Fact]
    public async Task MessageInspectorViewModel_ReasonGroups_Groups_by_reason_and_preserves_expansion_on_LoadMore()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-processing", Kind = EntityKind.Queue, DeadLetterMessageCount = 150 };

        await vm.OpenForEntityAsync(metric);
        vm.ToggleGroupByReason();

        Assert.True(vm.IsGroupedByReason);
        Assert.False(vm.IsFlatView);
        Assert.NotEmpty(vm.ReasonGroups);

        var topGroup = vm.ReasonGroups[0];
        Assert.False(topGroup.IsExpanded);
        vm.ToggleGroupExpanded(topGroup);
        Assert.True(topGroup.IsExpanded);

        // Loading +100 more messages rebuilds group counts while keeping the expanded group open
        await vm.LoadHundredAsync();
        var updatedTopGroup = vm.ReasonGroups.First(g => g.Reason == topGroup.Reason);
        Assert.True(updatedTopGroup.IsExpanded);
        Assert.Equal(150, vm.ReasonGroups.Sum(g => g.Count));
        Assert.InRange(vm.ReasonGroups.Sum(g => g.ShareOfLoaded), 0.99, 1.01);
    }

    [Fact]
    public async Task MessageInspectorViewModel_FilterToReasonAndShowList_Switches_to_flat_view_filtered_to_reason()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-processing", Kind = EntityKind.Queue, DeadLetterMessageCount = 150 };

        await vm.OpenForEntityAsync(metric);
        vm.ToggleGroupByReason();
        Assert.True(vm.IsGroupedByReason);

        vm.FilterToReasonAndShowList("HeaderValidationFailed");

        Assert.False(vm.IsGroupedByReason);
        Assert.True(vm.IsFlatView);
        Assert.Equal("HeaderValidationFailed", vm.SelectedReasonFilter);
        Assert.NotEmpty(vm.FilteredMessages);
        Assert.All(vm.FilteredMessages, m => Assert.Equal("HeaderValidationFailed", m.FormattedDeadLetterReason));
    }

    [Fact]
    public async Task MessageInspectorViewModel_ShowKeyboardHints_Controls_chip_shortcut_badge_visibility()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-processing", Kind = EntityKind.Queue, DeadLetterMessageCount = 150 };

        await vm.OpenForEntityAsync(metric);
        Assert.All(vm.ReasonSummaries.Where(s => s.HasShortcutBadge), s => Assert.True(s.IsShortcutBadgeVisible));

        vm.ShowKeyboardHints = false;
        Assert.All(vm.ReasonSummaries, s => Assert.False(s.IsShortcutBadgeVisible));

        vm.ShowKeyboardHints = true;
        Assert.All(vm.ReasonSummaries.Where(s => s.HasShortcutBadge), s => Assert.True(s.IsShortcutBadgeVisible));
    }

    [Fact]
    public void DeadLetterMessageDetail_FormattedReason_and_Subject_Handle_null_or_whitespace()
    {
        var detail = new DeadLetterMessageDetail
        {
            MessageId = "msg-empty-fields",
            SequenceNumber = 1,
            EnqueuedTime = DateTimeOffset.UtcNow,
            DeliveryCount = 1,
            DeadLetterReason = "   ",
            Subject = null,
            BodyRaw = "{}"
        };

        Assert.Equal("(No Reason)", detail.FormattedDeadLetterReason);
        Assert.Equal("—", detail.FormattedSubject);
    }

    [Fact]
    public void DeadLetterMessageDetail_MatchesSearch_Matches_all_supported_fields_case_insensitively()
    {
        var detail = new DeadLetterMessageDetail
        {
            MessageId = "msg-alpha-99",
            SequenceNumber = 77421,
            EnqueuedTime = DateTimeOffset.UtcNow,
            DeliveryCount = 4,
            DeadLetterReason = "SchemaValidationFailed",
            DeadLetterErrorDescription = "Currency field missing",
            CorrelationId = "corr-xyz-555",
            Subject = "OrderPlacedEvent",
            ApplicationProperties = new Dictionary<string, object>
            {
                { "TenantRegion", "eu-north-1" }
            },
            BodyRaw = "{\"orderId\":\"ORD-424242\"}"
        };

        Assert.True(detail.MatchesSearch(null));
        Assert.True(detail.MatchesSearch("   "));
        Assert.True(detail.MatchesSearch("ALPHA-99"));
        Assert.True(detail.MatchesSearch("77421"));
        Assert.True(detail.MatchesSearch("CORR-XYZ"));
        Assert.True(detail.MatchesSearch("orderplaced"));
        Assert.True(detail.MatchesSearch("schemavalidation"));
        Assert.True(detail.MatchesSearch("currency field"));
        Assert.True(detail.MatchesSearch("TenantRegion"));
        Assert.True(detail.MatchesSearch("EU-NORTH-1"));
        Assert.True(detail.MatchesSearch("ord-424242"));
        Assert.False(detail.MatchesSearch("does-not-exist-anywhere"));
    }

    [Fact]
    public async Task MessageInspectorViewModel_SearchQuery_Filters_loaded_messages_and_combines_with_reason_filter()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-processing", Kind = EntityKind.Queue, DeadLetterMessageCount = 150 };

        await vm.OpenForEntityAsync(metric);
        Assert.Equal(50, vm.FilteredMessages.Count);

        // Search by payload orderId for record #6 (index 5 -> ORD-98205-F)
        vm.SearchQuery = "ORD-98205";
        Assert.True(vm.HasActiveSearchQuery);
        Assert.True(vm.HasAnyActiveFilter);
        Assert.Single(vm.FilteredMessages);
        Assert.Single(vm.ReasonGroups);
        Assert.Contains("Showing 1 of 50", vm.LoadedSummaryDisplay);

        // Combine with a non-matching reason filter -> 0 results
        var otherReason = vm.ReasonSummaries
            .Skip(1)
            .First(c => c.ReasonKey != vm.FilteredMessages[0].FormattedDeadLetterReason)
            .ReasonKey;
        vm.SelectReasonFilter(otherReason);
        Assert.Empty(vm.FilteredMessages);
        Assert.Empty(vm.ReasonGroups);

        // Clear search restores reason-filtered results
        vm.ClearSearch();
        Assert.False(vm.HasActiveSearchQuery);
        Assert.NotEmpty(vm.FilteredMessages);
        Assert.All(vm.FilteredMessages, m => Assert.Equal(otherReason, m.FormattedDeadLetterReason));
    }

    [Fact]
    public async Task MessageInspectorViewModel_ScanNextForMatch_Stops_immediately_when_match_found_and_caps_calls_at_50()
    {
        var service = new MockPeekMonitorService(totalMessages: 300, maxPerBrokerCall: 50);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "big-dlq", Kind = EntityKind.Queue, DeadLetterMessageCount = 300 };

        await vm.OpenForEntityAsync(metric);
        Assert.Equal(50, vm.Messages.Count);

        // msg-120 is in the 2nd scan chunk (101..150); scan should stop at 150 rather than scanning all 200
        vm.SearchQuery = "msg-120";
        Assert.Empty(vm.FilteredMessages);
        Assert.True(vm.CanScanForMatch);

        await vm.ScanNextForMatchAsync();

        Assert.Equal(150, vm.Messages.Count);
        Assert.Single(vm.FilteredMessages);
        Assert.Equal("msg-120", vm.SelectedMessage?.MessageId);
        Assert.Contains("Found 1 match", vm.ScanStatusMessage);
        Assert.All(service.RequestedBatchSizes, size => Assert.InRange(size, 1, AzureServiceBusMonitorService.MaxMessagesPerPeekCall));
    }

    [Fact]
    public async Task MessageInspectorViewModel_ScanNextForMatch_Respects_ScanBatchCap_of_200_when_no_match()
    {
        var service = new MockPeekMonitorService(totalMessages: 400, maxPerBrokerCall: 50);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "huge-dlq", Kind = EntityKind.Queue, DeadLetterMessageCount = 400 };

        await vm.OpenForEntityAsync(metric);
        Assert.Equal(50, vm.Messages.Count);

        vm.SearchQuery = "definitely-not-present";
        await vm.ScanNextForMatchAsync();

        // Loaded 50 initially + scanned strictly capped 200 = 250 (never loops to 400)
        Assert.Equal(50 + MessageInspectorViewModel.ScanBatchCap, vm.Messages.Count);
        Assert.Empty(vm.FilteredMessages);
        Assert.True(vm.CanScanForMatch);
        Assert.Contains("No match in next 200", vm.ScanStatusMessage);
    }

    [Fact]
    public async Task MessageInspectorViewModel_ScanNextForMatch_Respects_MaxLoadedMessages_and_EndOfQueue()
    {
        // Case 1: Hits MaxLoadedMessages ceiling during scan
        var largeService = new MockPeekMonitorService(totalMessages: 300, maxPerBrokerCall: 50);
        var cappedVm = new MessageInspectorViewModel(largeService) { MaxLoadedMessages = 120 };
        await cappedVm.OpenForEntityAsync(new ServiceBusEntityMetric { Name = "cap-dlq", Kind = EntityKind.Queue, DeadLetterMessageCount = 300 });

        cappedVm.SearchQuery = "missing-term";
        await cappedVm.ScanNextForMatchAsync();

        Assert.Equal(120, cappedVm.Messages.Count);
        Assert.True(cappedVm.IsCapReached);
        Assert.False(cappedVm.CanScanForMatch);
        Assert.Contains("limit", cappedVm.ScanStatusMessage);

        // Case 2: Reaches true end of queue during scan
        var smallService = new MockPeekMonitorService(totalMessages: 90, maxPerBrokerCall: 50);
        var endVm = new MessageInspectorViewModel(smallService);
        await endVm.OpenForEntityAsync(new ServiceBusEntityMetric { Name = "small-dlq", Kind = EntityKind.Queue, DeadLetterMessageCount = 90 });

        endVm.SearchQuery = "missing-term";
        await endVm.ScanNextForMatchAsync();

        Assert.Equal(90, endVm.Messages.Count);
        Assert.True(endVm.IsEndReached);
        Assert.False(endVm.CanScanForMatch);
        Assert.Contains("end of queue", endVm.ScanStatusMessage);
    }

    [Fact]
    public async Task MessageInspectorViewModel_ScanNextForMatch_CancelLoad_Preserves_scanned_messages_without_error()
    {
        MessageInspectorViewModel? vmRef = null;
        var service = new MockPeekMonitorService(
            totalMessages: 300,
            maxPerBrokerCall: 50,
            beforePeekAsync: (callNumber, ct) =>
            {
                // Call 1 = initial 50, Call 2 = scan 51..100, Call 3 = cancel mid-scan
                if (callNumber == 3)
                {
                    vmRef?.CancelLoad();
                }
                return Task.CompletedTask;
            });

        var vm = new MessageInspectorViewModel(service);
        vmRef = vm;
        await vm.OpenForEntityAsync(new ServiceBusEntityMetric { Name = "cancel-scan-dlq", Kind = EntityKind.Queue, DeadLetterMessageCount = 300 });

        vm.SearchQuery = "missing-term";
        await vm.ScanNextForMatchAsync();

        Assert.Equal(100, vm.Messages.Count);
        Assert.Null(vm.ErrorMessage);
        Assert.False(vm.IsLoading);
        Assert.True(vm.CanScanForMatch);
        Assert.Contains("Scan cancelled", vm.ScanStatusMessage);
    }

    [Fact]
    public async Task MessageInspectorViewModel_JumpToSequence_Peeks_from_anchor_and_supports_LoadMore()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-processing", Kind = EntityKind.Queue, DeadLetterMessageCount = 150 };

        await vm.OpenForEntityAsync(metric);
        Assert.Equal("Loaded range: Seq #500–#549", vm.LoadedSequenceRangeDisplay);
        Assert.False(vm.HasActiveSequenceAnchor);

        // Jump to seq 580 -> loads 580..629
        vm.JumpSequenceInput = "580";
        await vm.JumpToSequenceAsync();

        Assert.True(vm.HasActiveSequenceAnchor);
        Assert.Equal(580, vm.ActiveFromSequenceNumber);
        Assert.Equal(50, vm.Messages.Count);
        Assert.Equal(580, vm.Messages.First().SequenceNumber);
        Assert.Equal(629, vm.Messages.Last().SequenceNumber);
        Assert.StartsWith("From #580 • ", vm.LoadedSummaryDisplay);
        Assert.Equal("Loaded range: Seq #580–#629", vm.LoadedSequenceRangeDisplay);

        // Load +50 appends remaining 20 (630..649) and hits end of queue
        await vm.LoadNextBatchAsync();
        Assert.Equal(70, vm.Messages.Count);
        Assert.Equal(649, vm.Messages.Last().SequenceNumber);
        Assert.True(vm.IsEndReached);
        Assert.Contains("From #580", vm.LoadedSummaryDisplay);
    }

    [Fact]
    public async Task MessageInspectorViewModel_JumpToSequence_Accepts_hash_prefix_and_rejects_invalid_input()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-processing", Kind = EntityKind.Queue, DeadLetterMessageCount = 150 };

        await vm.OpenForEntityAsync(metric);

        // Non-numeric input sets validation error without clearing loaded rows
        vm.JumpSequenceInput = "not-a-number";
        await vm.JumpToSequenceAsync();
        Assert.False(string.IsNullOrEmpty(vm.ErrorMessage));
        Assert.Equal(50, vm.Messages.Count);
        Assert.Null(vm.ActiveFromSequenceNumber);

        // Negative input also rejected safely
        vm.JumpSequenceInput = "-5";
        await vm.JumpToSequenceAsync();
        Assert.False(string.IsNullOrEmpty(vm.ErrorMessage));
        Assert.Equal(50, vm.Messages.Count);

        // Leading '#' is accepted and normalized
        vm.JumpSequenceInput = "#600";
        await vm.JumpToSequenceAsync();
        Assert.Null(vm.ErrorMessage);
        Assert.Equal(600, vm.ActiveFromSequenceNumber);
        Assert.Equal("600", vm.JumpSequenceInput);
        Assert.Equal(600, vm.Messages.First().SequenceNumber);
    }

    [Fact]
    public async Task MessageInspectorViewModel_JumpToSequence_Past_end_of_queue_and_reset_restores_start()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-processing", Kind = EntityKind.Queue, DeadLetterMessageCount = 150 };

        await vm.OpenForEntityAsync(metric);

        // Jump past last sequence number (649)
        vm.JumpSequenceInput = "99999";
        await vm.JumpToSequenceAsync();
        Assert.Empty(vm.Messages);
        Assert.True(vm.IsEndReached);
        Assert.True(vm.HasActiveSequenceAnchor);
        Assert.Contains("From #99999", vm.LoadedSummaryDisplay);

        // Reset via ResetSequenceAnchorAsync restores start of queue (seq 500)
        await vm.ResetSequenceAnchorAsync();
        Assert.False(vm.HasActiveSequenceAnchor);
        Assert.Equal(string.Empty, vm.JumpSequenceInput);
        Assert.Equal(50, vm.Messages.Count);
        Assert.Equal(500, vm.Messages.First().SequenceNumber);

        // Empty input + JumpToSequenceAsync also resets to start
        vm.JumpSequenceInput = "620";
        await vm.JumpToSequenceAsync();
        Assert.Equal(620, vm.Messages.First().SequenceNumber);

        vm.JumpSequenceInput = "   ";
        await vm.JumpToSequenceAsync();
        Assert.Null(vm.ActiveFromSequenceNumber);
        Assert.Equal(500, vm.Messages.First().SequenceNumber);
    }

    [Fact]
    public async Task MessageInspectorViewModel_JumpToSequence_Allows_continuing_past_MaxLoadedMessages_ceiling()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        var vm = new MessageInspectorViewModel(service) { MaxLoadedMessages = 60 };
        var metric = new ServiceBusEntityMetric { Name = "orders-processing", Kind = EntityKind.Queue, DeadLetterMessageCount = 150 };

        await vm.OpenForEntityAsync(metric);
        await vm.LoadNextBatchAsync();
        Assert.Equal(60, vm.Messages.Count);
        Assert.True(vm.IsCapReached);
        Assert.False(vm.CanLoadMore);
        Assert.Equal(559, vm.Messages.Last().SequenceNumber);

        // Jumping to seq 560 resets the 60-message window cleanly at 560
        vm.JumpSequenceInput = "560";
        await vm.JumpToSequenceAsync();
        Assert.Equal(50, vm.Messages.Count);
        Assert.Equal(560, vm.Messages.First().SequenceNumber);
        Assert.False(vm.IsCapReached);
        Assert.True(vm.CanLoadMore);
    }

    private sealed class StatefulCursorMonitorService : IServiceBusMonitorService
    {
        private readonly List<DeadLetterMessageDetail> _messages;
        public int SessionsCreated { get; private set; }
        public int SessionsDisposed { get; private set; }

        public bool IsConnected => true;
        public string? CurrentNamespace => "sb-test.servicebus.windows.net";
        public string AuthStatusMessage => "Connected";
        public string? CurrentAccountIdentity => "Test";
        public bool IsDemoMode => false;

        public StatefulCursorMonitorService(long firstSequence, int totalMessages)
        {
            var now = DateTimeOffset.UtcNow;
            _messages = Enumerable.Range(0, totalMessages).Select(i => new DeadLetterMessageDetail
            {
                MessageId = $"msg-{i}",
                SequenceNumber = firstSequence + i,
                EnqueuedTime = now.AddMinutes(-totalMessages + i),
                DeliveryCount = 1,
                DeadLetterReason = "InvalidOrderData",
                BodyRaw = $"{{\"index\":{i}}}"
            }).ToList();
        }

        public Task ConnectAsync(string namespaceOrEndpoint, AuthMode authMode, string? clientId = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task<IReadOnlyList<ServiceBusEntityMetric>> GetEntityMetricsAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ServiceBusEntityMetric>>(Array.Empty<ServiceBusEntityMetric>());
        public Task<IReadOnlyList<string>> DiscoverNamespacesAsync(CancellationToken ct = default) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public void SetDemoMode(bool enabled) { }
        public Task<IReadOnlyList<DeadLetterMessageDetail>> PeekDeadLetterMessagesAsync(string entityName, string? subscriptionName = null, long? fromSequenceNumber = null, int maxMessages = 20, CancellationToken ct = default)
            => CreateDeadLetterPeekSession(entityName, subscriptionName).PeekNextAsync(fromSequenceNumber, maxMessages, ct);

        public IDeadLetterPeekSession CreateDeadLetterPeekSession(string entityName, string? subscriptionName = null)
        {
            SessionsCreated++;
            return new StatefulCursorSession(this);
        }

        /// <summary>
        /// Simulates Azure.Messaging.ServiceBus.ServiceBusReceiver behavior where passing
        /// fromSequenceNumber: null continues from (LastPeekedSequenceNumber + 1).
        /// </summary>
        private sealed class StatefulCursorSession : IDeadLetterPeekSession
        {
            private readonly StatefulCursorMonitorService _owner;
            private long _lastPeekedSequenceNumber = 0;

            public StatefulCursorSession(StatefulCursorMonitorService owner) => _owner = owner;

            public Task<IReadOnlyList<DeadLetterMessageDetail>> PeekNextAsync(
                long? fromSequenceNumber = null,
                int maxMessages = 50,
                CancellationToken ct = default)
            {
                long startSeq = fromSequenceNumber ?? (_lastPeekedSequenceNumber + 1);
                var slice = _owner._messages
                    .Where(m => m.SequenceNumber >= startSeq)
                    .Take(maxMessages)
                    .ToList();

                if (slice.Count > 0)
                {
                    _lastPeekedSequenceNumber = slice.Last().SequenceNumber;
                }

                return Task.FromResult<IReadOnlyList<DeadLetterMessageDetail>>(slice);
            }

            public ValueTask DisposeAsync()
            {
                _owner.SessionsDisposed++;
                return ValueTask.CompletedTask;
            }
        }
    }

    [Fact]
    public async Task MessageInspectorViewModel_ResetSequenceAnchor_Returns_to_first_message_even_with_stateful_receiver_cursor()
    {
        var service = new StatefulCursorMonitorService(firstSequence: 26587, totalMessages: 120);
        var vm = new MessageInspectorViewModel(service) { BatchSize = 50 };
        var metric = new ServiceBusEntityMetric { Name = "orders-dlq", Kind = EntityKind.Queue, DeadLetterMessageCount = 120 };

        await vm.OpenForEntityAsync(metric);
        Assert.Equal(26587, vm.Messages.First().SequenceNumber);

        // Resetting must recreate the session and return to 26587 (not advance to 26637)
        await vm.ResetSequenceAnchorAsync();
        Assert.Equal(26587, vm.Messages.First().SequenceNumber);
        Assert.Equal(2, service.SessionsCreated);
        Assert.Equal(1, service.SessionsDisposed);
    }

    [Fact]
    public void DeadLetterExportService_FormatAsJson_Includes_metadata_and_parses_json_bodies_cleanly()
    {
        var messages = new List<DeadLetterMessageDetail>
        {
            new()
            {
                MessageId = "msg-json",
                SequenceNumber = 101,
                EnqueuedTime = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero),
                DeliveryCount = 3,
                DeadLetterReason = "InvalidOrderData",
                DeadLetterErrorDescription = "Missing currency",
                Subject = "OrderCreated",
                CorrelationId = "corr-1",
                ContentType = "application/json",
                ApplicationProperties = new Dictionary<string, object> { { "Tenant", "eu" } },
                BodyRaw = "{\"orderId\":\"ORD-1\",\"total\":42}"
            },
            new()
            {
                MessageId = "msg-text",
                SequenceNumber = 102,
                EnqueuedTime = new DateTimeOffset(2026, 12, 22, 10, 5, 0, TimeSpan.Zero),
                DeliveryCount = 1,
                DeadLetterReason = "BadEncoding",
                BodyRaw = "plain text payload"
            }
        };

        var json = DeadLetterExportService.FormatAsJson(messages, "orders-processing");
        using var doc = System.Text.Json.JsonDocument.Parse(json);

        Assert.Equal("orders-processing", doc.RootElement.GetProperty("entity").GetString());
        Assert.Equal(2, doc.RootElement.GetProperty("count").GetInt32());

        var exportedMessages = doc.RootElement.GetProperty("messages");
        Assert.Equal(2, exportedMessages.GetArrayLength());

        // Valid JSON body is embedded as a JSON object (not a double-escaped string)
        var firstBody = exportedMessages[0].GetProperty("body");
        Assert.Equal(System.Text.Json.JsonValueKind.Object, firstBody.ValueKind);
        Assert.Equal("ORD-1", firstBody.GetProperty("orderId").GetString());
        Assert.Equal("eu", exportedMessages[0].GetProperty("applicationProperties").GetProperty("Tenant").GetString());

        // Non-JSON body is preserved as a string
        var secondBody = exportedMessages[1].GetProperty("body");
        Assert.Equal(System.Text.Json.JsonValueKind.String, secondBody.ValueKind);
        Assert.Equal("plain text payload", secondBody.GetString());
    }

    [Fact]
    public void DeadLetterExportService_FormatAsCsv_Escapes_commas_quotes_and_newlines_per_RFC4180()
    {
        var messages = new List<DeadLetterMessageDetail>
        {
            new()
            {
                MessageId = "msg-csv-1",
                SequenceNumber = 55,
                EnqueuedTime = new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.Zero),
                DeliveryCount = 2,
                DeadLetterReason = "SchemaFailed",
                DeadLetterErrorDescription = "Error: \"bad\", value\nline2",
                BodyRaw = "{\"a\":\"hello, world\"}"
            }
        };

        var csv = DeadLetterExportService.FormatAsCsv(messages);
        Assert.StartsWith("SequenceNumber,EnqueuedTimeUtc,MessageId,", csv);
        Assert.Contains("\"Error: \"\"bad\"\", value\nline2\"", csv);
        Assert.Contains("\"{\"\"a\"\":\"\"hello, world\"\"}\"", csv);
    }

    [Fact]
    public void DeadLetterExportService_BuildDefaultFileName_Sanitizes_topic_subscription_slashes()
    {
        var stamp = new DateTimeOffset(2026, 12, 22, 13, 0, 0, TimeSpan.Zero);
        var fileName = DeadLetterExportService.BuildDefaultFileName("payment-events / audit-sub", ".CSV", stamp);

        Assert.Equal("dlq-payment-events-audit-sub-20261222-130000.csv", fileName);
    }

    [Fact]
    public async Task MessageInspectorViewModel_Export_Uses_filtered_messages_and_makes_zero_extra_broker_calls()
    {
        var service = new MockPeekMonitorService(totalMessages: 80, maxPerBrokerCall: 50);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-dlq", Kind = EntityKind.Queue, DeadLetterMessageCount = 80 };

        await vm.OpenForEntityAsync(metric);
        int callsAfterOpen = service.PeekCallCount;

        Assert.True(vm.CanExport);
        Assert.Equal(50, vm.ExportTargetCount);

        string? requestedFormat = null;
        vm.ExportRequested += f => requestedFormat = f;
        vm.RequestExportJson();
        Assert.Equal("json", requestedFormat);
        vm.RequestExportCsv();
        Assert.Equal("csv", requestedFormat);

        // Apply search filter -> export only exports matching messages, with zero additional broker calls
        vm.SearchQuery = "msg-12";
        Assert.Equal(1, vm.ExportTargetCount);

        var exportedJson = vm.BuildExportContent("json");
        using var doc = System.Text.Json.JsonDocument.Parse(exportedJson);
        Assert.Equal(1, doc.RootElement.GetProperty("count").GetInt32());
        Assert.Equal("msg-12", doc.RootElement.GetProperty("messages")[0].GetProperty("messageId").GetString());
        Assert.Equal(callsAfterOpen, service.PeekCallCount);

        vm.ReportExportSuccess("dlq-orders.json", 1);
        Assert.Contains("1 filtered message", vm.ExportStatusMessage);
    }

    [Fact]
    public async Task MessageInspectorViewModel_PreviewPane_Toggles_and_tracks_selected_message_or_group_sample()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);
        var vm = new MessageInspectorViewModel(service);
        var metric = new ServiceBusEntityMetric { Name = "orders-processing", Kind = EntityKind.Queue, DeadLetterMessageCount = 150 };

        await vm.OpenForEntityAsync(metric);

        Assert.False(vm.IsPreviewPaneOpen);
        vm.TogglePreviewPane();
        Assert.True(vm.IsPreviewPaneOpen);

        // Flat view tracks SelectedMessage
        var thirdMsg = vm.FilteredMessages[2];
        vm.SelectedMessage = thirdMsg;
        Assert.True(vm.HasPreviewMessage);
        Assert.Equal(thirdMsg, vm.PreviewMessage);

        // Grouped view tracks SelectedReasonGroup.SampleMessage
        vm.ToggleGroupByReason();
        var secondGroup = vm.ReasonGroups[1];
        vm.SelectedReasonGroup = secondGroup;
        Assert.Equal(secondGroup.SampleMessage, vm.PreviewMessage);
    }

    [Fact]
    public async Task MessageInspectorViewModel_OpenDetail_SelectsFirstMessageAndRaisesEvent()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);

        var vm = new MessageInspectorViewModel(service)
        {
            BatchSize = 10
        };

        var metric = new ServiceBusEntityMetric
        {
            Name = "orders-processing",
            Kind = EntityKind.Queue,
            DeadLetterMessageCount = 150
        };

        await vm.OpenForEntityAsync(metric);

        Assert.NotNull(vm.SelectedMessage);
        Assert.Equal(vm.Messages.First().MessageId, vm.SelectedMessage.MessageId);

        DeadLetterMessageDetail? openedMessage = null;
        int openedIndex = -1;
        vm.OpenMessageDetailRequested += (msg, list, idx) =>
        {
            openedMessage = msg;
            openedIndex = idx;
        };

        // When user invokes OpenDetail without explicit parameter (e.g. Enter key)
        vm.OpenDetail(null);

        Assert.NotNull(openedMessage);
        Assert.Equal(vm.SelectedMessage.MessageId, openedMessage.MessageId);
        Assert.Equal(0, openedIndex);
    }

    [Fact]
    public void AppSettings_MessageDetailWindowBounds_StoresAndRetrieves()
    {
        var settings = new AppSettings
        {
            MessageDetailWindowWidth = 920,
            MessageDetailWindowHeight = 740,
            MessageDetailWindowX = 150,
            MessageDetailWindowY = 220
        };

        Assert.Equal(920, settings.MessageDetailWindowWidth);
        Assert.Equal(740, settings.MessageDetailWindowHeight);
        Assert.Equal(150, settings.MessageDetailWindowX);
        Assert.Equal(220, settings.MessageDetailWindowY);
    }

    [Fact]
    public void ServiceBusEntityMetric_HotlistIndex_FormatsAndGeneratesShortcuts()
    {
        var entity = new ServiceBusEntityMetric
        {
            Name = "orders-dlq",
            Kind = EntityKind.Queue,
            DeadLetterMessageCount = 10
        };

        Assert.Equal(0, entity.HotlistIndex);
        Assert.Equal(string.Empty, entity.FormattedHotlistIndex);
        Assert.Equal(string.Empty, entity.FormattedRowNumber);
        Assert.Equal(string.Empty, entity.HotlistShortcutTip);

        entity.HotlistIndex = 1;
        Assert.Equal("1", entity.FormattedHotlistIndex);
        Assert.Equal("#1", entity.FormattedRowNumber);
        Assert.Contains("1", entity.HotlistShortcutTip);
        Assert.Contains("1", entity.HotlistInspectButtonToolTip);

        entity.HotlistIndex = 9;
        Assert.Equal("9", entity.FormattedHotlistIndex);
        Assert.Equal("#9", entity.FormattedRowNumber);
        Assert.Contains("9", entity.HotlistShortcutTip);

        entity.HotlistIndex = 10;
        Assert.Equal("10", entity.FormattedHotlistIndex);
        Assert.Equal("#10", entity.FormattedRowNumber);
        Assert.Equal("Item #10", entity.HotlistShortcutTip);
    }

    [Fact]
    public void ServiceBusEntityMetric_HotlistIndex_NotifiesPropertyChanged()
    {
        var entity = new ServiceBusEntityMetric
        {
            Name = "orders-dlq",
            Kind = EntityKind.Queue,
            DeadLetterMessageCount = 10
        };

        var changedProps = new System.Collections.Generic.List<string>();
        entity.PropertyChanged += (s, e) =>
        {
            if (e.PropertyName != null)
                changedProps.Add(e.PropertyName);
        };

        entity.HotlistIndex = 3;

        Assert.Contains(nameof(ServiceBusEntityMetric.HotlistIndex), changedProps);
        Assert.Contains(nameof(ServiceBusEntityMetric.FormattedHotlistIndex), changedProps);
        Assert.Contains(nameof(ServiceBusEntityMetric.HotlistShortcutTip), changedProps);
        Assert.Contains(nameof(ServiceBusEntityMetric.HotlistInspectButtonToolTip), changedProps);
    }

    private static MainWindowViewModel CreateTestMainWindowViewModel(AppSettings? settings = null)
    {
        var mockConfig = new MockConfigurationService();
        if (settings != null)
        {
            mockConfig.SavedSettings = settings;
        }
        return new MainWindowViewModel(
            new AzureServiceBusMonitorService(),
            mockConfig,
            new ThemeService());
    }

    [Fact]
    public void MainWindowViewModel_MenuState_TogglesAndClosesCorrectly()
    {
        var vm = CreateTestMainWindowViewModel();
        Assert.False(vm.IsMenuOpen);

        vm.ToggleMenu();
        Assert.True(vm.IsMenuOpen);

        vm.ToggleMenu();
        Assert.False(vm.IsMenuOpen);

        vm.ToggleMenuCommand.Execute(null);
        Assert.True(vm.IsMenuOpen);

        vm.CloseMenuCommand.Execute(null);
        Assert.False(vm.IsMenuOpen);
    }

    [Fact]
    public void MainWindowViewModel_AccountDialogCommand_ClosesMenuAndRaisesEvent()
    {
        var vm = CreateTestMainWindowViewModel();
        vm.IsMenuOpen = true;

        bool eventRaised = false;
        vm.OpenAccountDialogRequested += () => eventRaised = true;

        vm.OpenAccountDialogCommand.Execute(null);

        Assert.False(vm.IsMenuOpen, "Menu should close when opening Account dialog");
        Assert.True(eventRaised, "OpenAccountDialogRequested event should be fired");
    }

    [Fact]
    public void MainWindowViewModel_ThemeSubMenu_UpdatesThemeAndFlags()
    {
        var vm = CreateTestMainWindowViewModel();
        
        vm.SetThemeCommand.Execute(AppTheme.Dark);
        Assert.Equal(AppTheme.Dark, vm.SelectedTheme);
        Assert.True(vm.IsDarkThemeSelected);
        Assert.False(vm.IsLightThemeSelected);

        vm.SetThemeCommand.Execute(AppTheme.Lego);
        Assert.Equal(AppTheme.Lego, vm.SelectedTheme);
        Assert.True(vm.IsLegoThemeSelected);

        vm.SetThemeCommand.Execute(AppTheme.Barbie);
        Assert.Equal(AppTheme.Barbie, vm.SelectedTheme);
        Assert.True(vm.IsBarbieThemeSelected);
    }

    [Fact]
    public void MainWindowViewModel_ThemeSetting_IsPersistedToConfig()
    {
        var mockConfig = new MockConfigurationService();
        var themeService = new ThemeService();
        var vm = new MainWindowViewModel(
            new AzureServiceBusMonitorService(),
            mockConfig,
            themeService);

        vm.SetThemeCommand.Execute(AppTheme.Dark);
        Assert.Equal(AppTheme.Dark, mockConfig.SavedSettings.Theme);

        vm.SetThemeCommand.Execute(AppTheme.Barbie);
        Assert.Equal(AppTheme.Barbie, mockConfig.SavedSettings.Theme);
    }

    [Fact]
    public void MainWindowViewModel_DemoModeStatusText_ReflectsToggle()
    {
        var vm = CreateTestMainWindowViewModel();
        vm.IsDemoMode = false;
        Assert.Equal("OFF", vm.DemoModeStatusText);

        vm.ToggleDemoModeCommand.Execute(null);
        Assert.True(vm.IsDemoMode);
        Assert.Equal("ON", vm.DemoModeStatusText);
    }

    [Fact]
    public void MainWindowViewModel_ToggleThemeSubMenu_TogglesAndResetsOnClose()
    {
        var vm = CreateTestMainWindowViewModel();
        Assert.False(vm.IsThemeSubMenuOpen);

        vm.ToggleThemeSubMenuCommand.Execute(null);
        Assert.True(vm.IsThemeSubMenuOpen);

        vm.ToggleThemeSubMenuCommand.Execute(null);
        Assert.False(vm.IsThemeSubMenuOpen);

        vm.IsThemeSubMenuOpen = true;
        vm.CloseMenuCommand.Execute(null);
        Assert.False(vm.IsThemeSubMenuOpen);
    }

    [Fact]
    public void AppSettings_ShowKeyboardHints_DefaultsToTrue()
    {
        var settings = new AppSettings();
        Assert.True(settings.ShowKeyboardHints);
    }

    [Fact]
    public void MainWindowViewModel_ShowKeyboardHints_TogglesStatusTextAndSyncsInspector()
    {
        var vm = CreateTestMainWindowViewModel();
        Assert.True(vm.ShowKeyboardHints);
        Assert.Equal("ON", vm.KeyboardHintsStatusText);
        Assert.True(vm.Inspector.ShowKeyboardHints);

        vm.ToggleKeyboardHintsCommand.Execute(null);
        Assert.False(vm.ShowKeyboardHints);
        Assert.Equal("OFF", vm.KeyboardHintsStatusText);
        Assert.False(vm.Inspector.ShowKeyboardHints);

        vm.ToggleKeyboardHintsCommand.Execute(null);
        Assert.True(vm.ShowKeyboardHints);
        Assert.Equal("ON", vm.KeyboardHintsStatusText);
        Assert.True(vm.Inspector.ShowKeyboardHints);
    }

    [Fact]
    public void MessageDetailViewModel_ShowKeyboardHints_ReflectsAssignedState()
    {
        var detailVm = new MessageDetailViewModel(new System.Collections.Generic.List<DeadLetterMessageDetail>())
        {
            ShowKeyboardHints = false
        };
        Assert.False(detailVm.ShowKeyboardHints);

        detailVm.ShowKeyboardHints = true;
        Assert.True(detailVm.ShowKeyboardHints);
    }

    [Fact]
    public void AppSettings_IsDemoMode_DefaultsToFalse()
    {
        var settings = new AppSettings();
        Assert.False(settings.IsDemoMode);
    }

    [Fact]
    public void MainWindowViewModel_ToggleDemoMode_TogglesStateAndStatusText()
    {
        var vm = CreateTestMainWindowViewModel();
        var initial = vm.IsDemoMode;

        vm.ToggleDemoModeCommand.Execute(null);
        Assert.Equal(!initial, vm.IsDemoMode);
        Assert.Equal(!initial ? "ON" : "OFF", vm.DemoModeStatusText);

        vm.ToggleDemoModeCommand.Execute(null);
        Assert.Equal(initial, vm.IsDemoMode);
        Assert.Equal(initial ? "ON" : "OFF", vm.DemoModeStatusText);
    }

    [Fact]
    public async Task MessageInspectorViewModel_OpenForEntity_TopicSubscription_ResolvesEntityAndSubscriptionCorrectly()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);

        var vm = new MessageInspectorViewModel(service)
        {
            BatchSize = 10
        };

        var metric = new ServiceBusEntityMetric
        {
            Name = "payment-events/audit-sub",
            Kind = EntityKind.TopicSubscription,
            TopicName = "payment-events",
            SubscriptionName = "audit-sub",
            DeadLetterMessageCount = 14
        };

        await vm.OpenForEntityAsync(metric);

        Assert.Equal("payment-events", vm.EntityName);
        Assert.Equal("audit-sub", vm.SubscriptionName);
        Assert.Equal("payment-events / audit-sub", vm.EntityDisplayName);
        Assert.Equal("Topic Subscription", vm.EntityKind);
        Assert.NotEmpty(vm.Messages);
        Assert.False(string.IsNullOrEmpty(vm.Messages[0].MessageId));
    }

    [Fact]
    public async Task MessageInspectorViewModel_OpenForEntity_TopicSubscriptionWithoutExplicitTopicName_SplitsFromName()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);

        var vm = new MessageInspectorViewModel(service);

        var metric = new ServiceBusEntityMetric
        {
            Name = "customer-events/crm-subscriber",
            Kind = EntityKind.TopicSubscription,
            DeadLetterMessageCount = 5
        };

        await vm.OpenForEntityAsync(metric);

        Assert.Equal("customer-events", vm.EntityName);
        Assert.Equal("crm-subscriber", vm.SubscriptionName);
        Assert.NotEmpty(vm.Messages);
    }

    [Fact]
    public async Task MonitorService_PeekDeadLetterMessagesAsync_ResolvesSlashFormattedEntityName()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);

        // Call with slash-formatted entity name and null subscription
        var messages = await service.PeekDeadLetterMessagesAsync("payment-events/audit-sub", null, maxMessages: 5);

        Assert.NotNull(messages);
        Assert.NotEmpty(messages);
        Assert.Contains("payment-events", messages[0].DeadLetterErrorDescription);
        Assert.Contains("audit-sub", messages[0].DeadLetterErrorDescription);
    }

    [Fact]
    public async Task ConfigurationService_IsolatedDirectory_SavesAndLoadsThemeSuccessfully()
    {
        var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "test-config-" + System.Guid.NewGuid().ToString("N"));
        try
        {
            var configService = new ConfigurationService(tempDir);
            var settings = new AppSettings
            {
                Theme = AppTheme.Dark,
                SelectedNamespace = "test-namespace"
            };

            await configService.SaveSettingsAsync(settings);

            // Test sync load
            var loadedSync = configService.LoadSettings();
            Assert.Equal(AppTheme.Dark, loadedSync.Theme);
            Assert.Equal("test-namespace", loadedSync.SelectedNamespace);

            // Test async load
            var loadedAsync = await configService.LoadSettingsAsync();
            Assert.Equal(AppTheme.Dark, loadedAsync.Theme);
            Assert.Equal("test-namespace", loadedAsync.SelectedNamespace);
        }
        finally
        {
            if (System.IO.Directory.Exists(tempDir))
            {
                System.IO.Directory.Delete(tempDir, true);
            }
        }
    }

    [Fact]
    public void MainWindowViewModel_AppVersionDisplay_StartsWithVAndContainsSemanticVersion()
    {
        var vm = new MainWindowViewModel(new AzureServiceBusMonitorService(), new MockConfigurationService(), new ThemeService());
        Assert.NotNull(vm.AppVersionDisplay);
        Assert.StartsWith("v", vm.AppVersionDisplay);
        Assert.Contains(".", vm.AppVersionDisplay);
    }

    [Fact]
    public void Program_EnsureCliPathsInEnvironment_AugmentsPathWithoutDuplication()
    {
        var originalPath = Environment.GetEnvironmentVariable("PATH");
        try
        {
            Program.EnsureCliPathsInEnvironment();
            var augmentedPath = Environment.GetEnvironmentVariable("PATH");

            Assert.NotNull(augmentedPath);
            if (OperatingSystem.IsMacOS())
            {
                if (System.IO.Directory.Exists("/opt/homebrew/bin"))
                {
                    Assert.Contains("/opt/homebrew/bin", augmentedPath);
                }
            }

            // Ensure idempotency: running a second time does not duplicate paths
            Program.EnsureCliPathsInEnvironment();
            var secondAugmentedPath = Environment.GetEnvironmentVariable("PATH");
            Assert.Equal(augmentedPath, secondAugmentedPath);
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", originalPath);
        }
    }
}



