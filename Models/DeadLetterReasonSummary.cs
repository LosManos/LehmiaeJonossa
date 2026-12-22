namespace LehmiaeJonossa.Models;

/// <summary>
/// Represents a clickable triage filter chip summarizing a dead-letter reason over loaded messages.
/// </summary>
public class DeadLetterReasonSummary
{
    /// <summary>
    /// Normalized reason key to filter by, or null for the "All" summary chip.
    /// </summary>
    public string? ReasonKey { get; init; }

    public required string Label { get; init; }
    public int Count { get; init; }
    public bool IsSelected { get; init; }
    public int ShortcutNumber { get; init; }
    public bool ShowShortcutHint { get; init; }

    public string DisplayText => $"{Label} ({Count:N0})";
    public bool HasShortcutBadge => ShortcutNumber >= 0 && ShortcutNumber <= 9;
    public bool IsShortcutBadgeVisible => ShowShortcutHint && HasShortcutBadge;
    public string ShortcutBadge => HasShortcutBadge ? $"Alt+{ShortcutNumber}" : string.Empty;
    public string ToolTipText => ReasonKey == null
        ? $"Show all {Count:N0} loaded messages ({ShortcutBadge})"
        : $"Filter by '{Label}' ({Count:N0} messages){(HasShortcutBadge ? $" ({ShortcutBadge})" : string.Empty)}";
}
