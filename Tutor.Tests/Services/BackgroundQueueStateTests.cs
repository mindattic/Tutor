using Tutor.Core.Services.Queue;

namespace Tutor.Tests.Services;

public class BackgroundQueueStateTests
{
    private static BackgroundQueueItem Item(
        BackgroundTaskStatus status,
        int priority = 100,
        DateTime? createdAt = null,
        DateTime? completedAt = null,
        DateTime? updatedAt = null,
        int retryCount = 0,
        int maxRetries = 5,
        DateTime? nextRetryAt = null) => new()
    {
        Status = status,
        Priority = priority,
        CreatedAt = createdAt ?? completedAt ?? DateTime.UtcNow,
        CompletedAt = completedAt,
        UpdatedAt = updatedAt ?? completedAt ?? DateTime.UtcNow,
        RetryCount = retryCount,
        MaxRetries = maxRetries,
        NextRetryAt = nextRetryAt
    };

    [Test]
    public void GetReadyItems_OrdersByPriorityThenCreatedAt()
    {
        var now = DateTime.UtcNow;
        var low = Item(BackgroundTaskStatus.Pending, priority: 200, createdAt: now);
        var highOlder = Item(BackgroundTaskStatus.Pending, priority: 50, createdAt: now.AddMinutes(-5));
        var highNewer = Item(BackgroundTaskStatus.Pending, priority: 50, createdAt: now);
        var state = new BackgroundQueueState { Items = [low, highNewer, highOlder] };

        var ready = state.GetReadyItems().ToList();

        Assert.That(ready, Is.EqualTo(new[] { highOlder, highNewer, low }));
    }

    [Test]
    public void GetReadyItems_IncludesPendingAndRetryableFailedAndDueRateLimited()
    {
        var past = DateTime.UtcNow.AddMinutes(-1);
        var pending = Item(BackgroundTaskStatus.Pending);
        var retryableFailed = Item(BackgroundTaskStatus.Failed, retryCount: 1, maxRetries: 5, nextRetryAt: past);
        var dueRateLimited = Item(BackgroundTaskStatus.RateLimited, nextRetryAt: past);
        var state = new BackgroundQueueState { Items = [pending, retryableFailed, dueRateLimited] };

        var ready = state.GetReadyItems().ToList();

        Assert.That(ready, Is.EquivalentTo(new[] { pending, retryableFailed, dueRateLimited }));
    }

    [Test]
    public void GetReadyItems_ExcludesNotYetDueAndExhaustedAndTerminal()
    {
        var future = DateTime.UtcNow.AddMinutes(5);
        var notDueFailed = Item(BackgroundTaskStatus.Failed, retryCount: 1, maxRetries: 5, nextRetryAt: future);
        var exhaustedFailed = Item(BackgroundTaskStatus.Failed, retryCount: 5, maxRetries: 5);
        var notDueRateLimited = Item(BackgroundTaskStatus.RateLimited, nextRetryAt: future);
        var inProgress = Item(BackgroundTaskStatus.InProgress);
        var completed = Item(BackgroundTaskStatus.Completed);
        var state = new BackgroundQueueState
        {
            Items = [notDueFailed, exhaustedFailed, notDueRateLimited, inProgress, completed]
        };

        Assert.That(state.GetReadyItems(), Is.Empty);
    }

    [Test]
    public void GetInProgressItems_ReturnsOnlyInProgress()
    {
        var inProgress = Item(BackgroundTaskStatus.InProgress);
        var pending = Item(BackgroundTaskStatus.Pending);
        var state = new BackgroundQueueState { Items = [inProgress, pending] };

        Assert.That(state.GetInProgressItems(), Is.EquivalentTo(new[] { inProgress }));
    }

    [Test]
    public void GetRateLimitedItems_ReturnsOnlyRateLimited()
    {
        var rateLimited = Item(BackgroundTaskStatus.RateLimited);
        var pending = Item(BackgroundTaskStatus.Pending);
        var state = new BackgroundQueueState { Items = [rateLimited, pending] };

        Assert.That(state.GetRateLimitedItems(), Is.EquivalentTo(new[] { rateLimited }));
    }

    [Test]
    public void GetCompletedItems_ReturnsCompletedOrderedByCompletedAtDescending()
    {
        var now = DateTime.UtcNow;
        var older = Item(BackgroundTaskStatus.Completed, completedAt: now.AddMinutes(-10));
        var newer = Item(BackgroundTaskStatus.Completed, completedAt: now);
        var pending = Item(BackgroundTaskStatus.Pending);
        var state = new BackgroundQueueState { Items = [older, newer, pending] };

        Assert.That(state.GetCompletedItems(), Is.EqualTo(new[] { newer, older }));
    }

    [Test]
    public void GetPermanentlyFailedItems_ReturnsPermanentlyFailedOrderedByUpdatedAtDescending()
    {
        var now = DateTime.UtcNow;
        var older = Item(BackgroundTaskStatus.PermanentlyFailed, updatedAt: now.AddMinutes(-10));
        var newer = Item(BackgroundTaskStatus.PermanentlyFailed, updatedAt: now);
        var pending = Item(BackgroundTaskStatus.Pending);
        var state = new BackgroundQueueState { Items = [older, newer, pending] };

        Assert.That(state.GetPermanentlyFailedItems(), Is.EqualTo(new[] { newer, older }));
    }

    [Test]
    public void GetActiveItems_ExcludesTerminalAndOrdersByPriorityThenCreatedAt()
    {
        var now = DateTime.UtcNow;
        var completed = Item(BackgroundTaskStatus.Completed);
        var cancelled = Item(BackgroundTaskStatus.Cancelled);
        var permanentlyFailed = Item(BackgroundTaskStatus.PermanentlyFailed);
        var lowPriority = Item(BackgroundTaskStatus.Pending, priority: 200, createdAt: now);
        var highPriorityOlder = Item(BackgroundTaskStatus.InProgress, priority: 50, createdAt: now.AddMinutes(-5));
        var state = new BackgroundQueueState
        {
            Items = [completed, cancelled, permanentlyFailed, lowPriority, highPriorityOlder]
        };

        Assert.That(state.GetActiveItems(), Is.EqualTo(new[] { highPriorityOlder, lowPriority }));
    }

    [Test]
    public void PruneHistory_RemovesCompletedBeyondMaxCount_KeepingMostRecent()
    {
        var now = DateTime.UtcNow;
        var items = Enumerable.Range(0, 5)
            .Select(i => Item(BackgroundTaskStatus.Completed, completedAt: now.AddMinutes(-i)))
            .ToList();
        var state = new BackgroundQueueState { Items = [.. items] };

        state.PruneHistory(maxCompletedItems: 2, maxFailedItems: 20);

        Assert.That(state.Items, Is.EquivalentTo(new[] { items[0], items[1] }));
    }

    [Test]
    public void PruneHistory_RemovesFailedBeyondMaxCount_KeepingMostRecentlyUpdated()
    {
        var now = DateTime.UtcNow;
        var items = Enumerable.Range(0, 3)
            .Select(i => Item(BackgroundTaskStatus.PermanentlyFailed, updatedAt: now.AddMinutes(-i)))
            .ToList();
        var state = new BackgroundQueueState { Items = [.. items] };

        state.PruneHistory(maxCompletedItems: 50, maxFailedItems: 1);

        Assert.That(state.Items, Is.EquivalentTo(new[] { items[0] }));
    }

    [Test]
    public void PruneHistory_RemovesItemsOlderThanMaxAge_RegardlessOfCount()
    {
        var now = DateTime.UtcNow;
        var staleCompleted = Item(BackgroundTaskStatus.Completed, completedAt: now.AddDays(-10));
        var freshCompleted = Item(BackgroundTaskStatus.Completed, completedAt: now);
        var staleFailed = Item(BackgroundTaskStatus.PermanentlyFailed, updatedAt: now.AddDays(-10));
        var freshFailed = Item(BackgroundTaskStatus.PermanentlyFailed, updatedAt: now);
        var state = new BackgroundQueueState { Items = [staleCompleted, freshCompleted, staleFailed, freshFailed] };

        state.PruneHistory(maxCompletedItems: 50, maxFailedItems: 20, maxAge: TimeSpan.FromDays(7));

        Assert.That(state.Items, Is.EquivalentTo(new[] { freshCompleted, freshFailed }));
    }

    [Test]
    public void PruneHistory_LeavesActiveAndWithinLimitItemsUntouched()
    {
        var pending = Item(BackgroundTaskStatus.Pending);
        var inProgress = Item(BackgroundTaskStatus.InProgress);
        var rateLimited = Item(BackgroundTaskStatus.RateLimited);
        var completed = Item(BackgroundTaskStatus.Completed, completedAt: DateTime.UtcNow);
        var state = new BackgroundQueueState { Items = [pending, inProgress, rateLimited, completed] };

        state.PruneHistory();

        Assert.That(state.Items, Is.EquivalentTo(new[] { pending, inProgress, rateLimited, completed }));
    }
}
