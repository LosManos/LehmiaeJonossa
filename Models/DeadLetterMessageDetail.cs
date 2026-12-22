using System;
using System.Collections.Generic;
using System.Text.Json;

namespace LehmiaeJonossa.Models;

public class DeadLetterMessageDetail
{
    public required string MessageId { get; init; }
    public long SequenceNumber { get; init; }
    public DateTimeOffset EnqueuedTime { get; init; }
    public int DeliveryCount { get; init; }
    public string? DeadLetterReason { get; init; }
    public string? DeadLetterErrorDescription { get; init; }
    public string? ContentType { get; init; }
    public string? CorrelationId { get; init; }
    public string? Subject { get; init; }
    public IReadOnlyDictionary<string, object>? ApplicationProperties { get; init; }
    public string BodyRaw { get; init; } = string.Empty;

    public string FormattedEnqueuedTime => EnqueuedTime.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");

    public string FormattedDeadLetterReason => string.IsNullOrWhiteSpace(DeadLetterReason)
        ? "(No Reason)"
        : DeadLetterReason.Trim();

    public string FormattedSubject => string.IsNullOrWhiteSpace(Subject)
        ? "—"
        : Subject;

    public bool MatchesSearch(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        var term = query.Trim();

        if (!string.IsNullOrEmpty(MessageId) && MessageId.Contains(term, StringComparison.OrdinalIgnoreCase))
            return true;

        if (SequenceNumber.ToString().Contains(term, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(CorrelationId) && CorrelationId.Contains(term, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(Subject) && Subject.Contains(term, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(DeadLetterReason) && DeadLetterReason.Contains(term, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(DeadLetterErrorDescription) && DeadLetterErrorDescription.Contains(term, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrEmpty(BodyRaw) && BodyRaw.Contains(term, StringComparison.OrdinalIgnoreCase))
            return true;

        if (ApplicationProperties != null)
        {
            foreach (var kvp in ApplicationProperties)
            {
                if (kvp.Key.Contains(term, StringComparison.OrdinalIgnoreCase))
                    return true;

                var val = kvp.Value?.ToString();
                if (!string.IsNullOrEmpty(val) && val.Contains(term, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    public string BodyPreview
    {
        get
        {
            if (string.IsNullOrWhiteSpace(BodyRaw))
                return "(empty)";

            var singleLine = BodyRaw.Replace("\r", " ").Replace("\n", " ").Trim();
            return singleLine.Length > 80 ? singleLine.Substring(0, 80) + "..." : singleLine;
        }
    }

    public IReadOnlyList<KeyValuePair<string, string>> ApplicationPropertiesList
    {
        get
        {
            if (ApplicationProperties == null || ApplicationProperties.Count == 0)
                return Array.Empty<KeyValuePair<string, string>>();

            var list = new List<KeyValuePair<string, string>>();
            foreach (var kvp in ApplicationProperties)
            {
                list.Add(new KeyValuePair<string, string>(kvp.Key, kvp.Value?.ToString() ?? "null"));
            }
            return list;
        }
    }

    public string FormattedBody
    {
        get
        {
            if (string.IsNullOrWhiteSpace(BodyRaw))
                return "(Empty message body)";

            try
            {
                using var jsonDoc = JsonDocument.Parse(BodyRaw);
                return JsonSerializer.Serialize(jsonDoc.RootElement, new JsonSerializerOptions { WriteIndented = true });
            }
            catch
            {
                // Not JSON, return raw text
                return BodyRaw;
            }
        }
    }
}

