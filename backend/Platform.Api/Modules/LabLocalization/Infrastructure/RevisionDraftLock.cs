using System.Data.Common;
using Platform.LabLocalization.Infrastructure.Persistence;
using Platform.Laboratories.Domain.Enums;
using Platform.Laboratories.Infrastructure.Persistence;

namespace Platform.Api.Modules.LabLocalization.Infrastructure;

// REV objava zakljucava red revizije sa FOR UPDATE (ReviewService). FOR SHARE ovde ceka tu objavu, a objava ceka
// upis prevoda, pa se stanje "nacrt" proverava tek kada nijedna objava ne moze da ga promeni do kraja transakcije.
public sealed class RevisionDraftLock : IDraftRevisionLock
{
    public async Task<bool> LockIfDraftAsync(
        DbConnection connection, DbTransaction transaction, Guid revisionId, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"""SELECT "Status" FROM {LaboratoriesDbContext.SchemaName}."LabRevisions" WHERE "Id" = @id FOR SHARE""";
        var id = command.CreateParameter();
        id.ParameterName = "id";
        id.Value = revisionId;
        command.Parameters.Add(id);

        var status = await command.ExecuteScalarAsync(ct);
        return status is int value && value == (int)LabRevisionStatus.Draft;
    }
}
