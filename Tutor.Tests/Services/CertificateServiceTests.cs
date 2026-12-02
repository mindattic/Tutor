using Tutor.Core.Models;
using Tutor.Core.Services;
using Tutor.Tests.Fakes;

namespace Tutor.Tests.Services;

public class CertificateServiceTests
{
    private FakeAppDataPathProvider paths = null!;
    private CourseStructureStorageService structureStorage = null!;
    private CertificateService sut = null!;

    [SetUp]
    public void SetUp()
    {
        paths = new FakeAppDataPathProvider();
        structureStorage = new CourseStructureStorageService(paths);
        sut = new CertificateService(new LocalCertificateAuthority(), structureStorage, paths);
    }

    [TearDown]
    public void TearDown() => paths.Dispose();

    private static Course CreateCourse(string id, string name = "Moby Dick; Or, The Whale") => new() { Id = id, Name = name };

    private static CourseStructure CreateStructure(string structureId, string courseId) => new()
    {
        Id = structureId, CourseId = courseId, Status = CourseStructureStatus.Ready,
        Lessons =
        {
            new Lesson { Id = "L1", Order = 0, Title = "Loomings",
                Sections = { new Section { Id = "s1a", Order = 0, Title = "Call me Ishmael", LessonId = "L1", HasQuiz = true, ConceptIds = { "c1" } } } },
        },
    };

    private static QuizResult PassedFinalExam(string id, string courseId, int correctAnswers = 9) => new()
    {
        Id = id, CourseId = courseId, IsFinalExam = true,
        TotalQuestions = 10, CorrectAnswers = correctAnswers,
        CompletedAt = DateTime.UtcNow,
    };

    [Test]
    public async Task IssueAsync_DifferentCourses_IssuesOneCertificatePerCourse()
    {
        var courseA = CreateCourse("course-a", "Course A");
        var courseB = CreateCourse("course-b", "Course B");
        await structureStorage.SaveAsync(CreateStructure("structure-a", "course-a"));
        await structureStorage.SaveAsync(CreateStructure("structure-b", "course-b"));

        await sut.IssueAsync("student-1", "Ada Lovelace", courseA, PassedFinalExam("final-a", "course-a"));
        await sut.IssueAsync("student-1", "Ada Lovelace", courseB, PassedFinalExam("final-b", "course-b"));

        var all = await sut.GetAllAsync("student-1");
        Assert.That(all, Has.Count.EqualTo(2));
        Assert.That(all.Select(c => c.CourseId), Is.EquivalentTo(new[] { "course-a", "course-b" }));
    }

    [Test]
    public async Task IssueAsync_ReIssuingSameCourse_ReplacesRatherThanDuplicates()
    {
        var course = CreateCourse("course-a");
        await structureStorage.SaveAsync(CreateStructure("structure-a", "course-a"));

        var first = await sut.IssueAsync("student-1", "Ada Lovelace", course, PassedFinalExam("final-1", "course-a", correctAnswers: 8));
        var second = await sut.IssueAsync("student-1", "Ada Lovelace", course, PassedFinalExam("final-2", "course-a", correctAnswers: 10));

        var all = await sut.GetAllAsync("student-1");
        Assert.That(all, Has.Count.EqualTo(1), "re-issuing replaces rather than appending");
        Assert.That(all[0].CertificateNumber, Is.EqualTo(second.CertificateNumber));
        Assert.That(all[0].CertificateNumber, Is.Not.EqualTo(first.CertificateNumber));
        Assert.That(all[0].FinalScorePct, Is.EqualTo(100));
        Assert.That(all[0].FinalExamResultId, Is.EqualTo("final-2"));
    }

    [Test]
    public async Task GetForCourseAsync_NoCertificateIssued_ReturnsNull()
    {
        Assert.That(await sut.GetForCourseAsync("student-1", "course-a"), Is.Null);
    }

    [Test]
    public async Task GetForCourseAsync_ReturnsTheCertificateForThatCourseOnly()
    {
        var courseA = CreateCourse("course-a");
        var courseB = CreateCourse("course-b");
        await structureStorage.SaveAsync(CreateStructure("structure-a", "course-a"));
        await structureStorage.SaveAsync(CreateStructure("structure-b", "course-b"));
        await sut.IssueAsync("student-1", "Ada Lovelace", courseA, PassedFinalExam("final-a", "course-a"));
        await sut.IssueAsync("student-1", "Ada Lovelace", courseB, PassedFinalExam("final-b", "course-b"));

        var cert = await sut.GetForCourseAsync("student-1", "course-b");

        Assert.That(cert, Is.Not.Null);
        Assert.That(cert!.CourseId, Is.EqualTo("course-b"));
    }

    [Test]
    public async Task GetAllAsync_IsolatesByUser()
    {
        var course = CreateCourse("course-a");
        await structureStorage.SaveAsync(CreateStructure("structure-a", "course-a"));
        await sut.IssueAsync("student-1", "Ada Lovelace", course, PassedFinalExam("final-1", "course-a"));

        Assert.That(await sut.GetAllAsync("student-1"), Has.Count.EqualTo(1));
        Assert.That(await sut.GetAllAsync("student-2"), Is.Empty);
    }

    [Test]
    public async Task ComputeCourseContentHashAsync_NoStructureForCourse_ReturnsEmpty()
    {
        var hash = await sut.ComputeCourseContentHashAsync("no-such-course");

        Assert.That(hash, Is.Empty);
    }

    [Test]
    public async Task ComputeCourseContentHashAsync_SameStructure_IsStableAcrossCalls()
    {
        await structureStorage.SaveAsync(CreateStructure("structure-a", "course-a"));

        var first = await sut.ComputeCourseContentHashAsync("course-a");
        var second = await sut.ComputeCourseContentHashAsync("course-a");

        Assert.That(first, Is.Not.Empty);
        Assert.That(second, Is.EqualTo(first));
    }

    [Test]
    public async Task ComputeCourseContentHashAsync_StructureContentChanges_HashChanges()
    {
        var structure = CreateStructure("structure-a", "course-a");
        await structureStorage.SaveAsync(structure);
        var before = await sut.ComputeCourseContentHashAsync("course-a");

        structure.Lessons.Add(new Lesson { Id = "L2", Order = 1, Title = "The Whale" });
        await structureStorage.SaveAsync(structure);
        var after = await sut.ComputeCourseContentHashAsync("course-a");

        Assert.That(after, Is.Not.EqualTo(before));
    }
}
