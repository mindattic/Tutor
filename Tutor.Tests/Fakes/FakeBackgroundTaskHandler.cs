using Tutor.Core.Services.Queue;

namespace Tutor.Tests.Fakes;

/// <summary>
/// Fake task handler for exercising BackgroundQueueService without touching a real handler's
/// dependencies. Callers can configure the validation/execute result and observe invocations.
/// </summary>
public class FakeBackgroundTaskHandler : IBackgroundTaskHandler
{
    public BackgroundTaskType TaskType { get; set; } = BackgroundTaskType.ConceptExtraction;
    public BackgroundTaskValidation ValidationResult { get; set; } = BackgroundTaskValidation.Valid();
    public BackgroundTaskResult ExecuteResult { get; set; } = BackgroundTaskResult.Succeeded();
    public BackgroundTaskResult ResumeResult { get; set; } = BackgroundTaskResult.Succeeded();

    public int ExecuteCount;
    public int ResumeCount;
    public readonly List<string> ExecutedItemIds = [];

    /// <summary>Signaled the moment ExecuteAsync is invoked, so tests can await it instead of polling.</summary>
    public TaskCompletionSource<BackgroundQueueItem> Executing { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public BackgroundTaskValidation Validate(BackgroundQueueItem item) => ValidationResult;

    public Task<BackgroundTaskResult> ExecuteAsync(BackgroundQueueItem item, BackgroundTaskContext context, CancellationToken ct)
    {
        Interlocked.Increment(ref ExecuteCount);
        lock (ExecutedItemIds) ExecutedItemIds.Add(item.Id);
        Executing.TrySetResult(item);
        return Task.FromResult(ExecuteResult);
    }

    public Task<BackgroundTaskResult> ResumeAsync(BackgroundQueueItem item, BackgroundTaskContext context, CancellationToken ct)
    {
        Interlocked.Increment(ref ResumeCount);
        return Task.FromResult(ResumeResult);
    }
}
