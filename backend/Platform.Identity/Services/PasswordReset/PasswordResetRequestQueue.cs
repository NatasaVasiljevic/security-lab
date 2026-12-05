using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Platform.Identity.Interfaces.PasswordReset;
using Platform.Identity.Models.PasswordReset;

namespace Platform.Identity.Services.PasswordReset;

public sealed class PasswordResetRequestQueue(
    TimeProvider timeProvider)
    : IPasswordResetRequestQueue
{
    private const int QueueCapacity = 128;
    private const int MaxEmailLength = 254;
    private const int MaxRequestAgeMinutes = 5;

    private static readonly TimeSpan MaxRequestAge =
        TimeSpan.FromMinutes(MaxRequestAgeMinutes);

    private readonly Channel<PasswordResetQueuedRequest> _channel =
        Channel.CreateBounded<PasswordResetQueuedRequest>(
            new BoundedChannelOptions(QueueCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                AllowSynchronousContinuations = false,
                FullMode = BoundedChannelFullMode.Wait
            });

    public bool TryEnqueue(string normalizedEmail)
    {
        if (normalizedEmail is not
                { Length: > 0 and <= MaxEmailLength } ||
            string.IsNullOrWhiteSpace(normalizedEmail))
        {
            return false;
        }

        PasswordResetQueuedRequest request = new(
            normalizedEmail,
            timeProvider.GetTimestamp());

        return _channel.Writer.TryWrite(request);
    }

    public async IAsyncEnumerable<string> ReadAllAsync(
        [EnumeratorCancellation]
        CancellationToken cancellationToken = default)
    {
        await foreach (PasswordResetQueuedRequest request in
            _channel.Reader.ReadAllAsync(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();

            TimeSpan elapsed = timeProvider.GetElapsedTime(
                request.EnqueuedTimestamp);

            if (elapsed < TimeSpan.Zero ||
                elapsed >= MaxRequestAge)
            {
                continue;
            }

            yield return request.NormalizedEmail;
        }
    }
}
