using System.Diagnostics.CodeAnalysis;

namespace Platform.Api.Modules.Laboratories.Application;

public enum CatalogReadStatus
{
    Success,
    NotFound,
    InvalidInput,
    InvalidStoredData,
    StorageUnavailable,
    Cancelled
}

public sealed record CatalogReadResult<T>
{
    private CatalogReadResult(CatalogReadStatus status, T? value = default)
    {
        Status = status;
        Value = value;
    }

    public CatalogReadStatus Status { get; }
    public T? Value { get; }

    [MemberNotNullWhen(true, nameof(Value))]
    public bool IsSuccess => Status == CatalogReadStatus.Success && Value is not null;

    public static CatalogReadResult<T> Success(T value) => new(CatalogReadStatus.Success, value);
    public static CatalogReadResult<T> Failure(CatalogReadStatus status) => new(status);
}

internal static class CatalogReadOperation
{
    // Translate expected infrastructure failures only; do not hide programming errors.
    public static Task<CatalogReadResult<T>> RunAsync<T>(
        Func<Task<CatalogReadResult<T>>> read,
        CancellationToken cancellationToken)
        => LaboratoryStorageOperation.RunAsync(read,
            () => CatalogReadResult<T>.Failure(CatalogReadStatus.StorageUnavailable),
            () => CatalogReadResult<T>.Failure(CatalogReadStatus.Cancelled),
            cancellationToken);
}
