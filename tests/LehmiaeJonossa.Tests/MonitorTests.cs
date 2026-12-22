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
    public async Task MessageInspectorViewModel_Paging_IncrementsAndDecrementsPages()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);

        var vm = new MessageInspectorViewModel(service)
        {
            PageSize = 10
        };

        var metric = new ServiceBusEntityMetric
        {
            Name = "orders-processing",
            Kind = EntityKind.Queue,
            DeadLetterMessageCount = 28
        };

        await vm.OpenForEntityAsync(metric);

        Assert.Equal(1, vm.CurrentPage);
        Assert.Equal(10, vm.Messages.Count);
        Assert.False(vm.HasPreviousPage);
        Assert.True(vm.HasNextPage);

        // Advance to page 2
        await vm.NextPageAsync();
        Assert.Equal(2, vm.CurrentPage);
        Assert.Equal(10, vm.Messages.Count);
        Assert.True(vm.HasPreviousPage);
        Assert.True(vm.HasNextPage);

        // Advance to page 3 (remaining 8 messages)
        await vm.NextPageAsync();
        Assert.Equal(3, vm.CurrentPage);
        Assert.Equal(8, vm.Messages.Count);
        Assert.True(vm.HasPreviousPage);
        Assert.False(vm.HasNextPage); // No more full pages

        // Go back to page 2
        await vm.PreviousPageAsync();
        Assert.Equal(2, vm.CurrentPage);
        Assert.Equal(10, vm.Messages.Count);
    }

    private sealed class ShortBatchMonitorService : IServiceBusMonitorService
    {
        private readonly List<DeadLetterMessageDetail> _messages;
        private readonly int _maxPerBrokerCall;

        public int PeekCallCount { get; private set; }
        public bool IsConnected => true;
        public string? CurrentNamespace => "sb-test.servicebus.windows.net";
        public string AuthStatusMessage => "Connected";
        public string? CurrentAccountIdentity => "Test";
        public bool IsDemoMode => false;

        public ShortBatchMonitorService(int totalMessages, int maxPerBrokerCall)
        {
            _maxPerBrokerCall = maxPerBrokerCall;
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
            PeekCallCount++;
            var effectiveMax = Math.Min(maxMessages, _maxPerBrokerCall);
            var query = _messages.AsEnumerable();
            if (fromSequenceNumber.HasValue)
            {
                query = query.Where(m => m.SequenceNumber >= fromSequenceNumber.Value);
            }
            IReadOnlyList<DeadLetterMessageDetail> result = query.Take(effectiveMax).ToList();
            return Task.FromResult(result);
        }
    }

    [Fact]
    public async Task MessageInspectorViewModel_ShortBrokerBatch_Fills_page_and_keeps_HasNextPage_true()
    {
        // Broker returns at most 4 messages per call even when 10 are requested
        var service = new ShortBatchMonitorService(totalMessages: 25, maxPerBrokerCall: 4);
        var vm = new MessageInspectorViewModel(service) { PageSize = 10 };
        var metric = new ServiceBusEntityMetric { Name = "large-payload-queue", Kind = EntityKind.Queue, DeadLetterMessageCount = 25 };

        await vm.OpenForEntityAsync(metric);

        Assert.Equal(1, vm.CurrentPage);
        Assert.Equal(10, vm.Messages.Count);
        Assert.Equal(1001, vm.Messages.First().SequenceNumber);
        Assert.Equal(1010, vm.Messages.Last().SequenceNumber);
        Assert.True(vm.HasNextPage);

        await vm.NextPageAsync();
        Assert.Equal(2, vm.CurrentPage);
        Assert.Equal(10, vm.Messages.Count);
        Assert.Equal(1011, vm.Messages.First().SequenceNumber);
        Assert.Equal(1020, vm.Messages.Last().SequenceNumber);
        Assert.True(vm.HasNextPage);

        await vm.NextPageAsync();
        Assert.Equal(3, vm.CurrentPage);
        Assert.Equal(5, vm.Messages.Count);
        Assert.Equal(1021, vm.Messages.First().SequenceNumber);
        Assert.Equal(1025, vm.Messages.Last().SequenceNumber);
        Assert.False(vm.HasNextPage);
    }

    [Fact]
    public async Task MessageInspectorViewModel_ShortBrokerBatch_Caps_calls_per_page_without_disabling_HasNextPage()
    {
        // Broker returns only 2 messages per call; MaxPeekCallsPerPage (5) yields 10 (< PageSize 20),
        // yet HasNextPage must remain true because the broker never returned an empty batch.
        var service = new ShortBatchMonitorService(totalMessages: 30, maxPerBrokerCall: 2);
        var vm = new MessageInspectorViewModel(service) { PageSize = 20 };
        var metric = new ServiceBusEntityMetric { Name = "huge-payload-queue", Kind = EntityKind.Queue, DeadLetterMessageCount = 30 };

        await vm.OpenForEntityAsync(metric);

        Assert.Equal(MessageInspectorViewModel.MaxPeekCallsPerPage, service.PeekCallCount);
        Assert.Equal(10, vm.Messages.Count);
        Assert.True(vm.HasNextPage);

        await vm.NextPageAsync();
        Assert.Equal(2, vm.CurrentPage);
        Assert.Equal(10, vm.Messages.Count);
        Assert.Equal(1011, vm.Messages.First().SequenceNumber);
        Assert.True(vm.HasNextPage);
    }

    [Fact]
    public async Task MessageInspectorViewModel_ExactPageBoundary_NextPage_stays_on_current_page_and_disables_HasNextPage()
    {
        var service = new ShortBatchMonitorService(totalMessages: 10, maxPerBrokerCall: 10);
        var vm = new MessageInspectorViewModel(service) { PageSize = 10 };
        var metric = new ServiceBusEntityMetric { Name = "exact-queue", Kind = EntityKind.Queue, DeadLetterMessageCount = 10 };

        await vm.OpenForEntityAsync(metric);

        Assert.Equal(1, vm.CurrentPage);
        Assert.Equal(10, vm.Messages.Count);
        Assert.True(vm.HasNextPage);

        // Next page peeks 0 messages -> stays on Page 1 with messages preserved, disables Next
        await vm.NextPageAsync();
        Assert.Equal(1, vm.CurrentPage);
        Assert.Equal(10, vm.Messages.Count);
        Assert.False(vm.HasNextPage);
    }

    [Fact]
    public async Task MessageInspectorViewModel_OpenDetail_SelectsFirstMessageAndRaisesEvent()
    {
        var service = new AzureServiceBusMonitorService();
        service.SetDemoMode(true);

        var vm = new MessageInspectorViewModel(service)
        {
            PageSize = 10
        };

        var metric = new ServiceBusEntityMetric
        {
            Name = "orders-processing",
            Kind = EntityKind.Queue,
            DeadLetterMessageCount = 28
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
            PageSize = 10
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



