using System.Security.Cryptography;
using System.Text;

namespace NovaBar;

/// <summary>
/// The page the phone opens after scanning the code: it asks the PC for permission, shows the same 4-digit
/// code the PC shows, then fetches the screen frame by frame. Self-contained (no outside scripts, fonts or
/// images) and locked down with a Content-Security-Policy that only allows this exact script and style.
/// </summary>
internal static class MirrorPage
{
    const string StyleSource = """
*{box-sizing:border-box;margin:0}
[hidden]{display:none!important}
html,body{height:100%;background:#0b0c0e;color:#edeef0;font:15px/1.45 -apple-system,system-ui,"Segoe UI",Roboto,sans-serif;-webkit-text-size-adjust:100%}
#stage{position:fixed;inset:0;display:flex;align-items:center;justify-content:center;background:#000}
#frame{max-width:100%;max-height:100%;object-fit:contain;-webkit-user-select:none;user-select:none;-webkit-touch-callout:none}
#card{position:fixed;inset:0;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:12px;padding:32px 28px;text-align:center}
#logo{color:#7fb2ff;font-weight:600;letter-spacing:.04em}
h1{font-size:22px;font-weight:600}
#msg{color:#a3a7ae;max-width:340px}
#code{font:600 40px/1 ui-monospace,"SF Mono",Menlo,Consolas,monospace;letter-spacing:.3em;padding:14px 12px 14px 22px;border-radius:14px;background:#1a1b1f;border:1px solid #2a2c31}
#note{color:#6b6f76;font-size:13px;max-width:320px}
#bar{position:fixed;left:50%;bottom:max(14px,env(safe-area-inset-bottom));transform:translateX(-50%);display:flex;align-items:center;gap:8px;padding:6px 6px 6px 14px;border-radius:999px;background:rgba(20,21,24,.88);border:1px solid rgba(255,255,255,.1);transition:opacity .2s}
#bar.away{opacity:0;pointer-events:none}
#live{display:flex;align-items:center;gap:6px;font-size:13px;font-weight:600;white-space:nowrap}
#live i{width:8px;height:8px;border-radius:50%;background:#ff5a5a}
#fps{color:#8d9198;font-size:12px;min-width:46px}
button{font:inherit;font-size:14px;color:#edeef0;background:rgba(255,255,255,.1);border:0;border-radius:999px;padding:8px 14px}
""";

    const string ScriptSource = """
"use strict";
(() => {
  const $ = id => document.getElementById(id);
  const stage = $("stage"), img = $("frame"), card = $("card"), bar = $("bar");
  const sleep = ms => new Promise(r => setTimeout(r, ms));
  const m = /^\/p\/([A-Za-z0-9_-]{16,64})$/.exec(location.pathname);
  const pairToken = m ? m[1] : null;
  if (m) history.replaceState(null, "", "/"); // the code only works once: keep it out of the history
  let session = null, seq = "-1", running = false, url = null, hideTimer = 0;

  function show(title, msg, code) {
    $("title").textContent = title;
    $("msg").textContent = msg || "";
    $("code").textContent = code || "";
    $("code").hidden = !code;
    card.hidden = false; stage.hidden = true; bar.hidden = true;
  }
  function ended(title, msg) {
    running = false; session = null;
    if (url) { URL.revokeObjectURL(url); url = null; }
    img.removeAttribute("src");
    show(title, msg || "To watch again, open Customize in NovaBar on your PC, press Start, and scan the new code.");
  }
  async function json(r) { try { return await r.json(); } catch { return {}; } }

  async function pair() {
    show("Connecting…", "Asking your PC for permission.");
    let r;
    try { r = await fetch("/api/pair", { method: "POST", headers: { "X-Pair": pairToken }, cache: "no-store" }); }
    catch { return ended("Can't reach your PC", "Check that this phone is on the same Wi-Fi as the PC. If Windows asked about its firewall, allow NovaBar on private networks."); }
    if (r.status === 409) return ended("Your PC is busy", "Another device is connecting or watching right now.");
    if (!r.ok) return ended("This code has expired", "Each code works only once. Scan the new code shown in NovaBar on your PC.");
    const p = await json(r);
    show("Check your PC", "Click Allow on your PC only if it shows this same code.", p.code);
    for (;;) {
      await sleep(1000);
      try { r = await fetch("/api/pair", { headers: { "X-Pending": p.id }, cache: "no-store" }); } catch { continue; }
      if (!r.ok) return ended("Not connected", "The request was cancelled on your PC.");
      const s = await json(r);
      if (s.state === "ok") { session = s.session; return watch(); }
      if (s.state === "denied") return ended("Not allowed", "Your PC didn't allow this phone. To try again, scan the new code on your PC.");
    }
  }

  async function watch() {
    running = true; card.hidden = true; stage.hidden = false; showBar();
    let fails = 0, frames = 0, since = performance.now();
    while (running) {
      if (document.hidden) { await sleep(400); continue; }
      let r;
      try { r = await fetch("/api/frame", { headers: { "Authorization": "Bearer " + session, "X-Seq": seq }, cache: "no-store" }); }
      catch { if (++fails > 2) return ended("Mirroring ended", "Your PC stopped sharing its screen, or this phone lost the Wi-Fi connection."); await sleep(600); continue; }
      fails = 0;
      if (!running) break;
      if (r.status === 204) continue;
      if (r.status !== 200) return ended(r.status === 410 ? "Mirroring ended" : "Disconnected");
      seq = r.headers.get("X-Seq") || seq;
      const u = URL.createObjectURL(await r.blob());
      await new Promise(done => { img.onload = img.onerror = done; img.src = u; });
      if (url) URL.revokeObjectURL(url);
      url = u;
      frames++;
      const now = performance.now();
      if (now - since >= 2000) { $("fps").textContent = Math.round(frames * 1000 / (now - since)) + " fps"; frames = 0; since = now; }
    }
  }

  function bye() {
    if (!session) return;
    const s = session;
    session = null; running = false;
    fetch("/api/bye", { method: "POST", headers: { "Authorization": "Bearer " + s }, keepalive: true }).catch(() => {});
  }
  function showBar() {
    bar.hidden = false; bar.classList.remove("away");
    clearTimeout(hideTimer);
    hideTimer = setTimeout(() => bar.classList.add("away"), 3500);
  }

  stage.addEventListener("click", showBar);
  const root = document.documentElement, full = $("full");
  const enter = root.requestFullscreen || root.webkitRequestFullscreen;
  const exit = document.exitFullscreen || document.webkitExitFullscreen;
  if (!enter) full.hidden = true;
  full.addEventListener("click", () => {
    const p = (document.fullscreenElement || document.webkitFullscreenElement) ? exit.call(document) : enter.call(root);
    if (p && p.catch) p.catch(() => {});
  });
  addEventListener("pagehide", bye);

  if (pairToken) pair();
  else ended("Scan the code on your PC", "In NovaBar on your PC, open Customize → Screen mirroring, press Start, and scan the code with this phone's camera.");
})();
""";

    // Browsers turn CR LF into LF before hashing an inline script or style for the CSP, so the page must
    // use plain LF line endings whatever this source file uses, or the hashes won't match and nothing runs.
    static readonly string Style = StyleSource.ReplaceLineEndings("\n");
    static readonly string Script = ScriptSource.ReplaceLineEndings("\n");

    public static readonly byte[] Html = Encoding.UTF8.GetBytes(string.Concat(
        "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">",
        "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1,viewport-fit=cover\">",
        "<meta name=\"referrer\" content=\"no-referrer\"><meta name=\"color-scheme\" content=\"dark\">",
        "<meta name=\"robots\" content=\"noindex\"><title>NovaBar screen</title>",
        "<style>", Style, "</style></head><body>",
        "<div id=\"stage\" hidden><img id=\"frame\" alt=\"Your PC's screen\"></div>",
        "<div id=\"card\"><div id=\"logo\">✦ NovaBar</div><h1 id=\"title\">Connecting…</h1><p id=\"msg\"></p>",
        "<div id=\"code\" hidden></div><p id=\"note\">View only: this phone can't click, type or open anything on your PC.</p></div>",
        "<div id=\"bar\" hidden><span id=\"live\"><i></i>Live</span><span id=\"fps\"></span>",
        "<button id=\"full\" type=\"button\">Full screen</button></div>",
        "<script>", Script, "</script></body></html>"));

    /// <summary>Only this page's own script and style may run; it may only talk to the PC it came from.</summary>
    public static readonly string CspHeader =
        $"Content-Security-Policy: default-src 'none'; script-src 'sha256-{Sha(Script)}'; style-src 'sha256-{Sha(Style)}'; " +
        "img-src blob:; connect-src 'self'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'\r\n";

    static string Sha(string s) => Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
}
