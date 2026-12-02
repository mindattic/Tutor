using Microsoft.Extensions.DependencyInjection;
using Tutor.Core.Services.Queue;
using Tutor.Tests.Fakes;

namespace Tutor.Tests.Services;

/// <summary>
/// BackgroundQueueService is a process-wide static singleton with its own background processing
/// loops, so these tests share one initialization (OneTimeSetUp) and a fake handler registered
/// against a task type no built-in handler claims (ConceptExtraction). Every test pauses the
/// queue in [SetUp] so enqueued items sit still until a test explicitly resumes it, keeping
/// Enqueue/CancelTask/RetryTask assertions deterministic despite the real background loops.
/// </summary>
[TestFixture, NonParallelizable]
public class BackgroundQueueServiceTests
{
    private static FakeBackgroundTaskHandler handler = null!;

    [OneTimeSetUp]
    public static async Task OneTimeSetUp()
    {
        var provider = new ServiceCollection().BuildServiceProvider();
        await BackgroundQueueService.InitializeAsync(provider);

        handler = new FakeBackgroundTaskHandler();
        BackgroundQueueService.RegisterHandler(handler);
    }

    [SetUp]
    public void SetUp()
    {
        BackgroundQueueService.Pause();
    }

    // Cancels whatever a test left behind so no stray Pending/Failed item from an earlier test
    // gets swept up by a later test's Resume() call.
    [TearDown]
    public void TearDown()
    {
        foreach (var item in BackgroundQueueService.GetActiveTasks().ToList())
            BackgroundQueueService.CancelTask(item.Id);
    }

    private static BackgroundQueueItem NewItem(string displayName = "test task") => new()
    {
        TaskType = BackgroundTaskType.ConceptExtraction,
        DisplayName = displayName,
        PayloadJson = "{}"
    };

    // ---- Enqueue ----------------------------------------------------------------------------

    [Test]
    public void Enqueue_ReturnsItemIdAndMakesTaskRetrievableAsPending()
    {
        var item = NewItem();
        var before = DateTime.UtcNow;

        var id = BackgroundQueueService.Enqueue(item);

        Assert.That(id, Is.EqualTo(item.Id));
        Assert.That(item.Status, Is.EqualTo(BackgroundTaskStatus.Pending));
        Assert.That(item.CreatedAt, Is.GreaterThanOrEqualTo(before));
        Assert.That(item.UpdatedAt, Is.GreaterThanOrEqualTo(before));

        var fetched = BackgroundQueueService.GetTask(id);
        Assert.That(fetched, Is.SameAs(item));
        Assert.That(BackgroundQueueService.GetAllTasks().Select(i => i.Id), Does.Contain(id));
        Assert.That(BackgroundQueueService.GetActiveTasks().Select(i => i.Id), Does.Contain(id));
    }

    // ---- CancelTask ---------------------------------------------------------------------------

    [Test]
    public void CancelTask_PendingItem_CancelsAndReturnsTrue()
    {
        var id = BackgroundQueueService.Enqueue(NewItem());

        var result = BackgroundQueueService.CancelTask(id);

        Assert.That(result, Is.True);
        Assert.That(BackgroundQueueService.GetTask(id)!.Status, Is.EqualTo(BackgroundTaskStatus.Cancelled));
    }

    [Test]
    public void CancelTask_InProgressItem_CancelsAndReturnsTrue()
    {
        var item = NewItem();
        var id = BackgroundQueueService.Enqueue(item);
        item.Status = BackgroundTaskStatus.InProgress;

        var result = BackgroundQueueService.CancelTask(id);

        Assert.That(result, Is.True);
        Assert.That(item.Status, Is.EqualTo(BackgroundTaskStatus.Cancelled));
    }

    [Test]
    public void CancelTask_UnknownId_ReturnsFalse()
    {
        Assert.That(BackgroundQueueService.CancelTask("no-such-id"), Is.False);
    }

    [Test]
    public void CancelTask_AlreadyTerminalItem_ReturnsFalse()
    {
        var id = BackgroundQueueService.Enqueue(NewItem());
        Assert.That(BackgroundQueueService.CancelTask(id), Is.True);

        var result = BackgroundQueueService.CancelTask(id);

        Assert.That(result, Is.False);
    }

    // ---- RetryTask ----------------------------------------------------------------------------

    [Test]
    public void RetryTask_FailedItem_ResetsStateAndReturnsTrue()
    {
        var item = NewItem();
        var id = BackgroundQueueService.Enqueue(item);
        item.Status = BackgroundTaskStatus.Failed;
        item.RetryCount = 3;
        item.NextRetryAt = DateTime.UtcNow.AddMinutes(5);
        item.LastError = "boom";

        var result = BackgroundQueueService.RetryTask(id);

        Assert.That(result, Is.True);
        Assert.That(item.Status, Is.EqualTo(BackgroundTaskStatus.Pending));
        Assert.That(item.RetryCount, Is.EqualTo(0));
        Assert.That(item.NextRetryAt, Is.Null);
        Assert.That(item.LastError, Is.Null);
    }

    [Test]
    public void RetryTask_PermanentlyFailedItem_ResetsStateAndReturnsTrue()
    {
        var item = NewItem();
        var id = BackgroundQueueService.Enqueue(item);
        item.Status = BackgroundTaskStatus.PermanentlyFailed;
        item.LastError = "boom";

        var result = BackgroundQueueService.RetryTask(id);

        Assert.That(result, Is.True);
        Assert.That(item.Status, Is.EqualTo(BackgroundTaskStatus.Pending));
        Assert.That(item.LastError, Is.Null);
    }

    [Test]
    public void RetryTask_NonFailedItem_ReturnsFalse()
    {
        var id = BackgroundQueueService.Enqueue(NewItem());

        var result = BackgroundQueueService.RetryTask(id);

        Assert.That(result, Is.False);
        Assert.That(BackgroundQueueService.GetTask(id)!.Status, Is.EqualTo(BackgroundTaskStatus.Pending));
    }

    [Test]
    public void RetryTask_UnknownId_ReturnsFalse()
    {
        Assert.That(BackgroundQueueService.RetryTask("no-such-id"), Is.False);
    }

    // ---- Pause / Resume -----------------------------------------------------------------------

    [Test]
    public void Pause_SetsIsPausedTrue()
    {
        BackgroundQueueService.Resume();
        Assert.That(BackgroundQueueService.IsPaused, Is.False);

        BackgroundQueueService.Pause();

        Assert.That(BackgroundQueueService.IsPaused, Is.True);
    }

    [Test]
    public async Task Resume_SetsIsPausedFalseAndDrivesReadyItemThroughHandler()
    {
        handler.ExecuteResult = BackgroundTaskResult.Succeeded();
        var id = BackgroundQueueService.Enqueue(NewItem());

        try
        {
            BackgroundQueueService.Resume();
            Assert.That(BackgroundQueueService.IsPaused, Is.False);

            var completed = await Task.WhenAny(handler.Executing.Task, Task.Delay(TimeSpan.FromSeconds(5)));
            Assert.That(completed, Is.SameAs(handler.Executing.Task), "handler was never invoked for the resumed task");
            Assert.That(handler.Executing.Task.Result.Id, Is.EqualTo(id));

            await WaitUntilAsync(() => BackgroundQueueService.GetTask(id)!.Status == BackgroundTaskStatus.Completed);
        }
        finally
        {
            BackgroundQueueService.Pause();
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Condition was not met within the timeout");
            await Task.Delay(25);
        }
    }
}
