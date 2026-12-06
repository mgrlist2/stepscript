(function () {
  "use strict";

  // --- Theme Switcher (dark / color) matching StepScripts ---
  const defaultTheme = document.body.dataset.defaultTheme || "dark";
  const savedTheme = localStorage.getItem("stepscripts_theme") || defaultTheme;
  document.body.classList.remove("dark", "color");
  document.body.classList.add(savedTheme === "color" ? "color" : "dark");

  document.querySelectorAll("[data-theme-toggle]").forEach((btn) => {
    btn.addEventListener("click", () => {
      const next = document.body.classList.contains("color") ? "dark" : "color";
      document.body.classList.remove("dark", "color");
      document.body.classList.add(next);
      localStorage.setItem("stepscripts_theme", next);
      showToast(next === "color" ? "Aurora theme enabled" : "Dark gaming theme enabled");
    });
  });

  // --- Slide-out Sidebar Drawer ---
  const drawer = document.getElementById("sidebarDrawer");
  const backdrop = document.getElementById("drawerBackdrop");
  const openDrawer = () => {
    if (!drawer || !backdrop) return;
    drawer.classList.add("open");
    backdrop.classList.add("open");
  };
  const closeDrawer = () => {
    if (!drawer || !backdrop) return;
    drawer.classList.remove("open");
    backdrop.classList.remove("open");
  };
  document.querySelectorAll("[data-drawer-toggle]").forEach((el) => el.addEventListener("click", openDrawer));
  document.querySelectorAll("[data-drawer-close]").forEach((el) => el.addEventListener("click", closeDrawer));
  if (backdrop) backdrop.addEventListener("click", closeDrawer);

  // --- Toast helper ---
  window.showToast = function (message, isError) {
    let toast = document.getElementById("globalToast");
    if (!toast) {
      toast = document.createElement("div");
      toast.id = "globalToast";
      toast.className = "toast";
      document.body.appendChild(toast);
    }
    toast.textContent = message;
    toast.style.borderColor = isError ? "rgba(249,0,24,0.8)" : "rgba(200,80,192,0.75)";
    toast.classList.add("show");
    clearTimeout(window.__toastTimer);
    window.__toastTimer = setTimeout(() => toast.classList.remove("show"), 3200);
  };

  // --- Execute Ad <script> tags properly for dynamically inserted ads ---
  window.executeAdScripts = function (container) {
    if (!container) return;
    const scripts = Array.from(container.querySelectorAll("script"));
    scripts.forEach((oldScript) => {
      const newScript = document.createElement("script");
      for (const attr of oldScript.attributes) {
        newScript.setAttribute(attr.name, attr.value);
      }
      if (oldScript.textContent) {
        newScript.textContent = oldScript.textContent;
      }
      oldScript.parentNode.replaceChild(newScript, oldScript);
    });
  };

  // --- Load More Videos on Homepage / Category / Search ---
  const loadMoreBtn = document.getElementById("loadMoreBtn");
  const videoGrid = document.getElementById("latestVideoGrid");
  if (loadMoreBtn && videoGrid) {
    let betweenAdsCache = null;

    const getBetweenAds = async () => {
      if (betweenAdsCache !== null) return betweenAdsCache;
      try {
        const res = await fetch("/api/ads/placement/homepage_between_posts");
        betweenAdsCache = res.ok ? await res.json() : [];
      } catch {
        betweenAdsCache = [];
      }
      return betweenAdsCache;
    };

    loadMoreBtn.addEventListener("click", async () => {
      const nextPage = parseInt(loadMoreBtn.dataset.nextPage || "2", 10);
      const totalPages = parseInt(loadMoreBtn.dataset.totalPages || "1", 10);
      const q = loadMoreBtn.dataset.query || "";
      const cat = loadMoreBtn.dataset.category || "";
      const sort = loadMoreBtn.dataset.sort || "latest";
      const pageSize = parseInt(loadMoreBtn.dataset.pageSize || "12", 10);

      loadMoreBtn.disabled = true;
      loadMoreBtn.textContent = "Loading...";

      try {
        const params = new URLSearchParams({
          page: String(nextPage),
          pageSize: String(pageSize),
          sort
        });
        if (q) params.set("q", q);
        if (cat) params.set("category", cat);

        const [vidRes, betweenAds] = await Promise.all([
          fetch(`/api/videos?${params.toString()}`),
          getBetweenAds()
        ]);
        if (!vidRes.ok) throw new Error("Failed to load more videos");
        const data = await vidRes.json();

        let existingCount = videoGrid.querySelectorAll(".video-card").length;
        for (const v of data.videos) {
          const card = document.createElement("article");
          card.className = "video-card";
          card.innerHTML = buildVideoCardHtml(v);
          videoGrid.appendChild(card);
          existingCount++;

          if (betweenAds.length > 0) {
            for (const ad of betweenAds) {
              const every = Math.max(1, ad.injectEveryN || 6);
              if (existingCount % every === 0) {
                const adWrap = document.createElement("div");
                adWrap.className = `ad-container ad-container--between-posts ad-device--${ad.deviceTarget || "all"}`;
                adWrap.innerHTML = `<div class="ad-slot" data-ad-id="${ad.id}"><div class="ad-slot-label">Advertisement</div><div class="ad-slot-inner">${ad.htmlCode}</div></div>`;
                videoGrid.appendChild(adWrap);
                window.executeAdScripts(adWrap);
              }
            }
          }
        }

        if (nextPage >= totalPages || data.videos.length === 0) {
          loadMoreBtn.remove();
        } else {
          loadMoreBtn.dataset.nextPage = String(nextPage + 1);
          loadMoreBtn.disabled = false;
          loadMoreBtn.textContent = "Load More Videos";
        }
      } catch (err) {
        loadMoreBtn.disabled = false;
        loadMoreBtn.textContent = "Load More Videos";
        showToast(err.message || "Error loading videos", true);
      }
    });
  }

  function esc(str) {
    return String(str ?? "")
      .replace(/&/g, "&amp;")
      .replace(/</g, "&lt;")
      .replace(/>/g, "&gt;")
      .replace(/"/g, "&quot;");
  }

  function buildVideoCardHtml(v) {
    const dur = v.durationFormatted ? `<span class="video-duration">${esc(v.durationFormatted)}</span>` : "";
    const cat = v.categoryName ? `<span class="video-cat-badge">${esc(v.categoryName)}</span>` : "";
    return `
      <a class="video-thumb-wrap" href="/v/${esc(v.slug)}">
        <img src="${esc(v.thumbnailUrl)}" alt="${esc(v.title)}" loading="lazy" />
        ${cat}
        ${dur}
      </a>
      <div class="video-card-actions">
        <a class="watch-btn" data-ad-popup-trigger="true" href="/v/${esc(v.slug)}">Get Script</a>
        <a class="yt-ext-btn" href="${esc(v.videoUrl)}" target="_blank" rel="noopener noreferrer">YouTube ↗</a>
      </div>
      <div class="video-card-body">
        <h3 class="video-title"><a href="/v/${esc(v.slug)}">${esc(v.title)}</a></h3>
        <p class="video-excerpt">${esc(v.excerpt)}</p>
        <div class="video-meta">
          <span>${esc(v.publishedFormatted)}</span>
          <span>${esc(v.viewsFormatted)} views</span>
        </div>
      </div>`;
  }

  // --- Anti Ad-Blocker Detector ---
  let adBlockerDetected = false;
  const antiEnabled = document.body.dataset.antiAdblockEnabled === "true";
  const antiMode = document.body.dataset.antiAdblockMode || "script_gate";
  const antiModal = document.getElementById("antiAdBlockModal");

  const showAntiAdBlockModal = () => {
    if (!antiModal) return;
    antiModal.hidden = false;
    if (antiMode === "hard") {
      document.body.style.overflow = "hidden";
    }
  };

  const hideAntiAdBlockModal = () => {
    if (!antiModal || antiMode === "hard") return;
    antiModal.hidden = true;
    document.body.style.overflow = "";
  };

  if (antiEnabled && antiModal) {
    const refreshBtn = document.getElementById("antiAdBlockRefresh");
    const closeBtn = document.getElementById("antiAdBlockClose");
    if (refreshBtn) refreshBtn.addEventListener("click", () => location.reload());
    if (closeBtn) closeBtn.addEventListener("click", hideAntiAdBlockModal);
    antiModal.addEventListener("click", (e) => {
      if (e.target === antiModal && antiMode !== "hard") hideAntiAdBlockModal();
    });

    const detectAdBlocker = async () => {
      // 1. Script check: /js/ads.js sets window.__stepAdsLoaded = true
      if (window.__stepAdsLoaded !== true) return true;

      // 2. DOM bait element check (cosmetic filter lists hide .adsbox / .ad-banner)
      const bait = document.createElement("div");
      bait.className = "adsbox ad-banner pub_300x250 pub_300x250m text-ad";
      bait.style.cssText = "position:absolute;left:-9999px;top:-9999px;width:10px;height:10px;";
      bait.innerHTML = "&nbsp;";
      document.body.appendChild(bait);
      const cs = window.getComputedStyle(bait);
      const domBlocked =
        bait.offsetHeight === 0 ||
        cs.display === "none" ||
        cs.visibility === "hidden";
      bait.remove();
      if (domBlocked) return true;

      // 3. Network probe check on /js/ads.js
      try {
        const res = await fetch(`/js/ads.js?ping=${Date.now()}`, { method: "HEAD", cache: "no-store" });
        if (!res.ok) return true;
      } catch {
        return true;
      }

      return false;
    };

    detectAdBlocker().then((blocked) => {
      adBlockerDetected = blocked;
      if (!blocked) return;
      if (antiMode === "hard") {
        showAntiAdBlockModal();
      } else if (antiMode === "soft") {
        if (!sessionStorage.getItem("stepscripts_adblock_noticed")) {
          sessionStorage.setItem("stepscripts_adblock_noticed", "1");
          showAntiAdBlockModal();
        }
      }
    });
  }

  // --- Separate Ad Pop-up Trigger on "Get Script" click (keeps Script destination URL separate from Ad Code) ---
  document.addEventListener("click", (e) => {
    const triggerBtn = e.target.closest("[data-ad-popup-trigger]");
    if (!triggerBtn) return;

    if (antiEnabled && adBlockerDetected && (antiMode === "script_gate" || antiMode === "hard")) {
      e.preventDefault();
      e.stopImmediatePropagation();
      showAntiAdBlockModal();
      return;
    }

    const urls = Array.isArray(window.__watchButtonPopupUrls) ? window.__watchButtonPopupUrls : [];
    if (urls.length > 0) {
      const adUrl = urls[Math.floor(Math.random() * urls.length)];
      try {
        window.open(adUrl, "_blank", "noopener,noreferrer");
      } catch {
        // Ignore if popup blocked
      }
    }
  });

  // --- Copy link helper on video detail page ---
  document.querySelectorAll("[data-copy-url]").forEach((btn) => {
    btn.addEventListener("click", async () => {
      try {
        await navigator.clipboard.writeText(window.location.href);
        showToast("Video link copied to clipboard!");
      } catch {
        showToast("Copy failed", true);
      }
    });
  });

  // --- Admin Dashboard Logic ---
  const adminRoot = document.getElementById("adminDashboard");
  if (!adminRoot) return;

  const csrf = adminRoot.dataset.csrf || "";
  const apiFetch = async (url, options = {}) => {
    const headers = Object.assign({ "X-CSRF-Token": csrf }, options.headers || {});
    if (options.body && typeof options.body === "string") {
      headers["Content-Type"] = "application/json";
    }
    const res = await fetch(url, Object.assign({}, options, { headers }));
    const text = await res.text();
    let json = {};
    try { json = text ? JSON.parse(text) : {}; } catch { json = { message: text }; }
    if (!res.ok) throw new Error(json.error || json.message || `HTTP ${res.status}`);
    return json;
  };

  // Tabs
  const tabs = document.querySelectorAll("[data-admin-tab]");
  const panels = document.querySelectorAll("[data-admin-panel]");
  const activateTab = (name) => {
    tabs.forEach((t) => t.classList.toggle("active", t.dataset.adminTab === name));
    panels.forEach((p) => p.classList.toggle("active", p.dataset.adminPanel === name));
    history.replaceState(null, "", `#${name}`);
  };
  tabs.forEach((t) => t.addEventListener("click", () => activateTab(t.dataset.adminTab)));
  if (location.hash) {
    const target = location.hash.slice(1);
    if (document.querySelector(`[data-admin-tab="${target}"]`)) activateTab(target);
  }

  // Sync triggers
  document.querySelectorAll("[data-sync-trigger]").forEach((btn) => {
    btn.addEventListener("click", async () => {
      const full = btn.dataset.full === "true";
      const orig = btn.textContent;
      btn.disabled = true;
      btn.textContent = full ? "Importing All Videos..." : "Syncing...";
      try {
        const res = await apiFetch(`/api/admin/sync?full=${full}`, { method: "POST" });
        showToast(res.message || "Sync completed!");
        setTimeout(() => location.reload(), 900);
      } catch (err) {
        showToast(err.message, true);
        btn.disabled = false;
        btn.textContent = orig;
      }
    });
  });

  // WebSub subscribe
  const websubBtn = document.getElementById("websubSubscribeBtn");
  if (websubBtn) {
    websubBtn.addEventListener("click", async () => {
      websubBtn.disabled = true;
      try {
        const res = await apiFetch("/api/admin/websub/subscribe", { method: "POST" });
        showToast(res.message || "WebSub subscribed!");
        setTimeout(() => location.reload(), 900);
      } catch (err) {
        showToast(err.message, true);
        websubBtn.disabled = false;
      }
    });
  }

  // Ad Form Create / Edit
  const adForm = document.getElementById("adForm");
  if (adForm) {
    const adIdEl = document.getElementById("adId");
    const adFormTitle = document.getElementById("adFormTitle");
    const adCancelBtn = document.getElementById("adCancelEditBtn");
    const adPlacementEl = document.getElementById("adPlacement");
    const injectGroupEl = document.getElementById("injectEveryGroup");

    const syncInjectVisibility = () => {
      if (injectGroupEl && adPlacementEl) {
        injectGroupEl.style.display = adPlacementEl.value === "homepage_between_posts" ? "flex" : "none";
      }
    };
    if (adPlacementEl) adPlacementEl.addEventListener("change", syncInjectVisibility);
    syncInjectVisibility();

    const resetAdForm = () => {
      adForm.reset();
      adIdEl.value = "";
      adFormTitle.textContent = "Add New Advertisement";
      if (adCancelBtn) adCancelBtn.style.display = "none";
      syncInjectVisibility();
    };
    if (adCancelBtn) adCancelBtn.addEventListener("click", resetAdForm);

    adForm.addEventListener("submit", async (e) => {
      e.preventDefault();
      const id = adIdEl.value.trim();
      const payload = {
        name: document.getElementById("adName").value.trim(),
        network: document.getElementById("adNetwork").value.trim() || "Custom",
        placement: adPlacementEl.value,
        deviceTarget: document.getElementById("adDeviceTarget").value,
        sortOrder: parseInt(document.getElementById("adSortOrder").value || "0", 10),
        injectEveryN: parseInt(document.getElementById("adInjectEveryN").value || "6", 10),
        isEnabled: document.getElementById("adIsEnabled").checked,
        htmlCode: document.getElementById("adHtmlCode").value
      };

      try {
        if (id) {
          await apiFetch(`/api/admin/ads/${id}`, { method: "PUT", body: JSON.stringify(payload) });
          showToast("Advertisement updated!");
        } else {
          await apiFetch("/api/admin/ads", { method: "POST", body: JSON.stringify(payload) });
          showToast("Advertisement created!");
        }
        setTimeout(() => location.reload(), 650);
      } catch (err) {
        showToast(err.message, true);
      }
    });

    document.querySelectorAll("[data-edit-ad]").forEach((btn) => {
      btn.addEventListener("click", () => {
        const data = JSON.parse(btn.dataset.editAd);
        adIdEl.value = data.id;
        document.getElementById("adName").value = data.name;
        document.getElementById("adNetwork").value = data.network;
        adPlacementEl.value = data.placement;
        document.getElementById("adDeviceTarget").value = data.deviceTarget;
        document.getElementById("adSortOrder").value = data.sortOrder;
        document.getElementById("adInjectEveryN").value = data.injectEveryN;
        document.getElementById("adIsEnabled").checked = !!data.isEnabled;
        document.getElementById("adHtmlCode").value = data.htmlCode;
        adFormTitle.textContent = `Edit Advertisement #${data.id}`;
        if (adCancelBtn) adCancelBtn.style.display = "inline-flex";
        syncInjectVisibility();
        adForm.scrollIntoView({ behavior: "smooth", block: "center" });
      });
    });

    document.querySelectorAll("[data-toggle-ad]").forEach((btn) => {
      btn.addEventListener("click", async () => {
        try {
          await apiFetch(`/api/admin/ads/${btn.dataset.toggleAd}/toggle`, { method: "POST" });
          showToast("Advertisement status updated");
          setTimeout(() => location.reload(), 400);
        } catch (err) {
          showToast(err.message, true);
        }
      });
    });

    document.querySelectorAll("[data-delete-ad]").forEach((btn) => {
      btn.addEventListener("click", async () => {
        if (!confirm("Delete this advertisement permanently?")) return;
        try {
          await apiFetch(`/api/admin/ads/${btn.dataset.deleteAd}`, { method: "DELETE" });
          showToast("Advertisement deleted");
          setTimeout(() => location.reload(), 400);
        } catch (err) {
          showToast(err.message, true);
        }
      });
    });
  }

  // Video Admin Controls
  const adminVideoFilter = document.getElementById("adminVideoFilter");
  if (adminVideoFilter) {
    adminVideoFilter.addEventListener("input", () => {
      const q = adminVideoFilter.value.trim().toLowerCase();
      document.querySelectorAll("#adminVideosTable tbody tr").forEach((row) => {
        const title = row.dataset.videoTitle || "";
        row.style.display = !q || title.includes(q) ? "" : "none";
      });
    });
  }

  document.querySelectorAll("[data-save-video]").forEach((btn) => {
    btn.addEventListener("click", async () => {
      const id = btn.dataset.saveVideo;
      const row = btn.closest("tr");
      const catSel = row.querySelector("[data-video-category]");
      const popInput = row.querySelector("[data-video-popup]");
      const pubChk = row.querySelector("[data-video-public]");
      const featChk = row.querySelector("[data-video-featured]");
      try {
        await apiFetch(`/api/admin/videos/${id}`, {
          method: "PUT",
          body: JSON.stringify({
            categorySlug: catSel.value,
            categoryName: catSel.options[catSel.selectedIndex].textContent,
            popupUrl: popInput ? popInput.value.trim() : "",
            isPublic: pubChk.checked,
            isFeatured: featChk.checked
          })
        });
        showToast("Video updated");
      } catch (err) {
        showToast(err.message, true);
      }
    });
  });

  document.querySelectorAll("[data-resync-video]").forEach((btn) => {
    btn.addEventListener("click", async () => {
      btn.disabled = true;
      try {
        const res = await apiFetch(`/api/admin/videos/${btn.dataset.resyncVideo}/resync`, { method: "POST" });
        showToast(res.message || "Video re-synced");
        setTimeout(() => location.reload(), 650);
      } catch (err) {
        showToast(err.message, true);
        btn.disabled = false;
      }
    });
  });

  // Settings Forms (YouTube + General)
  document.querySelectorAll("[data-settings-form]").forEach((form) => {
    form.addEventListener("submit", async (e) => {
      e.preventDefault();
      const payload = {};
      form.querySelectorAll("[name]").forEach((el) => {
        if (el.type === "checkbox") payload[el.name] = el.checked ? "true" : "false";
        else payload[el.name] = el.value;
      });
      try {
        await apiFetch("/api/admin/settings", { method: "PUT", body: JSON.stringify(payload) });
        showToast("Settings saved successfully!");
      } catch (err) {
        showToast(err.message, true);
      }
    });
  });

  // Password Change Form
  const pwForm = document.getElementById("passwordForm");
  if (pwForm) {
    pwForm.addEventListener("submit", async (e) => {
      e.preventDefault();
      const currentPassword = document.getElementById("currentPassword").value;
      const newPassword = document.getElementById("newPassword").value;
      try {
        await apiFetch("/api/admin/password", {
          method: "POST",
          body: JSON.stringify({ currentPassword, newPassword })
        });
        pwForm.reset();
        showToast("Admin password changed!");
      } catch (err) {
        showToast(err.message, true);
      }
    });
  }

  // Contact message actions
  document.querySelectorAll("[data-read-msg]").forEach((btn) => {
    btn.addEventListener("click", async () => {
      try {
        await apiFetch(`/api/admin/messages/${btn.dataset.readMsg}/read`, { method: "POST" });
        location.reload();
      } catch (err) {
        showToast(err.message, true);
      }
    });
  });

  document.querySelectorAll("[data-delete-msg]").forEach((btn) => {
    btn.addEventListener("click", async () => {
      try {
        await apiFetch(`/api/admin/messages/${btn.dataset.deleteMsg}`, { method: "DELETE" });
        location.reload();
      } catch (err) {
        showToast(err.message, true);
      }
    });
  });
})();

