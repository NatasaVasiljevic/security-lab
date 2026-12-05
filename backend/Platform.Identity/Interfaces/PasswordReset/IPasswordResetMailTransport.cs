using System.Net;
using System.Net.Mail;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Interfaces.PasswordReset;

public interface IPasswordResetMailTransport
{
    Task<PasswordResetMailDeliveryResult> SendAsync(
        MailMessage message,
        string host,
        int port,
        NetworkCredential credentials,
        CancellationToken cancellationToken = default);
}