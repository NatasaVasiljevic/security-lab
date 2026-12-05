using Platform.Access.Domain.Models;

namespace Platform.Access.Contracts;

public interface ICourseStatusAttributeReader
{
    ValueTask<AttributeValue> GetStatusAttributeAsync(
        Guid courseId,
        CancellationToken cancellationToken = default);
}
