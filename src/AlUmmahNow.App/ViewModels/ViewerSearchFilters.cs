using System;
using AlUmmahNow.CoreBridge;

namespace AlUmmahNow.App.ViewModels
{
    public sealed record ViewerSearchFilter(string Key, string[] Options, Func<ViewerSearchQuery, string> Selected,
        Func<ViewerSearchQuery, string, ViewerSearchQuery> Apply);

    public static class ViewerSearchFilters
    {
        public static readonly ViewerSearchFilter[] All =
        {
            new("sort", new[] { "relevance", "date", "popular" }, q => q.Sort ?? "relevance",
                (q, v) => q with { Sort = v == "relevance" ? null : v }),
            new("date", new[] { "any", "hour", "today", "week", "month", "year" }, q => q.Date ?? "any",
                (q, v) => q with { Date = Any(v) }),
            new("language", new[] { "any", "ar", "en", "ur", "fr" }, q => q.Language ?? "any",
                (q, v) => q with { Language = Any(v) }),
            new("duration", new[] { "any", "short", "medium", "long" }, q => q.Duration ?? "any",
                (q, v) => q with { Duration = Any(v), Type = v == "any" ? q.Type : "video" }),
            new("verified", new[] { "any", "only" }, q => q.Verified ? "only" : "any",
                (q, v) => q with { Verified = v == "only" })
        };

        private static string? Any(string value) => value == "any" ? null : value;
    }
}
