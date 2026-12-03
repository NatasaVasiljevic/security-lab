namespace Platform.AssignmentOverview.Domain;

public enum OverviewStatus
{
    Success = 1,
    InvalidStudent = 2,
    DependencyUnavailable = 3
}

// ASN-02: ishod servisa kao vrednost (result pattern), bez izuzetaka za tok programa.
public sealed class OverviewResult<T>
{
    private OverviewResult(OverviewStatus status, T? value, string? unavailableContract)
    {
        Status = status;
        Value = value;
        UnavailableContract = unavailableContract;
    }

    public OverviewStatus Status { get; }

    // Ima smisla samo kada je IsSuccess tačno.
    public T? Value { get; }

    // Koji ugovor nije povezan; samo za log, nikad za odgovor klijentu.
    public string? UnavailableContract { get; }

    public bool IsSuccess => Status == OverviewStatus.Success;

    public static OverviewResult<T> Success(T value) => new(OverviewStatus.Success, value, null);

    public static OverviewResult<T> InvalidStudent() => new(OverviewStatus.InvalidStudent, default, null);

    public static OverviewResult<T> Unavailable(string contract) =>
        new(OverviewStatus.DependencyUnavailable, default, contract);
}
