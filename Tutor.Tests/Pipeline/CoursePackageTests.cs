using System.IO.Compression;
using Tutor.Cli.Pipeline;

namespace Tutor.Tests.Pipeline;

/// <summary>
/// Pins CoursePackage.Open over both package shapes (a plain folder and a zip
/// archive, including one that wraps everything in a single top-level folder)
/// and ResolveItemPath's guard against a manifest entry that escapes the package.
/// </summary>
public class CoursePackageTests
{
    private string sandbox = null!;

    [SetUp]
    public void SetUp()
    {
        sandbox = Path.Combine(Path.GetTempPath(), "tutor-coursepackage-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(sandbox);
    }

    [TearDown]
    public void TearDown()
    {
        try { Directory.Delete(sandbox, recursive: true); } catch { /* best effort */ }
    }

    private static readonly string ManifestJson = """
        {
          "Name": "Dracula",
          "Description": "The classic vampire novel.",
          "Items": [
            { "File": "part1.txt", "Title": "Part 1" }
          ]
        }
        """;

    private string MakeFolderPackage()
    {
        var dir = Path.Combine(sandbox, "folder-pkg");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), ManifestJson);
        File.WriteAllText(Path.Combine(dir, "part1.txt"), "Chapter one.");
        return dir;
    }

    private string MakeZipPackage(bool wrapInTopLevelFolder = false)
    {
        var zipPath = Path.Combine(sandbox, Guid.NewGuid().ToString("N") + ".zip");
        var entryPrefix = wrapInTopLevelFolder ? "Dracula/" : "";

        using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        var manifestEntry = archive.CreateEntry(entryPrefix + "manifest.json");
        using (var writer = new StreamWriter(manifestEntry.Open()))
            writer.Write(ManifestJson);

        var itemEntry = archive.CreateEntry(entryPrefix + "part1.txt");
        using (var writer = new StreamWriter(itemEntry.Open()))
            writer.Write("Chapter one.");

        return zipPath;
    }

    [Test]
    public void Open_Folder_ReadsManifestAndResolvesBaseDir()
    {
        var dir = MakeFolderPackage();

        using var package = CoursePackage.Open(dir);

        Assert.That(package.Manifest.Name, Is.EqualTo("Dracula"));
        Assert.That(package.Manifest.Description, Is.EqualTo("The classic vampire novel."));
        Assert.That(package.Manifest.Items, Has.Count.EqualTo(1));
        Assert.That(package.Manifest.Items[0].File, Is.EqualTo("part1.txt"));
        Assert.That(package.BaseDir, Is.EqualTo(dir));
    }

    [Test]
    public void Open_Zip_ExtractsToTempDirAndReadsManifest()
    {
        var zipPath = MakeZipPackage();

        using var package = CoursePackage.Open(zipPath);

        Assert.That(package.Manifest.Name, Is.EqualTo("Dracula"));
        Assert.That(package.Manifest.Items, Has.Count.EqualTo(1));
        Assert.That(File.Exists(Path.Combine(package.BaseDir, "manifest.json")), Is.True);
        Assert.That(package.BaseDir, Is.Not.EqualTo(zipPath));
    }

    [Test]
    public void Open_Zip_DisposeRemovesTempExtraction()
    {
        var zipPath = MakeZipPackage();

        var package = CoursePackage.Open(zipPath);
        var baseDir = package.BaseDir;
        Assert.That(Directory.Exists(baseDir), Is.True);

        package.Dispose();

        Assert.That(Directory.Exists(baseDir), Is.False);
    }

    [Test]
    public void Open_ZipWrappedInSingleTopLevelFolder_DescendsIntoIt()
    {
        var zipPath = MakeZipPackage(wrapInTopLevelFolder: true);

        using var package = CoursePackage.Open(zipPath);

        Assert.That(package.Manifest.Name, Is.EqualTo("Dracula"));
        Assert.That(Path.GetFileName(package.BaseDir), Is.EqualTo("Dracula"));
    }

    [Test]
    public void Open_MissingPath_ThrowsFileNotFound()
    {
        var missing = Path.Combine(sandbox, "does-not-exist");

        Assert.Throws<FileNotFoundException>(() => CoursePackage.Open(missing));
    }

    [Test]
    public void Open_FolderWithoutManifest_ThrowsFileNotFound()
    {
        var dir = Path.Combine(sandbox, "no-manifest");
        Directory.CreateDirectory(dir);

        Assert.Throws<FileNotFoundException>(() => CoursePackage.Open(dir));
    }

    [Test]
    public void Open_ManifestWithNoItems_ThrowsInvalidOperation()
    {
        var dir = Path.Combine(sandbox, "empty-items");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "manifest.json"), """{ "Name": "Empty", "Items": [] }""");

        Assert.Throws<InvalidOperationException>(() => CoursePackage.Open(dir));
    }

    [Test]
    public void ResolveItemPath_ItemWithinPackage_ReturnsFullPath()
    {
        var dir = MakeFolderPackage();
        using var package = CoursePackage.Open(dir);

        var resolved = package.ResolveItemPath(package.Manifest.Items[0]);

        Assert.That(resolved, Is.EqualTo(Path.GetFullPath(Path.Combine(dir, "part1.txt"))));
    }

    [TestCase("../outside.txt")]
    [TestCase("../../outside.txt")]
    [TestCase(@"..\outside.txt")]
    [TestCase("sub/../../outside.txt")]
    public void ResolveItemPath_EscapingPath_Throws(string escapingFile)
    {
        var dir = MakeFolderPackage();
        // The escape target just needs to exist outside the package so the
        // path-escape check (not the file-not-found check) is what fires.
        File.WriteAllText(Path.Combine(sandbox, "outside.txt"), "nope");
        using var package = CoursePackage.Open(dir);

        var item = new CourseManifestItem { File = escapingFile };

        var ex = Assert.Throws<InvalidOperationException>(() => package.ResolveItemPath(item));
        Assert.That(ex!.Message, Does.Contain("escapes the package"));
    }

    [Test]
    public void ResolveItemPath_MissingItemFile_ThrowsFileNotFound()
    {
        var dir = MakeFolderPackage();
        using var package = CoursePackage.Open(dir);

        var item = new CourseManifestItem { File = "missing.txt" };

        Assert.Throws<FileNotFoundException>(() => package.ResolveItemPath(item));
    }
}
