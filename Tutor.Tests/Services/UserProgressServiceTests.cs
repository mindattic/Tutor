using Tutor.Core.Services;
using Tutor.Tests.Fakes;

namespace Tutor.Tests.Services;

public class UserProgressServiceTests
{
    private const string TestUserId = "user1";

    [Test]
    public async Task GetProgressAsync_NoStoredRecord_CreatesAndPersistsDefault()
    {
        var prefs = new FakeSecurePreferences();
        var sut = new UserProgressService(prefs);

        var progress = await sut.GetProgressAsync("course1", TestUserId);

        Assert.That(progress.CourseId, Is.EqualTo("course1"));
        Assert.That(progress.UserId, Is.EqualTo(TestUserId));
        Assert.That(progress.LearnedConceptIds, Is.Empty);
        Assert.That(prefs.ContainsKey($"USER_PROGRESS_{TestUserId}_course1"), Is.True);
    }

    [Test]
    public async Task SaveProgressAsync_ThenGetProgressAsync_RoundTripsAcrossInstances()
    {
        var prefs = new FakeSecurePreferences();
        var sut = new UserProgressService(prefs);
        var progress = await sut.GetProgressAsync("course1", TestUserId);
        progress.CurrentChapterId = "chapter1";
        progress.MarkConceptLearned("concept1");

        await sut.SaveProgressAsync(progress);

        var reloaded = new UserProgressService(prefs);
        var fetched = await reloaded.GetProgressAsync("course1", TestUserId);

        Assert.That(fetched.CurrentChapterId, Is.EqualTo("chapter1"));
        Assert.That(fetched.LearnedConceptIds, Is.EquivalentTo(new[] { "concept1" }));
    }

    [Test]
    public async Task MarkConceptLearnedAsync_AddsToLearnedAndVisited()
    {
        var prefs = new FakeSecurePreferences();
        var sut = new UserProgressService(prefs);

        await sut.MarkConceptLearnedAsync("course1", "concept1", TestUserId);
        var progress = await sut.GetProgressAsync("course1", TestUserId);

        Assert.That(progress.IsConceptLearned("concept1"), Is.True);
        Assert.That(progress.IsConceptVisited("concept1"), Is.True);
    }

    [Test]
    public async Task MarkConceptVisitedAsync_AddsToVisitedOnly()
    {
        var prefs = new FakeSecurePreferences();
        var sut = new UserProgressService(prefs);

        await sut.MarkConceptVisitedAsync("course1", "concept1", TestUserId);
        var progress = await sut.GetProgressAsync("course1", TestUserId);

        Assert.That(progress.IsConceptVisited("concept1"), Is.True);
        Assert.That(progress.IsConceptLearned("concept1"), Is.False);
    }

    [Test]
    public async Task SetPositionAsync_UpdatesChapterAndConcept()
    {
        var prefs = new FakeSecurePreferences();
        var sut = new UserProgressService(prefs);

        await sut.SetPositionAsync("course1", "chapter2", "concept5", TestUserId);
        var progress = await sut.GetProgressAsync("course1", TestUserId);

        Assert.That(progress.CurrentChapterId, Is.EqualTo("chapter2"));
        Assert.That(progress.CurrentConceptId, Is.EqualTo("concept5"));
    }

    [Test]
    public async Task ClearProgressAsync_RemovesFromCacheAndStorage()
    {
        var prefs = new FakeSecurePreferences();
        var sut = new UserProgressService(prefs);
        await sut.MarkConceptLearnedAsync("course1", "concept1", TestUserId);

        await sut.ClearProgressAsync("course1", TestUserId);

        Assert.That(prefs.ContainsKey($"USER_PROGRESS_{TestUserId}_course1"), Is.False);

        var fresh = await sut.GetProgressAsync("course1", TestUserId);
        Assert.That(fresh.LearnedConceptIds, Is.Empty);
    }

    [Test]
    public async Task GetAllProgressAsync_IsolatesByUser()
    {
        var prefs = new FakeSecurePreferences();
        var sut = new UserProgressService(prefs);

        await sut.MarkConceptLearnedAsync("course1", "concept1", "alice");
        await sut.MarkConceptLearnedAsync("course2", "concept2", "alice");
        await sut.MarkConceptLearnedAsync("course1", "concept3", "bob");

        var aliceProgress = await sut.GetAllProgressAsync("alice");
        var bobProgress = await sut.GetAllProgressAsync("bob");

        Assert.That(aliceProgress, Has.Count.EqualTo(2));
        Assert.That(aliceProgress.Select(p => p.CourseId), Is.EquivalentTo(new[] { "course1", "course2" }));
        Assert.That(bobProgress, Has.Count.EqualTo(1));
        Assert.That(bobProgress[0].CourseId, Is.EqualTo("course1"));
    }
}
