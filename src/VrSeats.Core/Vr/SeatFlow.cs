using System.Text.Json;

namespace VrSeats.Core.Vr;

/// <summary>
/// JavaScript run inside the host's vr.fi browser page. vr.fi's firewall (AWS WAF) only lets
/// searchJourney and the wagon map through with the WAF token a real page earns, so these calls
/// must run there. Each script is an async function expression; <see cref="Wrap"/> turns it into
/// a self-running snippet that posts the function's result back to the host, tagged with a
/// request id.
///
/// Seat map (since late 2026): the site reads the per-seat map with the tRPC query
/// wagonMap.getWagonMapData, keyed by the leg (stations, departure time, train) and needing no
/// sales session. The old GraphQL flow (createNewSalesSession → getSalesSession →
/// getWagonMapData → releaseSale on /api/v7) is gone, so nothing is created, held or released.
/// </summary>
public static class SeatFlow
{
    public const string MessageMarker = "__vrseats";

    /// <summary>
    /// Wraps an async function expression so that running it in the page posts its result object
    /// (plus <c>__vrseats: true</c> and <paramref name="rid"/>) via window.chrome.webview.postMessage.
    /// A thrown error becomes <c>{ error }</c>.
    /// </summary>
    public static string Wrap(string asyncFunction, string rid) => $$"""
(async () => {
  let out;
  try { out = await ({{asyncFunction}})(); } catch (e) { out = { error: String(e) }; }
  if (!out || typeof out !== "object") out = { value: out };
  out.{{MessageMarker}} = true;
  out.rid = {{Js(rid)}};
  window.chrome.webview.postMessage(JSON.stringify(out));
})();
""";

    /// <summary>
    /// Request headers the site's own tRPC client sends: the AWS WAF token from the page's WAF
    /// integration (when present), plus accept JSON.
    /// </summary>
    private const string HeadersHelper = """
  const vrHeaders = async () => {
    const h = { accept: "application/json" };
    try {
      if (window.AwsWafIntegration) {
        const t = await window.AwsWafIntegration.getToken();
        if (t) h["x-aws-waf-token"] = t;
      }
    } catch (e) { }
    return h;
  };
""";

    /// <summary>GET a same-origin vr.fi path in the page. Result: <c>{ status, body }</c>.</summary>
    public static string BuildFetchScript(string pathAndQuery) => $$"""
async () => {
{{HeadersHelper}}
  const r = await fetch({{Js(pathAndQuery)}}, { headers: await vrHeaders() });
  return { status: r.status, body: await r.text() };
}
""";

    /// <summary>
    /// For one segment: find the train among the segment's direct options (searchJourney), then
    /// read its wagon map (wagonMap.getWagonMapData). With no train number, the first direct
    /// option is used. Result: <c>{ matched, train, sjStatus, wagonStatus, map | sjError | wagonError }</c>.
    /// "matched: false" with sjStatus 200 means the train isn't sold for this pair (a micro-hop).
    /// </summary>
    public static string BuildSegmentScript(string from, string to, string date, string? trainNumber) => $$"""
async () => {
{{HeadersHelper}}
  const out = { from: {{Js(from)}}, to: {{Js(to)}}, train: {{Js(trainNumber)}}, matched: false };
  const inp = encodeURIComponent(JSON.stringify({ "0": {
    locale: "fi", arrivalStation: {{Js(to)}}, departureStation: {{Js(from)}}, departureTime: {{Js(date)}},
    passengers: [{ key: "k1", type: "ADULT", wheelchair: false, vehicles: [] }],
    placeTypes: ["SEAT", "CABIN_SEAT", "CABIN_BED"], filters: [] } }));
  const sjResp = await fetch("/api/trpc/journey.searchJourney?batch=1&input=" + inp, { headers: await vrHeaders() });
  out.sjStatus = sjResp.status;
  if (!sjResp.ok) { out.sjError = (await sjResp.text()).slice(0, 300); return out; }
  const sj = await sjResp.json();
  const data = sj && sj[0] && sj[0].result && sj[0].result.data;
  const options = ((data && data.options) || []).filter(o => o.legs && o.legs.length === 1);
  const opt = out.train ? options.find(o => o.legs[0].trainNumber === out.train) : options[0];
  if (!opt) return out;
  const leg = opt.legs[0];
  out.matched = true;
  out.train = leg.trainNumber;
  const wagonInput = {
    departureStation: leg.departureStation, arrivalStation: leg.arrivalStation,
    departureTime: leg.departureTime, trainNumber: leg.trainNumber, trainType: leg.trainType,
    travelPartyIncludesWheelchair: false };
  out.wagonInput = wagonInput;
  const wmResp = await fetch("/api/trpc/wagonMap.getWagonMapData?batch=1&input=" +
    encodeURIComponent(JSON.stringify({ "0": wagonInput })), { headers: await vrHeaders() });
  out.wagonStatus = wmResp.status;
  const text = await wmResp.text();
  let wm = null;
  try { wm = JSON.parse(text); } catch (e) { }
  let map = wm && wm[0] && wm[0].result && wm[0].result.data;
  if (map && !map.coaches && map.data && map.data.coaches) map = map.data;
  if (wmResp.ok && map && typeof map === "object" && Array.isArray(map.coaches)) out.map = map;
  else out.wagonError = text.slice(0, 300);
  return out;
}
""";

    /// <summary>A JavaScript literal for a string (or null), safely escaped.</summary>
    private static string Js(string? s) => JsonSerializer.Serialize(s);
}
