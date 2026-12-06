using StepScripts.Data;
using StepScripts.Models;
using StepScripts.Services;

namespace StepScripts.Endpoints;

public static class AdminEndpoints
{
    private static readonly HashSet<string> AllowedSettingKeys = new(StringComparer.Ordinal)
    {
        "SiteName", "Tagline", "SeoDescription", "ChannelHandle", "ChannelId",
        "ChannelTitle", "ChannelSubscribers", "ChannelLogoUrl", "ChannelBannerUrl",
        "DiscordUrl", "DefaultTheme", "VideosPerPage", "AutoSyncEnabled",
        "SyncIntervalMinutes", "YouTubeApiKey", "SiteBaseUrl",
        "WebSubVerifyToken", "WebSubSecret", "HeadCustomCode",
        "AntiAdBlockEnabled", "AntiAdBlockMode", "AntiAdBlockTitle", "AntiAdBlockMessage"
    };

    public static void MapAdminEndpoints(this WebApplication app)
    {
        app.MapGet("/admin/login", async (HttpContext ctx, Database db, AuthService auth, SiteRenderer renderer, CancellationToken ct) =>
        {
            var (isAuth, _, _) = await auth.ValidateRequestAsync(ctx, ct);
            if (isAuth) return Results.Redirect("/admin");

            var settings = await db.GetSettingsAsync(ct);
            return Results.Content(renderer.RenderAdminLoginPage(settings), "text/html; charset=utf-8");
        });

        app.MapPost("/admin/login", async (HttpContext ctx, Database db, AuthService auth, SiteRenderer renderer, CancellationToken ct) =>
        {
            var ip = ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var settings = await db.GetSettingsAsync(ct);

            if (auth.IsRateLimited(ip))
            {
                ctx.Response.StatusCode = 429;
                return Results.Content(renderer.RenderAdminLoginPage(settings, "Too many failed login attempts. Try again in 10 minutes."), "text/html; charset=utf-8");
            }

            var form = await ctx.Request.ReadFormAsync(ct);
            var username = form["username"].ToString().Trim();
            var password = form["password"].ToString();

            var user = await db.GetAdminUserAsync(username, ct);
            if (user is null || !auth.VerifyPassword(password, user.PasswordHash))
            {
                auth.RecordLoginFailure(ip);
                ctx.Response.StatusCode = 401;
                return Results.Content(renderer.RenderAdminLoginPage(settings, "Invalid username or password."), "text/html; charset=utf-8");
            }

            auth.ClearLoginFailures(ip);
            await db.UpdateAdminLastLoginAsync(user.Id, ct);
            var (cookieVal, _) = await auth.CreateSessionAsync(user.Username, ct);
            auth.SetAuthCookie(ctx, cookieVal);
            return Results.Redirect("/admin");
        });

        app.MapPost("/admin/logout", (HttpContext ctx, AuthService auth) =>
        {
            auth.ClearAuthCookie(ctx);
            return Results.Redirect("/admin/login");
        });

        app.MapGet("/admin", async (HttpContext ctx, Database db, AuthService auth, SiteRenderer renderer, CancellationToken ct) =>
        {
            var (isAuth, username, csrf) = await auth.ValidateRequestAsync(ctx, ct);
            if (!isAuth) return Results.Redirect("/admin/login");

            var settings = await db.GetSettingsAsync(ct);
            var stats = await db.GetSiteStatsAsync(ct);
            var logs = await db.GetRecentSyncLogsAsync(20, ct);
            var videos = (await db.QueryVideosAsync(page: 1, pageSize: 1000, includeHidden: true, ct: ct)).Videos;
            var ads = await db.GetAllAdsAsync(ct);
            var messages = await db.GetContactMessagesAsync(50, ct);

            var html = renderer.RenderAdminDashboardPage(
                settings, stats, logs, videos, ads, messages, username, csrf, PublicEndpoints.GetRequestBaseUrl(ctx));
            return Results.Content(html, "text/html; charset=utf-8");
        });

        // --- Admin JSON APIs ---

        app.MapPost("/api/admin/sync", async (HttpContext ctx, AuthService auth, YouTubeSyncService sync, bool full = false, CancellationToken ct = default) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: true, ct);
            if (err is not null) return err;

            var log = await sync.SyncChannelAsync("manual", fullImport: full, ct);
            return log.Status == "success"
                ? Results.Ok(log)
                : Results.BadRequest(new { error = log.Message, log });
        });

        app.MapPost("/api/admin/websub/subscribe", async (HttpContext ctx, AuthService auth, YouTubeSyncService sync, CancellationToken ct) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: true, ct);
            if (err is not null) return err;

            var (ok, msg) = await sync.SubscribeWebSubAsync(ct);
            return ok ? Results.Ok(new { message = msg }) : Results.BadRequest(new { error = msg });
        });

        app.MapGet("/api/admin/ads", async (HttpContext ctx, AuthService auth, Database db, CancellationToken ct) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: false, ct);
            if (err is not null) return err;
            return Results.Ok(await db.GetAllAdsAsync(ct));
        });

        app.MapPost("/api/admin/ads", async (HttpContext ctx, AuthService auth, Database db, AdRequest req, CancellationToken ct) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: true, ct);
            if (err is not null) return err;

            if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.HtmlCode) || !AdPlacements.IsValid(req.Placement))
                return Results.BadRequest(new { error = "Valid ad name, placement, and HTML/JS code are required." });

            var id = await db.CreateAdAsync(new Advertisement
            {
                Name = req.Name.Trim(),
                Network = string.IsNullOrWhiteSpace(req.Network) ? "Custom" : req.Network.Trim(),
                Placement = req.Placement,
                HtmlCode = req.HtmlCode,
                IsEnabled = req.IsEnabled,
                SortOrder = req.SortOrder,
                DeviceTarget = NormalizeDevice(req.DeviceTarget),
                InjectEveryN = Math.Clamp(req.InjectEveryN, 1, 50)
            }, ct);

            return Results.Ok(new { id, message = "Advertisement created." });
        });

        app.MapPut("/api/admin/ads/{id:long}", async (HttpContext ctx, AuthService auth, Database db, long id, AdRequest req, CancellationToken ct) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: true, ct);
            if (err is not null) return err;

            var existing = await db.GetAdByIdAsync(id, ct);
            if (existing is null) return Results.NotFound(new { error = "Advertisement not found." });

            if (string.IsNullOrWhiteSpace(req.Name) || string.IsNullOrWhiteSpace(req.HtmlCode) || !AdPlacements.IsValid(req.Placement))
                return Results.BadRequest(new { error = "Valid ad name, placement, and HTML/JS code are required." });

            existing.Name = req.Name.Trim();
            existing.Network = string.IsNullOrWhiteSpace(req.Network) ? "Custom" : req.Network.Trim();
            existing.Placement = req.Placement;
            existing.HtmlCode = req.HtmlCode;
            existing.IsEnabled = req.IsEnabled;
            existing.SortOrder = req.SortOrder;
            existing.DeviceTarget = NormalizeDevice(req.DeviceTarget);
            existing.InjectEveryN = Math.Clamp(req.InjectEveryN, 1, 50);

            await db.UpdateAdAsync(existing, ct);
            return Results.Ok(new { message = "Advertisement updated." });
        });

        app.MapPost("/api/admin/ads/{id:long}/toggle", async (HttpContext ctx, AuthService auth, Database db, long id, CancellationToken ct) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: true, ct);
            if (err is not null) return err;

            var enabled = await db.ToggleAdAsync(id, ct);
            return enabled is null
                ? Results.NotFound(new { error = "Advertisement not found." })
                : Results.Ok(new { id, isEnabled = enabled.Value });
        });

        app.MapDelete("/api/admin/ads/{id:long}", async (HttpContext ctx, AuthService auth, Database db, long id, CancellationToken ct) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: true, ct);
            if (err is not null) return err;

            await db.DeleteAdAsync(id, ct);
            return Results.Ok(new { message = "Advertisement deleted." });
        });

        app.MapPut("/api/admin/videos/{id:long}", async (HttpContext ctx, AuthService auth, Database db, long id, VideoUpdateRequest req, CancellationToken ct) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: true, ct);
            if (err is not null) return err;

            var popupUrl = (req.PopupUrl ?? "").Trim();
            if (!string.IsNullOrEmpty(popupUrl) &&
                (!Uri.TryCreate(popupUrl, UriKind.Absolute, out var pUri) ||
                 (pUri.Scheme != Uri.UriSchemeHttp && pUri.Scheme != Uri.UriSchemeHttps)))
            {
                return Results.BadRequest(new { error = "Pop-up URL must start with http:// or https:// (or leave blank)." });
            }

            await db.UpdateVideoAdminAsync(id, req.CategorySlug, req.CategoryName, req.IsPublic, req.IsFeatured, popupUrl, ct);
            return Results.Ok(new { message = "Video updated." });
        });

        app.MapPost("/api/admin/videos/{id:long}/resync", async (HttpContext ctx, AuthService auth, Database db, YouTubeSyncService sync, long id, CancellationToken ct) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: true, ct);
            if (err is not null) return err;

            var v = await db.GetVideoByNumericIdAsync(id, ct);
            if (v is null) return Results.NotFound(new { error = "Video not found." });

            var log = await sync.SyncSingleVideoAsync(v.YouTubeVideoId, "manual", ct);
            return log.Status == "success"
                ? Results.Ok(log)
                : Results.BadRequest(new { error = log.Message });
        });

        app.MapPut("/api/admin/settings", async (HttpContext ctx, AuthService auth, Database db, Dictionary<string, string> updates, CancellationToken ct) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: true, ct);
            if (err is not null) return err;

            var current = await db.GetSettingsAsync(ct);
            var filtered = new Dictionary<string, string>();
            foreach (var kv in updates)
            {
                if (!AllowedSettingKeys.Contains(kv.Key)) continue;
                if (kv.Key == "YouTubeApiKey" && current.ApiKeyFromEnv) continue;
                filtered[kv.Key] = kv.Value ?? "";
            }

            if ((filtered.TryGetValue("ChannelHandle", out var nh) && !string.Equals(nh, current.ChannelHandle, StringComparison.OrdinalIgnoreCase)) ||
                (filtered.TryGetValue("ChannelId", out var ncid) && !string.Equals(ncid, current.ChannelId, StringComparison.OrdinalIgnoreCase)))
            {
                filtered["LastFullImportChannelId"] = "";
            }

            await db.SaveSettingsDictAsync(filtered, ct);
            return Results.Ok(new { message = "Settings saved." });
        });

        app.MapPost("/api/admin/password", async (HttpContext ctx, AuthService auth, Database db, PasswordChangeRequest req, CancellationToken ct) =>
        {
            var (isAuth, username, csrf) = await auth.ValidateRequestAsync(ctx, ct);
            if (!isAuth) return Results.Unauthorized();
            if (!CheckCsrf(ctx, csrf)) return Results.StatusCode(403);

            if (string.IsNullOrWhiteSpace(req.NewPassword) || req.NewPassword.Length < 8)
                return Results.BadRequest(new { error = "New password must be at least 8 characters." });

            var user = await db.GetAdminUserAsync(username, ct);
            if (user is null || !auth.VerifyPassword(req.CurrentPassword, user.PasswordHash))
                return Results.BadRequest(new { error = "Current password is incorrect." });

            await db.UpdateAdminPasswordAsync(username, auth.HashPassword(req.NewPassword), ct);
            return Results.Ok(new { message = "Password updated." });
        });

        app.MapPost("/api/admin/messages/{id:long}/read", async (HttpContext ctx, AuthService auth, Database db, long id, CancellationToken ct) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: true, ct);
            if (err is not null) return err;

            await db.MarkMessageReadAsync(id, ct);
            return Results.Ok(new { message = "Marked as read." });
        });

        app.MapDelete("/api/admin/messages/{id:long}", async (HttpContext ctx, AuthService auth, Database db, long id, CancellationToken ct) =>
        {
            var err = await RequireAdminApiAsync(ctx, auth, requireCsrf: true, ct);
            if (err is not null) return err;

            await db.DeleteContactMessageAsync(id, ct);
            return Results.Ok(new { message = "Message deleted." });
        });
    }

    private static async Task<IResult?> RequireAdminApiAsync(HttpContext ctx, AuthService auth, bool requireCsrf, CancellationToken ct)
    {
        var (isAuth, _, csrf) = await auth.ValidateRequestAsync(ctx, ct);
        if (!isAuth) return Results.Unauthorized();
        if (requireCsrf && !CheckCsrf(ctx, csrf))
            return Results.Json(new { error = "Invalid CSRF token." }, statusCode: 403);
        return null;
    }

    private static bool CheckCsrf(HttpContext ctx, string expectedCsrf)
    {
        var header = ctx.Request.Headers["X-CSRF-Token"].FirstOrDefault();
        return !string.IsNullOrWhiteSpace(header) && string.Equals(header, expectedCsrf, StringComparison.Ordinal);
    }

    private static string NormalizeDevice(string? d) => d switch
    {
        "desktop" => "desktop",
        "mobile" => "mobile",
        _ => "all"
    };

    public sealed record AdRequest(
        string Name,
        string Network,
        string Placement,
        string HtmlCode,
        bool IsEnabled = true,
        int SortOrder = 0,
        string DeviceTarget = "all",
        int InjectEveryN = 6);

    public sealed record VideoUpdateRequest(
        string CategorySlug,
        string CategoryName,
        bool IsPublic,
        bool IsFeatured,
        string? PopupUrl = null);

    public sealed record PasswordChangeRequest(
        string CurrentPassword,
        string NewPassword);
}

