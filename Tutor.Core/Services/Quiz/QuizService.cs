using Tutor.Core.Models;

namespace Tutor.Core.Services;

/// <summary>
/// Service for managing quiz sessions and results.
/// </summary>
public class QuizService
{
    private readonly IQuizController quizController;
    private QuizSession? currentSession;

    // The result saved when the current session completed. GetCurrentResult hands back this same
    // instance: ToResult() mints a fresh Id on every call, so re-deriving it would give callers
    // (final-exam completion, certificates) an Id that matches no saved result.
    private QuizResult? currentResult;

    /// <summary>Event fired when quiz session state changes</summary>
    public event Action? OnQuizStateChanged;

    public QuizService(IQuizController quizController)
    {
        this.quizController = quizController;
    }

    /// <summary>Gets whether there's an active quiz session</summary>
    public bool HasActiveSession => currentSession != null && !currentSession.IsComplete;

    /// <summary>Gets the current quiz session</summary>
    public QuizSession? CurrentSession => currentSession;

    /// <summary>
    /// Start a new quiz session for the given sections, attributed to <paramref name="userId"/>
    /// (the caller's MindAttic.Authentication user id, sourced from its own AuthenticationState).
    /// </summary>
    public async Task<QuizSession?> StartQuizAsync(
        string userId,
        string courseId,
        List<string> sectionIds,
        List<string> conceptIds,
        int questionCount = 5)
    {
        var questions = await quizController.GenerateQuestionsAsync(
            courseId, sectionIds, conceptIds, questionCount);

        if (questions.Count == 0)
            return null;

        currentResult = null;
        currentSession = new QuizSession
        {
            UserId = userId,
            CourseId = courseId,
            SectionIds = sectionIds,
            Questions = questions,
            CurrentQuestionIndex = 0,
            StartedAt = DateTime.UtcNow
        };

        OnQuizStateChanged?.Invoke();
        return currentSession;
    }

    /// <summary>
    /// Submit an answer for the current question.
    /// </summary>
    public async Task<(bool isCorrect, string? feedback, bool quizComplete)> SubmitAnswerAsync(string answer)
    {
        if (currentSession == null || currentSession.IsComplete)
            return (false, "No active quiz session.", true);

        var question = currentSession.CurrentQuestion;
        if (question == null)
            return (false, "No current question.", true);

        var (isCorrect, feedback) = await quizController.EvaluateAnswerAsync(question, answer);

        var quizAnswer = new QuizAnswer
        {
            QuestionId = question.Id,
            UserAnswer = answer,
            IsCorrect = isCorrect,
            AnsweredAt = DateTime.UtcNow
        };

        currentSession.Answers.Add(quizAnswer);
        currentSession.CurrentQuestionIndex++;

        var quizComplete = currentSession.IsComplete;

        if (quizComplete)
        {
            // Save the result
            var result = currentSession.ToResult();
            currentResult = result;
            await quizController.SaveQuizResultAsync(result);
        }

        OnQuizStateChanged?.Invoke();
        return (isCorrect, feedback, quizComplete);
    }

    /// <summary>
    /// Get the current question.
    /// </summary>
    public QuizQuestion? GetCurrentQuestion()
    {
        return currentSession?.CurrentQuestion;
    }

    /// <summary>
    /// Get the quiz result for the current session.
    /// </summary>
    public QuizResult? GetCurrentResult()
    {
        if (currentSession?.IsComplete != true)
            return null;
        return currentResult ??= currentSession.ToResult();
    }

    /// <summary>
    /// Cancel the current quiz session.
    /// </summary>
    public void CancelQuiz()
    {
        currentSession = null;
        currentResult = null;
        OnQuizStateChanged?.Invoke();
    }

    /// <summary>
    /// Get quiz history for <paramref name="userId"/> (the caller's MindAttic.Authentication user id).
    /// </summary>
    public async Task<List<QuizResult>> GetQuizHistoryAsync(string userId, string? courseId = null)
    {
        return await quizController.GetQuizResultsAsync(userId, courseId);
    }

    /// <summary>
    /// Check if a section's quiz has been completed.
    /// </summary>
    public async Task<bool> IsSectionQuizCompletedAsync(string userId, string courseId, string sectionId)
    {
        var history = await GetQuizHistoryAsync(userId, courseId);
        return history.Any(r => r.SectionIds.Contains(sectionId) && r.Passed);
    }

    /// <summary>
    /// Get the best score for a section.
    /// </summary>
    public async Task<double?> GetBestScoreForSectionAsync(string userId, string courseId, string sectionId)
    {
        var history = await GetQuizHistoryAsync(userId, courseId);
        var sectionResults = history.Where(r => r.SectionIds.Contains(sectionId)).ToList();
        
        if (sectionResults.Count == 0)
            return null;
        
        return sectionResults.Max(r => r.ScorePercentage);
    }
}
