using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using LehmiaeJonossa.Models;

namespace LehmiaeJonossa.Services;

/// <summary>
/// Formats already-loaded dead-letter messages into JSON or RFC 4180 CSV without issuing any broker calls.
/// </summary>
public static class DeadLetterExportService
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true
    };

    private static readonly JsonSerializerOptions CompactJsonOptions = new()
    {
        WriteIndented = false
    };

    public static string FormatAsJson(
        IReadOnlyCollection<DeadLetterMessageDetail> messages,
        string entityDisplayName,
        DateTimeOffset? exportedAtUtc = null)
    {
        var timestamp = (exportedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var items = new JsonArray();

        foreach (var msg in messages)
        {
            var obj = new JsonObject
            {
                ["sequenceNumber"] = msg.SequenceNumber,
                ["messageId"] = msg.MessageId,
                ["enqueuedTimeUtc"] = msg.EnqueuedTime.ToUniversalTime().ToString("O"),
                ["deliveryCount"] = msg.DeliveryCount,
                ["deadLetterReason"] = msg.DeadLetterReason,
                ["deadLetterErrorDescription"] = msg.DeadLetterErrorDescription,
                ["subject"] = msg.Subject,
                ["correlationId"] = msg.CorrelationId,
                ["contentType"] = msg.ContentType
            };

            if (msg.ApplicationProperties != null && msg.ApplicationProperties.Count > 0)
            {
                var propsObj = new JsonObject();
                foreach (var kvp in msg.ApplicationProperties)
                {
                    propsObj[kvp.Key] = kvp.Value?.ToString();
                }
                obj["applicationProperties"] = propsObj;
            }
            else
            {
                obj["applicationProperties"] = new JsonObject();
            }

            obj["body"] = ParseBodyNodeOrString(msg.BodyRaw);
            items.Add(obj);
        }

        var root = new JsonObject
        {
            ["entity"] = entityDisplayName,
            ["exportedAtUtc"] = timestamp.ToString("O"),
            ["count"] = messages.Count,
            ["messages"] = items
        };

        return root.ToJsonString(IndentedJsonOptions);
    }

    public static string FormatAsCsv(IReadOnlyCollection<DeadLetterMessageDetail> messages)
    {
        var sb = new StringBuilder();
        sb.AppendLine("SequenceNumber,EnqueuedTimeUtc,MessageId,DeliveryCount,DeadLetterReason,DeadLetterErrorDescription,Subject,CorrelationId,ContentType,ApplicationProperties,Body");

        foreach (var msg in messages)
        {
            string propsJson = msg.ApplicationProperties != null && msg.ApplicationProperties.Count > 0
                ? JsonSerializer.Serialize(
                    msg.ApplicationProperties.ToDictionary(k => k.Key, v => v.Value?.ToString() ?? string.Empty),
                    CompactJsonOptions)
                : string.Empty;

            sb.Append(msg.SequenceNumber).Append(',');
            sb.Append(EscapeCsv(msg.EnqueuedTime.ToUniversalTime().ToString("O"))).Append(',');
            sb.Append(EscapeCsv(msg.MessageId)).Append(',');
            sb.Append(msg.DeliveryCount).Append(',');
            sb.Append(EscapeCsv(msg.DeadLetterReason)).Append(',');
            sb.Append(EscapeCsv(msg.DeadLetterErrorDescription)).Append(',');
            sb.Append(EscapeCsv(msg.Subject)).Append(',');
            sb.Append(EscapeCsv(msg.CorrelationId)).Append(',');
            sb.Append(EscapeCsv(msg.ContentType)).Append(',');
            sb.Append(EscapeCsv(propsJson)).Append(',');
            sb.AppendLine(EscapeCsv(msg.BodyRaw));
        }

        return sb.ToString();
    }

    public static string BuildDefaultFileName(
        string entityDisplayName,
        string extension,
        DateTimeOffset? timestamp = null)
    {
        var cleanExt = extension.TrimStart('.').ToLowerInvariant();
        var invalidChars = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder();

        foreach (char c in (entityDisplayName ?? "dlq").Trim())
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_')
            {
                sb.Append(c);
            }
            else if (c == '/' || c == '\\' || char.IsWhiteSpace(c) || invalidChars.Contains(c))
            {
                if (sb.Length > 0 && sb[^1] != '-')
                {
                    sb.Append('-');
                }
            }
        }

        var slug = sb.ToString().Trim('-');
        if (string.IsNullOrEmpty(slug))
        {
            slug = "dlq";
        }

        var stamp = (timestamp ?? DateTimeOffset.UtcNow).ToUniversalTime().ToString("yyyyMMdd-HHmmss");
        return $"dlq-{slug}-{stamp}.{cleanExt}";
    }

    private static JsonNode? ParseBodyNodeOrString(string? bodyRaw)
    {
        if (string.IsNullOrWhiteSpace(bodyRaw))
            return JsonValue.Create(string.Empty);

        try
        {
            return JsonNode.Parse(bodyRaw);
        }
        catch
        {
            return JsonValue.Create(bodyRaw);
        }
    }

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        bool needsQuotes = value.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0;
        if (!needsQuotes)
            return value;

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
