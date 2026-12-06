using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using StepScripts.Models;

namespace StepScripts.Data;

public sealed class Database
{
    private readonly string _connectionString;
    private readonly IConfiguration _config;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private bool _initialized;

    public Database(IConfiguration config, IWebHostEnvironment env)
    {
        _config = config;
        var relPath = config["StepScripts:DatabasePath"] ?? "App_Data/stepscripts.db";
        var fullPath = Path.IsPathRooted(relPath)
            ? relPath
            : Path.Combine(env.ContentRootPath, relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct = default)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);
        await using var pragma = conn.CreateCommand();
        pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        await pragma.ExecuteNonQueryAsync(ct);
        return conn;
    }

    public async Task InitializeAsync(Func<string, string> hashPassword, CancellationToken ct = default)
    {
        if (_initialized) return;
        await _initLock.WaitAsync(ct);
        try
        {
            if (_initialized) return;
            await using var conn = await OpenConnectionAsync(ct);

            var ddl = """
                CREATE TABLE IF NOT EXISTS Videos (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    YouTubeVideoId TEXT NOT NULL UNIQUE,
                    Slug TEXT NOT NULL UNIQUE,
                    Title TEXT NOT NULL,
                    Description TEXT NOT NULL DEFAULT '',
                    ThumbnailUrl TEXT NOT NULL DEFAULT '',
                    ThumbnailQuality TEXT NOT NULL DEFAULT 'high',
                    VideoUrl TEXT NOT NULL,
                    EmbedUrl TEXT NOT NULL,
                    PublishedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL,
                    DurationIso TEXT NOT NULL DEFAULT '',
                    DurationFormatted TEXT NOT NULL DEFAULT '',
                    ViewCount INTEGER NOT NULL DEFAULT 0,
                    LikeCount INTEGER NOT NULL DEFAULT 0,
                    LocalViews INTEGER NOT NULL DEFAULT 0,
                    CategorySlug TEXT NOT NULL DEFAULT 'roblox-scripts',
                    CategoryName TEXT NOT NULL DEFAULT 'Roblox Scripts',
                    CategoryLocked INTEGER NOT NULL DEFAULT 0,
                    Tags TEXT NOT NULL DEFAULT '',
                    PopupUrl TEXT NOT NULL DEFAULT '',
                    IsPublic INTEGER NOT NULL DEFAULT 1,
                    IsFeatured INTEGER NOT NULL DEFAULT 0,
                    SyncedAt TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_Videos_PublishedAt ON Videos(PublishedAt DESC);
                CREATE INDEX IF NOT EXISTS IX_Videos_ViewCount ON Videos(ViewCount DESC, LocalViews DESC);
                CREATE INDEX IF NOT EXISTS IX_Videos_Category ON Videos(CategorySlug, IsPublic);

                CREATE TABLE IF NOT EXISTS Advertisements (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Network TEXT NOT NULL DEFAULT 'Custom',
                    Placement TEXT NOT NULL,
                    HtmlCode TEXT NOT NULL,
                    IsEnabled INTEGER NOT NULL DEFAULT 1,
                    SortOrder INTEGER NOT NULL DEFAULT 0,
                    DeviceTarget TEXT NOT NULL DEFAULT 'all',
                    InjectEveryN INTEGER NOT NULL DEFAULT 6,
                    CreatedAt TEXT NOT NULL,
                    UpdatedAt TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_Ads_Placement ON Advertisements(Placement, IsEnabled, SortOrder);

                CREATE TABLE IF NOT EXISTS Settings (
                    Key TEXT PRIMARY KEY,
                    Value TEXT NOT NULL DEFAULT ''
                );

                CREATE TABLE IF NOT EXISTS SyncLogs (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    TriggerSource TEXT NOT NULL,
                    SyncMode TEXT NOT NULL,
                    Status TEXT NOT NULL,
                    VideosAdded INTEGER NOT NULL DEFAULT 0,
                    VideosUpdated INTEGER NOT NULL DEFAULT 0,
                    VideosHidden INTEGER NOT NULL DEFAULT 0,
                    Message TEXT NOT NULL DEFAULT '',
                    StartedAt TEXT NOT NULL,
                    CompletedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS ContactMessages (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    Email TEXT NOT NULL,
                    Subject TEXT NOT NULL,
                    Message TEXT NOT NULL,
                    IsRead INTEGER NOT NULL DEFAULT 0,
                    CreatedAt TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS AdminUsers (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Username TEXT NOT NULL UNIQUE,
                    PasswordHash TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL,
                    LastLoginAt TEXT NULL
                );
                """;

            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = ddl;
                await cmd.ExecuteNonQueryAsync(ct);
            }

            await EnsureColumnsExistAsync(conn, ct);
            await SeedDefaultsAsync(conn, hashPassword, ct);
            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private static async Task EnsureColumnsExistAsync(SqliteConnection conn, CancellationToken ct)
    {
        var cols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var infoCmd = conn.CreateCommand())
        {
            infoCmd.CommandText = "PRAGMA table_info(Videos);";
            await using var reader = await infoCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                cols.Add(reader.GetString(1));
        }

        if (!cols.Contains("PopupUrl"))
        {
            await using var alter = conn.CreateCommand();
            alter.CommandText = "ALTER TABLE Videos ADD COLUMN PopupUrl TEXT NOT NULL DEFAULT '';";
            await alter.ExecuteNonQueryAsync(ct);
        }
    }

    private async Task SeedDefaultsAsync(SqliteConnection conn, Func<string, string> hashPassword, CancellationToken ct)
    {
        var defaults = new Dictionary<string, string>
        {
            ["SiteName"] = _config["StepScripts:SiteName"] ?? "StepScripts",
            ["Tagline"] = "Official StepScripts YouTube Hub — Latest Gaming Scripts, Tutorials & Showcases",
            ["SeoDescription"] = "Watch the latest Roblox scripts, showcases, and tutorials automatically synced from @step003 on StepScripts.",
            ["ChannelHandle"] = Environment.GetEnvironmentVariable("YOUTUBE_CHANNEL_HANDLE")
                ?? _config["StepScripts:YouTube:ChannelHandle"] ?? "@step003",
            ["ChannelId"] = Environment.GetEnvironmentVariable("YOUTUBE_CHANNEL_ID")
                ?? _config["StepScripts:YouTube:ChannelId"] ?? "UCy0Uh-ei280iSru2zPnIO6w",
            ["ChannelTitle"] = "StepScripts",
            ["ChannelSubscribers"] = "YouTube Channel @step003",
            ["ChannelLogoUrl"] = "/images/logo.svg",
            ["ChannelBannerUrl"] = "/images/og-banner.svg",
            ["DiscordUrl"] = "https://www.youtube.com/@step003",
            ["DefaultTheme"] = "dark",
            ["VideosPerPage"] = "12",
            ["AutoSyncEnabled"] = (_config.GetValue<bool?>("StepScripts:YouTube:AutoSyncEnabled") ?? true) ? "true" : "false",
            ["SyncIntervalMinutes"] = (_config.GetValue<int?>("StepScripts:YouTube:SyncIntervalMinutes") ?? 15).ToString(CultureInfo.InvariantCulture),
            ["YouTubeApiKey"] = _config["StepScripts:YouTube:ApiKey"] ?? "",
            ["SiteBaseUrl"] = Environment.GetEnvironmentVariable("SITE_BASE_URL")
                ?? _config["StepScripts:SiteBaseUrl"] ?? "",
            ["WebSubVerifyToken"] = Environment.GetEnvironmentVariable("WEBSUB_VERIFY_TOKEN")
                ?? NullIfEmpty(_config["StepScripts:YouTube:WebSubVerifyToken"])
                ?? GenerateToken(24),
            ["WebSubSecret"] = Environment.GetEnvironmentVariable("WEBSUB_SECRET")
                ?? NullIfEmpty(_config["StepScripts:YouTube:WebSubSecret"])
                ?? GenerateToken(32),
            ["WebSubStatus"] = "Pending Public Callback URL",
            ["WebSubLastSubscribedAt"] = "",
            ["WebSubLeaseExpiresAt"] = "",
            ["HeadCustomCode"] = "",
            ["AntiAdBlockEnabled"] = "true",
            ["AntiAdBlockMode"] = "script_gate",
            ["AntiAdBlockTitle"] = "Ad Blocker Detected",
            ["AntiAdBlockMessage"] = "StepScripts stays free thanks to ads. Please disable your ad blocker for this site and refresh to unlock Get Script links.",
            ["CookieSecret"] = Environment.GetEnvironmentVariable("COOKIE_SECRET") ?? GenerateToken(32)
        };

        foreach (var kv in defaults)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO Settings (Key, Value) VALUES ($k, $v);";
            cmd.Parameters.AddWithValue("$k", kv.Key);
            cmd.Parameters.AddWithValue("$v", kv.Value);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        // Ensure admin user exists
        await using (var countCmd = conn.CreateCommand())
        {
            countCmd.CommandText = "SELECT COUNT(*) FROM AdminUsers;";
            var count = Convert.ToInt64(await countCmd.ExecuteScalarAsync(ct));
            if (count == 0)
            {
                var username = Environment.GetEnvironmentVariable("ADMIN_USERNAME")
                    ?? NullIfEmpty(_config["StepScripts:Admin:Username"])
                    ?? "admin";
                var password = Environment.GetEnvironmentVariable("ADMIN_PASSWORD")
                    ?? NullIfEmpty(_config["StepScripts:Admin:DefaultPassword"])
                    ?? "StepScripts!Admin2026";

                await using var ins = conn.CreateCommand();
                ins.CommandText = "INSERT INTO AdminUsers (Username, PasswordHash, CreatedAt) VALUES ($u, $p, $c);";
                ins.Parameters.AddWithValue("$u", username);
                ins.Parameters.AddWithValue("$p", hashPassword(password));
                ins.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("O"));
                await ins.ExecuteNonQueryAsync(ct);
            }
        }
    }

    private static string? NullIfEmpty(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    private static string GenerateToken(int byteCount) =>
        Convert.ToHexString(RandomNumberGenerator.GetBytes(byteCount)).ToLowerInvariant();

    public async Task<string> GetCookieSecretAsync(CancellationToken ct = default)
    {
        var envSecret = Environment.GetEnvironmentVariable("COOKIE_SECRET");
        if (!string.IsNullOrWhiteSpace(envSecret)) return envSecret;

        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Value FROM Settings WHERE Key='CookieSecret';";
        var res = await cmd.ExecuteScalarAsync(ct) as string;
        if (!string.IsNullOrWhiteSpace(res)) return res;

        var fresh = GenerateToken(32);
        await using var ins = conn.CreateCommand();
        ins.CommandText = "INSERT OR REPLACE INTO Settings (Key, Value) VALUES ('CookieSecret', $v);";
        ins.Parameters.AddWithValue("$v", fresh);
        await ins.ExecuteNonQueryAsync(ct);
        return fresh;
    }

    public async Task<SiteSettings> GetSettingsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT Key, Value FROM Settings;";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                map[reader.GetString(0)] = reader.GetString(1);
        }

        string Get(string k, string fallback = "") => map.TryGetValue(k, out var v) ? v : fallback;

        var envApiKey = Environment.GetEnvironmentVariable("YOUTUBE_API_KEY");
        var apiKeyFromEnv = !string.IsNullOrWhiteSpace(envApiKey);
        var effectiveApiKey = apiKeyFromEnv ? envApiKey! : Get("YouTubeApiKey");

        var envSiteUrl = Environment.GetEnvironmentVariable("SITE_BASE_URL");

        return new SiteSettings
        {
            SiteName = Get("SiteName", "StepScripts"),
            Tagline = Get("Tagline"),
            SeoDescription = Get("SeoDescription"),
            ChannelHandle = Get("ChannelHandle", "@step003"),
            ChannelId = Get("ChannelId", "UCy0Uh-ei280iSru2zPnIO6w"),
            ChannelTitle = Get("ChannelTitle", "StepScripts"),
            ChannelSubscribers = Get("ChannelSubscribers", "YouTube Channel @step003"),
            ChannelLogoUrl = Get("ChannelLogoUrl", "/images/logo.svg"),
            ChannelBannerUrl = Get("ChannelBannerUrl", "/images/og-banner.svg"),
            DiscordUrl = Get("DiscordUrl", "https://www.youtube.com/@step003"),
            DefaultTheme = Get("DefaultTheme", "dark") == "color" ? "color" : "dark",
            VideosPerPage = int.TryParse(Get("VideosPerPage", "12"), out var vpp) ? Math.Clamp(vpp, 4, 60) : 12,
            AutoSyncEnabled = !string.Equals(Get("AutoSyncEnabled", "true"), "false", StringComparison.OrdinalIgnoreCase),
            SyncIntervalMinutes = int.TryParse(Get("SyncIntervalMinutes", "15"), out var sim) ? Math.Clamp(sim, 1, 1440) : 15,
            YouTubeApiKey = effectiveApiKey,
            ApiKeyFromEnv = apiKeyFromEnv,
            SiteBaseUrl = !string.IsNullOrWhiteSpace(envSiteUrl) ? envSiteUrl! : Get("SiteBaseUrl"),
            WebSubVerifyToken = Get("WebSubVerifyToken"),
            WebSubSecret = Get("WebSubSecret"),
            WebSubStatus = Get("WebSubStatus", "Not Subscribed"),
            WebSubLastSubscribedAt = DateTime.TryParse(Get("WebSubLastSubscribedAt"), null, DateTimeStyles.RoundtripKind, out var ls) ? ls : null,
            WebSubLeaseExpiresAt = DateTime.TryParse(Get("WebSubLeaseExpiresAt"), null, DateTimeStyles.RoundtripKind, out var le) ? le : null,
            LastFullImportChannelId = Get("LastFullImportChannelId"),
            HeadCustomCode = Get("HeadCustomCode"),
            AntiAdBlockEnabled = !string.Equals(Get("AntiAdBlockEnabled", "true"), "false", StringComparison.OrdinalIgnoreCase),
            AntiAdBlockMode = Get("AntiAdBlockMode", "script_gate") switch { "hard" => "hard", "soft" => "soft", _ => "script_gate" },
            AntiAdBlockTitle = Get("AntiAdBlockTitle", "Ad Blocker Detected"),
            AntiAdBlockMessage = Get("AntiAdBlockMessage", "StepScripts stays free thanks to ads. Please disable your ad blocker for this site and refresh to unlock Get Script links.")
        };
    }

    public async Task SaveSettingsDictAsync(IDictionary<string, string> updates, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        foreach (var kv in updates)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "INSERT OR REPLACE INTO Settings (Key, Value) VALUES ($k, $v);";
            cmd.Parameters.AddWithValue("$k", kv.Key);
            cmd.Parameters.AddWithValue("$v", kv.Value ?? string.Empty);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<(bool Added, bool Updated)> UpsertVideoAsync(VideoPost video, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var findCmd = conn.CreateCommand();
        findCmd.CommandText = """
            SELECT Id, Slug, Title, Description, ThumbnailUrl, ThumbnailQuality, DurationFormatted,
                   ViewCount, LikeCount, CategorySlug, CategoryName, CategoryLocked, Tags, IsPublic
            FROM Videos WHERE YouTubeVideoId = $ytId;
            """;
        findCmd.Parameters.AddWithValue("$ytId", video.YouTubeVideoId);

        await using var reader = await findCmd.ExecuteReaderAsync(ct);
        if (await reader.ReadAsync(ct))
        {
            var id = reader.GetInt64(0);
            var existingSlug = reader.GetString(1);
            var existingTitle = reader.GetString(2);
            var existingDesc = reader.GetString(3);
            var existingThumb = reader.GetString(4);
            var existingThumbQ = reader.GetString(5);
            var existingDur = reader.GetString(6);
            var existingViews = reader.GetInt64(7);
            var existingLikes = reader.GetInt64(8);
            var existingCatSlug = reader.GetString(9);
            var existingCatName = reader.GetString(10);
            var catLocked = reader.GetInt64(11) == 1;
            var existingTags = reader.GetString(12);
            var existingPublic = reader.GetInt64(13) == 1;
            await reader.CloseAsync();

            var newThumb = ShouldReplaceThumbnail(existingThumb, existingThumbQ, video.ThumbnailUrl, video.ThumbnailQuality)
                ? video.ThumbnailUrl : existingThumb;
            var newThumbQ = newThumb == video.ThumbnailUrl ? video.ThumbnailQuality : existingThumbQ;

            var newDur = string.IsNullOrWhiteSpace(video.DurationFormatted) ? existingDur : video.DurationFormatted;
            var newDurIso = string.IsNullOrWhiteSpace(video.DurationIso) ? "" : video.DurationIso;
            var newViews = Math.Max(existingViews, video.ViewCount);
            var newLikes = Math.Max(existingLikes, video.LikeCount);
            var newTags = string.IsNullOrWhiteSpace(video.Tags) ? existingTags : video.Tags;
            var newCatSlug = catLocked ? existingCatSlug : video.CategorySlug;
            var newCatName = catLocked ? existingCatName : video.CategoryName;

            var changed = existingTitle != video.Title
                || existingDesc != video.Description
                || existingThumb != newThumb
                || existingDur != newDur
                || existingViews != newViews
                || existingLikes != newLikes
                || existingCatSlug != newCatSlug
                || existingTags != newTags
                || existingPublic != video.IsPublic;

            await using var upd = conn.CreateCommand();
            upd.CommandText = """
                UPDATE Videos SET
                    Title = $title,
                    Description = $desc,
                    ThumbnailUrl = $thumb,
                    ThumbnailQuality = $thumbQ,
                    DurationIso = CASE WHEN $durIso <> '' THEN $durIso ELSE DurationIso END,
                    DurationFormatted = $durFmt,
                    ViewCount = $views,
                    LikeCount = $likes,
                    CategorySlug = $catSlug,
                    CategoryName = $catName,
                    Tags = $tags,
                    IsPublic = $pub,
                    UpdatedAt = $upd,
                    SyncedAt = $sync
                WHERE Id = $id;
                """;
            upd.Parameters.AddWithValue("$title", video.Title);
            upd.Parameters.AddWithValue("$desc", video.Description);
            upd.Parameters.AddWithValue("$thumb", newThumb);
            upd.Parameters.AddWithValue("$thumbQ", newThumbQ);
            upd.Parameters.AddWithValue("$durIso", newDurIso);
            upd.Parameters.AddWithValue("$durFmt", newDur);
            upd.Parameters.AddWithValue("$views", newViews);
            upd.Parameters.AddWithValue("$likes", newLikes);
            upd.Parameters.AddWithValue("$catSlug", newCatSlug);
            upd.Parameters.AddWithValue("$catName", newCatName);
            upd.Parameters.AddWithValue("$tags", newTags);
            upd.Parameters.AddWithValue("$pub", video.IsPublic ? 1 : 0);
            upd.Parameters.AddWithValue("$upd", DateTime.UtcNow.ToString("O"));
            upd.Parameters.AddWithValue("$sync", DateTime.UtcNow.ToString("O"));
            upd.Parameters.AddWithValue("$id", id);
            await upd.ExecuteNonQueryAsync(ct);

            return (false, changed);
        }
        await reader.CloseAsync();

        // Ensure unique slug
        var slug = await EnsureUniqueSlugAsync(conn, video.Slug, ct);
        await using var ins = conn.CreateCommand();
        ins.CommandText = """
            INSERT INTO Videos (
                YouTubeVideoId, Slug, Title, Description, ThumbnailUrl, ThumbnailQuality,
                VideoUrl, EmbedUrl, PublishedAt, UpdatedAt, DurationIso, DurationFormatted,
                ViewCount, LikeCount, LocalViews, CategorySlug, CategoryName, CategoryLocked,
                Tags, PopupUrl, IsPublic, IsFeatured, SyncedAt
            ) VALUES (
                $ytId, $slug, $title, $desc, $thumb, $thumbQ,
                $vUrl, $eUrl, $pubAt, $updAt, $durIso, $durFmt,
                $views, $likes, 0, $catSlug, $catName, 0,
                $tags, $popupUrl, $pub, $feat, $sync
            );
            """;
        ins.Parameters.AddWithValue("$ytId", video.YouTubeVideoId);
        ins.Parameters.AddWithValue("$slug", slug);
        ins.Parameters.AddWithValue("$title", video.Title);
        ins.Parameters.AddWithValue("$desc", video.Description);
        ins.Parameters.AddWithValue("$thumb", video.ThumbnailUrl);
        ins.Parameters.AddWithValue("$thumbQ", video.ThumbnailQuality);
        ins.Parameters.AddWithValue("$vUrl", video.VideoUrl);
        ins.Parameters.AddWithValue("$eUrl", video.EmbedUrl);
        ins.Parameters.AddWithValue("$pubAt", video.PublishedAt.ToUniversalTime().ToString("O"));
        ins.Parameters.AddWithValue("$updAt", DateTime.UtcNow.ToString("O"));
        ins.Parameters.AddWithValue("$durIso", video.DurationIso);
        ins.Parameters.AddWithValue("$durFmt", video.DurationFormatted);
        ins.Parameters.AddWithValue("$views", video.ViewCount);
        ins.Parameters.AddWithValue("$likes", video.LikeCount);
        ins.Parameters.AddWithValue("$catSlug", video.CategorySlug);
        ins.Parameters.AddWithValue("$catName", video.CategoryName);
        ins.Parameters.AddWithValue("$tags", video.Tags);
        ins.Parameters.AddWithValue("$popupUrl", video.PopupUrl ?? "");
        ins.Parameters.AddWithValue("$pub", video.IsPublic ? 1 : 0);
        ins.Parameters.AddWithValue("$feat", video.IsFeatured ? 1 : 0);
        ins.Parameters.AddWithValue("$sync", DateTime.UtcNow.ToString("O"));
        await ins.ExecuteNonQueryAsync(ct);

        return (true, false);
    }

    private static bool ShouldReplaceThumbnail(string oldUrl, string oldQ, string newUrl, string newQ)
    {
        if (string.IsNullOrWhiteSpace(newUrl)) return false;
        if (string.IsNullOrWhiteSpace(oldUrl)) return true;
        int Rank(string q) => q switch
        {
            "maxres" => 5,
            "standard" => 4,
            "high" => 3,
            "medium" => 2,
            _ => 1
        };
        return Rank(newQ) >= Rank(oldQ);
    }

    private static async Task<string> EnsureUniqueSlugAsync(SqliteConnection conn, string baseSlug, CancellationToken ct)
    {
        var candidate = baseSlug;
        for (var i = 1; i <= 20; i++)
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM Videos WHERE Slug = $s;";
            cmd.Parameters.AddWithValue("$s", candidate);
            var exists = Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) > 0;
            if (!exists) return candidate;
            candidate = $"{baseSlug}-{i}";
        }
        return $"{baseSlug}-{Guid.NewGuid().ToString("N")[..6]}";
    }

    public async Task MarkVideoHiddenAsync(string youtubeVideoId, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Videos SET IsPublic = 0, UpdatedAt = $u WHERE YouTubeVideoId = $id;";
        cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$id", youtubeVideoId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<VideoQueryResult> QueryVideosAsync(
        string? search = null,
        string? categorySlug = null,
        string sort = "latest",
        int page = 1,
        int pageSize = 12,
        bool includeHidden = false,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 1000);

        await using var conn = await OpenConnectionAsync(ct);
        var whereParts = new List<string>();
        var parameters = new List<(string Name, object Value)>();

        if (!includeHidden)
            whereParts.Add("IsPublic = 1");

        if (!string.IsNullOrWhiteSpace(categorySlug) && categorySlug != "all")
        {
            whereParts.Add("CategorySlug = $cat");
            parameters.Add(("$cat", categorySlug.Trim().ToLowerInvariant()));
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            whereParts.Add("(Title LIKE $q OR Description LIKE $q OR Tags LIKE $q OR CategoryName LIKE $q)");
            parameters.Add(("$q", $"%{search.Trim()}%"));
        }

        var whereSql = whereParts.Count > 0 ? "WHERE " + string.Join(" AND ", whereParts) : "";
        var orderSql = sort == "popular"
            ? "ORDER BY IsFeatured DESC, (ViewCount + LocalViews * 10) DESC, PublishedAt DESC"
            : "ORDER BY PublishedAt DESC";

        int totalCount;
        await using (var countCmd = conn.CreateCommand())
        {
            countCmd.CommandText = $"SELECT COUNT(*) FROM Videos {whereSql};";
            foreach (var (name, val) in parameters)
                countCmd.Parameters.AddWithValue(name, val);
            totalCount = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct));
        }

        var offset = (page - 1) * pageSize;
        var list = new List<VideoPost>();
        await using (var listCmd = conn.CreateCommand())
        {
            listCmd.CommandText = $"""
                SELECT Id, YouTubeVideoId, Slug, Title, Description, ThumbnailUrl, ThumbnailQuality,
                       VideoUrl, EmbedUrl, PublishedAt, UpdatedAt, DurationIso, DurationFormatted,
                       ViewCount, LikeCount, LocalViews, CategorySlug, CategoryName, CategoryLocked,
                       Tags, PopupUrl, IsPublic, IsFeatured, SyncedAt
                FROM Videos
                {whereSql}
                {orderSql}
                LIMIT $limit OFFSET $offset;
                """;
            foreach (var (name, val) in parameters)
                listCmd.Parameters.AddWithValue(name, val);
            listCmd.Parameters.AddWithValue("$limit", pageSize);
            listCmd.Parameters.AddWithValue("$offset", offset);

            await using var reader = await listCmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                list.Add(ReadVideo(reader));
        }

        return new VideoQueryResult
        {
            Videos = list,
            TotalCount = totalCount,
            Page = page,
            PageSize = pageSize
        };
    }

    public async Task<VideoPost?> GetVideoBySlugOrIdAsync(string slugOrId, bool includeHidden = false, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        var pubClause = includeHidden ? "" : "AND IsPublic = 1";
        cmd.CommandText = $"""
            SELECT Id, YouTubeVideoId, Slug, Title, Description, ThumbnailUrl, ThumbnailQuality,
                   VideoUrl, EmbedUrl, PublishedAt, UpdatedAt, DurationIso, DurationFormatted,
                   ViewCount, LikeCount, LocalViews, CategorySlug, CategoryName, CategoryLocked,
                   Tags, PopupUrl, IsPublic, IsFeatured, SyncedAt
            FROM Videos
            WHERE (Slug = $val OR YouTubeVideoId = $val) {pubClause}
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$val", slugOrId);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadVideo(reader) : null;
    }

    public async Task<VideoPost?> GetVideoByNumericIdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, YouTubeVideoId, Slug, Title, Description, ThumbnailUrl, ThumbnailQuality,
                   VideoUrl, EmbedUrl, PublishedAt, UpdatedAt, DurationIso, DurationFormatted,
                   ViewCount, LikeCount, LocalViews, CategorySlug, CategoryName, CategoryLocked,
                   Tags, PopupUrl, IsPublic, IsFeatured, SyncedAt
            FROM Videos WHERE Id = $id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", id);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadVideo(reader) : null;
    }

    public async Task IncrementLocalViewsAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE Videos SET LocalViews = LocalViews + 1 WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<VideoPost>> GetRelatedVideosAsync(VideoPost current, int count = 6, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, YouTubeVideoId, Slug, Title, Description, ThumbnailUrl, ThumbnailQuality,
                   VideoUrl, EmbedUrl, PublishedAt, UpdatedAt, DurationIso, DurationFormatted,
                   ViewCount, LikeCount, LocalViews, CategorySlug, CategoryName, CategoryLocked,
                   Tags, PopupUrl, IsPublic, IsFeatured, SyncedAt
            FROM Videos
            WHERE IsPublic = 1 AND Id <> $id
            ORDER BY CASE WHEN CategorySlug = $cat THEN 0 ELSE 1 END,
                     (ViewCount + LocalViews * 10) DESC,
                     PublishedAt DESC
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$id", current.Id);
        cmd.Parameters.AddWithValue("$cat", current.CategorySlug);
        cmd.Parameters.AddWithValue("$limit", count);

        var list = new List<VideoPost>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadVideo(reader));
        return list;
    }

    public async Task UpdateVideoAdminAsync(long id, string categorySlug, string categoryName, bool isPublic, bool isFeatured, string popupUrl, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Videos
            SET CategorySlug = $cs, CategoryName = $cn, CategoryLocked = 1,
                IsPublic = $pub, IsFeatured = $feat, PopupUrl = $pop, UpdatedAt = $upd
            WHERE Id = $id;
            """;
        cmd.Parameters.AddWithValue("$cs", categorySlug);
        cmd.Parameters.AddWithValue("$cn", categoryName);
        cmd.Parameters.AddWithValue("$pub", isPublic ? 1 : 0);
        cmd.Parameters.AddWithValue("$feat", isFeatured ? 1 : 0);
        cmd.Parameters.AddWithValue("$pop", popupUrl);
        cmd.Parameters.AddWithValue("$upd", DateTime.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<CategoryInfo>> GetCategoriesAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT CategorySlug, CategoryName, COUNT(*) as Cnt
            FROM Videos
            WHERE IsPublic = 1
            GROUP BY CategorySlug, CategoryName
            ORDER BY Cnt DESC, CategoryName ASC;
            """;

        var list = new List<CategoryInfo>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var slug = reader.GetString(0);
            list.Add(new CategoryInfo
            {
                Slug = slug,
                Name = reader.GetString(1),
                VideoCount = reader.GetInt32(2),
                IconPath = ResolveCategoryIcon(slug)
            });
        }
        return list;
    }

    public static string ResolveCategoryIcon(string slug) => slug switch
    {
        "adopt-me" => "/images/games/adopt-me.svg",
        "arsenal" => "/images/games/arsenal.svg",
        "blade-ball" => "/images/games/blade-ball.svg",
        "blox-fruits" => "/images/games/blox-fruits.svg",
        "brookhaven-rp" => "/images/games/brookhaven-rp.svg",
        "doors" => "/images/games/doors.svg",
        "fisch" => "/images/games/fisch.svg",
        "lumber-tycoon-2" => "/images/games/lumber-tycoon-2.svg",
        "murder-mystery-2" => "/images/games/murder-mystery-2.svg",
        "pet-simulator-99" => "/images/games/pet-simulator-99.svg",
        _ => "/images/games/default-game.svg"
    };

    private static VideoPost ReadVideo(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        YouTubeVideoId = r.GetString(1),
        Slug = r.GetString(2),
        Title = r.GetString(3),
        Description = r.GetString(4),
        ThumbnailUrl = r.GetString(5),
        ThumbnailQuality = r.GetString(6),
        VideoUrl = r.GetString(7),
        EmbedUrl = r.GetString(8),
        PublishedAt = DateTime.Parse(r.GetString(9), null, DateTimeStyles.RoundtripKind),
        UpdatedAt = DateTime.Parse(r.GetString(10), null, DateTimeStyles.RoundtripKind),
        DurationIso = r.GetString(11),
        DurationFormatted = r.GetString(12),
        ViewCount = r.GetInt64(13),
        LikeCount = r.GetInt64(14),
        LocalViews = r.GetInt64(15),
        CategorySlug = r.GetString(16),
        CategoryName = r.GetString(17),
        CategoryLocked = r.GetInt64(18) == 1,
        Tags = r.GetString(19),
        PopupUrl = r.GetString(20),
        IsPublic = r.GetInt64(21) == 1,
        IsFeatured = r.GetInt64(22) == 1,
        SyncedAt = DateTime.Parse(r.GetString(23), null, DateTimeStyles.RoundtripKind)
    };

    // --- Advertisements ---

    public async Task<Dictionary<string, List<Advertisement>>> GetEnabledAdsByPlacementAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Name, Network, Placement, HtmlCode, IsEnabled, SortOrder, DeviceTarget, InjectEveryN, CreatedAt, UpdatedAt
            FROM Advertisements
            WHERE IsEnabled = 1
            ORDER BY SortOrder ASC, Id ASC;
            """;

        var dict = new Dictionary<string, List<Advertisement>>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var ad = ReadAd(reader);
            if (!dict.TryGetValue(ad.Placement, out var bucket))
            {
                bucket = [];
                dict[ad.Placement] = bucket;
            }
            bucket.Add(ad);
        }
        return dict;
    }

    public async Task<List<Advertisement>> GetAllAdsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Name, Network, Placement, HtmlCode, IsEnabled, SortOrder, DeviceTarget, InjectEveryN, CreatedAt, UpdatedAt
            FROM Advertisements
            ORDER BY Placement ASC, SortOrder ASC, Id DESC;
            """;

        var list = new List<Advertisement>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(ReadAd(reader));
        return list;
    }

    public async Task<Advertisement?> GetAdByIdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Name, Network, Placement, HtmlCode, IsEnabled, SortOrder, DeviceTarget, InjectEveryN, CreatedAt, UpdatedAt
            FROM Advertisements WHERE Id = $id LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$id", id);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? ReadAd(reader) : null;
    }

    public async Task<long> CreateAdAsync(Advertisement ad, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow.ToString("O");
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Advertisements (Name, Network, Placement, HtmlCode, IsEnabled, SortOrder, DeviceTarget, InjectEveryN, CreatedAt, UpdatedAt)
            VALUES ($name, $net, $place, $html, $en, $sort, $dev, $every, $now, $now);
            SELECT last_insert_rowid();
            """;
        cmd.Parameters.AddWithValue("$name", ad.Name);
        cmd.Parameters.AddWithValue("$net", ad.Network);
        cmd.Parameters.AddWithValue("$place", ad.Placement);
        cmd.Parameters.AddWithValue("$html", ad.HtmlCode);
        cmd.Parameters.AddWithValue("$en", ad.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$sort", ad.SortOrder);
        cmd.Parameters.AddWithValue("$dev", ad.DeviceTarget);
        cmd.Parameters.AddWithValue("$every", Math.Clamp(ad.InjectEveryN, 1, 50));
        cmd.Parameters.AddWithValue("$now", now);
        return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct));
    }

    public async Task UpdateAdAsync(Advertisement ad, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Advertisements SET
                Name = $name,
                Network = $net,
                Placement = $place,
                HtmlCode = $html,
                IsEnabled = $en,
                SortOrder = $sort,
                DeviceTarget = $dev,
                InjectEveryN = $every,
                UpdatedAt = $now
            WHERE Id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", ad.Id);
        cmd.Parameters.AddWithValue("$name", ad.Name);
        cmd.Parameters.AddWithValue("$net", ad.Network);
        cmd.Parameters.AddWithValue("$place", ad.Placement);
        cmd.Parameters.AddWithValue("$html", ad.HtmlCode);
        cmd.Parameters.AddWithValue("$en", ad.IsEnabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$sort", ad.SortOrder);
        cmd.Parameters.AddWithValue("$dev", ad.DeviceTarget);
        cmd.Parameters.AddWithValue("$every", Math.Clamp(ad.InjectEveryN, 1, 50));
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<bool?> ToggleAdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE Advertisements SET IsEnabled = CASE WHEN IsEnabled = 1 THEN 0 ELSE 1 END, UpdatedAt = $now
            WHERE Id = $id;
            SELECT IsEnabled FROM Advertisements WHERE Id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$now", DateTime.UtcNow.ToString("O"));
        var res = await cmd.ExecuteScalarAsync(ct);
        return res is null or DBNull ? null : Convert.ToInt64(res) == 1;
    }

    public async Task DeleteAdAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM Advertisements WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static Advertisement ReadAd(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0),
        Name = r.GetString(1),
        Network = r.GetString(2),
        Placement = r.GetString(3),
        HtmlCode = r.GetString(4),
        IsEnabled = r.GetInt64(5) == 1,
        SortOrder = r.GetInt32(6),
        DeviceTarget = r.GetString(7),
        InjectEveryN = r.GetInt32(8),
        CreatedAt = DateTime.Parse(r.GetString(9), null, DateTimeStyles.RoundtripKind),
        UpdatedAt = DateTime.Parse(r.GetString(10), null, DateTimeStyles.RoundtripKind)
    };

    // --- Sync Logs ---

    public async Task AddSyncLogAsync(SyncLog log, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO SyncLogs (TriggerSource, SyncMode, Status, VideosAdded, VideosUpdated, VideosHidden, Message, StartedAt, CompletedAt)
            VALUES ($src, $mode, $status, $add, $upd, $hid, $msg, $start, $end);
            """;
        cmd.Parameters.AddWithValue("$src", log.TriggerSource);
        cmd.Parameters.AddWithValue("$mode", log.SyncMode);
        cmd.Parameters.AddWithValue("$status", log.Status);
        cmd.Parameters.AddWithValue("$add", log.VideosAdded);
        cmd.Parameters.AddWithValue("$upd", log.VideosUpdated);
        cmd.Parameters.AddWithValue("$hid", log.VideosHidden);
        cmd.Parameters.AddWithValue("$msg", log.Message);
        cmd.Parameters.AddWithValue("$start", log.StartedAt.ToUniversalTime().ToString("O"));
        cmd.Parameters.AddWithValue("$end", log.CompletedAt.ToUniversalTime().ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<SyncLog>> GetRecentSyncLogsAsync(int limit = 20, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, TriggerSource, SyncMode, Status, VideosAdded, VideosUpdated, VideosHidden, Message, StartedAt, CompletedAt
            FROM SyncLogs ORDER BY Id DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);

        var list = new List<SyncLog>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new SyncLog
            {
                Id = reader.GetInt64(0),
                TriggerSource = reader.GetString(1),
                SyncMode = reader.GetString(2),
                Status = reader.GetString(3),
                VideosAdded = reader.GetInt32(4),
                VideosUpdated = reader.GetInt32(5),
                VideosHidden = reader.GetInt32(6),
                Message = reader.GetString(7),
                StartedAt = DateTime.Parse(reader.GetString(8), null, DateTimeStyles.RoundtripKind),
                CompletedAt = DateTime.Parse(reader.GetString(9), null, DateTimeStyles.RoundtripKind)
            });
        }
        return list;
    }

    // --- Contact Messages ---

    public async Task AddContactMessageAsync(ContactMessage msg, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO ContactMessages (Name, Email, Subject, Message, IsRead, CreatedAt)
            VALUES ($n, $e, $s, $m, 0, $c);
            """;
        cmd.Parameters.AddWithValue("$n", msg.Name);
        cmd.Parameters.AddWithValue("$e", msg.Email);
        cmd.Parameters.AddWithValue("$s", msg.Subject);
        cmd.Parameters.AddWithValue("$m", msg.Message);
        cmd.Parameters.AddWithValue("$c", DateTime.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<List<ContactMessage>> GetContactMessagesAsync(int limit = 50, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT Id, Name, Email, Subject, Message, IsRead, CreatedAt
            FROM ContactMessages ORDER BY Id DESC LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);

        var list = new List<ContactMessage>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            list.Add(new ContactMessage
            {
                Id = reader.GetInt64(0),
                Name = reader.GetString(1),
                Email = reader.GetString(2),
                Subject = reader.GetString(3),
                Message = reader.GetString(4),
                IsRead = reader.GetInt64(5) == 1,
                CreatedAt = DateTime.Parse(reader.GetString(6), null, DateTimeStyles.RoundtripKind)
            });
        }
        return list;
    }

    public async Task MarkMessageReadAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE ContactMessages SET IsRead = 1 WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteContactMessageAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM ContactMessages WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // --- Admin Auth & Stats ---

    public async Task<AdminUser?> GetAdminUserAsync(string username, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Id, Username, PasswordHash, CreatedAt, LastLoginAt FROM AdminUsers WHERE Username = $u LIMIT 1;";
        cmd.Parameters.AddWithValue("$u", username);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return null;
        return new AdminUser
        {
            Id = reader.GetInt64(0),
            Username = reader.GetString(1),
            PasswordHash = reader.GetString(2),
            CreatedAt = DateTime.Parse(reader.GetString(3), null, DateTimeStyles.RoundtripKind),
            LastLoginAt = reader.IsDBNull(4) ? null : DateTime.Parse(reader.GetString(4), null, DateTimeStyles.RoundtripKind)
        };
    }

    public async Task UpdateAdminLastLoginAsync(long id, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE AdminUsers SET LastLoginAt = $t WHERE Id = $id;";
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("O"));
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task UpdateAdminPasswordAsync(string username, string newPasswordHash, CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE AdminUsers SET PasswordHash = $h WHERE Username = $u;";
        cmd.Parameters.AddWithValue("$h", newPasswordHash);
        cmd.Parameters.AddWithValue("$u", username);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<SiteStats> GetSiteStatsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT
                (SELECT COUNT(*) FROM Videos WHERE IsPublic = 1),
                (SELECT COUNT(*) FROM Videos WHERE IsPublic = 0),
                (SELECT COALESCE(SUM(ViewCount), 0) FROM Videos WHERE IsPublic = 1),
                (SELECT COALESCE(SUM(LocalViews), 0) FROM Videos WHERE IsPublic = 1),
                (SELECT COUNT(*) FROM Advertisements),
                (SELECT COUNT(*) FROM Advertisements WHERE IsEnabled = 1),
                (SELECT COUNT(DISTINCT CategorySlug) FROM Videos WHERE IsPublic = 1),
                (SELECT COUNT(*) FROM ContactMessages WHERE IsRead = 0);
            """;

        var stats = new SiteStats();
        await using (var reader = await cmd.ExecuteReaderAsync(ct))
        {
            if (await reader.ReadAsync(ct))
            {
                stats.TotalPublicVideos = reader.GetInt32(0);
                stats.TotalHiddenVideos = reader.GetInt32(1);
                stats.TotalYouTubeViews = reader.GetInt64(2);
                stats.TotalLocalViews = reader.GetInt64(3);
                stats.TotalAds = reader.GetInt32(4);
                stats.ActiveAds = reader.GetInt32(5);
                stats.TotalCategories = reader.GetInt32(6);
                stats.UnreadMessages = reader.GetInt32(7);
            }
        }
        var logs = await GetRecentSyncLogsAsync(1, ct);
        stats.LastSync = logs.FirstOrDefault();
        return stats;
    }

    public async Task<HashSet<string>> GetExistingVideoIdsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT YouTubeVideoId FROM Videos;";
        var set = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            set.Add(reader.GetString(0));
        return set;
    }

    public async Task<int> DeleteVideosNotInSetAsync(HashSet<string> validIds, CancellationToken ct = default)
    {
        if (validIds.Count == 0) return 0;
        await using var conn = await OpenConnectionAsync(ct);
        var toDelete = new List<string>();
        await using (var sel = conn.CreateCommand())
        {
            sel.CommandText = "SELECT YouTubeVideoId FROM Videos;";
            await using var reader = await sel.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetString(0);
                if (!validIds.Contains(id))
                    toDelete.Add(id);
            }
        }
        if (toDelete.Count == 0) return 0;

        await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
        foreach (var id in toDelete)
        {
            await using var del = conn.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM Videos WHERE YouTubeVideoId = $id;";
            del.Parameters.AddWithValue("$id", id);
            await del.ExecuteNonQueryAsync(ct);
        }
        await tx.CommitAsync(ct);
        return toDelete.Count;
    }

    public async Task<List<string>> GetAllPublicSlugsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenConnectionAsync(ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT Slug FROM Videos WHERE IsPublic = 1 ORDER BY PublishedAt DESC;";
        var list = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            list.Add(reader.GetString(0));
        return list;
    }
}

