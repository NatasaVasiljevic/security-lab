using Microsoft.Extensions.DependencyInjection;
using Platform.Access.Domain.Constants;
using Platform.Access.Domain.Models;
using Platform.Api.Modules.Access.Integration;
using Team21.Acc.Core.Groups.Visibility;
using Team21.Acc.Core.Groups.Visibility.Interfaces;

namespace Platform.Access.Tests.Integration;

[TestFixture]
[Property("RequirementId", "ACC-08")]
public sealed class Team21CourseStatusAttributeReaderTests
{
    private static readonly Guid CourseId = Guid.Parse("21000000-0000-0000-0000-000000000001");

    [TestCase(CourseState.Active, "Active")]
    [TestCase(CourseState.Archived, "Archived")]
    public async Task ACC08_MapsTeam21CourseStateToAccessAttribute(CourseState state, string expected)
    {
        using var provider = CreateProvider(state);
        var reader = new Team21CourseStatusAttributeReader(
            provider.GetRequiredService<IServiceScopeFactory>());

        var result = await reader.GetStatusAttributeAsync(CourseId);

        Assert.That(result, Is.EqualTo(AttributeValue.Of(expected)));
    }

    [Test]
    public async Task ACC08_MissingTeam21CourseStateMapsToMissingAttribute()
    {
        using var provider = CreateProvider(null);
        var reader = new Team21CourseStatusAttributeReader(
            provider.GetRequiredService<IServiceScopeFactory>());

        var result = await reader.GetStatusAttributeAsync(CourseId);

        Assert.That(result, Is.EqualTo(AttributeValue.Missing));
    }

    [Test]
    public async Task ACC08_EmptyCourseIdDoesNotQueryTeam21Reader()
    {
        var calls = 0;
        using var provider = new ServiceCollection()
            .AddScoped<ICourseStateReader>(_ => new StubCourseStateReader(
                (_, _) =>
                {
                    calls++;
                    return Task.FromResult<CourseState?>(CourseState.Active);
                }))
            .BuildServiceProvider(validateScopes: true);
        var reader = new Team21CourseStatusAttributeReader(
            provider.GetRequiredService<IServiceScopeFactory>());

        var result = await reader.GetStatusAttributeAsync(Guid.Empty);

        Assert.Multiple(() =>
        {
            Assert.That(result, Is.EqualTo(AttributeValue.Missing));
            Assert.That(calls, Is.Zero);
        });
    }

    [Test]
    public void ACC08_Team21ReaderFailureIsNotConvertedToAnAllowingValue()
    {
        using var provider = new ServiceCollection()
            .AddScoped<ICourseStateReader>(_ => new StubCourseStateReader(
                (_, _) => throw new InvalidOperationException("course store unavailable")))
            .BuildServiceProvider(validateScopes: true);
        var reader = new Team21CourseStatusAttributeReader(
            provider.GetRequiredService<IServiceScopeFactory>());

        Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await reader.GetStatusAttributeAsync(CourseId);
        });
    }

    private static ServiceProvider CreateProvider(CourseState? state) =>
        new ServiceCollection()
            .AddScoped<ICourseStateReader>(_ => new StubCourseStateReader(
                (_, _) => Task.FromResult(state)))
            .BuildServiceProvider(validateScopes: true);

    private sealed class StubCourseStateReader(
        Func<Guid, CancellationToken, Task<CourseState?>> handler) : ICourseStateReader
    {
        public Task<CourseState?> GetStateAsync(Guid courseId, CancellationToken ct = default) =>
            handler(courseId, ct);
    }
}
