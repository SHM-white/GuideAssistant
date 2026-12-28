using System;
using System.Collections.Generic;
using System.Net;
using GuideAssistant.Models;

namespace GuideAssistant.Services;

public enum BookmarkIssueKind { InvalidUrl, DuplicateUrl, EmptyTitle, Uncategorized, InvalidTimestamp }

public sealed record BookmarkAuditIssue(int BookmarkId, BookmarkIssueKind Kind, string Message, string? NormalizedKey = null);

public sealed record BookmarkAuditReport(int TotalCount, int HealthyCount, IReadOnlyList<BookmarkAuditIssue> Issues);

public static class BookmarkAuditService
{
    public static string NormalizeBookmarkKey(string? url)
    {
        var trimmedUrl = url?.Trim() ?? "";
        var uri = GetHttpUri(trimmedUrl);
        if (uri is null)
            return trimmedUrl.ToLowerInvariant();

        if (SiteAdapterRegistry.TryParseVideo(trimmedUrl, out var info))
            return info.TimestampSeconds is double seconds && seconds > 0
                ? $"{info.CanonicalKey}@t={(int)Math.Floor(seconds)}"
                : info.CanonicalKey;

        var path = uri.AbsolutePath.TrimEnd('/');
        return uri.GetLeftPart(UriPartial.Authority) + (path.Length == 0 ? "/" : path) + uri.Query;
    }

    public static BookmarkAuditReport Audit(IEnumerable<Bookmark>? bookmarks)
    {
        if (bookmarks is null)
            return new BookmarkAuditReport(0, 0, Array.Empty<BookmarkAuditIssue>());

        var issues = new List<BookmarkAuditIssue>();
        var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var totalCount = 0;
        var healthyCount = 0;

        foreach (var bookmark in bookmarks)
        {
            if (bookmark is null)
                continue;

            totalCount++;
            var hasIssue = false;

            void AddIssue(BookmarkIssueKind kind, string message, string? normalizedKey = null)
            {
                issues.Add(new BookmarkAuditIssue(bookmark.Id, kind, message, normalizedKey));
                hasIssue = true;
            }

            var uri = GetHttpUri(bookmark.Url?.Trim());
            if (uri is null)
                AddIssue(BookmarkIssueKind.InvalidUrl, "Bookmark URL must be an absolute HTTP or HTTPS URL.");

            if (string.IsNullOrWhiteSpace(bookmark.Title))
                AddIssue(BookmarkIssueKind.EmptyTitle, "Bookmark has no title.");

            if (bookmark.FolderId is null && bookmark.GameId is null)
                AddIssue(BookmarkIssueKind.Uncategorized, "Bookmark has no folder or game.");

            if (uri is not null)
            {
                if (HasInvalidTimestamp(uri))
                    AddIssue(BookmarkIssueKind.InvalidTimestamp, "Bookmark URL has an invalid timestamp.");

                var key = NormalizeBookmarkKey(bookmark.Url);
                if (!seenKeys.Add(key))
                    AddIssue(BookmarkIssueKind.DuplicateUrl, "Bookmark URL duplicates an earlier bookmark.", key);
            }

            if (!hasIssue)
                healthyCount++;
        }

        return new BookmarkAuditReport(totalCount, healthyCount, issues);
    }

    private static Uri? GetHttpUri(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && SiteAdapterUrl.IsHttpUri(uri) ? uri : null;

    private static bool HasInvalidTimestamp(Uri uri)
    {
        var query = uri.GetComponents(UriComponents.Query, UriFormat.UriEscaped);
        foreach (var parameter in query.Split('&'))
        {
            var separator = parameter.IndexOf('=');
            if (separator < 0 || !string.Equals(WebUtility.UrlDecode(parameter[..separator]), "t", StringComparison.OrdinalIgnoreCase))
                continue;

            var value = WebUtility.UrlDecode(parameter[(separator + 1)..]);
            if (value.Length == 0 || SiteAdapterUrl.ParseNumericTimestamp(value) is >= 0)
                continue;

            // Put this value first so the adapter parses it alongside the original video ID.
            var timestampUrl = uri.GetLeftPart(UriPartial.Path) + "?" + parameter + "&" + query;
            if (!SiteAdapterRegistry.TryParseVideo(timestampUrl, out var info)
                || info.Site != VideoSiteKind.YouTube || info.TimestampSeconds is not >= 0)
                return true;
        }

        return false;
    }
}
