using Platform.Audit.Contracts;

namespace Platform.Identity.Models.Audit;

/// <summary>A prepared delivery; its existence is not proof that a lockout or an Audit row was committed.</summary>
public sealed record AccountLockoutAuditMessage(AuditEventDraft Draft, AuditContext Context);
