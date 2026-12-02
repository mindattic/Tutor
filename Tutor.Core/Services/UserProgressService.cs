using System.Text.Json;
using Tutor.Core.Models;
using Tutor.Core.Services.Abstractions;

namespace Tutor.Core.Services;

/// <summary>
/// Service for managing user learning progress across courses.
/// Persists progress to local storage.
/// </summary>
public sealed class UserProgressService
{
    private const string ProgressKeyPrefix = "USER_PROGRESS_";
    private const string DefaultUserId = "default";

    private readonly ISecurePreferences securePreferences;

    // In-memory cache of progress (keyed by user/course).
    // Concurrent: this service is a singleton shared by every Blazor circuit,
    // so the cache is read and written from several threads at once.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, UserProgress> cachedProgress = new();

    public UserProgressService(ISecurePreferences securePreferences)
    {
        this.securePreferences = securePreferences;
    }

    /// <summary>
    /// Event fired when progress is updated.
    /// </summary>
    public event Action<string>? OnProgressUpdated;

    /// <summary>
    /// Gets or creates progress for a course.
    /// </summary>
    public async Task<UserProgress> GetProgressAsync(string courseId, string? userId = null)
    {
        userId ??= DefaultUserId;
        var key = GetCacheKey(courseId, userId);

        if (cachedProgress.TryGetValue(key, out var cached))
            return cached;

        var loadFailed = false;
        try
        {
            var storageKey = GetStorageKey(courseId, userId);
            var json = await securePreferences.GetAsync(storageKey);

            if (!string.IsNullOrEmpty(json))
            {
                var progress = JsonSerializer.Deserialize<UserProgress>(json);
                if (progress != null)
                {
                    cachedProgress[key] = progress;
                    return progress;
                }
            }
        }
        catch
        {
            // If loading fails, create new progress (in memory only - see below)
            loadFailed = true;
        }

        // Create new progress
        var newProgress = new UserProgress
        {
            UserId = userId,
            CourseId = courseId
        };

        cachedProgress[key] = newProgress;

        // Persist the blank record only when nothing was stored. When the stored record failed
        // to load (unreadable/corrupt/locked), saving here would overwrite the learner's real
        // progress with an empty one.
        if (!loadFailed)
            await SaveProgressAsync(newProgress);

        return newProgress;
    }

    /// <summary>
    /// Saves progress to storage.
    /// </summary>
    public async Task SaveProgressAsync(UserProgress progress)
    {
        var key = GetCacheKey(progress.CourseId, progress.UserId);
        cachedProgress[key] = progress;

        try
        {
            var storageKey = GetStorageKey(progress.CourseId, progress.UserId);
            var json = JsonSerializer.Serialize(progress);
            await securePreferences.SetAsync(storageKey, json);
            
            OnProgressUpdated?.Invoke(progress.CourseId);
        }
        catch
        {
            // Storage failure - progress will be in memory only
        }
    }

    /// <summary>
    /// Marks a concept as learned and saves progress.
    /// </summary>
    public async Task MarkConceptLearnedAsync(string courseId, string conceptId, string? userId = null)
    {
        var progress = await GetProgressAsync(courseId, userId);
        progress.MarkConceptLearned(conceptId);
        await SaveProgressAsync(progress);
    }

    /// <summary>
    /// Marks a concept as visited and saves progress.
    /// </summary>
    public async Task MarkConceptVisitedAsync(string courseId, string conceptId, string? userId = null)
    {
        var progress = await GetProgressAsync(courseId, userId);
        progress.MarkConceptVisited(conceptId);
        await SaveProgressAsync(progress);
    }

    /// <summary>
    /// Updates the user's current position and saves progress.
    /// </summary>
    public async Task SetPositionAsync(string courseId, string? chapterId, string? conceptId, string? userId = null)
    {
        var progress = await GetProgressAsync(courseId, userId);
        progress.SetPosition(chapterId, conceptId);
        await SaveProgressAsync(progress);
    }

    /// <summary>
    /// Gets the learned concept IDs for a course.
    /// </summary>
    public async Task<List<string>> GetLearnedConceptsAsync(string courseId, string? userId = null)
    {
        var progress = await GetProgressAsync(courseId, userId);
        return progress.LearnedConceptIds.ToList();
    }

    /// <summary>
    /// Clears all progress for a course.
    /// </summary>
    public async Task ClearProgressAsync(string courseId, string? userId = null)
    {
        userId ??= DefaultUserId;
        var key = GetCacheKey(courseId, userId);
        
        cachedProgress.TryRemove(key, out _);

        try
        {
            var storageKey = GetStorageKey(courseId, userId);
            await securePreferences.RemoveAsync(storageKey);
        }
        catch
        {
            // Ignore storage errors
        }

        OnProgressUpdated?.Invoke(courseId);
    }

    /// <summary>
    /// Gets progress for all courses the user has started.
    /// </summary>
    public async Task<List<UserProgress>> GetAllProgressAsync(string? userId = null)
    {
        // Return cached progress for the user
        userId ??= DefaultUserId;
        return cachedProgress.Values
            .Where(p => p.UserId == userId)
            .ToList();
    }

    private static string GetCacheKey(string courseId, string userId)
    {
        return $"{userId}_{courseId}";
    }

    private static string GetStorageKey(string courseId, string userId)
    {
        return $"{ProgressKeyPrefix}{userId}_{courseId}";
    }
}
