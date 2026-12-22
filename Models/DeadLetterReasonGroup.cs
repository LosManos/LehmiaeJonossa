using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LehmiaeJonossa.Models;

/// <summary>
/// Represents a collapsible group of dead-letter messages sharing the same DeadLetterReason.
/// </summary>
public partial class DeadLetterReasonGroup : ObservableObject
{
    public required string Reason { get; init; }
    public int Count => Messages.Count;
    public double ShareOfLoaded { get; init; }
    public required DeadLetterMessageDetail SampleMessage { get; init; }
    public DateTimeOffset OldestEnqueuedTime { get; init; }
    public DateTimeOffset NewestEnqueuedTime { get; init; }
    public ObservableCollection<DeadLetterMessageDetail> Messages { get; init; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandIcon))]
    private bool _isExpanded;

    public string ExpandIcon => IsExpanded ? "▼" : "▶";

    public string CountDisplay => $"{Count:N0} message{(Count == 1 ? "" : "s")} ({ShareOfLoaded:P0})";

    public string SampleErrorPreview
    {
        get
        {
            var desc = SampleMessage.DeadLetterErrorDescription;
            if (string.IsNullOrWhiteSpace(desc))
                return "(No error description)";

            var singleLine = desc.Replace("\r", " ").Replace("\n", " ").Trim();
            return singleLine.Length > 140 ? singleLine.Substring(0, 140) + "..." : singleLine;
        }
    }

    public string TimeRangeDisplay
    {
        get
        {
            var oldest = OldestEnqueuedTime.ToLocalTime();
            var newest = NewestEnqueuedTime.ToLocalTime();
            if (Count <= 1 || oldest == newest)
            {
                return oldest.ToString("yyyy-MM-dd HH:mm:ss");
            }

            if (oldest.Date == newest.Date)
            {
                return $"{oldest:yyyy-MM-dd HH:mm:ss} – {newest:HH:mm:ss}";
            }

            return $"{oldest:yyyy-MM-dd HH:mm} – {newest:yyyy-MM-dd HH:mm}";
        }
    }
}
