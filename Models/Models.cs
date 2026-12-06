namespace StepScripts.Models;

public static class AdPlacements
{
    public const string HomepageTop = "homepage_top";
    public const string HomepageBetweenPosts = "homepage_between_posts";
    public const string Sidebar = "sidebar";
    public const string BetweenSections = "between_sections";
    public const string VideoDetail = "video_detail";
    public const string Footer = "footer";
    public const string Mobile = "mobile";
    public const string WatchButton = "watch_button";

    public static readonly IReadOnlyList<(string Key, string Label, string Description)> All =
    [
        (HomepageTop, "Homepage Top", "Banner displayed above the main homepage video sections."),
        (HomepageBetweenPosts, "Homepage Between Video Posts", "Injected between video cards inside the homepage and feed grids."),
        (Sidebar, "Sidebar", "Displayed in the desktop right sidebar on home and video detail pages."),
        (BetweenSections, "Between Video Content Sections", "Displayed between Popular Videos and Latest Videos sections."),
        (VideoDetail, "Video Detail Page", "Displayed on individual video pages above/below the description."),
        (Footer, "Footer", "Displayed above the site footer across public pages."),
        (Mobile, "Mobile Placement", "Responsive ad slot shown specifically on mobile viewports (< 900px)."),
        (WatchButton, "Get Script Button (Pop-up Ad Code)", "Separate from the video's Script URL: hoists <meta> tags to <head>, runs ad scripts, or opens a pop-up ad URL when 'Get Script' is clicked.")
    ];

    public static bool IsValid(string placement) => All.Any(p => p.Key == placement);

    public static string GetLabel(string placement) =>
        All.FirstOrDefault(p => p.Key == placement).Label ?? placement;
}

public sealed class VideoPost
{
    public long Id { get; set; }
    public string YouTubeVideoId { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public string ThumbnailUrl { get; set; } = string.Empty;
    public string ThumbnailQuality { get; set; } = "high";
    public string VideoUrl { get; set; } = string.Empty;
    public string EmbedUrl { get; set; } = string.Empty;
    public DateTime PublishedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public string DurationIso { get; set; } = string.Empty;
    public string DurationFormatted { get; set; } = string.Empty;
    public long ViewCount { get; set; }
    public long LikeCount { get; set; }
    public long LocalViews { get; set; }
    public string CategorySlug { get; set; } = "roblox-scripts";
    public string CategoryName { get; set; } = "Roblox Scripts";
    public bool CategoryLocked { get; set; }
    public string Tags { get; set; } = string.Empty;
    public string PopupUrl { get; set; } = string.Empty;
    public bool IsPublic { get; set; } = true;
    public bool IsFeatured { get; set; }
    public DateTime SyncedAt { get; set; }
}

public sealed class CategoryInfo
{
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int VideoCount { get; set; }
    public string IconPath { get; set; } = "/images/games/default-game.svg";
}

public sealed class Advertisement
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Network { get; set; } = "Custom";
    public string Placement { get; set; } = AdPlacements.HomepageTop;
    public string HtmlCode { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public int SortOrder { get; set; }
    public string DeviceTarget { get; set; } = "all"; // all, desktop, mobile
    public int InjectEveryN { get; set; } = 6; // used for homepage_between_posts
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public sealed class SiteSettings
{
    public string SiteName { get; set; } = "StepScripts";
    public string Tagline { get; set; } = "Official StepScripts YouTube Hub — Latest Gaming Scripts, Tutorials & Showcases";
    public string SeoDescription { get; set; } = "Watch the latest Roblox scripts, showcases, and tutorials automatically synced from @step003 on StepScripts.";
    public string ChannelHandle { get; set; } = "@step003";
    public string ChannelId { get; set; } = "UCy0Uh-ei280iSru2zPnIO6w";
    public string ChannelTitle { get; set; } = "StepScripts";
    public string ChannelSubscribers { get; set; } = "YouTube Channel @step003";
    public string ChannelLogoUrl { get; set; } = "/images/logo.svg";
    public string ChannelBannerUrl { get; set; } = "/images/og-banner.svg";
    public string DiscordUrl { get; set; } = "https://www.youtube.com/@step003";
    public string DefaultTheme { get; set; } = "dark"; // dark or color
    public int VideosPerPage { get; set; } = 12;
    public bool AutoSyncEnabled { get; set; } = true;
    public int SyncIntervalMinutes { get; set; } = 15;
    public string YouTubeApiKey { get; set; } = string.Empty;
    public bool ApiKeyFromEnv { get; set; }
    public string SiteBaseUrl { get; set; } = string.Empty;
    public string WebSubVerifyToken { get; set; } = string.Empty;
    public string WebSubSecret { get; set; } = string.Empty;
    public string WebSubStatus { get; set; } = "Not Subscribed";
    public DateTime? WebSubLastSubscribedAt { get; set; }
    public DateTime? WebSubLeaseExpiresAt { get; set; }
    public string LastFullImportChannelId { get; set; } = string.Empty;
    public string HeadCustomCode { get; set; } = string.Empty;
    public bool AntiAdBlockEnabled { get; set; } = true;
    public string AntiAdBlockMode { get; set; } = "script_gate"; // script_gate, hard, soft
    public string AntiAdBlockTitle { get; set; } = "Ad Blocker Detected";
    public string AntiAdBlockMessage { get; set; } = "StepScripts stays free thanks to ads. Please disable your ad blocker for this site and refresh to unlock Get Script links.";
}

public sealed class SyncLog
{
    public long Id { get; set; }
    public string TriggerSource { get; set; } = "manual";
    public string SyncMode { get; set; } = "Public Feed";
    public string Status { get; set; } = "success";
    public int VideosAdded { get; set; }
    public int VideosUpdated { get; set; }
    public int VideosHidden { get; set; }
    public string Message { get; set; } = string.Empty;
    public DateTime StartedAt { get; set; }
    public DateTime CompletedAt { get; set; }
}

public sealed class ContactMessage
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public bool IsRead { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed class AdminUser
{
    public long Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string PasswordHash { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }
}

public sealed class SiteStats
{
    public int TotalPublicVideos { get; set; }
    public int TotalHiddenVideos { get; set; }
    public long TotalYouTubeViews { get; set; }
    public long TotalLocalViews { get; set; }
    public int TotalAds { get; set; }
    public int ActiveAds { get; set; }
    public int TotalCategories { get; set; }
    public int UnreadMessages { get; set; }
    public SyncLog? LastSync { get; set; }
}

public sealed class VideoQueryResult
{
    public List<VideoPost> Videos { get; set; } = [];
    public int TotalCount { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalPages => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling((double)TotalCount / PageSize));
}

