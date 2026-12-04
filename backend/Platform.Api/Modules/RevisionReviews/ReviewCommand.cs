using System.Globalization;
using Platform.Laboratories.Domain.Rules;

namespace Platform.Api.Modules.RevisionReviews;

public sealed record ReviewBody(string? RowVersion, string? ContentHash, string? Comment);

public sealed record ReviewCommand(string Action, long Version, string Hash, string Key, string? Comment)
{
    public static ReviewCommand? Parse(string action, ReviewBody? body, string key)
    {
        if (action is not ("submit" or "approve" or "return") || body is null
            || !long.TryParse(body.RowVersion, NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            || version < 1 || !RevisionContentHash.IsValid(body.ContentHash!)
            || key.Length is < 1 or > 128 || key.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_')))
            return null;

        // Return needs a reason, approve may carry an optional one, submit never has one.
        var comment = body.Comment?.Trim();
        if (string.IsNullOrEmpty(comment))
            comment = null;
        var invalid = action switch
        {
            "return" => comment is null || comment.Length > 1000,
            "approve" => comment is { Length: > 1000 },
            _ => body.Comment is not null
        };
        if (invalid)
            return null;

        return new ReviewCommand(action, version, body.ContentHash!, key, comment);
    }
}
