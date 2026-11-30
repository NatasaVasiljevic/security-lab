using Platform.Identity.Enums.Accounts;
using Platform.Identity.Enums;

namespace Platform.Identity.Models.Accounts;

public sealed record ChangeStatusResult(ChangeStatusOutcome Outcome, AccountStatus? NewStatus = null);
