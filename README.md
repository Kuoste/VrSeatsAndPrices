# VrSeatsAndPrices

A personal trip-planning helper for [vr.fi](https://www.vr.fi) that does what the site won't:

- **Monthly price calendar** — extends vr.fi's ~1-week *hintakalenteri* to arbitrary date ranges. ✅
- **Night-train cabin prices** over a range (*hyttien hinta yöjunassa*). ✅
- **Schedule filtering** — exclude departures/arrivals by time of day (no 3 AM trains). ✅
- **Seat occupancy calendar** — per-seat timeline across a journey's stops, drawn on the **real vr.fi wagon maps** (backrest strip per seat = which legs it's taken), with a colored grid as fallback. ✅

> Personal-use tool. It calls vr.fi's own public-facing endpoints at low volume. Keep it that way:
> don't run it as a public service or hammer the API.

## How the data works (the load-bearing findings)

vr.fi is a Next.js SPA behind **AWS WAF**, with two backends:

| Need | Endpoint | Reachable without a browser? |
|------|----------|------------------------------|
| Journey search: schedule + cheapest price + legs + cabins + seats | `GET https://www.vr.fi/api/trpc/journey.searchJourney?batch=1&input=…` (**tRPC**) | **Yes** — no WAF token needed |
| Cheapest-per-day strip (7 days/call) | `POST https://www.vr.fi/api/v7` → GraphQL `priceCalendarV2` | (request shape not yet captured) |
| Stops / train composition | `https://rata.digitraffic.fi` (Digitraffic open data) | Yes |
| Per-seat map | `getWagonMapData` (GraphQL `/api/v7`), gated behind a sales session | **No — WebView only** |
| Coach floorplans (seat geometry) | `GET https://www.vr.fi/static/floorplans/{TYPE}_{down\|up}.svg` | **Yes** — plain static asset, cached per type |

### Seat occupancy (the per-seat timeline)

The wagon map needs a **sales session**, and creating one is **WAF-gated**, so this flow runs as
JS inside the WebView page context (`SeatFlow.cs`), per consecutive sellable segment:
`sales.createNewSalesSession → getSalesSession (legKey) → getWagonMapData → releaseSale`.
It **never selects a seat** and **always releases** the session, so beyond the transient seat VR
auto-holds on session creation (which `releaseSale` frees) nothing is reserved. Adjacent micro-hops
that aren't separately sellable (e.g. HKI→PSL on an IC) are merged, so resolution = sellable
city-pair segments. The bitmask reconstruction lives in `Seats/OccupancyMatrix.cs`. Runs are
strictly sequential and paced; a stale session cookie is cleared + re-minted on any 401.

**Wagon-map view.** `getWagonMapData` carries no seat coordinates — only `coach.type`, `floor`,
`logicalSection`, `number`, `position`. The real geometry lives in vr.fi's static floorplan SVGs
(`/static/floorplans/{TYPE}_{down|up}.svg`), one per coach **type** per deck, where each seat is a
`<g id="seat_N" transform="translate(x y)">`. `Seats/FloorplanStore.cs` fetches+caches these by
type (reused across all trains — geometry never changes per train), `Seats/WagonMapHtml.cs` inlines
them with a per-seat occupancy JSON, and a small script uses the browser's own `getBBox`/`getCTM` to
lay an always-horizontal segmented strip on each seat in an overlay layer (red = taken on that leg,
left→right in travel order). Each deck is mirrored when needed so the largest seat number is on the
left (number glyphs are un-mirrored to stay readable, and the strip's cell order is reversed to keep
the journey left→right); the upper deck draws above the lower deck; coaches are laid out in a
horizontal row (panned sideways) with coach 1 rightmost; and the route header shows opened station
names. Shown in `WagonMapView.cs` (WebView2). The grid
(`OccupancyView.cs`) remains as a fallback (uncheck "Wagon map"). Offline render check:
`VrSeats.Host wagonmap`.

`journey.searchJourney` is the workhorse: one call per date returns everything we need.
Prices are integer **cents** (`4250` = €42.50). Stations are short codes (`HKI`, `OL`, `KAJ`).
Night cabins: add `"scope":"ONLY_BED_CABINS"` to the input.

The **capture harness** (`VrSeats.Host`) is how the above was reverse-engineered: a WebView2
browser that clears the WAF and logs every JSON response the page fetches. It's a discovery
tool, not part of the runtime data path.

## Projects

- `src/VrSeats.Core` — all logic, no platform deps. `Vr/VrClient`, `Pricing/PriceCalendarService`, capture models.
- `src/VrSeats.Probe` — console: prints a live price calendar.
- `src/VrSeats.Host` — WebView2 capture harness (Windows) for discovering new APIs.
- `tests/VrSeats.Core.Tests` — pure-logic unit tests.

## Run

```sh
# Monthly price calendar (FROM TO DAYS START)
dotnet run --project src/VrSeats.Probe -- HKI OL 30 2026-07-01

# Seat-occupancy timeline UI: launch the host, use the "Build seat timeline" bar.
#   From/To: type a station name (autocomplete, e.g. "Kajaani") — no codes to remember.
#   Date: Monday-first calendar popup + ◀ ▶ day arrows (shows weekday).
#   Train: live direct-train dropdown, refreshed on date/route change (keeps your pick if it still runs).
#   "Use vr.fi selection": replays the last search you did on the vr.fi page (from/to/date + opened train).
dotnet run --project src/VrSeats.Host
# headless validation of the seat timeline (writes an ASCII chart to the capture folder):
#   VrSeats.Host occupancy HKI OL 2026-07-16 [TRAIN]

# manual live smoke check for VR seat-map flow (PowerShell):
# runs occupancy, then verifies latest capture has non-null wagonMapData with seat markers
powershell -ExecutionPolicy Bypass -File scripts/vr-live-smoke.ps1 -From HKI -To TPE -Date 2026-07-27 -Train 35
```
