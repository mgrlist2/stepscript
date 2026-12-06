using System.Globalization;
using System.Net;
using System.Text;
using StepScripts.Data;
using StepScripts.Models;
using StepScripts.Services;

namespace StepScripts.Endpoints;

public static class PublicEndpoints
{
    public static void MapPublicEndpoints(this WebApplication app)
    {
        app.MapGet("/", (HttpContext ctx, Database db, SiteRenderer renderer, int page = 1) =>
            RenderFeedAsync(ctx, db, renderer, search: null, category: null, sort: "latest", page: page));

        app.MapGet("/popular", (HttpContext ctx, Database db, SiteRenderer renderer, int page = 1) =>
            RenderFeedAsync(ctx, db, renderer, search: null, category: null, sort: "popular", page: page));

        app.MapGet("/category/{slug}", (HttpContext ctx, Database db, SiteRenderer renderer, string slug, int page = 1) =>
            RenderFeedAsync(ctx, db, renderer, search: null, category: slug, sort: "latest", page: page));

        app.MapGet("/search", (HttpContext ctx, Database db, SiteRenderer renderer, string? q = null, int page = 1) =>
            RenderFeedAsync(ctx, db, renderer, search: q, category: null, sort: "latest", page: page));

        app.MapGet("/v/{slugOrId}", async (HttpContext ctx, Database db, SiteRenderer renderer, string slugOrId, CancellationToken ct) =>
        {
            var video = await db.GetVideoBySlugOrIdAsync(slugOrId, includeHidden: false, ct);
            if (video is null)
            {
                ctx.Response.StatusCode = 404;
                return Results.Content("<h1>404 — Video not found</h1><p><a href=\"/\">Return to StepScripts</a></p>", "text/html");
            }

            if (!string.Equals(video.Slug, slugOrId, StringComparison.Ordinal))
                return Results.Redirect($"/v/{Uri.EscapeDataString(video.Slug)}", permanent: true);

            await db.IncrementLocalViewsAsync(video.Id, ct);
            video.LocalViews += 1;

            var settings = await db.GetSettingsAsync(ct);
            var related = await db.GetRelatedVideosAsync(video, 6, ct);
            var popular = (await db.QueryVideosAsync(sort: "popular", page: 1, pageSize: 5, ct: ct)).Videos;
            var ads = await db.GetEnabledAdsByPlacementAsync(ct);
            var html = renderer.RenderVideoDetailPage(settings, video, related, popular, ads, GetRequestBaseUrl(ctx));
            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapGet("/info", async (HttpContext ctx, Database db, SiteRenderer renderer, CancellationToken ct) =>
        {
            var settings = await db.GetSettingsAsync(ct);
            var stats = await db.GetSiteStatsAsync(ct);
            var ads = await db.GetEnabledAdsByPlacementAsync(ct);
            var html = renderer.RenderInfoPage(settings, stats, ads, GetRequestBaseUrl(ctx));
            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapGet("/contact", async (HttpContext ctx, Database db, SiteRenderer renderer, CancellationToken ct) =>
        {
            var settings = await db.GetSettingsAsync(ct);
            var ads = await db.GetEnabledAdsByPlacementAsync(ct);
            var html = renderer.RenderContactPage(settings, ads, GetRequestBaseUrl(ctx));
            return Results.Content(html, "text/html; charset=utf-8");
        });

        app.MapPost("/contact", async (HttpContext ctx, Database db, SiteRenderer renderer, CancellationToken ct) =>
        {
            var form = await ctx.Request.ReadFormAsync(ct);
            var name = form["name"].ToString().Trim();
            var email = form["email"].ToString().Trim();
            var subject = form["subject"].ToString().Trim();
            var message = form["message"].ToString().Trim();

            var settings = await db.GetSettingsAsync(ct);
            var ads = await db.GetEnabledAdsByPlacementAsync(ct);

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(email) ||
                string.IsNullOrWhiteSpace(subject) || string.IsNullOrWhiteSpace(message))
            {
                ctx.Response.StatusCode = 400;
                return Results.Content(
                    renderer.RenderContactPage(settings, ads, GetRequestBaseUrl(ctx), submitted: false, error: "Please fill in all fields."),
                    "text/html; charset=utf-8");
            }

            await db.AddContactMessageAsync(new ContactMessage
            {
                Name = name[..Math.Min(100, name.Length)],
                Email = email[..Math.Min(160, email.Length)],
                Subject = subject[..Math.Min(180, subject.Length)],
                Message = message[..Math.Min(3000, message.Length)]
            }, ct);

            return Results.Content(
                renderer.RenderContactPage(settings, ads, GetRequestBaseUrl(ctx), submitted: true),
                "text/html; charset=utf-8");
        });

        // --- Public JSON APIs ---

        app.MapGet("/api/videos", async (
            Database db,
            string? q = null,
            string? category = null,
            string sort = "latest",
            int page = 1,
            int pageSize = 12,
            CancellationToken ct = default) =>
        {
            var result = await db.QueryVideosAsync(q, category, sort, page, pageSize, includeHidden: false, ct);
            return Results.Ok(new
            {
                result.TotalCount,
                result.Page,
                result.PageSize,
                result.TotalPages,
                videos = result.Videos.Select(v => new
                {
                    v.Id,
                    v.YouTubeVideoId,
                    v.Slug,
                    v.Title,
                    excerpt = v.Description.Length > 100 ? v.Description[..97].TrimEnd() + "..." : v.Description,
                    v.ThumbnailUrl,
                    v.VideoUrl,
                    v.EmbedUrl,
                    v.DurationFormatted,
                    v.CategorySlug,
                    v.CategoryName,
                    v.PopupUrl,
                    v.ViewCount,
                    v.LocalViews,
                    publishedAt = v.PublishedAt.ToString("O"),
                    publishedFormatted = v.PublishedAt.ToString("MMM dd, yyyy", CultureInfo.InvariantCulture),
                    viewsFormatted = YouTubeSyncService.FormatCompactNumber(v.ViewCount + v.LocalViews)
                })
            });
        });

        app.MapGet("/api/ads/placement/{placement}", async (Database db, string placement, CancellationToken ct) =>
        {
            if (!AdPlacements.IsValid(placement))
                return Results.BadRequest(new { error = "Unknown placement" });
            var ads = await db.GetEnabledAdsByPlacementAsync(ct);
            var list = ads.TryGetValue(placement, out var found) ? found : [];
            return Results.Ok(list.Select(a => new
            {
                a.Id,
                a.Name,
                a.Placement,
                a.DeviceTarget,
                a.InjectEveryN,
                a.HtmlCode
            }));
        });

        // --- YouTube WebSub (PubSubHubbub) Push Notification Webhook ---

        app.MapGet("/api/youtube/websub", async (HttpContext ctx, Database db, CancellationToken ct) =>
        {
            var mode = ctx.Request.Query["hub.mode"].ToString();
            var challenge = ctx.Request.Query["hub.challenge"].ToString();
            var verifyToken = ctx.Request.Query["hub.verify_token"].ToString();
            var leaseSecondsStr = ctx.Request.Query["hub.lease_seconds"].ToString();

            var settings = await db.GetSettingsAsync(ct);
            if (!string.IsNullOrWhiteSpace(settings.WebSubVerifyToken) &&
                !string.IsNullOrWhiteSpace(verifyToken) &&
                !string.Equals(verifyToken, settings.WebSubVerifyToken, StringComparison.Ordinal))
            {
                return Results.StatusCode(403);
            }

            if (string.IsNullOrWhiteSpace(challenge))
                return Results.BadRequest("Missing hub.challenge");

            var updates = new Dictionary<string, string>
            {
                ["WebSubStatus"] = mode == "unsubscribe" ? "Unsubscribed" : "Active (Verified)"
            };
            if (int.TryParse(leaseSecondsStr, out var leaseSeconds) && leaseSeconds > 0)
                updates["WebSubLeaseExpiresAt"] = DateTime.UtcNow.AddSeconds(leaseSeconds).ToString("O");
            await db.SaveSettingsDictAsync(updates, ct);

            return Results.Text(challenge, "text/plain");
        });

        app.MapPost("/api/youtube/websub", async (HttpContext ctx, YouTubeSyncService syncService, CancellationToken ct) =>
        {
            using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
            var xmlBody = await reader.ReadToEndAsync(ct);
            if (string.IsNullOrWhiteSpace(xmlBody))
                return Results.BadRequest();

            var sig = ctx.Request.Headers["X-Hub-Signature"].FirstOrDefault();
            var (accepted, msg) = await syncService.HandleWebSubNotificationAsync(xmlBody, sig, ct);
            return accepted ? Results.Ok(new { status = "ok", message = msg }) : Results.StatusCode(403);
        });

        // --- SEO Sitemap, Robots & Health ---

        app.MapGet("/sitemap.xml", async (HttpContext ctx, Database db, CancellationToken ct) =>
        {
            var baseUrl = GetRequestBaseUrl(ctx);
            var slugs = await db.GetAllPublicSlugsAsync(ct);
            var sb = new StringBuilder();
            sb.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            sb.AppendLine("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">");
            foreach (var staticPath in new[] { "/", "/popular", "/info", "/contact" })
                sb.AppendLine($"  <url><loc>{WebUtility.HtmlEncode(baseUrl + staticPath)}</loc><changefreq>daily</changefreq></url>");
            foreach (var slug in slugs)
                sb.AppendLine($"  <url><loc>{WebUtility.HtmlEncode($"{baseUrl}/v/{slug}")}</loc><changefreq>weekly</changefreq></url>");
            sb.AppendLine("</urlset>");
            return Results.Text(sb.ToString(), "application/xml; charset=utf-8");
        });

        app.MapGet("/robots.txt", (HttpContext ctx) =>
        {
            var baseUrl = GetRequestBaseUrl(ctx);
            var text = $"""
                User-agent: *
                Allow: /
                Disallow: /admin
                Disallow: /api/admin
                Sitemap: {baseUrl}/sitemap.xml
                """;
            return Results.Text(text, "text/plain");
        });

        app.MapGet("/api/health", async (Database db, CancellationToken ct) =>
        {
            var stats = await db.GetSiteStatsAsync(ct);
            return Results.Ok(new
            {
                status = "healthy",
                publicVideos = stats.TotalPublicVideos,
                activeAds = stats.ActiveAds,
                lastSync = stats.LastSync?.CompletedAt
            });
        });
    }

    private static async Task<IResult> RenderFeedAsync(
        HttpContext ctx,
        Database db,
        SiteRenderer renderer,
        string? search,
        string? category,
        string sort,
        int page)
    {
        var ct = ctx.RequestAborted;
        var settings = await db.GetSettingsAsync(ct);
        var mainFeed = await db.QueryVideosAsync(search, category, sort, page, settings.VideosPerPage, includeHidden: false, ct);
        var popular = (await db.QueryVideosAsync(sort: "popular", page: 1, pageSize: 5, includeHidden: false, ct: ct)).Videos;
        var categories = await db.GetCategoriesAsync(ct);
        var ads = await db.GetEnabledAdsByPlacementAsync(ct);

        var html = renderer.RenderHomePage(
            settings,
            mainFeed,
            popular,
            categories,
            ads,
            search,
            category,
            sort,
            GetRequestBaseUrl(ctx));

        return Results.Content(html, "text/html; charset=utf-8");
    }

    public static string GetRequestBaseUrl(HttpContext ctx) =>
        $"{ctx.Request.Scheme}://{ctx.Request.Host}";
}
