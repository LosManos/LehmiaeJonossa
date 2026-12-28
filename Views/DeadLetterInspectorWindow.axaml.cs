using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using LehmiaeJonossa.Models;
using LehmiaeJonossa.ViewModels;

namespace LehmiaeJonossa.Views;

public partial class DeadLetterInspectorWindow : Window
{
    private MessageDetailWindow? _activeDetailWindow;
    private bool _isUserSelection = false;
    private bool _suppressSelectionEvent = false;
    private FlyoutBase? ExportFlyout => ExportMenuButton.Flyout;

    public DeadLetterInspectorWindow()
    {
        InitializeComponent();
        AddHandler(InputElement.KeyDownEvent, OnInspectorKeyDown, RoutingStrategies.Tunnel);
        MessagesGrid.AddHandler(InputElement.KeyDownEvent, OnMessagesGridKeyDown, RoutingStrategies.Tunnel);
        ExportMenuPanel.AddHandler(InputElement.KeyDownEvent, OnExportMenuKeyDown, RoutingStrategies.Tunnel);
        Loaded += OnWindowLoaded;
    }

    private void OnWindowLoaded(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MessageInspectorViewModel vm)
        {
            vm.CloseRequested += OnCloseRequested;
            vm.OpenMessageDetailRequested += OnOpenMessageDetailRequested;
            vm.ExportRequested += OnExportRequested;
            vm.PropertyChanged += OnViewModelPropertyChanged;
            vm.FilteredMessages.CollectionChanged += OnFilteredMessagesCollectionChanged;

            SyncSelection();
        }
        _isUserSelection = true;

        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            FocusActiveList();
        });
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is MessageInspectorViewModel vm)
        {
            vm.CloseRequested -= OnCloseRequested;
            vm.OpenMessageDetailRequested -= OnOpenMessageDetailRequested;
            vm.ExportRequested -= OnExportRequested;
            vm.PropertyChanged -= OnViewModelPropertyChanged;
            vm.FilteredMessages.CollectionChanged -= OnFilteredMessagesCollectionChanged;
            vm.CancelLoad();
            _ = vm.DisposeSessionAsync();
        }

        _activeDetailWindow?.Close();
        _activeDetailWindow = null;
        base.OnClosed(e);
    }

    private void FocusActiveList()
    {
        if (DataContext is MessageInspectorViewModel vm && vm.IsGroupedByReason)
        {
            ReasonGroupsList.Focus();
        }
        else
        {
            MessagesGrid.Focus();
        }
    }

    private void OnFilteredMessagesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_activeDetailWindow?.DataContext is MessageDetailViewModel detailVm)
        {
            detailVm.NotifyMessagesUpdated();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MessageInspectorViewModel.SelectedMessage) ||
            e.PropertyName == nameof(MessageInspectorViewModel.IsLoading) ||
            e.PropertyName == nameof(MessageInspectorViewModel.SelectedReasonFilter) ||
            e.PropertyName == nameof(MessageInspectorViewModel.SearchQuery))
        {
            SyncSelection();
        }
        else if (e.PropertyName == nameof(MessageInspectorViewModel.IsGroupedByReason))
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(FocusActiveList);
        }
    }

    private void SyncSelection()
    {
        if (DataContext is MessageInspectorViewModel vm && vm.FilteredMessages.Count > 0)
        {
            if (vm.SelectedMessage == null || !vm.FilteredMessages.Contains(vm.SelectedMessage))
            {
                vm.SelectedMessage = vm.FilteredMessages[0];
            }
            if (!Equals(MessagesGrid.SelectedItem, vm.SelectedMessage))
            {
                MessagesGrid.SelectedItem = vm.SelectedMessage;
            }
            var idx = vm.FilteredMessages.IndexOf(vm.SelectedMessage);
            if (idx >= 0 && MessagesGrid.SelectedIndex != idx)
            {
                MessagesGrid.SelectedIndex = idx;
            }
        }
    }

    private void OnMessagesGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            OpenSelectedMessageDetail();
        }
    }

    private void OnInspectorKeyDown(object? sender, KeyEventArgs e)
    {
        var vm = DataContext as MessageInspectorViewModel;
        if (vm == null) return;

        bool isCmdOrCtrl = e.KeyModifiers.HasFlag(KeyModifiers.Meta) || e.KeyModifiers.HasFlag(KeyModifiers.Control);
        bool isAlt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);
        bool isShift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // 1. Refresh / Reset: F5, Cmd+R, Ctrl+R, Alt+R
        if (e.Key == Key.F5 || (isCmdOrCtrl && e.Key == Key.R) || (isAlt && e.Key == Key.R))
        {
            if (vm.RefreshCommand.CanExecute(null))
            {
                vm.RefreshCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        // 2. Escape: Close export menu if open; cancel active load if loading; if search/jump box focused, clear or exit box; otherwise Close
        if (e.Key == Key.Escape)
        {
            if (ExportFlyout?.IsOpen == true)
            {
                ExportFlyout.Hide();
            }
            else if (vm.IsLoading)
            {
                vm.CancelLoad();
            }
            else if (SearchTextBox.IsFocused)
            {
                if (vm.HasActiveSearchQuery)
                {
                    vm.ClearSearch();
                }
                else
                {
                    FocusActiveList();
                }
            }
            else if (JumpSequenceTextBox.IsFocused)
            {
                if (!string.IsNullOrWhiteSpace(vm.JumpSequenceInput))
                {
                    vm.JumpSequenceInput = string.Empty;
                }
                else
                {
                    FocusActiveList();
                }
            }
            else
            {
                Close();
            }
            e.Handled = true;
            return;
        }

        if (isAlt && e.Key == Key.C)
        {
            Close();
            e.Handled = true;
            return;
        }

        // 3. Focus Filter/Search box: Cmd+F, Ctrl+F, Alt+F
        if ((isCmdOrCtrl && e.Key == Key.F) || (isAlt && e.Key == Key.F))
        {
            SearchTextBox.Focus();
            SearchTextBox.SelectAll();
            e.Handled = true;
            return;
        }

        // 3b. Focus Jump to Sequence # box: Cmd+J, Ctrl+J, Alt+J
        if ((isCmdOrCtrl && e.Key == Key.J) || (isAlt && e.Key == Key.J))
        {
            JumpSequenceTextBox.Focus();
            JumpSequenceTextBox.SelectAll();
            e.Handled = true;
            return;
        }

        // 4. Bounded Scan +200 for Match: Alt+S
        if (isAlt && e.Key == Key.S)
        {
            if (vm.CanScanForMatch && vm.ScanNextForMatchCommand.CanExecute(null))
            {
                vm.ScanNextForMatchCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        // 5. Cancel active load: Alt+X
        if (isAlt && e.Key == Key.X && vm.CanCancelLoad)
        {
            vm.CancelLoad();
            e.Handled = true;
            return;
        }

        // 6. Toggle Group by Reason: Alt+G
        if (isAlt && e.Key == Key.G)
        {
            vm.ToggleGroupByReason();
            e.Handled = true;
            return;
        }

        // 6b. Toggle Inline Preview Pane: Alt+P
        if (isAlt && e.Key == Key.P)
        {
            vm.TogglePreviewPane();
            e.Handled = true;
            return;
        }

        // 6c. Open / Toggle Export Menu: Alt+E
        if (isAlt && e.Key == Key.E && vm.CanExport)
        {
            if (ExportFlyout != null)
            {
                if (ExportFlyout.IsOpen)
                {
                    ExportFlyout.Hide();
                }
                else
                {
                    ExportFlyout.ShowAt(ExportMenuButton);
                }
            }
            e.Handled = true;
            return;
        }

        // 6d. Copy Preview Body: Alt+B
        if (isAlt && e.Key == Key.B && vm.HasPreviewMessage)
        {
            if (vm.CopyBodyCommand.CanExecute(null))
            {
                vm.CopyBodyCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        // 7. Quick Reason Filter Chips: Alt+0 (All) and Alt+1..9
        if (isAlt)
        {
            int? chipNumber = e.Key switch
            {
                Key.D0 or Key.NumPad0 => 0,
                Key.D1 or Key.NumPad1 => 1,
                Key.D2 or Key.NumPad2 => 2,
                Key.D3 or Key.NumPad3 => 3,
                Key.D4 or Key.NumPad4 => 4,
                Key.D5 or Key.NumPad5 => 5,
                Key.D6 or Key.NumPad6 => 6,
                Key.D7 or Key.NumPad7 => 7,
                Key.D8 or Key.NumPad8 => 8,
                Key.D9 or Key.NumPad9 => 9,
                _ => null
            };

            if (chipNumber.HasValue && vm.SelectReasonFilterByShortcut(chipNumber.Value))
            {
                e.Handled = true;
                return;
            }
        }

        // 8. Bounded Batch Loading:
        // Load +50: Cmd+Right / Ctrl+Right or Alt+L
        if ((isCmdOrCtrl && !isShift && e.Key == Key.Right) || (isAlt && e.Key == Key.L))
        {
            if (vm.CanLoadMore && vm.LoadNextBatchCommand.CanExecute(null))
            {
                vm.LoadNextBatchCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        // Load +100: Shift+Cmd+Right / Shift+Ctrl+Right or Alt+M
        if ((isCmdOrCtrl && isShift && e.Key == Key.Right) || (isAlt && e.Key == Key.M))
        {
            if (vm.CanLoadMore && vm.LoadHundredCommand.CanExecute(null))
            {
                vm.LoadHundredCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        // 9. When typing in SearchTextBox or JumpSequenceTextBox, allow native editing except Down/Enter helpers
        if (SearchTextBox.IsFocused)
        {
            if (e.Key == Key.Down && !isAlt && !isCmdOrCtrl)
            {
                FocusActiveList();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter && !isAlt && !isCmdOrCtrl)
            {
                if (vm.FilteredMessages.Count > 0)
                {
                    FocusActiveList();
                }
                else if (vm.CanScanForMatch && vm.ScanNextForMatchCommand.CanExecute(null))
                {
                    vm.ScanNextForMatchCommand.Execute(null);
                }
                e.Handled = true;
                return;
            }

            return;
        }

        if (JumpSequenceTextBox.IsFocused)
        {
            if (e.Key == Key.Down && !isAlt && !isCmdOrCtrl)
            {
                FocusActiveList();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter && !isAlt && !isCmdOrCtrl)
            {
                if (vm.CanJumpToSequence && vm.JumpToSequenceCommand.CanExecute(null))
                {
                    vm.JumpToSequenceCommand.Execute(null);
                }
                e.Handled = true;
                return;
            }

            return;
        }

        if (ExportMenuButton.IsFocused && !isAlt && !isCmdOrCtrl)
        {
            if (e.Key is Key.Enter or Key.Space or Key.Down)
            {
                if (vm.CanExport)
                {
                    ExportFlyout?.ShowAt(ExportMenuButton);
                }
                e.Handled = true;
                return;
            }
        }

        // 7. Grouped view navigation & expand/collapse
        if (vm.IsGroupedByReason)
        {
            if (e.Key == Key.Space && !isAlt && !isCmdOrCtrl)
            {
                vm.ToggleGroupExpanded(vm.SelectedReasonGroup);
                e.Handled = true;
                return;
            }

            if ((e.Key == Key.Right || e.Key == Key.Left) && !isAlt && !isCmdOrCtrl && vm.SelectedReasonGroup != null)
            {
                bool shouldExpand = e.Key == Key.Right;
                if (vm.SelectedReasonGroup.IsExpanded != shouldExpand)
                {
                    vm.ToggleGroupExpanded(vm.SelectedReasonGroup);
                }
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Enter || (isAlt && e.Key == Key.D))
            {
                vm.OpenGroupDetail(vm.SelectedReasonGroup);
                e.Handled = true;
                return;
            }

            return;
        }

        // 8. Flat view Up / Down (or Cmd+Up / Cmd+Down) message navigation when grid is not focused
        if ((isCmdOrCtrl && (e.Key == Key.Up || e.Key == Key.Down)) || (!MessagesGrid.IsFocused && (e.Key == Key.Up || e.Key == Key.Down)))
        {
            if (vm.FilteredMessages.Count > 0)
            {
                int nextIdx = MessagesGrid.SelectedIndex;
                if (e.Key == Key.Down)
                {
                    nextIdx = Math.Min(nextIdx + 1, vm.FilteredMessages.Count - 1);
                }
                else
                {
                    nextIdx = Math.Max(nextIdx - 1, 0);
                }

                MessagesGrid.SelectedIndex = nextIdx;
                vm.SelectedMessage = vm.FilteredMessages[nextIdx];
                MessagesGrid.SelectedItem = vm.SelectedMessage;
                MessagesGrid.ScrollIntoView(vm.SelectedMessage, null);
                MessagesGrid.Focus();
                e.Handled = true;
                return;
            }
        }

        // 9. Enter or Space or Alt+D: Open details for selected message
        if (e.Key == Key.Enter || (e.Key == Key.Space && MessagesGrid.IsFocused) || (isAlt && e.Key == Key.D))
        {
            e.Handled = true;
            OpenSelectedMessageDetail();
            return;
        }
    }

    private void OpenSelectedMessageDetail()
    {
        var vm = DataContext as MessageInspectorViewModel;
        if (vm == null || vm.FilteredMessages.Count == 0) return;

        var target = vm.SelectedMessage
            ?? MessagesGrid.SelectedItem as DeadLetterMessageDetail
            ?? (MessagesGrid.SelectedIndex >= 0 && MessagesGrid.SelectedIndex < vm.FilteredMessages.Count ? vm.FilteredMessages[MessagesGrid.SelectedIndex] : null)
            ?? vm.FilteredMessages.FirstOrDefault();

        if (target != null)
        {
            vm.SelectedMessage = target;
            MessagesGrid.SelectedItem = target;
            var index = vm.FilteredMessages.IndexOf(target);
            OpenDetailWindow(vm.FilteredMessages, index >= 0 ? index : 0);
        }
    }

    private void OnCloseRequested()
    {
        Close();
    }

    private void OnOpenMessageDetailRequested(DeadLetterMessageDetail message, IReadOnlyList<DeadLetterMessageDetail> messages, int index)
    {
        OpenDetailWindow(messages, index);
    }

    private void OnExportFlyoutOpened(object? sender, EventArgs e)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            ExportJsonMenuItem.Focus();
        });
    }

    private void OnExportFlyoutClosed(object? sender, EventArgs e)
    {
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (ExportMenuButton.IsVisible && ExportMenuButton.IsEnabled)
            {
                ExportMenuButton.Focus();
            }
            else
            {
                FocusActiveList();
            }
        });
    }

    private void OnExportMenuKeyDown(object? sender, KeyEventArgs e)
    {
        var vm = DataContext as MessageInspectorViewModel;
        if (vm == null) return;

        bool isAlt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        if (e.Key == Key.Escape || (isAlt && e.Key == Key.E))
        {
            ExportFlyout?.Hide();
            e.Handled = true;
            return;
        }

        if (e.Key is Key.Down or Key.Up)
        {
            var nextItem = ExportJsonMenuItem.IsFocused ? ExportCsvMenuItem : ExportJsonMenuItem;
            nextItem.Focus();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter || e.Key == Key.Space)
        {
            if (ExportCsvMenuItem.IsFocused)
            {
                ExportFlyout?.Hide();
                vm.RequestExportCsv();
                e.Handled = true;
                return;
            }
            if (ExportJsonMenuItem.IsFocused)
            {
                ExportFlyout?.Hide();
                vm.RequestExportJson();
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.J && vm.CanExport)
        {
            ExportFlyout?.Hide();
            vm.RequestExportJson();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.C && vm.CanExport)
        {
            ExportFlyout?.Hide();
            vm.RequestExportCsv();
            e.Handled = true;
            return;
        }
    }

    private void OnExportRequested(string format)
    {
        if (ExportFlyout?.IsOpen == true)
        {
            ExportFlyout.Hide();
        }
        _ = ExportLoadedMessagesAsync(format);
    }

    private async Task ExportLoadedMessagesAsync(string format)
    {
        if (DataContext is not MessageInspectorViewModel vm || !vm.CanExport) return;

        bool isCsv = string.Equals(format, "csv", StringComparison.OrdinalIgnoreCase);
        var extension = isCsv ? "csv" : "json";
        var suggestedName = vm.GetSuggestedExportFileName(extension);

        try
        {
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = isCsv ? "Export Dead Letters as CSV" : "Export Dead Letters as JSON",
                SuggestedFileName = suggestedName,
                DefaultExtension = extension,
                FileTypeChoices = new[]
                {
                    isCsv
                        ? new FilePickerFileType("CSV Files") { Patterns = new[] { "*.csv" } }
                        : new FilePickerFileType("JSON Files") { Patterns = new[] { "*.json" } }
                }
            });

            if (file == null) return;

            var exportCount = vm.ExportTargetCount;
            var content = vm.BuildExportContent(extension);

            await using var stream = await file.OpenWriteAsync();
            stream.SetLength(0);
            await using var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            await writer.WriteAsync(content);
            await writer.FlushAsync();

            vm.ReportExportSuccess(file.Name, exportCount);
        }
        catch (Exception ex)
        {
            vm.ErrorMessage = $"Failed to export messages: {ex.Message}";
        }
    }

    private void OnReasonChipClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DeadLetterReasonSummary summary && DataContext is MessageInspectorViewModel vm)
        {
            vm.SelectReasonFilter(summary.ReasonKey);
        }
    }

    private void OnToggleGroupExpandedClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DeadLetterReasonGroup group && DataContext is MessageInspectorViewModel vm)
        {
            vm.SelectedReasonGroup = group;
            vm.ToggleGroupExpanded(group);
        }
    }

    private void OnFilterGroupToListClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DeadLetterReasonGroup group && DataContext is MessageInspectorViewModel vm)
        {
            vm.FilterToReasonAndShowList(group.Reason);
        }
    }

    private void OnInspectGroupClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DeadLetterReasonGroup group && DataContext is MessageInspectorViewModel vm)
        {
            vm.SelectedReasonGroup = group;
            vm.OpenGroupDetail(group);
        }
    }

    private void OnGroupMessageDetailsClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DeadLetterMessageDetail msg && DataContext is MessageInspectorViewModel vm)
        {
            var owningGroup = vm.ReasonGroups.FirstOrDefault(g => g.Messages.Contains(msg));
            if (owningGroup != null)
            {
                vm.SelectedReasonGroup = owningGroup;
                vm.OpenGroupDetail(owningGroup, msg);
            }
            else
            {
                vm.OpenDetail(msg);
            }
        }
    }

    private void OnDetailsButtonClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is DeadLetterMessageDetail msg && DataContext is MessageInspectorViewModel vm)
        {
            vm.SelectedMessage = msg;
            MessagesGrid.SelectedItem = msg;
            var index = vm.FilteredMessages.IndexOf(msg);
            OpenDetailWindow(vm.FilteredMessages, index >= 0 ? index : 0);
        }
        else
        {
            OpenSelectedMessageDetail();
        }
    }

    private void OnGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        OpenSelectedMessageDetail();
    }

    private void OnGridSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MessageInspectorViewModel vm)
        {
            if (MessagesGrid.SelectedItem is DeadLetterMessageDetail selected)
            {
                vm.SelectedMessage = selected;
            }
            else if (e.AddedItems.Count > 0 && e.AddedItems[0] is DeadLetterMessageDetail added)
            {
                vm.SelectedMessage = added;
            }

            if (_suppressSelectionEvent || !_isUserSelection) return;

            // If detail window is open, update it in-place
            if (_activeDetailWindow != null && vm.SelectedMessage != null && _activeDetailWindow.DataContext is MessageDetailViewModel detailVm)
            {
                var index = vm.FilteredMessages.IndexOf(vm.SelectedMessage);
                if (index >= 0)
                {
                    detailVm.SetMessages(vm.FilteredMessages, index);
                }
            }
        }
    }

    private void OpenDetailWindow(IReadOnlyList<DeadLetterMessageDetail> messages, int index)
    {
        if (messages.Count == 0) return;

        if (_activeDetailWindow != null)
        {
            if (_activeDetailWindow.DataContext is MessageDetailViewModel existingVm)
            {
                existingVm.SetMessages(messages, index);
            }
            _activeDetailWindow.Activate();
            return;
        }

        var detailVm = new MessageDetailViewModel(messages, index);
        if (DataContext is MessageInspectorViewModel inspectorVm)
        {
            detailVm.ShowKeyboardHints = inspectorVm.ShowKeyboardHints;
        }

        var detailWindow = new MessageDetailWindow
        {
            DataContext = detailVm
        };

        detailVm.CurrentMessageChanged += OnDetailMessageChanged;
        detailWindow.Closed += (s, args) =>
        {
            _activeDetailWindow = null;
        };

        _activeDetailWindow = detailWindow;
        detailWindow.Show(this);
    }

    private void OnDetailMessageChanged(DeadLetterMessageDetail message)
    {
        if (DataContext is MessageInspectorViewModel vm)
        {
            _suppressSelectionEvent = true;
            try
            {
                vm.SelectedMessage = message;
                if (vm.IsFlatView && vm.FilteredMessages.Contains(message))
                {
                    MessagesGrid.SelectedItem = message;
                    MessagesGrid.ScrollIntoView(message, null);
                }
            }
            finally
            {
                _suppressSelectionEvent = false;
            }
        }
    }
}
