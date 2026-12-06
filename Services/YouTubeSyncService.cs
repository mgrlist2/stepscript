using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using StepScripts.Data;
using StepScripts.Models;

namespace StepScripts.Services;

public sealed partial class YouTubeSyncService
{
    private readonly Database _db;
    private readonly IHttpClientFactory _httpFactory;
    private readonly ILogger<YouTubeSyncService> _logger;
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    private static readonly (string Slug, string Name, string[] Keywords)[] CategoryRules =
    [
        ("blox-fruits", "Blox Fruits", ["blox fruits", "bloxfruits", "blox fruit"]),
        ("arsenal", "Arsenal", ["arsenal"]),
        ("lumber-tycoon-2", "Lumber Tycoon 2", ["lumber tycoon", "lt2"]),
        ("fisch", "Fisch", ["fisch"]),
        ("adopt-me", "Adopt Me", ["adopt me"]),
        ("murder-mystery-2", "Murder Mystery 2", ["murder mystery", "mm2"]),
        ("doors", "Doors", ["doors script", "roblox doors", "[doors]"]),
        ("blade-ball", "Blade Ball", ["blade ball"]),
        ("pet-simulator-99", "Pet Simulator 99", ["pet simulator", "pet sim", "ps99"]),
        ("brookhaven-rp", "Brookhaven RP", ["brookhaven"]),
        ("tutorials-updates", "Tutorials & Updates", ["tutorial", "how to", "update", "executor", "fix", "showcase", "guide"])
    ];

    public YouTubeSyncService(Database db, IHttpClientFactory httpFactory, ILogger<YouTubeSyncService> logger)
    {
        _db = db;
        _httpFactory = httpFactory;
        _logger = logger;
    }

    public async Task<SyncLog> SyncChannelAsync(string triggerSource = "manual", bool fullImport = false, CancellationToken ct = default)
    {
        await _syncLock.WaitAsync(ct);
        var startedAt = DateTime.UtcNow;
        var added = 0;
        var updated = 0;
        var hidden = 0;
        var syncMode = "Public Feed";

        try
        {
            var settings = await _db.GetSettingsAsync(ct);
            var client = _httpFactory.CreateClient("YouTube");

            if (!string.IsNullOrWhiteSpace(settings.YouTubeApiKey))
            {
                syncMode = "YouTube Data API v3";
                var (channelId, uploadsPlaylistId) = await SyncChannelInfoApiAsync(client, settings, ct);
                if (string.IsNullOrWhiteSpace(uploadsPlaylistId))
                    throw new InvalidOperationException("Unable to locate uploads playlist for the configured YouTube channel.");

                var videoIds = await FetchUploadsPlaylistVideoIdsAsync(
                    client, settings.YouTubeApiKey, uploadsPlaylistId, fullImport ? 40 : 3, ct);

                foreach (var batch in videoIds.Chunk(50))
                {
                    var (bAdd, bUpd, bHid) = await FetchAndUpsertVideoDetailsApiAsync(client, settings.YouTubeApiKey, batch, ct);
                    added += bAdd;
                    updated += bUpd;
                    hidden += bHid;
                }

                if (fullImport && videoIds.Count >= 20)
                {
                    await _db.DeleteVideosNotInSetAsync(videoIds.ToHashSet(StringComparer.Ordinal), ct);
                    await _db.SaveSettingsDictAsync(new Dictionary<string, string> { ["LastFullImportChannelId"] = channelId }, ct);
                }

                // Refresh stats on older existing videos during incremental sync
                if (!fullImport && videoIds.Count > 0)
                {
                    var existing = await _db.QueryVideosAsync(page: 1, pageSize: 50, sort: "popular", ct: ct);
                    var extraIds = existing.Videos
                        .Select(v => v.YouTubeVideoId)
                        .Where(id => !videoIds.Contains(id))
                        .Take(50)
                        .ToArray();
                    if (extraIds.Length > 0)
                    {
                        var (eAdd, eUpd, eHid) = await FetchAndUpsertVideoDetailsApiAsync(client, settings.YouTubeApiKey, extraIds, ct);
                        added += eAdd;
                        updated += eUpd;
                        hidden += eHid;
                    }
                }
            }
            else
            {
                syncMode = "Public Feed Fallback";
                var channelId = await ResolveChannelInfoFallbackAsync(client, settings, ct);
                var videos = await FetchVideosFallbackAsync(client, channelId, fullImport, ct);

                foreach (var video in videos)
                {
                    var (a, u) = await _db.UpsertVideoAsync(video, ct);
                    if (a) added++;
                    else if (u) updated++;
                }

                if (fullImport && videos.Count >= 20)
                {
                    var validIds = videos.Select(v => v.YouTubeVideoId).ToHashSet(StringComparer.Ordinal);
                    await _db.DeleteVideosNotInSetAsync(validIds, ct);
                    await _db.SaveSettingsDictAsync(new Dictionary<string, string> { ["LastFullImportChannelId"] = channelId }, ct);
                }
            }

            var log = new SyncLog
            {
                TriggerSource = triggerSource,
                SyncMode = syncMode,
                Status = "success",
                VideosAdded = added,
                VideosUpdated = updated,
                VideosHidden = hidden,
                Message = $"Synced via {syncMode}: {added} added, {updated} updated, {hidden} hidden.",
                StartedAt = startedAt,
                CompletedAt = DateTime.UtcNow
            };
            await _db.AddSyncLogAsync(log, ct);
            return log;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "YouTube sync failed ({TriggerSource})", triggerSource);
            var log = new SyncLog
            {
                TriggerSource = triggerSource,
                SyncMode = syncMode,
                Status = "error",
                VideosAdded = added,
                VideosUpdated = updated,
                VideosHidden = hidden,
                Message = ex.Message,
                StartedAt = startedAt,
                CompletedAt = DateTime.UtcNow
            };
            await _db.AddSyncLogAsync(log, ct);
            return log;
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task<SyncLog> SyncSingleVideoAsync(string youtubeVideoId, string triggerSource = "websub", CancellationToken ct = default)
    {
        await _syncLock.WaitAsync(ct);
        var startedAt = DateTime.UtcNow;
        var added = 0;
        var updated = 0;
        var hidden = 0;
        var mode = "Public Feed";

        try
        {
            var settings = await _db.GetSettingsAsync(ct);
            var client = _httpFactory.CreateClient("YouTube");

            if (!string.IsNullOrWhiteSpace(settings.YouTubeApiKey))
            {
                mode = "YouTube Data API v3";
                (added, updated, hidden) = await FetchAndUpsertVideoDetailsApiAsync(client, settings.YouTubeApiKey, [youtubeVideoId], ct);
            }
            else
            {
                mode = "Public Feed Fallback";
                var video = await FetchSingleVideoFallbackAsync(client, youtubeVideoId, settings.ChannelId, ct);
                if (video is not null)
                {
                    var (a, u) = await _db.UpsertVideoAsync(video, ct);
                    if (a) added++;
                    else if (u) updated++;
                }
            }

            var log = new SyncLog
            {
                TriggerSource = triggerSource,
                SyncMode = mode,
                Status = "success",
                VideosAdded = added,
                VideosUpdated = updated,
                VideosHidden = hidden,
                Message = $"Single video {youtubeVideoId}: {added} added, {updated} updated, {hidden} hidden.",
                StartedAt = startedAt,
                CompletedAt = DateTime.UtcNow
            };
            await _db.AddSyncLogAsync(log, ct);
            return log;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Single video sync failed for {VideoId}", youtubeVideoId);
            var log = new SyncLog
            {
                TriggerSource = triggerSource,
                SyncMode = mode,
                Status = "error",
                Message = $"Video {youtubeVideoId}: {ex.Message}",
                StartedAt = startedAt,
                CompletedAt = DateTime.UtcNow
            };
            await _db.AddSyncLogAsync(log, ct);
            return log;
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task<(bool Accepted, string Message)> HandleWebSubNotificationAsync(
        string xmlBody, string? signatureHeader, CancellationToken ct = default)
    {
        var settings = await _db.GetSettingsAsync(ct);
        if (!string.IsNullOrWhiteSpace(settings.WebSubSecret) && !string.IsNullOrWhiteSpace(signatureHeader))
        {
            if (!VerifyHubSignature(xmlBody, signatureHeader, settings.WebSubSecret))
            {
                _logger.LogWarning("Rejected WebSub notification due to invalid X-Hub-Signature");
                return (false, "Invalid signature");
            }
        }

        try
        {
            var doc = XDocument.Parse(xmlBody);
            XNamespace atom = "http://www.w3.org/2005/Atom";
            XNamespace yt = "http://www.youtube.com/xml/schemas/2015";
            XNamespace at = "http://purl.org/atompub/tombstones/1.0";

            var deletedEntries = doc.Descendants(at + "deleted-entry").ToList();
            foreach (var del in deletedEntries)
            {
                var refAttr = del.Attribute("ref")?.Value ?? string.Empty;
                if (refAttr.StartsWith("yt:video:", StringComparison.OrdinalIgnoreCase))
                {
                    var vid = refAttr["yt:video:".Length..];
                    await _db.MarkVideoHiddenAsync(vid, ct);
                    await _db.AddSyncLogAsync(new SyncLog
                    {
                        TriggerSource = "websub",
                        SyncMode = "WebSub Push",
                        Status = "success",
                        VideosHidden = 1,
                        Message = $"Marked deleted/private video {vid} as hidden.",
                        StartedAt = DateTime.UtcNow,
                        CompletedAt = DateTime.UtcNow
                    }, ct);
                }
            }

            var entries = doc.Descendants(atom + "entry").ToList();
            foreach (var entry in entries)
            {
                var videoId = entry.Element(yt + "videoId")?.Value?.Trim();
                var channelId = entry.Element(yt + "channelId")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(videoId)) continue;

                if (!string.IsNullOrWhiteSpace(settings.ChannelId)
                    && !string.IsNullOrWhiteSpace(channelId)
                    && !string.Equals(channelId, settings.ChannelId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                await SyncSingleVideoAsync(videoId, "websub", ct);
            }

            return (true, $"Processed {entries.Count} entry(ies) and {deletedEntries.Count} deletion(s).");
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error parsing WebSub Atom XML");
            return (false, ex.Message);
        }
    }

    public async Task<(bool Ok, string Message)> SubscribeWebSubAsync(CancellationToken ct = default)
    {
        var settings = await _db.GetSettingsAsync(ct);
        if (string.IsNullOrWhiteSpace(settings.SiteBaseUrl))
        {
            await _db.SaveSettingsDictAsync(new Dictionary<string, string>
            {
                ["WebSubStatus"] = "Configure public Site Base URL to enable WebSub push notifications"
            }, ct);
            return (false, "Site Base URL must be set to a publicly reachable URL (e.g. https://yourdomain.com) for YouTube WebSub.");
        }

        if (string.IsNullOrWhiteSpace(settings.ChannelId))
            return (false, "Channel ID is not resolved yet. Run a sync first.");

        var baseUrl = settings.SiteBaseUrl.TrimEnd('/');
        var callback = $"{baseUrl}/api/youtube/websub";
        var topic = $"https://www.youtube.com/xml/feeds/videos.xml?channel_id={settings.ChannelId}";

        var form = new Dictionary<string, string>
        {
            ["hub.callback"] = callback,
            ["hub.topic"] = topic,
            ["hub.verify"] = "async",
            ["hub.mode"] = "subscribe",
            ["hub.verify_token"] = settings.WebSubVerifyToken,
            ["hub.secret"] = settings.WebSubSecret,
            ["hub.lease_seconds"] = "432000"
        };

        var client = _httpFactory.CreateClient("YouTube");
        using var content = new FormUrlEncodedContent(form);
        using var resp = await client.PostAsync("https://pubsubhubbub.appspot.com/subscribe", content, ct);
        var body = await resp.Content.ReadAsStringAsync(ct);

        if (resp.IsSuccessStatusCode)
        {
            await _db.SaveSettingsDictAsync(new Dictionary<string, string>
            {
                ["WebSubStatus"] = "Verification Pending / Subscribed",
                ["WebSubLastSubscribedAt"] = DateTime.UtcNow.ToString("O")
            }, ct);
            return (true, "WebSub subscription request accepted by Google PubSubHubbub hub.");
        }

        await _db.SaveSettingsDictAsync(new Dictionary<string, string>
        {
            ["WebSubStatus"] = $"Hub Error ({(int)resp.StatusCode})"
        }, ct);
        return (false, $"Hub returned {(int)resp.StatusCode}: {body}");
    }

    // --- Official YouTube Data API v3 Helpers ---

    private async Task<(string ChannelId, string UploadsPlaylistId)> SyncChannelInfoApiAsync(
        HttpClient client, SiteSettings settings, CancellationToken ct)
    {
        var handle = NormalizeHandle(settings.ChannelHandle);
        var cleanId = NormalizeChannelId(settings.ChannelId);
        var query = !string.IsNullOrWhiteSpace(handle)
            ? $"forHandle={Uri.EscapeDataString(handle.StartsWith('@') ? handle : "@" + handle)}"
            : $"id={Uri.EscapeDataString(cleanId)}";

        var url = $"https://www.googleapis.com/youtube/v3/channels?part=snippet,contentDetails,statistics,brandingSettings&{query}&key={Uri.EscapeDataString(settings.YouTubeApiKey)}";
        using var resp = await client.GetAsync(url, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);

        static bool HasItems(string j)
        {
            try
            {
                using var d = JsonDocument.Parse(j);
                return d.RootElement.TryGetProperty("items", out var it) && it.GetArrayLength() > 0;
            }
            catch { return false; }
        }

        if (!resp.IsSuccessStatusCode || !HasItems(json))
        {
            if (!string.IsNullOrWhiteSpace(cleanId) && query.StartsWith("forHandle", StringComparison.Ordinal))
            {
                url = $"https://www.googleapis.com/youtube/v3/channels?part=snippet,contentDetails,statistics,brandingSettings&id={Uri.EscapeDataString(cleanId)}&key={Uri.EscapeDataString(settings.YouTubeApiKey)}";
                using var resp2 = await client.GetAsync(url, ct);
                json = await resp2.Content.ReadAsStringAsync(ct);
                if (!resp2.IsSuccessStatusCode)
                    throw new InvalidOperationException($"YouTube Data API error {(int)resp2.StatusCode}: {ExtractApiError(json)}");
            }
            else if (!resp.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"YouTube Data API error {(int)resp.StatusCode}: {ExtractApiError(json)}");
            }
        }

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.GetArrayLength() == 0)
            throw new InvalidOperationException($"YouTube channel '{settings.ChannelHandle}' was not found.");

        var item = items[0];
        var channelId = item.GetProperty("id").GetString() ?? settings.ChannelId;
        var snippet = item.GetProperty("snippet");
        var title = snippet.GetProperty("title").GetString() ?? settings.ChannelTitle;
        var avatar = PickBestJsonThumbnail(snippet.GetProperty("thumbnails")).Url;

        var subsText = settings.ChannelSubscribers;
        if (item.TryGetProperty("statistics", out var stats) &&
            stats.TryGetProperty("subscriberCount", out var subEl) &&
            long.TryParse(subEl.GetString(), out var subs))
        {
            subsText = $"{FormatCompactNumber(subs)} Subscribers";
        }

        var bannerUrl = settings.ChannelBannerUrl;
        if (item.TryGetProperty("brandingSettings", out var brand) &&
            brand.TryGetProperty("image", out var img) &&
            img.TryGetProperty("bannerExternalUrl", out var bannerEl) &&
            !string.IsNullOrWhiteSpace(bannerEl.GetString()))
        {
            bannerUrl = bannerEl.GetString()! + "=w2120-fcrop64=1,00005a57ffffa5a8-k-c0xffffffff-no-nd-rj";
        }

        var uploadsPlaylist = item.GetProperty("contentDetails")
            .GetProperty("relatedPlaylists")
            .GetProperty("uploads")
            .GetString() ?? string.Empty;

        await _db.SaveSettingsDictAsync(new Dictionary<string, string>
        {
            ["ChannelId"] = channelId,
            ["ChannelTitle"] = title,
            ["ChannelSubscribers"] = subsText,
            ["ChannelLogoUrl"] = string.IsNullOrWhiteSpace(avatar) ? settings.ChannelLogoUrl : avatar,
            ["ChannelBannerUrl"] = bannerUrl
        }, ct);

        return (channelId, uploadsPlaylist);
    }

    private static async Task<List<string>> FetchUploadsPlaylistVideoIdsAsync(
        HttpClient client, string apiKey, string playlistId, int maxPages, CancellationToken ct)
    {
        var ids = new List<string>();
        string? pageToken = null;

        for (var p = 0; p < maxPages; p++)
        {
            var url = $"https://www.googleapis.com/youtube/v3/playlistItems?part=contentDetails&maxResults=50&playlistId={Uri.EscapeDataString(playlistId)}&key={Uri.EscapeDataString(apiKey)}";
            if (!string.IsNullOrWhiteSpace(pageToken))
                url += $"&pageToken={Uri.EscapeDataString(pageToken)}";

            using var resp = await client.GetAsync(url, ct);
            var json = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode)
                throw new InvalidOperationException($"YouTube playlistItems error {(int)resp.StatusCode}: {ExtractApiError(json)}");

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("items", out var items))
            {
                foreach (var item in items.EnumerateArray())
                {
                    if (item.TryGetProperty("contentDetails", out var cd) &&
                        cd.TryGetProperty("videoId", out var vidEl))
                    {
                        var vid = vidEl.GetString();
                        if (!string.IsNullOrWhiteSpace(vid) && !ids.Contains(vid))
                            ids.Add(vid);
                    }
                }
            }

            if (doc.RootElement.TryGetProperty("nextPageToken", out var npt) && !string.IsNullOrWhiteSpace(npt.GetString()))
                pageToken = npt.GetString();
            else
                break;
        }

        return ids;
    }

    private async Task<(int Added, int Updated, int Hidden)> FetchAndUpsertVideoDetailsApiAsync(
        HttpClient client, string apiKey, string[] videoIds, CancellationToken ct)
    {
        var added = 0;
        var updated = 0;
        var hidden = 0;

        var url = $"https://www.googleapis.com/youtube/v3/videos?part=snippet,contentDetails,statistics,status&id={Uri.EscapeDataString(string.Join(",", videoIds))}&key={Uri.EscapeDataString(apiKey)}";
        using var resp = await client.GetAsync(url, ct);
        var json = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
            throw new InvalidOperationException($"YouTube videos.list error {(int)resp.StatusCode}: {ExtractApiError(json)}");

        using var doc = JsonDocument.Parse(json);
        var returnedIds = new HashSet<string>(StringComparer.Ordinal);

        if (doc.RootElement.TryGetProperty("items", out var items))
        {
            foreach (var item in items.EnumerateArray())
            {
                var vid = item.GetProperty("id").GetString() ?? "";
                if (string.IsNullOrWhiteSpace(vid)) continue;
                returnedIds.Add(vid);

                var privacy = item.TryGetProperty("status", out var st) && st.TryGetProperty("privacyStatus", out var ps)
                    ? ps.GetString() ?? "public"
                    : "public";

                if (!string.Equals(privacy, "public", StringComparison.OrdinalIgnoreCase))
                {
                    await _db.MarkVideoHiddenAsync(vid, ct);
                    hidden++;
                    continue;
                }

                var snippet = item.GetProperty("snippet");
                var title = snippet.GetProperty("title").GetString() ?? "Untitled Video";
                var description = snippet.TryGetProperty("description", out var descEl) ? descEl.GetString() ?? "" : "";
                var publishedStr = snippet.GetProperty("publishedAt").GetString() ?? DateTime.UtcNow.ToString("O");
                var publishedAt = DateTime.Parse(publishedStr, null, DateTimeStyles.RoundtripKind);
                var (thumbUrl, thumbQuality) = PickBestJsonThumbnail(snippet.GetProperty("thumbnails"));

                var tags = "";
                if (snippet.TryGetProperty("tags", out var tagsEl) && tagsEl.ValueKind == JsonValueKind.Array)
                {
                    tags = string.Join(", ", tagsEl.EnumerateArray().Select(t => t.GetString()).Where(t => !string.IsNullOrWhiteSpace(t)).Take(12));
                }

                var durationIso = item.TryGetProperty("contentDetails", out var cd) && cd.TryGetProperty("duration", out var durEl)
                    ? durEl.GetString() ?? "" : "";
                var durationFormatted = FormatIsoDuration(durationIso);

                long viewCount = 0;
                long likeCount = 0;
                if (item.TryGetProperty("statistics", out var stats))
                {
                    if (stats.TryGetProperty("viewCount", out var vc)) long.TryParse(vc.GetString(), out viewCount);
                    if (stats.TryGetProperty("likeCount", out var lc)) long.TryParse(lc.GetString(), out likeCount);
                }

                var (catSlug, catName) = CategorizeVideo(title, description, tags);

                var post = new VideoPost
                {
                    YouTubeVideoId = vid,
                    Slug = BuildSeoSlug(title, vid),
                    Title = title,
                    Description = description,
                    ThumbnailUrl = thumbUrl,
                    ThumbnailQuality = thumbQuality,
                    VideoUrl = $"https://www.youtube.com/watch?v={vid}",
                    EmbedUrl = $"https://www.youtube.com/embed/{vid}",
                    PublishedAt = publishedAt,
                    DurationIso = durationIso,
                    DurationFormatted = durationFormatted,
                    ViewCount = viewCount,
                    LikeCount = likeCount,
                    CategorySlug = catSlug,
                    CategoryName = catName,
                    Tags = tags,
                    IsPublic = true
                };

                var (a, u) = await _db.UpsertVideoAsync(post, ct);
                if (a) added++;
                else if (u) updated++;
            }
        }

        // Hide any requested video ID that YouTube no longer returns
        foreach (var reqId in videoIds)
        {
            if (!returnedIds.Contains(reqId))
            {
                await _db.MarkVideoHiddenAsync(reqId, ct);
                hidden++;
            }
        }

        return (added, updated, hidden);
    }

    // --- Public Feed Fallback Helpers (when API key is not configured yet) ---

    private async Task<string> ResolveChannelInfoFallbackAsync(HttpClient client, SiteSettings settings, CancellationToken ct)
    {
        var cleanChannelId = NormalizeChannelId(settings.ChannelId);
        var cleanHandle = NormalizeHandle(settings.ChannelHandle);

        string? html = null;
        if (!string.IsNullOrWhiteSpace(cleanHandle))
        {
            var handleUrl = $"https://www.youtube.com/{(cleanHandle.StartsWith('@') ? cleanHandle : "@" + cleanHandle)}";
            using var req = new HttpRequestMessage(HttpMethod.Get, handleUrl);
            req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
            using var resp = await client.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
                html = await resp.Content.ReadAsStringAsync(ct);
        }

        // Fall back to /channel/{UC...} if handle returned 404 or was blank
        if (string.IsNullOrWhiteSpace(html) && !string.IsNullOrWhiteSpace(cleanChannelId))
        {
            using var req2 = new HttpRequestMessage(HttpMethod.Get, $"https://www.youtube.com/channel/{cleanChannelId}");
            req2.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
            using var resp2 = await client.SendAsync(req2, ct);
            if (resp2.IsSuccessStatusCode)
                html = await resp2.Content.ReadAsStringAsync(ct);
        }

        if (string.IsNullOrWhiteSpace(html))
            return cleanChannelId;

        var channelId = ExtractChannelIdFromHtml(html);
        if (string.IsNullOrWhiteSpace(channelId))
            channelId = cleanChannelId;

        var updates = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(channelId))
            updates["ChannelId"] = channelId;

        var vanityMatch = VanityHandleRegex().Match(html);
        if (vanityMatch.Success)
            updates["ChannelHandle"] = vanityMatch.Groups[1].Value;
        else if (!string.IsNullOrWhiteSpace(cleanHandle))
            updates["ChannelHandle"] = cleanHandle;

        var titleMatch = OgTitleRegex().Match(html);
        if (titleMatch.Success)
            updates["ChannelTitle"] = WebUtility.HtmlDecode(titleMatch.Groups[1].Value);

        var avatarMatch = OgImageRegex().Match(html);
        if (avatarMatch.Success && !string.Equals(settings.ChannelLogoUrl, "/images/channel-logo.png", StringComparison.OrdinalIgnoreCase))
            updates["ChannelLogoUrl"] = "/images/channel-logo.png";

        var subMatch = SubscriberCountRegex().Match(html);
        if (subMatch.Success)
            updates["ChannelSubscribers"] = WebUtility.HtmlDecode(subMatch.Groups[1].Value);

        var bannerMatch = BannerUrlRegex().Match(html);
        if (bannerMatch.Success)
            updates["ChannelBannerUrl"] = bannerMatch.Groups[1].Value.Replace("\\u0026", "&");

        if (updates.Count > 0)
            await _db.SaveSettingsDictAsync(updates, ct);

        return channelId;
    }

    private static string ExtractChannelIdFromHtml(string html)
    {
        var ext = ExternalIdRegex().Match(html);
        if (ext.Success) return ext.Groups[1].Value;
        var meta = MetaIdentifierRegex().Match(html);
        if (meta.Success) return meta.Groups[1].Value;
        var canon = CanonicalChannelRegex().Match(html);
        if (canon.Success) return canon.Groups[1].Value;
        return string.Empty;
    }

    private static string NormalizeChannelId(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = raw.Trim();
        var idx = s.IndexOf("/channel/", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0) s = s[(idx + "/channel/".Length)..];
        var qIdx = s.IndexOfAny(['?', '/', '&', '#']);
        if (qIdx >= 0) s = s[..qIdx];
        return s.Trim();
    }

    private static string NormalizeHandle(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        var s = raw.Trim();
        if (s.Contains("/channel/", StringComparison.OrdinalIgnoreCase)) return string.Empty;
        var atIdx = s.IndexOf('@');
        if (atIdx >= 0)
        {
            s = s[atIdx..];
            var qIdx = s.IndexOfAny(['?', '/', '&', '#']);
            if (qIdx >= 0) s = s[..qIdx];
            return s.Trim();
        }
        return s.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? string.Empty : s;
    }

    private async Task<List<VideoPost>> FetchVideosFallbackAsync(HttpClient client, string channelId, bool fetchChannelTab, CancellationToken ct)
    {
        var results = new System.Collections.Concurrent.ConcurrentDictionary<string, VideoPost>(StringComparer.Ordinal);
        var existingDbIds = await _db.GetExistingVideoIdsAsync(ct);

        // 1. Official YouTube Atom RSS feed (has full descriptions & exact ISO timestamps for latest 15 videos)
        var rssUrl = $"https://www.youtube.com/feeds/videos.xml?channel_id={Uri.EscapeDataString(channelId)}";
        using (var rssResp = await client.GetAsync(rssUrl, ct))
        {
            if (rssResp.IsSuccessStatusCode)
            {
                var xml = await rssResp.Content.ReadAsStringAsync(ct);
                var doc = XDocument.Parse(xml);
                XNamespace atom = "http://www.w3.org/2005/Atom";
                XNamespace yt = "http://www.youtube.com/xml/schemas/2015";
                XNamespace media = "http://search.yahoo.com/mrss/";

                foreach (var entry in doc.Descendants(atom + "entry"))
                {
                    var vid = entry.Element(yt + "videoId")?.Value?.Trim();
                    if (string.IsNullOrWhiteSpace(vid)) continue;

                    var title = entry.Element(atom + "title")?.Value?.Trim() ?? "Untitled Video";
                    var pubStr = entry.Element(atom + "published")?.Value?.Trim();
                    var publishedAt = DateTime.TryParse(pubStr, null, DateTimeStyles.RoundtripKind, out var dt)
                        ? dt : DateTime.UtcNow;

                    var mediaGroup = entry.Element(media + "group");
                    var desc = mediaGroup?.Element(media + "description")?.Value ?? "";
                    var viewsAttr = mediaGroup?.Element(media + "community")?.Element(media + "statistics")?.Attribute("views")?.Value;
                    long.TryParse(viewsAttr, out var atomViews);
                    var (thumbUrl, thumbQuality) = await ResolveFastThumbnailAsync(client, vid, ct);
                    var (catSlug, catName) = CategorizeVideo(title, desc, "");

                    results[vid] = new VideoPost
                    {
                        YouTubeVideoId = vid,
                        Slug = BuildSeoSlug(title, vid),
                        Title = title,
                        Description = desc,
                        ThumbnailUrl = thumbUrl,
                        ThumbnailQuality = thumbQuality,
                        VideoUrl = $"https://www.youtube.com/watch?v={vid}",
                        EmbedUrl = $"https://www.youtube.com/embed/{vid}",
                        PublishedAt = publishedAt,
                        ViewCount = atomViews,
                        CategorySlug = catSlug,
                        CategoryName = catName,
                        IsPublic = true
                    };
                }
            }
        }

        // 2. Paginate channel /videos (and /shorts on fullImport) via YouTube InnerTube continuation tokens
        var discovered = new List<(string VideoId, string Title, long Views, string Duration)>();
        var maxPages = fetchChannelTab ? 35 : 2;
        await CollectChannelTabVideosAsync(client, $"https://www.youtube.com/channel/{channelId}/videos", maxPages, discovered, ct);
        if (fetchChannelTab)
            await CollectChannelTabVideosAsync(client, $"https://www.youtube.com/channel/{channelId}/shorts", 15, discovered, ct);

        // Deduplicate preserving discovery order (newest first)
        var uniqueItems = new List<(string VideoId, string Title, long Views, string Duration, int OrderIndex)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in discovered)
        {
            if (seen.Add(item.VideoId))
                uniqueItems.Add((item.VideoId, item.Title, item.Views, item.Duration, uniqueItems.Count));
        }

        // Enrich RSS entries with views/duration, and fetch metadata in parallel for older/new videos
        var toFetchWatch = new List<(string VideoId, string Title, long Views, string Duration, int OrderIndex)>();
        foreach (var item in uniqueItems)
        {
            if (results.TryGetValue(item.VideoId, out var existing))
            {
                existing.ViewCount = Math.Max(existing.ViewCount, item.Views);
                if (!string.IsNullOrWhiteSpace(item.Duration))
                    existing.DurationFormatted = item.Duration;
            }
            else if (existingDbIds.Contains(item.VideoId) && !fetchChannelTab)
            {
                // Already in SQLite: update basic stats cleanly without extra watch-page round-trips
                var (catSlug, catName) = CategorizeVideo(item.Title, "", "");
                results[item.VideoId] = new VideoPost
                {
                    YouTubeVideoId = item.VideoId,
                    Slug = BuildSeoSlug(item.Title, item.VideoId),
                    Title = item.Title,
                    ThumbnailUrl = $"https://i.ytimg.com/vi/{item.VideoId}/hqdefault.jpg",
                    ThumbnailQuality = "high",
                    VideoUrl = $"https://www.youtube.com/watch?v={item.VideoId}",
                    EmbedUrl = $"https://www.youtube.com/embed/{item.VideoId}",
                    PublishedAt = DateTime.UtcNow.AddHours(-item.OrderIndex),
                    DurationFormatted = item.Duration,
                    ViewCount = item.Views,
                    CategorySlug = catSlug,
                    CategoryName = catName,
                    IsPublic = true
                };
            }
            else
            {
                toFetchWatch.Add(item);
            }
        }

        if (toFetchWatch.Count > 0)
        {
            using var gate = new SemaphoreSlim(10, 10);
            var tasks = toFetchWatch.Select(async item =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    var watchMeta = await FetchWatchPageMetadataAsync(client, item.VideoId, ct);
                    var desc = watchMeta.Description;
                    var pubAt = watchMeta.PublishedAt ?? DateTime.UtcNow.AddDays(-item.OrderIndex);
                    var (thumbUrl, thumbQuality) = await ResolveFastThumbnailAsync(client, item.VideoId, ct);
                    var finalTitle = string.IsNullOrWhiteSpace(watchMeta.Title) ? item.Title : watchMeta.Title;
                    var (catSlug, catName) = CategorizeVideo(finalTitle, desc, watchMeta.Tags);

                    results[item.VideoId] = new VideoPost
                    {
                        YouTubeVideoId = item.VideoId,
                        Slug = BuildSeoSlug(finalTitle, item.VideoId),
                        Title = finalTitle,
                        Description = desc,
                        ThumbnailUrl = thumbUrl,
                        ThumbnailQuality = thumbQuality,
                        VideoUrl = $"https://www.youtube.com/watch?v={item.VideoId}",
                        EmbedUrl = $"https://www.youtube.com/embed/{item.VideoId}",
                        PublishedAt = pubAt,
                        DurationFormatted = item.Duration,
                        ViewCount = Math.Max(item.Views, watchMeta.ViewCount),
                        CategorySlug = catSlug,
                        CategoryName = catName,
                        Tags = watchMeta.Tags,
                        IsPublic = true
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Non-fatal error enriching video {VideoId}", item.VideoId);
                }
                finally
                {
                    gate.Release();
                }
            });
            await Task.WhenAll(tasks);
        }

        return results.Values.OrderByDescending(v => v.PublishedAt).ToList();
    }

    private async Task CollectChannelTabVideosAsync(
        HttpClient client,
        string tabUrl,
        int maxPages,
        List<(string VideoId, string Title, long Views, string Duration)> output,
        CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, tabUrl);
            req.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");
            using var resp = await client.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode) return;

            var html = await resp.Content.ReadAsStringAsync(ct);
            var jsonStr = ExtractYtInitialDataJson(html);
            if (string.IsNullOrWhiteSpace(jsonStr)) return;

            string? continuationToken;
            using (var jdoc = JsonDocument.Parse(jsonStr))
            {
                CollectFallbackChannelVideos(jdoc.RootElement, output);
                continuationToken = FindContinuationToken(jdoc.RootElement);
            }

            if (maxPages <= 1 || string.IsNullOrWhiteSpace(continuationToken))
                return;

            var apiKeyMatch = InnertubeKeyRegex().Match(html);
            var verMatch = InnertubeVerRegex().Match(html);
            if (!apiKeyMatch.Success) return;

            var innerKey = apiKeyMatch.Groups[1].Value;
            var clientVer = verMatch.Success ? verMatch.Groups[1].Value : "2.20261203.03.00";

            for (var page = 1; page < maxPages && !string.IsNullOrWhiteSpace(continuationToken); page++)
            {
                var payload = JsonSerializer.Serialize(new
                {
                    context = new
                    {
                        client = new
                        {
                            clientName = "WEB",
                            clientVersion = clientVer
                        }
                    },
                    continuation = continuationToken
                });

                using var postReq = new HttpRequestMessage(HttpMethod.Post, $"https://www.youtube.com/youtubei/v1/browse?key={Uri.EscapeDataString(innerKey)}");
                postReq.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                postReq.Headers.TryAddWithoutValidation("Accept-Language", "en-US,en;q=0.9");

                using var postResp = await client.SendAsync(postReq, ct);
                if (!postResp.IsSuccessStatusCode) break;

                var respJson = await postResp.Content.ReadAsStringAsync(ct);
                using var cdoc = JsonDocument.Parse(respJson);
                var before = output.Count;
                CollectFallbackChannelVideos(cdoc.RootElement, output);
                if (output.Count == before) break;

                continuationToken = FindContinuationToken(cdoc.RootElement);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Non-fatal error collecting tab {TabUrl}", tabUrl);
        }
    }

    private static async Task<(string Url, string Quality)> ResolveFastThumbnailAsync(
        HttpClient client, string videoId, CancellationToken ct)
    {
        var maxres = $"https://i.ytimg.com/vi/{videoId}/maxresdefault.jpg";
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Head, maxres);
            using var resp = await client.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
                return (maxres, "maxres");
        }
        catch { }
        return ($"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg", "high");
    }

    private static string? FindContinuationToken(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("continuationCommand", out var cc) &&
                cc.TryGetProperty("token", out var tokEl))
            {
                var tok = tokEl.GetString();
                if (!string.IsNullOrWhiteSpace(tok)) return tok;
            }
            foreach (var prop in el.EnumerateObject())
            {
                var found = FindContinuationToken(prop.Value);
                if (!string.IsNullOrWhiteSpace(found)) return found;
            }
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
            {
                var found = FindContinuationToken(item);
                if (!string.IsNullOrWhiteSpace(found)) return found;
            }
        }
        return null;
    }

    private async Task<VideoPost?> FetchSingleVideoFallbackAsync(HttpClient client, string vid, string channelId, CancellationToken ct)
    {
        // Check Atom feed first for exact metadata
        var rssUrl = $"https://www.youtube.com/feeds/videos.xml?channel_id={Uri.EscapeDataString(channelId)}";
        using (var rssResp = await client.GetAsync(rssUrl, ct))
        {
            if (rssResp.IsSuccessStatusCode)
            {
                var xml = await rssResp.Content.ReadAsStringAsync(ct);
                var doc = XDocument.Parse(xml);
                XNamespace atom = "http://www.w3.org/2005/Atom";
                XNamespace yt = "http://www.youtube.com/xml/schemas/2015";
                XNamespace media = "http://search.yahoo.com/mrss/";

                var entry = doc.Descendants(atom + "entry")
                    .FirstOrDefault(e => string.Equals(e.Element(yt + "videoId")?.Value?.Trim(), vid, StringComparison.Ordinal));
                if (entry is not null)
                {
                    var title = entry.Element(atom + "title")?.Value?.Trim() ?? "Untitled Video";
                    var pubStr = entry.Element(atom + "published")?.Value?.Trim();
                    var publishedAt = DateTime.TryParse(pubStr, null, DateTimeStyles.RoundtripKind, out var dt) ? dt : DateTime.UtcNow;
                    var mediaGroup = entry.Element(media + "group");
                    var desc = mediaGroup?.Element(media + "description")?.Value ?? "";
                    var viewsAttr = mediaGroup?.Element(media + "community")?.Element(media + "statistics")?.Attribute("views")?.Value;
                    long.TryParse(viewsAttr, out var atomViews);
                    var (thumbUrl, thumbQuality) = await ResolveHighestYouTubeThumbAsync(client, vid, ct);
                    var (catSlug, catName) = CategorizeVideo(title, desc, "");

                    return new VideoPost
                    {
                        YouTubeVideoId = vid,
                        Slug = BuildSeoSlug(title, vid),
                        Title = title,
                        Description = desc,
                        ThumbnailUrl = thumbUrl,
                        ThumbnailQuality = thumbQuality,
                        VideoUrl = $"https://www.youtube.com/watch?v={vid}",
                        EmbedUrl = $"https://www.youtube.com/embed/{vid}",
                        PublishedAt = publishedAt,
                        ViewCount = atomViews,
                        CategorySlug = catSlug,
                        CategoryName = catName,
                        IsPublic = true
                    };
                }
            }
        }

        var watch = await FetchWatchPageMetadataAsync(client, vid, ct);
        if (string.IsNullOrWhiteSpace(watch.Title)) return null;

        var (tUrl, tQ) = await ResolveHighestYouTubeThumbAsync(client, vid, ct);
        var (cs, cn) = CategorizeVideo(watch.Title, watch.Description, watch.Tags);
        return new VideoPost
        {
            YouTubeVideoId = vid,
            Slug = BuildSeoSlug(watch.Title, vid),
            Title = watch.Title,
            Description = watch.Description,
            ThumbnailUrl = tUrl,
            ThumbnailQuality = tQ,
            VideoUrl = $"https://www.youtube.com/watch?v={vid}",
            EmbedUrl = $"https://www.youtube.com/embed/{vid}",
            PublishedAt = watch.PublishedAt ?? DateTime.UtcNow,
            ViewCount = watch.ViewCount,
            CategorySlug = cs,
            CategoryName = cn,
            Tags = watch.Tags,
            IsPublic = true
        };
    }

    private static async Task<(string Title, string Description, DateTime? PublishedAt, long ViewCount, string Tags)> FetchWatchPageMetadataAsync(
        HttpClient client, string vid, CancellationToken ct)
    {
        try
        {
            using var resp = await client.GetAsync($"https://www.youtube.com/watch?v={vid}", ct);
            if (!resp.IsSuccessStatusCode) return ("", "", null, 0, "");
            var html = await resp.Content.ReadAsStringAsync(ct);

            var titleMatch = OgTitleRegex().Match(html);
            var title = titleMatch.Success ? WebUtility.HtmlDecode(titleMatch.Groups[1].Value) : "";

            var desc = "";
            var views = 0L;
            DateTime? pubAt = null;
            var tags = "";

            var playerIdx = html.IndexOf("ytInitialPlayerResponse", StringComparison.Ordinal);
            if (playerIdx >= 0)
            {
                var braceStart = html.IndexOf('{', playerIdx);
                if (braceStart >= 0)
                {
                    var jsonSlice = ExtractBalancedJson(html, braceStart);
                    if (!string.IsNullOrWhiteSpace(jsonSlice))
                    {
                        using var doc = JsonDocument.Parse(jsonSlice);
                        if (doc.RootElement.TryGetProperty("videoDetails", out var vd))
                        {
                            if (vd.TryGetProperty("title", out var tEl) && !string.IsNullOrWhiteSpace(tEl.GetString()))
                                title = tEl.GetString()!;
                            if (vd.TryGetProperty("shortDescription", out var dEl))
                                desc = dEl.GetString() ?? "";
                            if (vd.TryGetProperty("viewCount", out var vEl))
                                long.TryParse(vEl.GetString(), out views);
                            if (vd.TryGetProperty("keywords", out var kwEl) && kwEl.ValueKind == JsonValueKind.Array)
                                tags = string.Join(", ", kwEl.EnumerateArray().Select(k => k.GetString()).Where(k => !string.IsNullOrWhiteSpace(k)).Take(12));
                        }
                        if (doc.RootElement.TryGetProperty("microformat", out var mf) &&
                            mf.TryGetProperty("playerMicroformatRenderer", out var pmr) &&
                            pmr.TryGetProperty("publishDate", out var pdEl) &&
                            DateTime.TryParse(pdEl.GetString(), out var parsedDate))
                        {
                            pubAt = parsedDate;
                        }
                    }
                }
            }

            return (title, desc, pubAt, views, tags);
        }
        catch
        {
            return ("", "", null, 0, "");
        }
    }

    private static async Task<(string Url, string Quality)> ResolveHighestYouTubeThumbAsync(
        HttpClient client, string videoId, CancellationToken ct)
    {
        var candidates = new (string File, string Quality)[]
        {
            ("maxresdefault.jpg", "maxres"),
            ("sddefault.jpg", "standard"),
            ("hqdefault.jpg", "high")
        };

        foreach (var (file, quality) in candidates)
        {
            var url = $"https://i.ytimg.com/vi/{videoId}/{file}";
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Head, url);
                using var resp = await client.SendAsync(req, ct);
                if (resp.IsSuccessStatusCode)
                    return (url, quality);
            }
            catch
            {
                // try next
            }
        }
        return ($"https://i.ytimg.com/vi/{videoId}/hqdefault.jpg", "high");
    }

    // --- Utility & Parsing Helpers ---

    private static (string Url, string Quality) PickBestJsonThumbnail(JsonElement thumbs)
    {
        foreach (var key in new[] { "maxres", "standard", "high", "medium", "default" })
        {
            if (thumbs.TryGetProperty(key, out var obj) && obj.TryGetProperty("url", out var urlEl))
            {
                var u = urlEl.GetString();
                if (!string.IsNullOrWhiteSpace(u)) return (u, key);
            }
        }
        return ("", "high");
    }

    public static (string Slug, string Name) CategorizeVideo(string title, string description, string tags)
    {
        var titleLower = title.ToLowerInvariant();
        foreach (var (slug, name, keywords) in CategoryRules)
        {
            if (slug == "tutorials-updates") continue;
            if (keywords.Any(k => titleLower.Contains(k, StringComparison.Ordinal)))
                return (slug, name);
        }

        var tagsLower = tags.ToLowerInvariant();
        foreach (var (slug, name, keywords) in CategoryRules)
        {
            if (slug == "tutorials-updates") continue;
            if (keywords.Any(k => tagsLower.Contains(k, StringComparison.Ordinal)))
                return (slug, name);
        }

        if (CategoryRules.Last().Keywords.Any(k => titleLower.Contains(k, StringComparison.Ordinal)))
            return ("tutorials-updates", "Tutorials & Updates");

        return ("roblox-scripts", "Roblox Scripts");
    }

    public static string BuildSeoSlug(string title, string videoId)
    {
        var clean = SlugStripRegex().Replace(title.ToLowerInvariant(), "-").Trim('-');
        clean = MultiDashRegex().Replace(clean, "-");
        if (clean.Length > 64)
            clean = clean[..64].TrimEnd('-');
        return string.IsNullOrWhiteSpace(clean) ? videoId : $"{clean}-{videoId}";
    }

    private static string FormatIsoDuration(string iso)
    {
        if (string.IsNullOrWhiteSpace(iso)) return "";
        try
        {
            var ts = XmlConvert.ToTimeSpan(iso);
            return ts.TotalHours >= 1
                ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
                : $"{ts.Minutes}:{ts.Seconds:D2}";
        }
        catch
        {
            return "";
        }
    }

    public static string FormatCompactNumber(long num) => num switch
    {
        >= 1_000_000_000 => $"{num / 1_000_000_000.0:0.#}B",
        >= 1_000_000 => $"{num / 1_000_000.0:0.#}M",
        >= 1_000 => $"{num / 1_000.0:0.#}K",
        _ => num.ToString("N0", CultureInfo.InvariantCulture)
    };

    private static bool VerifyHubSignature(string body, string signatureHeader, string secret)
    {
        if (!signatureHeader.StartsWith("sha1=", StringComparison.OrdinalIgnoreCase)) return false;
        var sigHex = signatureHeader["sha1=".Length..].Trim().ToLowerInvariant();
        using var hmac = new HMACSHA1(Encoding.UTF8.GetBytes(secret));
        var computed = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(body))).ToLowerInvariant();
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(sigHex),
            Encoding.UTF8.GetBytes(computed));
    }

    private static string ExtractApiError(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var err) &&
                err.TryGetProperty("message", out var msg))
                return msg.GetString() ?? json;
        }
        catch { }
        return json.Length > 240 ? json[..240] : json;
    }

    private static string? ExtractYtInitialDataJson(string html)
    {
        var marker = "var ytInitialData = ";
        var idx = html.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0)
        {
            marker = "ytInitialData = ";
            idx = html.IndexOf(marker, StringComparison.Ordinal);
        }
        if (idx < 0) return null;
        var brace = html.IndexOf('{', idx);
        return brace < 0 ? null : ExtractBalancedJson(html, brace);
    }

    private static string? ExtractBalancedJson(string text, int startIndex)
    {
        var depth = 0;
        var inString = false;
        var escaped = false;
        for (var i = startIndex; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (escaped) escaped = false;
                else if (c == '\\') escaped = true;
                else if (c == '"') inString = false;
            }
            else
            {
                if (c == '"') inString = true;
                else if (c == '{') depth++;
                else if (c == '}')
                {
                    depth--;
                    if (depth == 0)
                        return text[startIndex..(i + 1)];
                }
            }
        }
        return null;
    }

    private static void CollectFallbackChannelVideos(
        JsonElement el,
        List<(string VideoId, string Title, long Views, string Duration)> output)
    {
        if (el.ValueKind == JsonValueKind.Object)
        {
            if (el.TryGetProperty("videoRenderer", out var vr))
            {
                var vid = vr.TryGetProperty("videoId", out var vidEl) ? vidEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(vid))
                {
                    var title = ExtractRunText(vr, "title") ?? "Untitled Video";
                    var views = ParseApproxViewCount(ExtractSimpleOrRunText(vr, "viewCountText"));
                    var dur = ExtractSimpleOrRunText(vr, "lengthText") ?? "";
                    output.Add((vid, title, views, dur));
                }
            }
            if (el.TryGetProperty("lockupViewModel", out var lv))
            {
                var vid = lv.TryGetProperty("contentId", out var cidEl) ? cidEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(vid))
                {
                    // Fallback to badge animationActivationTargetId
                    if (lv.TryGetProperty("contentImage", out var ci) &&
                        ci.TryGetProperty("thumbnailViewModel", out var tvm) &&
                        tvm.TryGetProperty("overlays", out var ovs) && ovs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var ov in ovs.EnumerateArray())
                        {
                            if (ov.TryGetProperty("thumbnailBottomOverlayViewModel", out var bvm) &&
                                bvm.TryGetProperty("badges", out var badges) && badges.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var b in badges.EnumerateArray())
                                {
                                    if (b.TryGetProperty("thumbnailBadgeViewModel", out var tb) &&
                                        tb.TryGetProperty("animationActivationTargetId", out var tid))
                                    {
                                        vid = tid.GetString();
                                        break;
                                    }
                                }
                            }
                            if (!string.IsNullOrWhiteSpace(vid)) break;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(vid))
                {
                    var title = "Untitled Video";
                    long views = 0;
                    var dur = "";

                    if (lv.TryGetProperty("metadata", out var md) &&
                        md.TryGetProperty("lockupMetadataViewModel", out var lmd))
                    {
                        if (lmd.TryGetProperty("title", out var tObj) && tObj.TryGetProperty("content", out var tCon))
                            title = tCon.GetString() ?? title;

                        if (lmd.TryGetProperty("metadata", out var cmd) &&
                            cmd.TryGetProperty("contentMetadataViewModel", out var cmvm) &&
                            cmvm.TryGetProperty("metadataRows", out var rows) &&
                            rows.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var row in rows.EnumerateArray())
                            {
                                if (row.TryGetProperty("metadataParts", out var parts) && parts.ValueKind == JsonValueKind.Array)
                                {
                                    foreach (var part in parts.EnumerateArray())
                                    {
                                        var acc = part.TryGetProperty("accessibilityLabel", out var aEl) ? aEl.GetString() ?? "" : "";
                                        var txt = part.TryGetProperty("text", out var txtObj) && txtObj.TryGetProperty("content", out var cEl)
                                            ? cEl.GetString() ?? "" : "";
                                        if (acc.Contains("view", StringComparison.OrdinalIgnoreCase) || txt.Contains("view", StringComparison.OrdinalIgnoreCase))
                                            views = Math.Max(views, ParseApproxViewCount(txt));
                                    }
                                }
                            }
                        }
                    }

                    if (lv.TryGetProperty("contentImage", out var ci2) &&
                        ci2.TryGetProperty("thumbnailViewModel", out var tvm2) &&
                        tvm2.TryGetProperty("overlays", out var ovs2) && ovs2.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var ov in ovs2.EnumerateArray())
                        {
                            if (ov.TryGetProperty("thumbnailBottomOverlayViewModel", out var bvm) &&
                                bvm.TryGetProperty("badges", out var badges) && badges.ValueKind == JsonValueKind.Array)
                            {
                                foreach (var b in badges.EnumerateArray())
                                {
                                    if (b.TryGetProperty("thumbnailBadgeViewModel", out var tb) &&
                                        tb.TryGetProperty("text", out var durEl))
                                    {
                                        dur = durEl.GetString() ?? "";
                                        break;
                                    }
                                }
                            }
                            if (!string.IsNullOrWhiteSpace(dur)) break;
                        }
                    }

                    output.Add((vid, title, views, dur));
                }
            }

            if (el.TryGetProperty("shortsLockupViewModel", out var slv))
            {
                string? vid = null;
                if (slv.TryGetProperty("onTap", out var ot) &&
                    ot.TryGetProperty("innertubeCommand", out var ic) &&
                    ic.TryGetProperty("reelWatchEndpoint", out var rwe) &&
                    rwe.TryGetProperty("videoId", out var svid))
                {
                    vid = svid.GetString();
                }

                if (!string.IsNullOrWhiteSpace(vid))
                {
                    var title = "Short Video";
                    if (slv.TryGetProperty("overlayMetadata", out var om) &&
                        om.TryGetProperty("primaryText", out var pt) &&
                        pt.TryGetProperty("content", out var ptc))
                    {
                        title = ptc.GetString() ?? title;
                    }
                    else if (slv.TryGetProperty("accessibilityText", out var accEl))
                    {
                        var acc = accEl.GetString() ?? "";
                        var commaIdx = acc.LastIndexOf(',');
                        title = commaIdx > 0 ? acc[..commaIdx].Trim() : acc;
                    }
                    long views = 0;
                    if (slv.TryGetProperty("overlayMetadata", out var om2) &&
                        om2.TryGetProperty("secondaryText", out var st) &&
                        st.TryGetProperty("content", out var stc))
                    {
                        views = ParseApproxViewCount(stc.GetString());
                    }
                    output.Add((vid, title, views, "0:60"));
                }
            }

            foreach (var prop in el.EnumerateObject())
                CollectFallbackChannelVideos(prop.Value, output);
        }
        else if (el.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in el.EnumerateArray())
                CollectFallbackChannelVideos(item, output);
        }
    }

    private static string? ExtractRunText(JsonElement obj, string propName)
    {
        if (!obj.TryGetProperty(propName, out var el)) return null;
        if (el.TryGetProperty("runs", out var runs) && runs.ValueKind == JsonValueKind.Array)
            return string.Concat(runs.EnumerateArray().Select(r => r.TryGetProperty("text", out var t) ? t.GetString() : ""));
        if (el.TryGetProperty("simpleText", out var st))
            return st.GetString();
        return null;
    }

    private static string? ExtractSimpleOrRunText(JsonElement obj, string propName) => ExtractRunText(obj, propName);

    private static long ParseApproxViewCount(string? viewText)
    {
        if (string.IsNullOrWhiteSpace(viewText)) return 0;
        var m = ViewDigitsRegex().Match(viewText.Replace(",", ""));
        if (!m.Success) return 0;
        if (!double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val)) return 0;
        var suffix = m.Groups[2].Value.ToUpperInvariant();
        return suffix switch
        {
            "K" => (long)(val * 1_000),
            "M" => (long)(val * 1_000_000),
            "B" => (long)(val * 1_000_000_000),
            _ => (long)val
        };
    }

    [GeneratedRegex(@"""externalId"":""(UC[a-zA-Z0-9_-]{22})""")]
    private static partial Regex ExternalIdRegex();

    [GeneratedRegex(@"<meta itemprop=""identifier"" content=""(UC[a-zA-Z0-9_-]{22})""")]
    private static partial Regex MetaIdentifierRegex();

    [GeneratedRegex(@"<link rel=""canonical"" href=""https://www\.youtube\.com/channel/(UC[a-zA-Z0-9_-]{22})""")]
    private static partial Regex CanonicalChannelRegex();

    [GeneratedRegex(@"""vanityChannelUrl"":""https?://www\.youtube\.com/(@[^""]+)""")]
    private static partial Regex VanityHandleRegex();

    [GeneratedRegex(@"""INNERTUBE_API_KEY""\s*:\s*""([^""]+)""")]
    private static partial Regex InnertubeKeyRegex();

    [GeneratedRegex(@"""INNERTUBE_CLIENT_VERSION""\s*:\s*""([^""]+)""")]
    private static partial Regex InnertubeVerRegex();

    [GeneratedRegex(@"<meta property=""og:title"" content=""([^""]+)""")]
    private static partial Regex OgTitleRegex();

    [GeneratedRegex(@"<meta property=""og:image"" content=""([^""]+)""")]
    private static partial Regex OgImageRegex();

    [GeneratedRegex(@"""subscriberCountText"":\{[^}]*""simpleText"":""([^""]+)""")]
    private static partial Regex SubscriberCountRegex();

    [GeneratedRegex(@"""banner"":\{""thumbnails"":\[\{""url"":""([^""]+)""")]
    private static partial Regex BannerUrlRegex();

    [GeneratedRegex(@"[^a-z0-9]+")]
    private static partial Regex SlugStripRegex();

    [GeneratedRegex(@"-{2,}")]
    private static partial Regex MultiDashRegex();

    [GeneratedRegex(@"([\d.]+)\s*([KMB]?)", RegexOptions.IgnoreCase)]
    private static partial Regex ViewDigitsRegex();
}
