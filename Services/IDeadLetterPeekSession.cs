using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LehmiaeJonossa.Models;

namespace LehmiaeJonossa.Services;

/// <summary>
/// Represents a reusable, non-destructive dead-letter peek session scoped to a single entity/subscription.
/// Keeps the underlying AMQP receiver open across bounded peek calls until disposed.
/// </summary>
public interface IDeadLetterPeekSession : IAsyncDisposable
{
    Task<IReadOnlyList<DeadLetterMessageDetail>> PeekNextAsync(
        long? fromSequenceNumber = null,
        int maxMessages = 50,
        CancellationToken ct = default);
}

