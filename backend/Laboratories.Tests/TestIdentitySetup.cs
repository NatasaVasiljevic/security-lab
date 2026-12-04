namespace Laboratories.Tests;

// fake identitet (X-Test-User) ostaje samo u testovima. Postojeci HTTP testovi ovog
// projekta ga koriste, pa ga ukljucujemo za cijeli projekat na jednom mjestu.
// Aplikacija bez ovog podesavanja koristi pravu IDN sesiju.
[SetUpFixture]
public sealed class TestIdentitySetup
{
    private const string Variable = "Laboratories__UseTestIdentity";
    private string? previous;

    [OneTimeSetUp]
    public void EnableTestIdentity()
    {
        previous = Environment.GetEnvironmentVariable(Variable);
        Environment.SetEnvironmentVariable(Variable, "true");
    }

    [OneTimeTearDown]
    public void RestoreTestIdentity() => Environment.SetEnvironmentVariable(Variable, previous);
}