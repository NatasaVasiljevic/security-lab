using Platform.AssignmentPrerequisites.Infrastructure.Persistence;

namespace Platform.AssignmentPrerequisites.Tests;

[TestFixture]
public class LocalConnectionStringTests
{
    private string _root = null!;

    // Svaki test dobija svoju privremenu fasciklu; TearDown je briše i kada test padne.
    [SetUp]
    public void CreateTempFolder()
    {
        _root = Path.Combine(Path.GetTempPath(), "asn07-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    [TearDown]
    public void DeleteTempFolder()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Test]
    public void Parse_ReplacesReferencesToEarlierKeys()
    {
        IReadOnlyDictionary<string, string> values = LocalConnectionString.Parse(
        [
            "# komentar",
            "POSTGRES_DB=securitylab",
            "POSTGRES_PASSWORD=\"tajna\"",
            "ConnectionStrings__Identity=Host=127.0.0.1;Database=${POSTGRES_DB};Password=${POSTGRES_PASSWORD}"
        ]);

        Assert.That(
            values[LocalConnectionString.IdentityKey],
            Is.EqualTo("Host=127.0.0.1;Database=securitylab;Password=tajna"));
    }

    [Test]
    public void Parse_IgnoresCommentsAndLinesWithoutKey()
    {
        IReadOnlyDictionary<string, string> values = LocalConnectionString.Parse(
        [
            "#KEY=value",
            "=value",
            "no separator"
        ]);

        Assert.That(values, Is.Empty);
    }

    [Test]
    public void ReadEnvFile_StopsAtRepositoryRoot()
    {
        string nested = Path.Combine(_root, "backend", "Module");
        Directory.CreateDirectory(nested);
        File.WriteAllText(Path.Combine(_root, "docker-compose.yml"), "services: {}");
        File.WriteAllText(Path.Combine(_root, ".env"), "ConnectionStrings__Assignments=Host=db");

        IReadOnlyDictionary<string, string> values = LocalConnectionString.ReadEnvFile(nested);

        Assert.That(values[LocalConnectionString.AssignmentsKey], Is.EqualTo("Host=db"));
    }

    [Test]
    public void ReadEnvFile_WithoutRepositoryRoot_ReturnsNothing()
    {
        File.WriteAllText(Path.Combine(_root, ".env"), "ConnectionStrings__Assignments=Host=db");

        Assert.That(LocalConnectionString.ReadEnvFile(_root), Is.Empty);
    }
}
