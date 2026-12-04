namespace Platform.LabVisibility.Domain;

// #323: očekivana greška je rezultat, ne izuzetak.
// Oblik je preuzet od AuthoringResult (AUT-01/AUT-06): zatvoreni Success / Failure(code).
// Konstruktor je privatan, pa postoje samo ova dva slučaja; Match ih obrađuje bez cast-a i bez izuzetka.
// Code je uvek konstanta iz LabVisibilityErrorCodes, nikad tekst iz zahteva (ključ, odgovor).
public abstract record LabVisibilityResult<T>
{
    private LabVisibilityResult()
    {
    }

    public sealed record Success(T Value) : LabVisibilityResult<T>
    {
        public override TOut Match<TOut>(Func<T, TOut> onSuccess, Func<string, TOut> onFailure) =>
            onSuccess(Value);
    }

    public sealed record Failure(string Code) : LabVisibilityResult<T>
    {
        public override TOut Match<TOut>(Func<T, TOut> onSuccess, Func<string, TOut> onFailure) =>
            onFailure(Code);
    }

    public bool IsSuccess => this is Success;

    // Jedno mesto gde pozivalac obrađuje oba slučaja.
    public abstract TOut Match<TOut>(Func<T, TOut> onSuccess, Func<string, TOut> onFailure);

    // Sledeći korak se izvršava samo posle uspeha; neuspeh se prenosi neizmenjen.
    public LabVisibilityResult<TOut> Bind<TOut>(Func<T, LabVisibilityResult<TOut>> next) =>
        Match(next, code => new LabVisibilityResult<TOut>.Failure(code));

    public LabVisibilityResult<TOut> Map<TOut>(Func<T, TOut> map) =>
        Match<LabVisibilityResult<TOut>>(
            value => new LabVisibilityResult<TOut>.Success(map(value)),
            code => new LabVisibilityResult<TOut>.Failure(code));
}

// Isto za operacije bez vrednosti (npr. upis ključa).
public abstract record LabVisibilityResult
{
    private LabVisibilityResult()
    {
    }

    public sealed record Success : LabVisibilityResult
    {
        public override TOut Match<TOut>(Func<TOut> onSuccess, Func<string, TOut> onFailure) =>
            onSuccess();
    }

    public sealed record Failure(string Code) : LabVisibilityResult
    {
        public override TOut Match<TOut>(Func<TOut> onSuccess, Func<string, TOut> onFailure) =>
            onFailure(Code);
    }

    public static LabVisibilityResult Ok { get; } = new Success();

    public bool IsSuccess => this is Success;

    public abstract TOut Match<TOut>(Func<TOut> onSuccess, Func<string, TOut> onFailure);
}

public static class LabVisibilityResults
{
    // Cela lista ili prvi neuspeh, istim redom kao ulaz.
    public static LabVisibilityResult<IReadOnlyList<T>> Collect<T>(IEnumerable<LabVisibilityResult<T>> results)
    {
        var items = new List<T>();
        foreach (var result in results)
        {
            if (result is LabVisibilityResult<T>.Failure failure)
                return new LabVisibilityResult<IReadOnlyList<T>>.Failure(failure.Code);

            if (result is LabVisibilityResult<T>.Success success)
                items.Add(success.Value);
        }

        return new LabVisibilityResult<IReadOnlyList<T>>.Success(items);
    }

    // Odbacuje vrednost: uspeh ostaje uspeh, neuspeh zadržava kod.
    public static LabVisibilityResult WithoutValue<T>(LabVisibilityResult<T> result) =>
        result.Match<LabVisibilityResult>(
            _ => LabVisibilityResult.Ok,
            code => new LabVisibilityResult.Failure(code));
}
