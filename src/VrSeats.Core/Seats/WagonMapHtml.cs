using System.Text;
using System.Text.Json;

namespace VrSeats.Core.Seats;

/// <summary>
/// Composes a self-contained HTML page that draws the real vr.fi wagon maps for a train and
/// overlays each seat's occupancy timeline on its backrest. The page inlines the cached floorplan
/// SVGs (one per coach deck) plus a JSON of per-seat per-segment occupancy; a small script then
/// uses the browser's own geometry (getBBox) to lay a segmented strip along each seat — red where
/// the seat is taken, green where free, left→right in the direction of travel.
///
/// Geometry comes from the type-keyed SVGs (cached, reused across trains); only the occupancy JSON
/// changes per train. So a new train re-overlays strips on the same cached drawings.
/// </summary>
public static class WagonMapHtml
{
    public static async Task<string> ComposeAsync(OccupancyMatrix matrix, FloorplanStore store, string title,
        IReadOnlyDictionary<string, string>? stationNames = null, CancellationToken ct = default)
    {
        // Per-seat occupancy payload the page's script consumes.
        var seats = matrix.Seats
            .OrderBy(k => k.Key.Coach).ThenBy(k => k.Key.Floor).ThenBy(k => k.Key.Number)
            .Select(k => new
            {
                coach = k.Key.Coach,
                floor = k.Key.Floor,
                num = k.Key.Number,
                product = k.Value.ProductType,
                position = k.Value.Position,
                seg = matrix.SegmentsFor(k.Key),
            })
            .ToList();

        // Header shows opened station names where we know them ("KAJ" → "Kajaani").
        var stopsDisplay = matrix.Stops
            .Select(code => stationNames != null && stationNames.TryGetValue(code, out var n) ? n : code)
            .ToList();
        var payload = JsonSerializer.Serialize(new { stops = matrix.Stops, stopsDisplay, seats });

        // Coaches laid out left→right by DESCENDING number, so coach 1 ends up rightmost.
        var coaches = matrix.Coaches.Values.OrderByDescending(c => c.Number).ToList();

        var body = new StringBuilder();
        if (coaches.Count == 0)
            body.Append("<p class='warn'>No coach composition was captured for this train.</p>");

        foreach (var c in coaches)
        {
            var decks = await store.GetCoachDecksAsync(c, ct);
            // Render upper deck first so the lower deck appears lower in the image.
            decks = decks.OrderByDescending(d => d.floor).ToList();
            body.Append($"<section class='coach'><h2>Coach {c.Number} <span class='ctype'>· {Esc(c.Type)}{(c.FloorCount >= 2 ? " · double-deck" : "")}</span></h2>");
            if (decks.Count == 0)
                body.Append($"<p class='warn'>No floorplan available for coach type “{Esc(c.Type)}”.</p>");
            foreach (var (floor, svg) in decks)
            {
                string label = c.FloorCount >= 2 ? (floor == 1 ? "Lower deck" : "Upper deck") : "";
                body.Append($"<div class='deck' data-coach='{c.Number}' data-floor='{floor}'>");
                if (label.Length > 0) body.Append($"<div class='decklabel'>{label}</div>");
                body.Append(StripSvgSize(svg));
                body.Append("</div>");
            }
            body.Append("</section>");
        }

        return Page(title, payload, body.ToString());
    }

    // vr.fi's SVGs carry only a viewBox (good — scalable). Strip any width/height just in case.
    private static string StripSvgSize(string svg)
    {
        int i = svg.IndexOf("<svg", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return svg;
        int end = svg.IndexOf('>', i);
        if (end < 0) return svg;
        var tag = svg.Substring(i, end - i);
        tag = System.Text.RegularExpressions.Regex.Replace(tag, "\\s(width|height)=\"[^\"]*\"", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return svg.Substring(0, i) + tag + svg.Substring(end);
    }

    private static string Esc(string s) => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string Page(string title, string payloadJson, string body) => $$"""
<!doctype html><html><head><meta charset="utf-8"><title>{{Esc(title)}}</title>
<style>
  :root { --free:#ffffff; --taken:#d23b3b; --taken-seat:#d6d9de; }
  body { font-family: 'Segoe UI', system-ui, sans-serif; margin:0; background:#f4f5f7; color:#1b2330; }
  header { position:sticky; top:0; background:#fff; border-bottom:1px solid #e2e5ea; padding:10px 16px; z-index:5; box-shadow:0 1px 4px rgba(0,0,0,.05); }
  header h1 { font-size:15px; margin:0 0 6px; }
  .legend { font-size:12px; color:#5a6473; display:flex; gap:16px; align-items:center; flex-wrap:wrap; }
  .swatch { display:inline-block; width:12px; height:12px; border-radius:2px; vertical-align:-1px; margin-right:5px; border:1px solid #c2c7cf; }
  .route { font-size:12px; color:#5a6473; }
  main { padding:14px 16px 60px; display:flex; flex-direction:row; gap:16px; align-items:flex-start; overflow-x:auto; }
  section.coach { background:#fff; border:1px solid #e2e5ea; border-radius:8px; padding:12px 14px; flex:0 0 auto; width:900px; }
  section.coach h2 { font-size:14px; margin:0 0 8px; }
  .ctype { color:#8a93a3; font-weight:400; }
  .decklabel { font-size:11px; color:#8a93a3; margin:6px 0 2px; }
  .deck { overflow:visible; }
  .deck svg { display:block; width:100%; height:auto; }
  .warn { color:#b06a00; font-size:13px; }
  .occ-strip rect { shape-rendering:crispEdges; }
</style></head>
<body>
<header>
  <h1>{{Esc(title)}}</h1>
  <div class="legend">
    <span><span class="swatch" style="background:var(--free)"></span>free</span>
    <span><span class="swatch" style="background:var(--taken)"></span>taken</span>
    <span class="route" id="route"></span>
  </div>
</header>
<main>{{body}}</main>
<script id="occ" type="application/json">{{payloadJson}}</script>
<script>
(function(){
  const OCC = JSON.parse(document.getElementById('occ').textContent);
  const stops = OCC.stops, labels = OCC.stopsDisplay || stops, nSeg = stops.length - 1;
  document.getElementById('route').textContent = 'Direction of travel →  ' + labels.join(' › ');
  const SVGNS = 'http://www.w3.org/2000/svg';

  for (const deck of document.querySelectorAll('.deck')) {
    const coach = +deck.dataset.coach, floor = +deck.dataset.floor;
    const svg = deck.querySelector('svg');
    if (!svg) continue;
    const vb = svg.viewBox.baseVal;
    const seats = OCC.seats.filter(s => s.coach === coach && s.floor === floor);

    // Decide flip: we want the largest seat number on the LEFT. Compare the local x of the
    // lowest- and highest-numbered seats; if the biggest is currently on the right, mirror.
    let lo = null, hi = null;
    for (const s of seats) {
      const g = svg.querySelector('#seat_' + s.num); if (!g) continue;
      let bb; try { bb = g.getBBox(); } catch(e){ continue; }
      const cx = bb.x + bb.width/2;
      if (lo === null || s.num < lo.n) lo = { n: s.num, cx };
      if (hi === null || s.num > hi.n) hi = { n: s.num, cx };
    }
    let flipped = false;
    if (lo && hi && lo.n !== hi.n && hi.cx > lo.cx) {
      flipped = true;
      const root = svg.querySelector('g');
      if (root) {
        const prev = root.getAttribute('transform') || '';
        root.setAttribute('transform', 'translate(' + vb.width + ',0) scale(-1,1) ' + prev);
        // Un-mirror the number glyphs (paths) so they read correctly while staying with their seat.
        for (const ng of svg.querySelectorAll('[id^="seatnumber_"]')) {
          let nb; try { nb = ng.getBBox(); } catch(e){ continue; }
          const cx = nb.x + nb.width/2;
          const p = ng.getAttribute('transform') || '';
          ng.setAttribute('transform', 'translate(' + (2*cx) + ',0) scale(-1,1) ' + p);
        }
      }
    }

    for (const s of seats) {
      const g = svg.querySelector('#seat_' + s.num); if (!g) continue;
      let bb; try { bb = g.getBBox(); } catch(e){ continue; }

      const takenCount = s.seg.filter(Boolean).length;
      const shape = svg.querySelector('#seat_' + s.num + '_shape') || g.querySelector('path');
      if (shape) shape.setAttribute('fill', takenCount === nSeg ? 'var(--taken-seat)' : '#ffffff');

      // Horizontal occupancy bar drawn INSIDE the seat group (local coords, so it sits on the
      // seat). The group may be mirrored for orientation — a horizontal bar stays horizontal, so
      // we just reverse the cell order when flipped to keep the journey reading left→right.
      const inset = bb.width * 0.12, x0 = bb.x + inset, w = bb.width - 2*inset;
      const h = Math.max(4, bb.height * 0.22), y = bb.y + bb.height * 0.06;
      const strip = document.createElementNS(SVGNS, 'g');
      strip.setAttribute('class', 'occ-strip');
      for (let i = 0; i < nSeg; i++) {
        const seg = flipped ? (nSeg - 1 - i) : i;
        const r = document.createElementNS(SVGNS, 'rect');
        r.setAttribute('x', x0 + w * i / nSeg); r.setAttribute('y', y);
        r.setAttribute('width', w / nSeg + 0.4); r.setAttribute('height', h);
        r.setAttribute('fill', s.seg[seg] ? 'var(--taken)' : 'var(--free)');
        strip.appendChild(r);
      }
      const b = document.createElementNS(SVGNS, 'rect');
      b.setAttribute('x', x0); b.setAttribute('y', y); b.setAttribute('width', w); b.setAttribute('height', h);
      b.setAttribute('fill', 'none'); b.setAttribute('stroke', 'rgba(0,0,0,.25)'); b.setAttribute('stroke-width', '0.5');
      strip.appendChild(b);
      g.appendChild(strip);

      const taken = [];
      for (let i = 0; i < nSeg; i++) if (s.seg[i]) taken.push(labels[i] + '→' + labels[i+1]);
      const t = document.createElementNS(SVGNS, 'title');
      t.textContent = 'Coach ' + coach + ' · seat ' + s.num + ' (' + s.product + ' ' + s.position + ')\n' +
                      (taken.length ? 'taken: ' + taken.join(', ') : 'free entire route');
      g.appendChild(t);
    }
  }
})();
</script>
</body></html>
""";
}
