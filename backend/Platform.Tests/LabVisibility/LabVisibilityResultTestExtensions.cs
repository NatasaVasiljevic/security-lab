using NUnit.Framework;
using Platform.LabVisibility.Domain;

namespace Platform.Tests.LabVisibility;

internal static class LabVisibilityResultTestExtensions
{
    internal static T RequireSuccess<T>(this LabVisibilityResult<T> result) =>
        result.Match<T>(
            value => value,
            code => throw new AssertionException($"Očekivan je uspeh, dobijena je greška: {code}"));
}
