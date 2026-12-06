using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StepScripts.Data;
using StepScripts.Models;

namespace StepScripts.Services;

public sealed partial class SiteRenderer
{
    private static readonly (string Slug, string Name)[] KnownCategories =
    [
        ("blox-fruits", "Blox Fruits"),
        ("arsenal", "Arsenal"),
        ("lumber-tycoon-2", "Lumber Tycoon 2"),
        ("fisch", "Fisch"),
        ("adopt-me", "Adopt Me"),
        ("murder-mystery-2", "Murder Mystery 2"),
        ("doors", "Doors"),
        ("blade-ball", "Blade Ball"),
        ("pet-simulator-99", "Pet Simulator 99"),
        ("brookhaven-rp", "Brookhaven RP"),
        ("tutorials-updates", "Tutorials & Updates"),
        ("roblox-scripts", "Roblox Scripts")
    ];

    public string RenderHomePage(
        SiteSettings settings,
        VideoQueryResult mainFeed,
        List<VideoPost> popularVideos,
        List<CategoryInfo> categories,
        Dictionary<string, List<Advertisement>> adsByPlacement,
        string? searchQuery,
        string? activeCategorySlug,
        string sort,
        string requestBaseUrl)
    {
        var isFiltered = !string.IsNullOrWhiteSpace(searchQuery) ||
                         (!string.IsNullOrWhiteSpace(activeCategorySlug) && activeCategorySlug != "all") ||
                         sort == "popular" ||
                         mainFeed.Page > 1;

        var activeCatName = categories.FirstOrDefault(c => c.Slug == activeCategorySlug)?.Name;
        var pageTitle = !string.IsNullOrWhiteSpace(searchQuery)
            ? $"Search: {searchQuery} — {settings.SiteName}"
            : !string.IsNullOrWhiteSpace(activeCatName)
                ? $"{activeCatName} Videos — {settings.SiteName}"
                : sort == "popular"
                    ? $"Popular Videos — {settings.SiteName}"
                    : settings.SiteName;

        var canonical = $"{requestBaseUrl}/";
        if (!string.IsNullOrWhiteSpace(activeCategorySlug) && activeCategorySlug != "all")
            canonical = $"{requestBaseUrl}/category/{Uri.EscapeDataString(activeCategorySlug)}";
        else if (sort == "popular")
            canonical = $"{requestBaseUrl}/popular";

        var body = new StringBuilder();
        body.Append(RenderHeroBanner(settings, mainFeed.TotalCount));
        body.Append("<main class=\"page-shell\">");

        // Placement 1: Homepage Top Ad & Placement 7: Mobile Ad
        body.Append(RenderAdPlacement(adsByPlacement, AdPlacements.HomepageTop));
        body.Append(RenderAdPlacement(adsByPlacement, AdPlacements.Mobile));

        // Popular Videos Section (shown on main landing view)
        if (!isFiltered && popularVideos.Count > 0)
        {
            body.Append("""
                <section aria-labelledby="popularHeading">
                  <div class="section-header">
                    <h2 id="popularHeading">Popular Videos <span class="section-badge">Trending</span></h2>
                    <a class="btn-secondary" href="/popular">View All Popular →</a>
                  </div>
                  <div class="video-grid video-grid--popular">
                """);
            foreach (var pv in popularVideos.Take(4))
                body.Append(RenderVideoCard(pv));
            body.Append("</div></section>");

            // Placement 4: Between Video Content Sections Ad
            body.Append(RenderAdPlacement(adsByPlacement, AdPlacements.BetweenSections));
        }

        // Category Filter Pills
        if (categories.Count > 0)
        {
            body.Append("<div class=\"category-pills\" aria-label=\"Video Categories\">");
            var allActive = string.IsNullOrWhiteSpace(activeCategorySlug) || activeCategorySlug == "all";
            body.Append($"<a class=\"cat-pill {(allActive ? "active" : "")}\" href=\"/\">All Videos</a>");
            foreach (var cat in categories)
            {
                var isAct = string.Equals(activeCategorySlug, cat.Slug, StringComparison.OrdinalIgnoreCase);
                body.Append($"""
                    <a class="cat-pill {(isAct ? "active" : "")}" href="/category/{E(cat.Slug)}">
                      <img src="{E(cat.IconPath)}" alt="" loading="lazy" />
                      <span>{E(cat.Name)}</span>
                      <span class="count">{cat.VideoCount}</span>
                    </a>
                    """);
            }
            body.Append("</div>");
        }

        // Main Section: Latest Videos (+ Sidebar only if Sidebar Ads are active)
        var homeSidebarAds = RenderAdPlacement(adsByPlacement, AdPlacements.Sidebar);
        var hasHomeSidebar = !string.IsNullOrWhiteSpace(homeSidebarAds);
        body.Append(hasHomeSidebar
            ? "<div class=\"content-with-sidebar\"><div class=\"main-column\">"
            : "<div class=\"main-column main-column--full\">");

        var sectionTitle = !string.IsNullOrWhiteSpace(searchQuery)
            ? $"Search Results for \"{E(searchQuery)}\""
            : !string.IsNullOrWhiteSpace(activeCatName)
                ? $"{E(activeCatName)} Videos"
                : sort == "popular"
                    ? "Popular Videos"
                    : "Latest Uploads";

        body.Append($"""
            <div class="section-header">
              <h2>{sectionTitle} <span class="section-badge">{mainFeed.TotalCount} videos</span></h2>
              <div style="display:flex;gap:8px;">
                <a class="btn-sm" href="/">Latest</a>
                <a class="btn-sm" href="/popular">Popular</a>
              </div>
            </div>
            """);

        if (mainFeed.Videos.Count == 0)
        {
            body.Append("""
                <div class="empty-state">
                  <h3>No videos found yet</h3>
                  <p style="color:var(--text-muted);">Videos from @step003 sync automatically. Try clearing your search filter or check back shortly.</p>
                  <a class="btn-primary" href="/">Reset Filters</a>
                </div>
                """);
        }
        else
        {
            var betweenAds = adsByPlacement.TryGetValue(AdPlacements.HomepageBetweenPosts, out var bList) ? bList : [];
            body.Append("<div id=\"latestVideoGrid\" class=\"video-grid\">");
            for (var i = 0; i < mainFeed.Videos.Count; i++)
            {
                body.Append(RenderVideoCard(mainFeed.Videos[i]));
                var idx1Based = i + 1;
                foreach (var ad in betweenAds)
                {
                    var every = Math.Max(1, ad.InjectEveryN);
                    if (idx1Based % every == 0)
                        body.Append(RenderSingleAdSlot(ad, "ad-container--between-posts"));
                }
            }
            body.Append("</div>");

            body.Append(RenderPagination(mainFeed, searchQuery, activeCategorySlug, sort));
        }

        body.Append("</div>"); // end main-column

        if (hasHomeSidebar)
        {
            body.Append($"<aside class=\"sidebar-column\">{homeSidebarAds}</aside>");
            body.Append("</div>"); // end content-with-sidebar
        }

        // Placement 6: Footer Ad
        body.Append(RenderAdPlacement(adsByPlacement, AdPlacements.Footer));
        body.Append("</main>");

        return WrapPublicLayout(settings, pageTitle, settings.SeoDescription, canonical, settings.ChannelBannerUrl, searchQuery, body.ToString(), requestBaseUrl, adsByPlacement);
    }

    public string RenderVideoDetailPage(
        SiteSettings settings,
        VideoPost video,
        List<VideoPost> relatedVideos,
        List<VideoPost> popularVideos,
        Dictionary<string, List<Advertisement>> adsByPlacement,
        string requestBaseUrl)
    {
        var canonical = $"{requestBaseUrl}/v/{Uri.EscapeDataString(video.Slug)}";
        var seoDesc = TruncateText(Regex.Replace(video.Description, @"\s+", " ").Trim(), 155);
        if (string.IsNullOrWhiteSpace(seoDesc))
            seoDesc = $"Watch {video.Title} on {settings.SiteName} — automatically synced from {settings.ChannelHandle}.";

        var jsonLd = JsonSerializer.Serialize(new
        {
            @context = "https://schema.org",
            @type = "VideoObject",
            name = video.Title,
            description = seoDesc,
            thumbnailUrl = new[] { video.ThumbnailUrl },
            uploadDate = video.PublishedAt.ToString("O"),
            embedUrl = video.EmbedUrl,
            url = canonical,
            interactionStatistic = new
            {
                @type = "InteractionCounter",
                interactionType = new { @type = "WatchAction" },
                userInteractionCount = video.ViewCount + video.LocalViews
            }
        });

        var body = new StringBuilder();
        body.Append("<main class=\"page-shell\">");
        body.Append(RenderAdPlacement(adsByPlacement, AdPlacements.Mobile));

        var detailSidebarAds = RenderAdPlacement(adsByPlacement, AdPlacements.Sidebar);
        var hasDetailSidebar = !string.IsNullOrWhiteSpace(detailSidebarAds);
        body.Append(hasDetailSidebar
            ? "<div class=\"content-with-sidebar\"><div class=\"main-column\">"
            : "<div class=\"main-column main-column--full\">");
        body.Append("<article class=\"video-detail-card\">");

        // Embedded YouTube Player
        body.Append($"""
            <div class="player-wrapper">
              <iframe src="{E(video.EmbedUrl)}?rel=0"
                      title="{E(video.Title)}"
                      allow="accelerometer; autoplay; clipboard-write; encrypted-media; gyroscope; picture-in-picture; web-share"
                      allowfullscreen></iframe>
            </div>
            """);

        var scriptTargetUrl = !string.IsNullOrWhiteSpace(video.PopupUrl)
            ? video.PopupUrl
            : video.VideoUrl;

        // Video Header & Actions
        body.Append($"""
            <div class="detail-header">
              <h1 class="detail-title">{E(video.Title)}</h1>
              <div class="detail-bar">
                <div class="detail-stats">
                  <a class="detail-stat-chip" href="/category/{E(video.CategorySlug)}">{E(video.CategoryName)}</a>
                  <span class="detail-stat-chip">Uploaded {video.PublishedAt.ToString("MMM dd, yyyy", CultureInfo.InvariantCulture)}</span>
                  <span class="detail-stat-chip">{YouTubeSyncService.FormatCompactNumber(video.ViewCount + video.LocalViews)} views</span>
                  {(string.IsNullOrWhiteSpace(video.DurationFormatted) ? "" : $"<span class=\"detail-stat-chip\">{E(video.DurationFormatted)}</span>")}
                </div>
                <div style="display:flex;gap:10px;flex-wrap:wrap;align-items:center;">
                  <span class="script-pointer-arrow" aria-hidden="true">
                    <svg viewBox="0 0 36 24" fill="none" xmlns="http://www.w3.org/2000/svg">
                      <path d="M2 12H31M31 12L21 4M31 12L21 20" stroke="currentColor" stroke-width="4" stroke-linecap="round" stroke-linejoin="round"/>
                    </svg>
                  </span>
                  <a class="btn-primary get-script-btn detail-get-script" data-ad-popup-trigger="true" href="{E(scriptTargetUrl)}" target="_blank" rel="noopener noreferrer"><span class="script-sparkle" aria-hidden="true">✦</span> Get Script ↗</a>
                  <a class="btn-secondary" href="{E(video.VideoUrl)}" target="_blank" rel="noopener noreferrer">YouTube ↗</a>
                  <button type="button" class="btn-secondary" data-copy-url>Share Link</button>
                </div>
              </div>
            </div>
            """);

        // Placement 5: Video Detail Page Advertisement
        body.Append(RenderAdPlacement(adsByPlacement, AdPlacements.VideoDetail));

        // Description
        var formattedDesc = FormatDescriptionWithLinks(video.Description);
        body.Append($"""
            <div class="detail-description">{(string.IsNullOrWhiteSpace(formattedDesc) ? "No description provided on YouTube." : formattedDesc)}</div>
            """);

        // Tags
        if (!string.IsNullOrWhiteSpace(video.Tags))
        {
            body.Append("<div class=\"detail-tags\">");
            foreach (var tag in video.Tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Take(12))
                body.Append($"<a class=\"tag-chip\" href=\"/search?q={Uri.EscapeDataString(tag)}\">#{E(tag)}</a>");
            body.Append("</div>");
        }

        body.Append("</article>");

        // Related Videos
        if (relatedVideos.Count > 0)
        {
            body.Append("""
                <section style="margin-top:28px;">
                  <div class="section-header">
                    <h2>Related Videos</h2>
                  </div>
                  <div class="video-grid">
                """);
            foreach (var rv in relatedVideos)
                body.Append(RenderVideoCard(rv));
            body.Append("</div></section>");
        }

        body.Append("</div>"); // end main-column

        if (hasDetailSidebar)
        {
            body.Append($"<aside class=\"sidebar-column\">{detailSidebarAds}</aside>");
            body.Append("</div>"); // end content-with-sidebar
        }
        body.Append(RenderAdPlacement(adsByPlacement, AdPlacements.Footer));
        body.Append("</main>");
        body.Append($"<script type=\"application/ld+json\">{jsonLd}</script>");

        return WrapPublicLayout(settings, $"{video.Title} — {settings.SiteName}", seoDesc, canonical, video.ThumbnailUrl, null, body.ToString(), requestBaseUrl, adsByPlacement);
    }

    public string RenderInfoPage(SiteSettings settings, SiteStats stats, Dictionary<string, List<Advertisement>> adsByPlacement, string requestBaseUrl)
    {
        var body = new StringBuilder();
        body.Append("<main class=\"page-shell\">");
        body.Append(RenderAdPlacement(adsByPlacement, AdPlacements.Mobile));
        body.Append($"""
            <div class="info-panel">
              <div style="display:flex;align-items:center;gap:16px;margin-bottom:18px;">
                <img src="{E(settings.ChannelLogoUrl)}" alt="{E(settings.SiteName)}" style="width:74px;height:74px;border-radius:18px;object-fit:cover;" />
                <div>
                  <h1 style="margin:0;font-size:28px;">Welcome to {E(settings.SiteName)}</h1>
                  <p style="margin:4px 0 0;color:var(--text-muted);">{E(settings.Tagline)}</p>
                </div>
              </div>
              <p style="color:var(--text-muted);line-height:1.75;">
                {E(settings.SiteName)} is automatically connected to the official YouTube channel <strong>{E(settings.ChannelHandle)}</strong>.
                Every new public upload is automatically fetched with its highest-resolution thumbnail, title, description, upload date, and watch links—no manual posting required.
              </p>
              <div class="stats-grid" style="margin-top:22px;grid-template-columns:repeat(3,minmax(0,1fr));">
                <div class="stat-card">
                  <div class="stat-label">Synced Videos</div>
                  <div class="stat-value">{stats.TotalPublicVideos}</div>
                </div>
                <div class="stat-card">
                  <div class="stat-label">Categories</div>
                  <div class="stat-value">{stats.TotalCategories}</div>
                </div>
                <div class="stat-card">
                  <div class="stat-label">Channel</div>
                  <div class="stat-value" style="font-size:20px;">{E(settings.ChannelHandle)}</div>
                </div>
              </div>
              <div style="display:flex;gap:12px;margin-top:20px;flex-wrap:wrap;">
                <a class="btn-primary" href="/">Browse All Videos</a>
                <a class="btn-secondary" href="https://www.youtube.com/{E(settings.ChannelHandle)}" target="_blank" rel="noopener noreferrer">Visit YouTube Channel ↗</a>
              </div>
            </div>
            """);
        body.Append(RenderAdPlacement(adsByPlacement, AdPlacements.Footer));
        body.Append("</main>");

        return WrapPublicLayout(settings, $"Info — {settings.SiteName}", settings.SeoDescription, $"{requestBaseUrl}/info", settings.ChannelBannerUrl, null, body.ToString(), requestBaseUrl, adsByPlacement);
    }

    public string RenderContactPage(SiteSettings settings, Dictionary<string, List<Advertisement>> adsByPlacement, string requestBaseUrl, bool submitted = false, string? error = null)
    {
        var alertHtml = submitted
            ? "<div class=\"badge badge-success\" style=\"padding:10px 14px;border-radius:12px;margin-bottom:16px;display:block;\">Thank you! Your message has been sent to the StepScripts team.</div>"
            : !string.IsNullOrWhiteSpace(error)
                ? $"<div class=\"badge badge-danger\" style=\"padding:10px 14px;border-radius:12px;margin-bottom:16px;display:block;\">{E(error)}</div>"
                : "";

        var body = new StringBuilder();
        body.Append("<main class=\"page-shell\">");
        body.Append(RenderAdPlacement(adsByPlacement, AdPlacements.Mobile));
        body.Append($"""
            <div class="info-panel">
              <h1 style="margin:0 0 8px;">Contact {E(settings.SiteName)}</h1>
              <p style="margin:0 0 20px;color:var(--text-muted);">Questions, partnership inquiries, or script requests? Send us a message below.</p>
              {alertHtml}
              <form class="form-grid" method="post" action="/contact">
                <div class="admin-grid-2">
                  <div class="form-group">
                    <label for="cName">Your Name</label>
                    <input id="cName" name="name" class="form-control" required maxlength="100" placeholder="Enter your name" />
                  </div>
                  <div class="form-group">
                    <label for="cEmail">Email Address</label>
                    <input id="cEmail" name="email" type="email" class="form-control" required maxlength="160" placeholder="you@example.com" />
                  </div>
                </div>
                <div class="form-group">
                  <label for="cSubject">Subject</label>
                  <input id="cSubject" name="subject" class="form-control" required maxlength="180" placeholder="How can we help?" />
                </div>
                <div class="form-group">
                  <label for="cMsg">Message</label>
                  <textarea id="cMsg" name="message" class="form-control" required maxlength="3000" placeholder="Write your message..."></textarea>
                </div>
                <div>
                  <button type="submit" class="btn-primary">Send Message</button>
                </div>
              </form>
            </div>
            """);
        body.Append(RenderAdPlacement(adsByPlacement, AdPlacements.Footer));
        body.Append("</main>");

        return WrapPublicLayout(settings, $"Contact — {settings.SiteName}", settings.SeoDescription, $"{requestBaseUrl}/contact", settings.ChannelBannerUrl, null, body.ToString(), requestBaseUrl, adsByPlacement);
    }

    public string RenderAdminLoginPage(SiteSettings settings, string? error = null)
    {
        var errHtml = string.IsNullOrWhiteSpace(error)
            ? ""
            : $"<div class=\"badge badge-danger\" style=\"padding:10px 14px;border-radius:12px;margin-bottom:14px;display:block;\">{E(error)}</div>";

        return $"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>Admin Login — {E(settings.SiteName)}</title>
              <link rel="icon" href="/images/channel-logo.png" />
              <link rel="stylesheet" href="/css/styles.css?v=5" />
            </head>
            <body class="dark">
              <div style="min-height:100vh;display:grid;place-items:center;padding:20px;">
                <div class="info-panel" style="width:100%;max-width:440px;">
                  <div style="display:flex;align-items:center;gap:12px;margin-bottom:18px;">
                    <img src="/images/logo.svg" alt="Logo" style="width:48px;height:48px;border-radius:12px;" />
                    <div>
                      <h1 style="margin:0;font-size:22px;">{E(settings.SiteName)} Admin</h1>
                      <p style="margin:2px 0 0;color:var(--text-muted);font-size:13px;">Sign in to manage YouTube sync, ads, and settings</p>
                    </div>
                  </div>
                  {errHtml}
                  <form method="post" action="/admin/login" class="form-grid">
                    <div class="form-group">
                      <label for="username">Username</label>
                      <input id="username" name="username" class="form-control" required autocomplete="username" value="admin" />
                    </div>
                    <div class="form-group">
                      <label for="password">Password</label>
                      <input id="password" name="password" type="password" class="form-control" required autocomplete="current-password" />
                    </div>
                    <button type="submit" class="btn-primary" style="width:100%;">Sign In</button>
                  </form>
                  <div style="margin-top:16px;text-align:center;">
                    <a href="/" style="font-size:13px;color:var(--text-muted);">← Back to {E(settings.SiteName)}</a>
                  </div>
                </div>
              </div>
            </body>
            </html>
            """;
    }

    public string RenderAdminDashboardPage(
        SiteSettings settings,
        SiteStats stats,
        List<SyncLog> syncLogs,
        List<VideoPost> videos,
        List<Advertisement> ads,
        List<ContactMessage> messages,
        string username,
        string csrfToken,
        string requestBaseUrl)
    {
        var callbackUrl = string.IsNullOrWhiteSpace(settings.SiteBaseUrl)
            ? $"{requestBaseUrl}/api/youtube/websub"
            : $"{settings.SiteBaseUrl.TrimEnd('/')}/api/youtube/websub";

        var apiStatusBadge = !string.IsNullOrWhiteSpace(settings.YouTubeApiKey)
            ? "<span class=\"badge badge-success\">YouTube Data API v3 Active</span>"
            : "<span class=\"badge badge-info\">Public Feed Fallback (Add API Key for full history)</span>";

        var sb = new StringBuilder();
        sb.Append($$"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>Admin Dashboard — {{E(settings.SiteName)}}</title>
              <link rel="icon" href="/images/channel-logo.png" />
              <link rel="stylesheet" href="/css/styles.css?v=5" />
            </head>
            <body class="dark">
              <div id="adminDashboard" class="admin-shell" data-csrf="{{E(csrfToken)}}">
                <div class="admin-topbar">
                  <div style="display:flex;align-items:center;gap:12px;">
                    <img src="/images/logo.svg" alt="Logo" style="width:42px;height:42px;border-radius:12px;" />
                    <div>
                      <div style="font-size:18px;font-weight:800;">{{E(settings.SiteName)}} Control Center</div>
                      <div style="font-size:12.5px;color:var(--text-muted);">Signed in as <strong>{{E(username)}}</strong> · Channel <strong>{{E(settings.ChannelHandle)}}</strong> · {{apiStatusBadge}}</div>
                    </div>
                  </div>
                  <div style="display:flex;gap:10px;align-items:center;flex-wrap:wrap;">
                    <button type="button" class="btn-primary" data-sync-trigger data-full="false">Sync Latest Videos</button>
                    <button type="button" class="btn-secondary" data-sync-trigger data-full="true">Full Channel Import</button>
                    <a class="btn-secondary" href="/" target="_blank">View Live Site ↗</a>
                    <form method="post" action="/admin/logout" style="margin:0;">
                      <button type="submit" class="btn-sm danger">Logout</button>
                    </form>
                  </div>
                </div>

                <div class="admin-tabs">
                  <button type="button" class="admin-tab active" data-admin-tab="overview">Overview & Stats</button>
                  <button type="button" class="admin-tab" data-admin-tab="youtube">YouTube & Auto-Sync</button>
                  <button type="button" class="admin-tab" data-admin-tab="videos">Synced Videos ({{stats.TotalPublicVideos}})</button>
                  <button type="button" class="admin-tab" data-admin-tab="ads">Advertisement Management ({{stats.ActiveAds}}/{{stats.TotalAds}})</button>
                  <button type="button" class="admin-tab" data-admin-tab="settings">Website Settings</button>
                  <button type="button" class="admin-tab" data-admin-tab="messages">Messages ({{stats.UnreadMessages}} unread)</button>
                </div>
            """);

        // --- TAB 1: OVERVIEW ---
        sb.Append($"""
            <section class="admin-panel active" data-admin-panel="overview">
              <div class="stats-grid">
                <div class="stat-card">
                  <div class="stat-label">Published Videos</div>
                  <div class="stat-value">{stats.TotalPublicVideos}</div>
                  <div style="font-size:12px;color:var(--text-muted);margin-top:4px;">{stats.TotalHiddenVideos} hidden / non-public</div>
                </div>
                <div class="stat-card">
                  <div class="stat-label">YouTube + Local Views</div>
                  <div class="stat-value">{YouTubeSyncService.FormatCompactNumber(stats.TotalYouTubeViews + stats.TotalLocalViews)}</div>
                  <div style="font-size:12px;color:var(--text-muted);margin-top:4px;">{stats.TotalLocalViews:N0} on-site clicks</div>
                </div>
                <div class="stat-card">
                  <div class="stat-label">Active Advertisements</div>
                  <div class="stat-value">{stats.ActiveAds} <span style="font-size:15px;color:var(--text-dim);">/ {stats.TotalAds}</span></div>
                  <div style="font-size:12px;color:var(--text-muted);margin-top:4px;">Across 7 configurable placements</div>
                </div>
                <div class="stat-card">
                  <div class="stat-label">Auto-Sync Status</div>
                  <div class="stat-value" style="font-size:18px;">{(settings.AutoSyncEnabled ? "Enabled" : "Paused")}</div>
                  <div style="font-size:12px;color:var(--text-muted);margin-top:4px;">Every {settings.SyncIntervalMinutes} min · WebSub: {E(settings.WebSubStatus)}</div>
                </div>
              </div>

              <div class="admin-card">
                <h3 style="margin-top:0;">Recent Synchronization Activity</h3>
                <div class="table-wrap">
                  <table class="admin-table">
                    <thead>
                      <tr><th>Time (UTC)</th><th>Trigger</th><th>Mode</th><th>Status</th><th>Added</th><th>Updated</th><th>Details</th></tr>
                    </thead>
                    <tbody>
            """);
        foreach (var log in syncLogs)
        {
            var badgeCls = log.Status == "success" ? "badge-success" : "badge-danger";
            sb.Append($"""
                <tr>
                  <td>{log.CompletedAt:yyyy-MM-dd HH:mm:ss}</td>
                  <td><span class="badge badge-info">{E(log.TriggerSource)}</span></td>
                  <td>{E(log.SyncMode)}</td>
                  <td><span class="badge {badgeCls}">{E(log.Status)}</span></td>
                  <td>{log.VideosAdded}</td>
                  <td>{log.VideosUpdated}</td>
                  <td>{E(log.Message)}</td>
                </tr>
                """);
        }
        sb.Append("</tbody></table></div></div></section>");

        // --- TAB 2: YOUTUBE & AUTO-SYNC ---
        var apiKeyPlaceholder = settings.ApiKeyFromEnv
            ? "Configured via YOUTUBE_API_KEY environment variable"
            : "Paste your Google YouTube Data API v3 key";

        sb.Append($"""
            <section class="admin-panel" data-admin-panel="youtube">
              <div class="admin-grid-2">
                <div class="admin-card">
                  <h3 style="margin-top:0;">YouTube Channel & API Configuration</h3>
                  <form class="form-grid" data-settings-form>
                    <div class="form-group">
                      <label>YouTube Channel Handle</label>
                      <input name="ChannelHandle" class="form-control" value="{E(settings.ChannelHandle)}" placeholder="@step003" />
                    </div>
                    <div class="form-group">
                      <label>Resolved YouTube Channel ID</label>
                      <input name="ChannelId" class="form-control" value="{E(settings.ChannelId)}" placeholder="UC..." />
                    </div>
                    <div class="form-group">
                      <label>YouTube Data API v3 Key {(settings.ApiKeyFromEnv ? "<span class=\"badge badge-info\">Loaded from ENV</span>" : "")}</label>
                      <input name="YouTubeApiKey" type="password" class="form-control" value="{(settings.ApiKeyFromEnv ? "" : E(settings.YouTubeApiKey))}" placeholder="{E(apiKeyPlaceholder)}" {(settings.ApiKeyFromEnv ? "disabled" : "")} />
                    </div>
                    <div class="admin-grid-2">
                      <div class="form-group">
                        <label>Backup Sync Interval (Minutes)</label>
                        <input name="SyncIntervalMinutes" type="number" min="1" max="1440" class="form-control" value="{settings.SyncIntervalMinutes}" />
                      </div>
                      <div class="form-group" style="justify-content:center;">
                        <label style="display:flex;align-items:center;gap:8px;cursor:pointer;margin-top:18px;">
                          <input name="AutoSyncEnabled" type="checkbox" {(settings.AutoSyncEnabled ? "checked" : "")} />
                          Enable Automatic Sync
                        </label>
                      </div>
                    </div>
                    <button type="submit" class="btn-primary">Save YouTube Settings</button>
                  </form>
                </div>

                <div class="admin-card">
                  <h3 style="margin-top:0;">Instant Push Notifications (YouTube WebSub)</h3>
                  <p style="font-size:13px;color:var(--text-muted);margin-top:0;">
                    When your site is deployed on a public HTTPS domain, YouTube pushes new upload notifications immediately to your WebSub endpoint. Scheduled backup sync also runs automatically every {settings.SyncIntervalMinutes} minutes.
                  </p>
                  <form class="form-grid" data-settings-form>
                    <div class="form-group">
                      <label>Public Site Base URL (HTTPS)</label>
                      <input name="SiteBaseUrl" class="form-control" value="{E(settings.SiteBaseUrl)}" placeholder="https://stepscripts.yourdomain.com" />
                    </div>
                    <div class="form-group">
                      <label>WebSub Callback URL (Auto-configured)</label>
                      <input class="form-control" readonly value="{E(callbackUrl)}" />
                    </div>
                    <div class="admin-grid-2">
                      <div class="form-group">
                        <label>WebSub Verify Token</label>
                        <input name="WebSubVerifyToken" class="form-control" value="{E(settings.WebSubVerifyToken)}" />
                      </div>
                      <div class="form-group">
                        <label>WebSub HMAC Secret</label>
                        <input name="WebSubSecret" class="form-control" value="{E(settings.WebSubSecret)}" />
                      </div>
                    </div>
                    <div style="display:flex;gap:10px;flex-wrap:wrap;align-items:center;">
                      <button type="submit" class="btn-secondary">Save WebSub Config</button>
                      <button type="button" id="websubSubscribeBtn" class="btn-primary">Subscribe / Renew WebSub</button>
                    </div>
                    <div style="font-size:12.5px;color:var(--text-muted);margin-top:4px;">
                      Status: <strong>{E(settings.WebSubStatus)}</strong>
                      {(settings.WebSubLeaseExpiresAt.HasValue ? $" · Lease expires: {settings.WebSubLeaseExpiresAt:yyyy-MM-dd HH:mm} UTC" : "")}
                    </div>
                  </form>
                </div>
              </div>
            </section>
            """);

        // --- TAB 3: SYNCED VIDEOS ---
        sb.Append("""
            <section class="admin-panel" data-admin-panel="videos">
              <div class="admin-card">
                <div style="display:flex;justify-content:space-between;align-items:center;flex-wrap:wrap;gap:12px;margin-bottom:14px;">
                  <div>
                    <h3 style="margin:0;">Automatically Synced YouTube Videos</h3>
                    <p style="margin:4px 0 0;font-size:13px;color:var(--text-muted);">Set a custom <strong>Get Script URL</strong> for any video (separate from your Advertisement pop-up codes in the Ads tab).</p>
                  </div>
                  <input id="adminVideoFilter" type="search" class="form-control" style="max-width:280px;" placeholder="Filter videos by title..." />
                </div>
                <div class="table-wrap">
                  <table class="admin-table" id="adminVideosTable">
                    <thead>
                      <tr><th>Video</th><th>YouTube ID</th><th>Published</th><th>Views</th><th>Category</th><th>Get Script URL (Destination)</th><th>Public</th><th>Featured</th><th>Actions</th></tr>
                    </thead>
                    <tbody>
            """);
        foreach (var v in videos)
        {
            var catOptions = new StringBuilder();
            foreach (var (cSlug, cName) in KnownCategories)
            {
                var sel = string.Equals(v.CategorySlug, cSlug, StringComparison.OrdinalIgnoreCase) ? "selected" : "";
                catOptions.Append($"<option value=\"{E(cSlug)}\" {sel}>{E(cName)}</option>");
            }
            sb.Append($"""
                <tr data-video-title="{E(v.Title.ToLowerInvariant())}">
                  <td>
                    <div style="display:flex;align-items:center;gap:10px;min-width:220px;">
                      <img src="{E(v.ThumbnailUrl)}" alt="" style="width:76px;aspect-ratio:16/9;object-fit:cover;border-radius:8px;flex-shrink:0;" />
                      <div>
                        <a href="/v/{E(v.Slug)}" target="_blank" style="font-weight:700;display:block;max-width:240px;">{E(v.Title)}</a>
                        <span style="font-size:11px;color:var(--text-dim);">Thumb: {E(v.ThumbnailQuality)} · {E(v.DurationFormatted)}</span>
                      </div>
                    </div>
                  </td>
                  <td><a href="{E(v.VideoUrl)}" target="_blank" rel="noopener">{E(v.YouTubeVideoId)} ↗</a></td>
                  <td style="white-space:nowrap;">{v.PublishedAt:yyyy-MM-dd}</td>
                  <td>{v.ViewCount:N0} <span style="color:var(--text-dim);">({v.LocalViews})</span></td>
                  <td><select class="form-control" style="padding:6px 8px;font-size:12px;min-width:130px;" data-video-category>{catOptions}</select></td>
                  <td><input type="url" class="form-control" style="min-width:220px;padding:6px 8px;font-size:12px;" data-video-popup value="{E(v.PopupUrl)}" placeholder="https://... (destination link for Get Script)" /></td>
                  <td><input type="checkbox" data-video-public {(v.IsPublic ? "checked" : "")} /></td>
                  <td><input type="checkbox" data-video-featured {(v.IsFeatured ? "checked" : "")} /></td>
                  <td style="white-space:nowrap;">
                    <button type="button" class="btn-sm" data-save-video="{v.Id}">Save</button>
                    <button type="button" class="btn-sm" data-resync-video="{v.Id}">Re-sync</button>
                  </td>
                </tr>
                """);
        }
        sb.Append("</tbody></table></div></div></section>");

        // --- TAB 4: ADVERTISEMENT MANAGEMENT ---
        var placementOptions = new StringBuilder();
        foreach (var (key, label, _) in AdPlacements.All)
            placementOptions.Append($"<option value=\"{E(key)}\">{E(label)}</option>");

        sb.Append($"""
            <section class="admin-panel" data-admin-panel="ads">
              <div class="admin-grid-2">
                <div class="admin-card">
                  <h3 id="adFormTitle" style="margin-top:0;">Add New Advertisement</h3>
                  <p style="font-size:13px;color:var(--text-muted);margin-top:0;">
                    Paste raw HTML or JavaScript snippets from AdMaven, Google AdSense, PropellerAds, PopAds, or any ad network. Scripts execute live in the chosen placement without modifying site code.
                  </p>
                  <form id="adForm" class="form-grid">
                    <input type="hidden" id="adId" value="" />
                    <div class="admin-grid-2">
                      <div class="form-group">
                        <label for="adName">Advertisement Name</label>
                        <input id="adName" class="form-control" required placeholder="e.g. AdMaven Top Banner" />
                      </div>
                      <div class="form-group">
                        <label for="adNetwork">Ad Network / Provider</label>
                        <input id="adNetwork" class="form-control" value="AdMaven" placeholder="AdMaven, AdSense, Custom..." />
                      </div>
                    </div>
                    <div class="admin-grid-2">
                      <div class="form-group">
                        <label for="adPlacement">Placement Slot</label>
                        <select id="adPlacement" class="form-control">{placementOptions}</select>
                      </div>
                      <div class="form-group">
                        <label for="adDeviceTarget">Device Visibility</label>
                        <select id="adDeviceTarget" class="form-control">
                          <option value="all">All Devices</option>
                          <option value="desktop">Desktop Only</option>
                          <option value="mobile">Mobile Only</option>
                        </select>
                      </div>
                    </div>
                    <div class="admin-grid-2">
                      <div class="form-group">
                        <label for="adSortOrder">Sort Order (lower shows first)</label>
                        <input id="adSortOrder" type="number" class="form-control" value="0" />
                      </div>
                      <div id="injectEveryGroup" class="form-group">
                        <label for="adInjectEveryN">Inject After Every N Videos</label>
                        <input id="adInjectEveryN" type="number" min="1" max="50" class="form-control" value="6" />
                      </div>
                    </div>
                    <div class="form-group">
                      <label for="adHtmlCode">Advertisement HTML / JavaScript Code (or Direct Pop-up URL for Watch Button)</label>
                      <textarea id="adHtmlCode" class="form-control code-editor" required placeholder="<script data-cfasync='false' src='//example.com/ad.js'></script> or https://..."></textarea>
                    </div>
                    <label style="display:flex;align-items:center;gap:8px;cursor:pointer;font-size:13.5px;font-weight:700;">
                      <input id="adIsEnabled" type="checkbox" checked />
                      Advertisement Enabled
                    </label>
                    <div style="display:flex;gap:10px;">
                      <button type="submit" class="btn-primary">Save Advertisement</button>
                      <button type="button" id="adCancelEditBtn" class="btn-secondary" style="display:none;">Cancel Edit</button>
                    </div>
                  </form>
                </div>

                <div class="admin-card">
                  <h3 style="margin-top:0;">Available Advertisement Placements</h3>
                  <div style="display:flex;flex-direction:column;gap:10px;">
            """);
        foreach (var (key, label, desc) in AdPlacements.All)
        {
            var countEnabled = ads.Count(a => a.Placement == key && a.IsEnabled);
            var countTotal = ads.Count(a => a.Placement == key);
            sb.Append($"""
                <div style="padding:11px 14px;border-radius:12px;background:rgba(255,255,255,0.04);border:1px solid var(--border-subtle);display:flex;justify-content:space-between;align-items:center;gap:10px;">
                  <div>
                    <div style="font-weight:800;font-size:13.5px;">{E(label)}</div>
                    <div style="font-size:12px;color:var(--text-muted);">{E(desc)}</div>
                  </div>
                  <span class="badge {(countEnabled > 0 ? "badge-success" : "badge-info")}">{countEnabled} active / {countTotal}</span>
                </div>
                """);
        }
        sb.Append("</div></div></div>"); // end admin-grid-2

        sb.Append("""
            <div class="admin-card">
              <h3 style="margin-top:0;">Configured Advertisements</h3>
              <div class="table-wrap">
                <table class="admin-table">
                  <thead>
                    <tr><th>Name</th><th>Network</th><th>Placement</th><th>Device</th><th>Status</th><th>Snippet Preview</th><th>Actions</th></tr>
                  </thead>
                  <tbody>
            """);
        if (ads.Count == 0)
        {
            sb.Append("<tr><td colspan=\"7\" style=\"text-align:center;color:var(--text-muted);padding:24px;\">No advertisements added yet. Paste your first HTML/JS ad code above.</td></tr>");
        }
        else
        {
            foreach (var ad in ads)
            {
                var adJson = JsonSerializer.Serialize(new
                {
                    id = ad.Id,
                    name = ad.Name,
                    network = ad.Network,
                    placement = ad.Placement,
                    deviceTarget = ad.DeviceTarget,
                    sortOrder = ad.SortOrder,
                    injectEveryN = ad.InjectEveryN,
                    isEnabled = ad.IsEnabled,
                    htmlCode = ad.HtmlCode
                });
                var snippetPreview = TruncateText(Regex.Replace(ad.HtmlCode, @"\s+", " ").Trim(), 64);
                sb.Append($"""
                    <tr>
                      <td><strong>{E(ad.Name)}</strong></td>
                      <td>{E(ad.Network)}</td>
                      <td><span class="badge badge-info">{E(AdPlacements.GetLabel(ad.Placement))}</span></td>
                      <td>{E(ad.DeviceTarget)}</td>
                      <td><span class="badge {(ad.IsEnabled ? "badge-success" : "badge-danger")}">{(ad.IsEnabled ? "Enabled" : "Disabled")}</span></td>
                      <td><code style="font-size:11.5px;color:var(--text-muted);">{E(snippetPreview)}</code></td>
                      <td style="white-space:nowrap;">
                        <button type="button" class="btn-sm" data-toggle-ad="{ad.Id}">{(ad.IsEnabled ? "Disable" : "Enable")}</button>
                        <button type="button" class="btn-sm" data-edit-ad="{E(adJson)}">Edit</button>
                        <button type="button" class="btn-sm danger" data-delete-ad="{ad.Id}">Delete</button>
                      </td>
                    </tr>
                    """);
            }
        }
        sb.Append("</tbody></table></div></div></section>");

        // --- TAB 5: WEBSITE SETTINGS ---
        sb.Append($"""
            <section class="admin-panel" data-admin-panel="settings">
              <div class="admin-grid-2">
                <div class="admin-card">
                  <h3 style="margin-top:0;">General & SEO Settings</h3>
                  <form class="form-grid" data-settings-form>
                    <div class="form-group">
                      <label>Website Name</label>
                      <input name="SiteName" class="form-control" value="{E(settings.SiteName)}" />
                    </div>
                    <div class="form-group">
                      <label>Tagline</label>
                      <input name="Tagline" class="form-control" value="{E(settings.Tagline)}" />
                    </div>
                    <div class="form-group">
                      <label>SEO Meta Description</label>
                      <textarea name="SeoDescription" class="form-control" style="min-height:80px;">{E(settings.SeoDescription)}</textarea>
                    </div>
                    <div class="admin-grid-2">
                      <div class="form-group">
                        <label>Default Theme</label>
                        <select name="DefaultTheme" class="form-control">
                          <option value="dark" {(settings.DefaultTheme == "dark" ? "selected" : "")}>Dark Gaming (#653294 / Obsidian)</option>
                          <option value="color" {(settings.DefaultTheme == "color" ? "selected" : "")}>Aurora Color Gradient</option>
                        </select>
                      </div>
                      <div class="form-group">
                        <label>Videos Per Page</label>
                        <input name="VideosPerPage" type="number" min="4" max="60" class="form-control" value="{settings.VideosPerPage}" />
                      </div>
                    </div>
                    <div class="form-group">
                      <label>Channel / Community Link</label>
                      <input name="DiscordUrl" class="form-control" value="{E(settings.DiscordUrl)}" />
                    </div>
                    <div class="form-group">
                      <label>Global Custom &lt;head&gt; Code (Verification / Analytics / Ad Scripts)</label>
                      <textarea name="HeadCustomCode" class="form-control code-editor">{E(settings.HeadCustomCode)}</textarea>
                    </div>
                    <button type="submit" class="btn-primary">Save Website Settings</button>
                  </form>
                </div>

                <div class="admin-card">
                  <h3 style="margin-top:0;">Anti Ad-Blocker Protection</h3>
                  <p style="font-size:13px;color:var(--text-muted);margin-top:0;">
                    Detect visitors using ad blockers (uBlock, AdBlock, Brave Shields) and ask them to disable it.
                  </p>
                  <form class="form-grid" data-settings-form>
                    <label style="display:flex;align-items:center;gap:8px;cursor:pointer;font-size:13.5px;font-weight:700;">
                      <input name="AntiAdBlockEnabled" type="checkbox" {(settings.AntiAdBlockEnabled ? "checked" : "")} />
                      Enable Anti Ad-Blocker
                    </label>
                    <div class="form-group">
                      <label>Protection Mode</label>
                      <select name="AntiAdBlockMode" class="form-control">
                        <option value="script_gate" {(settings.AntiAdBlockMode == "script_gate" ? "selected" : "")}>Get Script Gate (blocks Get Script until disabled)</option>
                        <option value="hard" {(settings.AntiAdBlockMode == "hard" ? "selected" : "")}>Full Page Wall (blocks site until disabled)</option>
                        <option value="soft" {(settings.AntiAdBlockMode == "soft" ? "selected" : "")}>Dismissible Notice (shows popup once per session)</option>
                      </select>
                    </div>
                    <div class="form-group">
                      <label>Modal Title</label>
                      <input name="AntiAdBlockTitle" class="form-control" value="{E(settings.AntiAdBlockTitle)}" />
                    </div>
                    <div class="form-group">
                      <label>Modal Message</label>
                      <textarea name="AntiAdBlockMessage" class="form-control" style="min-height:80px;">{E(settings.AntiAdBlockMessage)}</textarea>
                    </div>
                    <button type="submit" class="btn-primary">Save Anti Ad-Blocker Settings</button>
                  </form>
                </div>

                <div class="admin-card">
                  <h3 style="margin-top:0;">Admin Security</h3>
                  <p style="font-size:13px;color:var(--text-muted);margin-top:0;">
                    Change your administrator password. Passwords are stored using PBKDF2-SHA256 with per-user salts.
                  </p>
                  <form id="passwordForm" class="form-grid">
                    <div class="form-group">
                      <label for="currentPassword">Current Password</label>
                      <input id="currentPassword" type="password" class="form-control" required />
                    </div>
                    <div class="form-group">
                      <label for="newPassword">New Password (min 8 characters)</label>
                      <input id="newPassword" type="password" class="form-control" minlength="8" required />
                    </div>
                    <button type="submit" class="btn-primary">Update Admin Password</button>
                  </form>
                </div>
              </div>
            </section>
            """);

        // --- TAB 6: MESSAGES ---
        sb.Append("""
            <section class="admin-panel" data-admin-panel="messages">
              <div class="admin-card">
                <h3 style="margin-top:0;">Contact Form Messages</h3>
                <div class="table-wrap">
                  <table class="admin-table">
                    <thead>
                      <tr><th>Date</th><th>From</th><th>Subject</th><th>Message</th><th>Status</th><th>Actions</th></tr>
                    </thead>
                    <tbody>
            """);
        if (messages.Count == 0)
        {
            sb.Append("<tr><td colspan=\"6\" style=\"text-align:center;color:var(--text-muted);padding:24px;\">No messages received yet.</td></tr>");
        }
        else
        {
            foreach (var m in messages)
            {
                sb.Append($"""
                    <tr>
                      <td style="white-space:nowrap;">{m.CreatedAt:yyyy-MM-dd HH:mm}</td>
                      <td><strong>{E(m.Name)}</strong><br><span style="font-size:12px;color:var(--text-muted);">{E(m.Email)}</span></td>
                      <td>{E(m.Subject)}</td>
                      <td style="max-width:340px;">{E(m.Message)}</td>
                      <td><span class="badge {(m.IsRead ? "badge-info" : "badge-success")}">{(m.IsRead ? "Read" : "Unread")}</span></td>
                      <td style="white-space:nowrap;">
                        {(!m.IsRead ? $"<button type=\"button\" class=\"btn-sm\" data-read-msg=\"{m.Id}\">Mark Read</button>" : "")}
                        <button type="button" class="btn-sm danger" data-delete-msg="{m.Id}">Delete</button>
                      </td>
                    </tr>
                    """);
            }
        }
        sb.Append("""
                    </tbody>
                  </table>
                </div>
              </div>
            </section>
            </div>
            <script src="/js/shared.js"></script>
            </body>
            </html>
            """);

        return sb.ToString();
    }

    // --- Shared Public Layout & Components ---

    private static string WrapPublicLayout(
        SiteSettings settings,
        string title,
        string metaDescription,
        string canonicalUrl,
        string ogImage,
        string? searchQuery,
        string mainBody,
        string requestBaseUrl,
        Dictionary<string, List<Advertisement>>? adsByPlacement = null)
    {
        var absOgImage = ogImage.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            ? ogImage
            : $"{requestBaseUrl}{ogImage}";

        var (watchHeadMeta, watchBodyScripts, watchPopupUrls) = ExtractAdHeadAndWatchPayloads(adsByPlacement);
        var watchPopupJson = JsonSerializer.Serialize(watchPopupUrls);

        return $"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8" />
              <meta name="viewport" content="width=device-width, initial-scale=1" />
              <title>{E(title)}</title>
              <meta name="description" content="{E(metaDescription)}" />
              <link rel="canonical" href="{E(canonicalUrl)}" />
              <link rel="icon" href="/images/channel-logo.png" />
              <meta property="og:type" content="website" />
              <meta property="og:site_name" content="{E(settings.SiteName)}" />
              <meta property="og:title" content="{E(title)}" />
              <meta property="og:description" content="{E(metaDescription)}" />
              <meta property="og:url" content="{E(canonicalUrl)}" />
              <meta property="og:image" content="{E(absOgImage)}" />
              <meta name="twitter:card" content="summary_large_image" />
              <meta name="twitter:title" content="{E(title)}" />
              <meta name="twitter:description" content="{E(metaDescription)}" />
              <meta name="twitter:image" content="{E(absOgImage)}" />
              <link rel="stylesheet" href="/css/styles.css?v=8" />
              {watchHeadMeta}
              {settings.HeadCustomCode}
            </head>
            <body class="{E(settings.DefaultTheme)}"
                  data-default-theme="{E(settings.DefaultTheme)}"
                  data-anti-adblock-enabled="{(settings.AntiAdBlockEnabled ? "true" : "false")}"
                  data-anti-adblock-mode="{E(settings.AntiAdBlockMode)}">
              {RenderHeader(settings, searchQuery)}
              {RenderDrawer(settings)}
              {mainBody}
              {RenderFooter(settings)}
              {(settings.AntiAdBlockEnabled ? RenderAntiAdBlockModal(settings) : "")}
              <script>window.__watchButtonPopupUrls = {watchPopupJson};</script>
              {watchBodyScripts}
              {(settings.AntiAdBlockEnabled ? "<script src=\"/js/ads.js?v=6\"></script>" : "")}
              <script src="/js/shared.js?v=6"></script>
            </body>
            </html>
            """;
    }

    private static (string HeadMeta, string BodyScripts, List<string> PopupUrls) ExtractAdHeadAndWatchPayloads(
        Dictionary<string, List<Advertisement>>? adsByPlacement)
    {
        if (adsByPlacement is null || adsByPlacement.Count == 0)
            return ("", "", []);

        var headTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var headSb = new StringBuilder();
        var bodySb = new StringBuilder();
        var popupUrls = new List<string>();

        foreach (var (placement, list) in adsByPlacement)
        {
            foreach (var ad in list)
            {
                var raw = ad.HtmlCode.Trim();
                if (string.IsNullOrWhiteSpace(raw)) continue;

                // Hoist any <meta ...> tags from any enabled ad into <head> (deduplicated)
                var remaining = MetaTagRegex().Replace(raw, m =>
                {
                    if (headTags.Add(m.Value.Trim()))
                        headSb.AppendLine(m.Value.Trim());
                    return "";
                }).Trim();

                if (!string.Equals(placement, AdPlacements.WatchButton, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrWhiteSpace(remaining))
                    continue;

                // Direct URL (e.g. AdMaven Direct Link / Smart Link)
                if (Uri.TryCreate(remaining, UriKind.Absolute, out var directUri) &&
                    (directUri.Scheme == Uri.UriSchemeHttp || directUri.Scheme == Uri.UriSchemeHttps))
                {
                    popupUrls.Add(remaining);
                    continue;
                }

                // Anchor tag with direct href -> extract URL for Watch Video pop-up
                var hrefMatch = AnchorHrefRegex().Match(remaining);
                if (hrefMatch.Success &&
                    !remaining.Contains("<script", StringComparison.OrdinalIgnoreCase) &&
                    Uri.TryCreate(hrefMatch.Groups[1].Value, UriKind.Absolute, out var aUri) &&
                    (aUri.Scheme == Uri.UriSchemeHttp || aUri.Scheme == Uri.UriSchemeHttps))
                {
                    popupUrls.Add(hrefMatch.Groups[1].Value);
                    continue;
                }

                bodySb.AppendLine($"<div class=\"watch-button-ad-hook\" data-ad-id=\"{ad.Id}\" style=\"display:contents;\">{remaining}</div>");
            }
        }

        return (headSb.ToString(), bodySb.ToString(), popupUrls);
    }

    private static string RenderHeader(SiteSettings settings, string? searchQuery)
    {
        var qVal = E(searchQuery ?? "");
        return $"""
            <header class="site-header">
              <div class="navigation">
                <div class="nav-left">
                  <svg data-drawer-toggle xmlns="http://www.w3.org/2000/svg" viewBox="0 0 14.1788 16.20724" class="menu-icon" aria-label="Open menu" role="button" tabindex="0">
                    <path class="cls-el cls-el-1" d="M0,0H5.74049a0,0,0,0,1,0,0V6.31628a.29644.29644,0,0,1-.29644.29644H0a0,0,0,0,1,0,0V0A0,0,0,0,1,0,0Z"/>
                    <path class="cls-el cls-el-2" d="M8.43831,0H14.1788a0,0,0,0,1,0,0V6.61272a0,0,0,0,1,0,0H8.74134a.303.303,0,0,1-.303-.303V0A0,0,0,0,1,8.43831,0Z"/>
                    <path class="cls-el cls-el-3" d="M0,9.59452H5.43617a.30432.30432,0,0,1,.30432.30432v6.3084a0,0,0,0,1,0,0H0a0,0,0,0,1,0,0V9.59452A0,0,0,0,1,0,9.59452Z"/>
                    <path class="cls-el cls-el-4" d="M8.742,9.59452H14.1788a0,0,0,0,1,0,0v6.61272a0,0,0,0,1,0,0H8.43831a0,0,0,0,1,0,0V9.8982A.30367.30367,0,0,1,8.742,9.59452Z"/>
                  </svg>
                  <a class="channel-description" href="/">
                    <img class="logo" src="{E(GetLogoUrl(settings))}" alt="{E(settings.SiteName)}" />
                    <div class="header-meta">
                      <span class="title">{E(settings.SiteName)}</span>
                      <span class="subtitle">{E(settings.ChannelSubscribers)}</span>
                    </div>
                  </a>
                </div>

                <div class="desktop-search">
                  <form class="search-form" action="/search" method="get">
                    <input class="search-input" type="search" name="q" value="{qVal}" placeholder="Search scripts, games, videos..." aria-label="Search videos" />
                    <button type="submit" class="search-submit-btn" aria-label="Search">⌕</button>
                  </form>
                </div>

                <nav class="top-menu" aria-label="Primary Navigation">
                  <button type="button" class="theme-toggle-btn" data-theme-toggle title="Toggle Dark / Aurora Theme" aria-label="Toggle theme">◐</button>
                  <a class="nav-pill" href="/">Videos</a>
                  <a class="nav-pill hide-mobile" href="/popular">Popular</a>
                  <a class="nav-pill" href="https://www.youtube.com/{E(settings.ChannelHandle)}" target="_blank" rel="noopener noreferrer">Subscribe</a>
                  <a class="nav-pill hide-mobile" href="/info">Info</a>
                  <a class="nav-pill hide-mobile" href="/contact">Contact</a>
                  <a class="nav-pill admin-pill" href="/admin">Admin</a>
                </nav>
              </div>
              <div class="mobile-search">
                <form class="search-form" action="/search" method="get">
                  <input class="search-input" type="search" name="q" value="{qVal}" placeholder="Search videos..." aria-label="Search videos mobile" />
                  <button type="submit" class="search-submit-btn" aria-label="Search">⌕</button>
                </form>
              </div>
            </header>
            """;
    }

    private static string RenderDrawer(SiteSettings settings) => $"""
        <div id="drawerBackdrop" class="drawer-backdrop"></div>
        <aside id="sidebarDrawer" class="sidebar-drawer" aria-label="Mobile Navigation">
          <div class="drawer-header">
            <div class="drawer-brand">
              <img src="{E(GetLogoUrl(settings))}" alt="{E(settings.SiteName)}" />
              <span>{E(settings.SiteName)}</span>
            </div>
            <button type="button" class="drawer-close" data-drawer-close aria-label="Close menu">×</button>
          </div>
          <a class="drawer-link" href="/">Latest Videos <span>→</span></a>
          <a class="drawer-link" href="/popular">Popular Videos <span>🔥</span></a>
          <a class="drawer-link" href="https://www.youtube.com/{E(settings.ChannelHandle)}" target="_blank" rel="noopener noreferrer">YouTube {E(settings.ChannelHandle)} <span>↗</span></a>
          <a class="drawer-link" href="/info">About / Info <span>ℹ</span></a>
          <a class="drawer-link" href="/contact">Contact Us <span>✉</span></a>
          <div class="drawer-section-label">Management</div>
          <a class="drawer-link" href="/admin">Admin Dashboard <span>⚙</span></a>
          <button type="button" class="drawer-link" style="border:none;cursor:pointer;text-align:left;width:100%;" data-theme-toggle>Switch Theme <span>◐</span></button>
        </aside>
        """;

    private static string RenderHeroBanner(SiteSettings settings, int totalVideos) => $"""
        <section class="hero-banner" style="background-image:url('{E(settings.ChannelBannerUrl)}');">
          <div class="hero-banner-inner">
            <div class="hero-channel-info">
              <img class="hero-avatar" src="{E(GetLogoUrl(settings))}" alt="{E(settings.ChannelTitle)}" />
              <div class="hero-text">
                <h1>{E(settings.SiteName)} · {E(settings.ChannelHandle)}</h1>
                <p>{E(settings.Tagline)} · <strong>{totalVideos}</strong> public videos synced automatically.</p>
              </div>
            </div>
            <div class="hero-actions">
              <a class="btn-primary" href="https://www.youtube.com/{E(settings.ChannelHandle)}?sub_confirmation=1" target="_blank" rel="noopener noreferrer">Subscribe on YouTube ↗</a>
              <a class="btn-secondary" href="/popular">Popular Scripts</a>
            </div>
          </div>
        </section>
        """;

    private static string RenderVideoCard(VideoPost v)
    {
        var excerpt = TruncateText(Regex.Replace(v.Description, @"\s+", " ").Trim(), 95);
        if (string.IsNullOrWhiteSpace(excerpt)) excerpt = $"Watch {v.Title} from @step003.";
        var durBadge = string.IsNullOrWhiteSpace(v.DurationFormatted)
            ? ""
            : $"<span class=\"video-duration\">{E(v.DurationFormatted)}</span>";

        return $"""
            <article class="video-card">
              <a class="video-thumb-wrap" href="/v/{E(v.Slug)}">
                <img src="{E(v.ThumbnailUrl)}" alt="{E(v.Title)}" loading="lazy" />
                <span class="video-cat-badge">{E(v.CategoryName)}</span>
                {durBadge}
              </a>
              <div class="video-card-actions">
                <a class="watch-btn" data-ad-popup-trigger="true" href="/v/{E(v.Slug)}">Get Script</a>
                <a class="yt-ext-btn" href="{E(v.VideoUrl)}" target="_blank" rel="noopener noreferrer">YouTube ↗</a>
              </div>
              <div class="video-card-body">
                <h3 class="video-title"><a href="/v/{E(v.Slug)}">{E(v.Title)}</a></h3>
                <p class="video-excerpt">{E(excerpt)}</p>
                <div class="video-meta">
                  <span>{v.PublishedAt.ToString("MMM dd, yyyy", CultureInfo.InvariantCulture)}</span>
                  <span>{YouTubeSyncService.FormatCompactNumber(v.ViewCount + v.LocalViews)} views</span>
                </div>
              </div>
            </article>
            """;
    }

    private static string RenderPagination(VideoQueryResult feed, string? searchQuery, string? categorySlug, string sort)
    {
        if (feed.TotalPages <= 1) return string.Empty;

        string BuildPageUrl(int p)
        {
            var basePath = !string.IsNullOrWhiteSpace(categorySlug) && categorySlug != "all"
                ? $"/category/{Uri.EscapeDataString(categorySlug)}"
                : sort == "popular" ? "/popular" : !string.IsNullOrWhiteSpace(searchQuery) ? "/search" : "/";
            var qs = new List<string> { $"page={p}" };
            if (!string.IsNullOrWhiteSpace(searchQuery)) qs.Add($"q={Uri.EscapeDataString(searchQuery)}");
            return $"{basePath}?{string.Join("&", qs)}";
        }

        var sb = new StringBuilder("<div class=\"pagination-bar\">");
        if (feed.Page < feed.TotalPages)
        {
            sb.Append($"""
                <button type="button"
                        id="loadMoreBtn"
                        class="btn-primary"
                        data-next-page="{feed.Page + 1}"
                        data-total-pages="{feed.TotalPages}"
                        data-page-size="{feed.PageSize}"
                        data-sort="{E(sort)}"
                        data-category="{E(categorySlug ?? "")}"
                        data-query="{E(searchQuery ?? "")}">
                  Load More Videos
                </button>
                """);
        }

        sb.Append("<nav class=\"page-numbers\" aria-label=\"Pagination\">");
        if (feed.Page > 1)
            sb.Append($"<a class=\"page-link\" href=\"{BuildPageUrl(feed.Page - 1)}\">‹ Prev</a>");

        var start = Math.Max(1, feed.Page - 2);
        var end = Math.Min(feed.TotalPages, feed.Page + 2);
        for (var p = start; p <= end; p++)
            sb.Append($"<a class=\"page-link {(p == feed.Page ? "active" : "")}\" href=\"{BuildPageUrl(p)}\">{p}</a>");

        if (feed.Page < feed.TotalPages)
            sb.Append($"<a class=\"page-link\" href=\"{BuildPageUrl(feed.Page + 1)}\">Next ›</a>");
        sb.Append("</nav></div>");
        return sb.ToString();
    }

    private static string RenderSidebarChannelBox(SiteSettings settings) => $"""
        <div class="sidebar-widget">
          <div class="widget-title">Official Channel</div>
          <div style="display:flex;align-items:center;gap:12px;margin-bottom:12px;">
            <img src="{E(settings.ChannelLogoUrl)}" alt="{E(settings.ChannelTitle)}" style="width:48px;height:48px;border-radius:12px;object-fit:cover;" />
            <div>
              <div style="font-weight:800;">{E(settings.ChannelTitle)}</div>
              <div style="font-size:12px;color:var(--text-muted);">{E(settings.ChannelHandle)} · {E(settings.ChannelSubscribers)}</div>
            </div>
          </div>
          <a class="btn-primary" style="width:100%;" href="https://www.youtube.com/{E(settings.ChannelHandle)}?sub_confirmation=1" target="_blank" rel="noopener noreferrer">Subscribe on YouTube ↗</a>
        </div>
        """;

    private static string RenderSidebarPopularList(List<VideoPost> popular)
    {
        var sb = new StringBuilder("""
            <div class="sidebar-widget">
              <div class="widget-title">Trending Now <a href="/popular" style="font-size:12px;color:#ff6b7a;">See all</a></div>
              <div class="mini-video-list">
            """);
        foreach (var v in popular)
        {
            sb.Append($"""
                <a class="mini-video-item" href="/v/{E(v.Slug)}">
                  <img src="{E(v.ThumbnailUrl)}" alt="{E(v.Title)}" loading="lazy" />
                  <div>
                    <div class="mini-title">{E(v.Title)}</div>
                    <div class="mini-meta">{YouTubeSyncService.FormatCompactNumber(v.ViewCount + v.LocalViews)} views · {v.PublishedAt:MMM dd}</div>
                  </div>
                </a>
                """);
        }
        sb.Append("</div></div>");
        return sb.ToString();
    }

    private static string RenderAdPlacement(Dictionary<string, List<Advertisement>> adsByPlacement, string placementKey)
    {
        if (!adsByPlacement.TryGetValue(placementKey, out var list) || list.Count == 0)
            return string.Empty;

        var slots = new StringBuilder();
        foreach (var ad in list)
            slots.Append(RenderSingleAdSlot(ad));

        if (slots.Length == 0)
            return string.Empty;

        var extraClass = placementKey == AdPlacements.Mobile ? " ad-device--mobile" : "";
        return $"<div class=\"ad-container{extraClass}\" data-placement=\"{E(placementKey)}\">{slots}</div>";
    }

    private static string RenderSingleAdSlot(Advertisement ad, string extraWrapperClass = "")
    {
        var bodyHtml = MetaTagRegex().Replace(ad.HtmlCode, "").Trim();
        if (string.IsNullOrWhiteSpace(bodyHtml))
            return string.Empty;

        var devClass = $"ad-device--{ad.DeviceTarget}";
        var slotHtml = $"""
            <div class="ad-slot {devClass}" data-ad-id="{ad.Id}">
              <div class="ad-slot-label">Advertisement</div>
              <div class="ad-slot-inner">{bodyHtml}</div>
            </div>
            """;

        return string.IsNullOrWhiteSpace(extraWrapperClass)
            ? slotHtml
            : $"<div class=\"ad-container {extraWrapperClass} {devClass}\">{slotHtml}</div>";
    }

    private static string RenderFooter(SiteSettings settings) => $"""
        <footer class="site-footer">
          <div class="footer-inner">
            <div style="display:flex;align-items:center;gap:10px;">
              <img src="{E(GetLogoUrl(settings))}" alt="{E(settings.SiteName)}" style="width:32px;height:32px;border-radius:50%;object-fit:cover;clip-path:circle(48% at 50% 50%);" />
              <span style="font-weight:800;">{E(settings.SiteName)}</span>
              <span style="color:var(--text-dim);font-size:13px;">© {DateTime.UtcNow.Year} · Auto-synced with {E(settings.ChannelHandle)}</span>
            </div>
            <div class="footer-links">
              <a href="/">Home</a>
              <a href="/popular">Popular</a>
              <a href="/info">Info</a>
              <a href="/contact">Contact</a>
              <a href="https://www.youtube.com/{E(settings.ChannelHandle)}" target="_blank" rel="noopener noreferrer">YouTube</a>
              <a href="/sitemap.xml">Sitemap</a>
              <a href="/admin">Admin</a>
            </div>
          </div>
        </footer>
        """;

    private static string RenderAntiAdBlockModal(SiteSettings settings)
    {
        var closeBtn = settings.AntiAdBlockMode == "hard"
            ? ""
            : "<button type=\"button\" id=\"antiAdBlockClose\" class=\"btn-secondary\">Close</button>";

        return $"""
            <div id="antiAdBlockModal" class="adblock-modal-backdrop" role="dialog" aria-modal="true" aria-labelledby="adblockModalTitle" hidden>
              <div class="adblock-modal">
                <div class="adblock-shield" aria-hidden="true">🛡️</div>
                <h2 id="adblockModalTitle">{E(settings.AntiAdBlockTitle)}</h2>
                <p>{E(settings.AntiAdBlockMessage)}</p>
                <div class="adblock-actions">
                  <button type="button" id="antiAdBlockRefresh" class="btn-primary">I Disabled It — Refresh Page</button>
                  {closeBtn}
                </div>
              </div>
            </div>
            """;
    }

    private static string FormatDescriptionWithLinks(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var encoded = WebUtility.HtmlEncode(text);
        return UrlLinkRegex().Replace(encoded, match =>
        {
            var url = match.Value;
            return $"<a href=\"{url}\" target=\"_blank\" rel=\"noopener noreferrer nofollow\">{url}</a>";
        });
    }

    private static string TruncateText(string text, int maxLen) =>
        text.Length <= maxLen ? text : text[..(maxLen - 1)].TrimEnd() + "…";

    private static string GetLogoUrl(SiteSettings settings) =>
        string.IsNullOrWhiteSpace(settings.ChannelLogoUrl) ||
        settings.ChannelLogoUrl == "/images/logo.svg" ||
        settings.ChannelLogoUrl.Contains("yt3.googleusercontent.com", StringComparison.OrdinalIgnoreCase) ||
        settings.ChannelLogoUrl.Contains("ggpht.com", StringComparison.OrdinalIgnoreCase)
            ? "/images/channel-logo.png"
            : settings.ChannelLogoUrl;

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? string.Empty);

    [GeneratedRegex(@"https?://[^\s<""']+")]
    private static partial Regex UrlLinkRegex();

    [GeneratedRegex(@"<meta\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex MetaTagRegex();

    [GeneratedRegex(@"<a\b[^>]*\bhref\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex AnchorHrefRegex();
}

