# VrSeatsAndPrices

A personal trip-planning helper for [vr.fi](https://www.vr.fi) that does what the site won't:

- **Monthly price calendar** — extends vr.fi's ~1-week *hintakalenteri* to arbitrary date ranges. ✅
- **Night-train cabin prices** over a range (*hyttien hinta yöjunassa*). ✅
- **Schedule filtering** — exclude departures/arrivals by time of day (no 3 AM trains). ✅
- **Seat occupancy calendar** — per-seat timeline across a journey's stops, drawn on the **real vr.fi wagon maps** (backrest strip per seat = which legs it's taken), with a colored grid as fallback. ✅

> Personal-use tool. It calls vr.fi's own public-facing endpoints at low volume. Keep it that way:
> don't run it as a public service or hammer the API.

## License, data sources, and disclaimers

The source code is licensed under the [MIT License](LICENSE). It is provided "as is",
without warranty; see the license for the full limitation of liability. This license applies
to this repository's code, not to data or assets obtained from third parties.

- **Finnish railway metadata and timetable data:** Source: [Fintraffic / Digitraffic](https://www.digitraffic.fi/en/), license [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). The application transforms this data into station lists and train-stop sequences. See Digitraffic's [terms of service and attribution guidelines](https://www.digitraffic.fi/en/terms-of-service).
- **Journey, price, seat-availability, and floorplan data:** retrieved live from [VR](https://www.vr.fi/). VR owns its data and assets; they are not relicensed by this repository. This is an unofficial, independent project and is not affiliated with, endorsed by, or supported by VR or Fintraffic. Use remains subject to the applicable VR terms and service limits.

Prices, availability, schedules, and seat maps can change at any time. Verify travel and
purchase details with VR before making a booking.

## How the data works (the load-bearing findings)

vr.fi is a Next.js SPA behind **AWS WAF**. Its site talks to a **tRPC** backend at `/api/trpc`; the
old GraphQL endpoint `/api/v7` is no longer used (late 2026).

| Need | Endpoint | Reachable without a browser? |
|------|----------|------------------------------|
| Journey search: schedule + cheapest price + legs + cabins + seats | `GET https://www.vr.fi/api/trpc/journey.searchJourney?batch=1&input=…` (**tRPC**) | **No** (since late 2026) — the WAF wants its token; runs in the WebView page |
| Stops / train composition | `https://rata.digitraffic.fi` (Digitraffic open data) | Yes |
| Per-seat map (coaches + free/taken seats of one leg) | `GET /api/trpc/wagonMap.getWagonMapData?batch=1&input=…` | **No — WebView only**; no sales session needed |
| Coach floorplans (seat geometry) | `GET https://www.vr.fi/static/floorplans/{TYPE}_{down\|up}.svg` | **Yes** — plain static asset, cached per type |

**The WAF token.** The site's tRPC client sends the token from the page's AWS WAF integration
(`AwsWafIntegration.getToken()`) as `x-aws-waf-token`, and the WAF blocks searchJourney (CloudFront
"Request blocked", HTTP 403) without it. So the host runs these requests as `fetch()` inside its
vr.fi WebView page (`SeatFlow.BuildFetchScript`, passed to `VrClient` as its transport), one at a
time. On a 401/403 it clears cookies, reloads vr.fi (fresh session + token) and retries once; a long
price-calendar run sees about one such 403 per ~60 requests. `VrSeats.Probe` still uses plain
HTTPS and so now stops with the firewall message.

### Seat occupancy (the per-seat timeline)

Per consecutive sellable segment, the WebView page (`SeatFlow.BuildSegmentScript`) finds the train
among the segment's direct options with `journey.searchJourney`, then reads its seats with the tRPC
query `wagonMap.getWagonMapData`, keyed by the leg: `{departureStation, arrivalStation,
departureTime, trainNumber, trainType, travelPartyIncludesWheelchair}`. Each place carries
`bookable` (free on that segment). **No sales session is needed**: the site's own booking flow calls
the same query with the same input, and outside a booking it gives the same seats (one fewer free
per seat a booking holds). A sold-out train really does come back with every seat taken
(searchJourney then shows `highestLegTrainFill: 100` and price 0). Nothing is created, held or
released.

Adjacent micro-hops that aren't separately sellable (e.g. HKI→PSL on an IC) are merged, so
resolution = sellable city-pair segments. The bitmask reconstruction lives in
`Seats/OccupancyMatrix.cs`. Runs are strictly sequential and paced, and any API failure stops the
run with vr.fi's answer.

For reference, the site's booking flow as captured in Dec 2026 (all tRPC): `sales.createNewSalesSession`
(POST `{journeyOptionId}` → saleId) → `sales.getSalesSession {id, locale}` → batched
`wagonMap.getWagonMapData` + `sales.createSeatChangeOffers {saleId, legIds, returnAllOptions}` (per
product, not per seat) → `sales.selectSeats` (POST, picks a seat) → `sales.releaseSale` (POST
`{saleId}`). Until late 2026 the app used that path through GraphQL persisted queries on `/api/v7`,
which no longer exists.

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
browser that clears the WAF and logs every JSON response the page fetches (plus the status of any
non-JSON answer from `vr.fi/api`, such as a firewall block). Since the WAF change its vr.fi page is
also the runtime data path for journey searches.

## Projects

- `src/VrSeats.Core` — all logic, no platform deps. `Vr/VrClient`, `Pricing/PriceCalendarService`, capture models.
- `src/VrSeats.Probe` — console price calendar over plain HTTPS; blocked by vr.fi's WAF since late 2026.
- `src/VrSeats.Host` — the app (Windows, WebView2): seat map, price calendar, and the capture harness.
- `tests/VrSeats.Core.Tests` — pure-logic unit tests.

## Run

```sh
# Monthly price calendar (FROM TO DAYS START) — plain HTTPS, now blocked by vr.fi's WAF;
# use the host's "Price calendar" tab instead.
dotnet run --project src/VrSeats.Probe -- HKI OL 30 2026-07-01

# Seat-occupancy timeline UI: launch the host, use the "Build seat timeline" bar.
#   From/To: type a station name (autocomplete, e.g. "Kajaani") — no codes to remember.
#   Date: Monday-first calendar popup + ◀ ▶ day arrows (shows weekday).
#   Train: live direct-train dropdown, refreshed on date/route change (keeps your pick if it still runs).
#   "Use vr.fi selection": replays the last search you did on the vr.fi page (from/to/date + opened train).
dotnet run --project src/VrSeats.Host
# headless validation of the seat timeline (writes an ASCII chart to the capture folder):
#   VrSeats.Host occupancy HKI OL 2026-07-16 [TRAIN]

# manual live smoke check for VR seat-map flow (PowerShell; close the app window when it's done):
# runs occupancy, then verifies the latest capture has wagon maps with free seats and no sales.* calls
powershell -ExecutionPolicy Bypass -File scripts/vr-live-smoke.ps1 -From HKI -To TPE   # date: 2 weeks ahead
```
