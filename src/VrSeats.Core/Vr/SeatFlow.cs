namespace VrSeats.Core.Vr;

/// <summary>
/// The vr.fi seat-map flow runs as JavaScript inside a real browser tab, because the
/// sale-creation POST is WAF-gated (bare HttpClient gets 404 — only the page context carries
/// the aws-waf-token + cookies). This class holds the persisted-query hashes and a JS template
/// that performs, for one leg: create sale → read wagon map → ALWAYS release the sale.
///
/// It never selects a seat (no createSeatChangeOffers), so beyond the transient auto-held seat
/// that VR assigns on session creation — which releaseSale frees — nothing is reserved.
/// </summary>
public static class SeatFlow
{
  public const string MessageMarker = "__vrseats";
    public const string GetSalesSessionHash = "d331e225a43bdafbfdae1822c62f34c5ac620cba9895faa2143445a604949024";
    public const string GetWagonMapDataHash = "3f69db39120b6a64dda257f0bb23481b85f2806ec08fb2b656a469b8178fc461";
    public const string ReleaseSaleHash = "5d70acc00c895743c3fef0ce90bb1c28009d7f81224b7c48e2184bb7a6116ee0";

    /// <summary>
    /// Builds a self-contained async IIFE that runs the flow for one leg and posts the result
    /// JSON back via window.chrome.webview.postMessage. Always calls releaseSale in finally.
    /// Placeholders are simple string substitutions (station codes / ISO date / hashes).
    /// </summary>
    public static string BuildScript(string from, string to, string date) => $$"""
(async () => {
  const out = { __vrseats: true, from: "{{from}}", to: "{{to}}", date: "{{date}}" };
  let saleId = null;
  const gql = async (op, vars, hash) => {
    const r = await fetch("/api/v7", {
      method: "POST", headers: { "content-type": "application/json" },
      body: JSON.stringify({ operationName: op, variables: vars,
        extensions: { persistedQuery: { version: 1, sha256Hash: hash } } })
    });
    return { status: r.status, json: await r.json().catch(() => null) };
  };
  try {
    const inp = encodeURIComponent(JSON.stringify({ "0": {
      locale: "fi", arrivalStation: "{{to}}", departureStation: "{{from}}",
      departureTime: "{{date}}",
      passengers: [{ key: "k1", type: "ADULT", wheelchair: false, vehicles: [] }],
      placeTypes: ["SEAT", "CABIN_SEAT", "CABIN_BED"], filters: [] } }));
    const sj = await (await fetch("/api/trpc/journey.searchJourney?batch=1&input=" + inp)).json();
    const options = sj[0].result.data.options || [];
    const opt = options.find(o => o.legs.length === 1) || options[0];
    if (!opt) { out.error = "no options"; }
    else {
      out.optionId = opt.id;
      out.train = opt.legs.map(l => l.trainNumber).join("+");
      const cs = await fetch("/api/trpc/sales.createNewSalesSession?batch=1", {
        method: "POST", headers: { "content-type": "application/json" },
        body: JSON.stringify({ "0": { journeyOptionId: opt.id } }) });
      out.createStatus = cs.status;
      const csj = await cs.json().catch(() => null);
      out.createRaw = JSON.stringify(csj).slice(0, 400);
      const data = csj && csj[0] && csj[0].result && csj[0].result.data;
      // create response shape: result.data = { success: true, data: "<saleId>" }
      saleId = (data && (data.data || data.id || data.saleId || data.sessionId)) || (typeof data === "string" ? data : null);
      out.saleId = saleId;
      if (saleId) {
        const ss = await gql("getSalesSession", { sessionId: saleId }, "{{SeatFlow.GetSalesSessionHash}}");
        out.sessionStatus = ss.status;
        const sales = ss && ss.json && ss.json.data && ss.json.data.salesSession;
        let leg = null;
        if (sales && Array.isArray(sales.groupJourneys)) {
          for (const g of sales.groupJourneys) {
            const pjs = (g && Array.isArray(g.passengerJourneys)) ? g.passengerJourneys : [];
            for (const pj of pjs) {
              const legs = (pj && Array.isArray(pj.legs)) ? pj.legs : [];
              for (const l of legs) {
                if (!leg) leg = l;
                if (l && l.departureStation === "{{from}}" && l.arrivalStation === "{{to}}") {
                  leg = l;
                  break;
                }
              }
            }
          }
        }
        const legKey = (leg && leg.legKey) || (opt.legs && opt.legs[0] && opt.legs[0].legKey) || null;
        out.legId = (leg && leg.id) || null;
        out.legKey = legKey;
        const wm = await gql("getWagonMapData", { saleId: saleId, legKey: legKey }, "{{SeatFlow.GetWagonMapDataHash}}");
        out.wagonStatus = wm.status;
        const map = wm && wm.json && wm.json.data && wm.json.data.wagonMapData;
        if (map && typeof map === "object") {
          const s = JSON.stringify(map);
          out.free = (s.match(/"bookable":true/g) || []).length;
          out.taken = (s.match(/"bookable":false/g) || []).length;
        } else {
          out.wagonMapNull = true;
        }
      }
    }
  } catch (e) { out.error = String(e); }
  finally {
    if (saleId) {
      try { const rel = await gql("releaseSale", { saleId: saleId }, "{{SeatFlow.ReleaseSaleHash}}");
            out.releaseStatus = rel.status;
            out.released = JSON.stringify(rel.json).includes("releaseSale"); }
      catch (e) { out.released = false; out.releaseError = String(e); }
    }
    window.chrome.webview.postMessage(JSON.stringify(out));
  }
})();
""";

    /// <summary>
    /// Like BuildScript but pins to a specific train number and returns the full wagonMapData
    /// (for WagonMap.Parse). Posts { matched, from, to, train, released, map } and always releases.
    /// </summary>
    /// <summary>Page-context search returning direct trains (number + departure) for a route/date.</summary>
    public static string BuildSearchTrainsScript(string from, string to, string date) => $$"""
(async () => {
  const out = { __vrseats: true, from: "{{from}}", to: "{{to}}", trains: [] };
  try {
    const inp = encodeURIComponent(JSON.stringify({ "0": {
      locale: "fi", arrivalStation: "{{to}}", departureStation: "{{from}}", departureTime: "{{date}}",
      passengers: [{ key: "k1", type: "ADULT", wheelchair: false, vehicles: [] }],
      placeTypes: ["SEAT", "CABIN_SEAT", "CABIN_BED"], filters: [] } }));
    const resp = await fetch("/api/trpc/journey.searchJourney?batch=1&input=" + inp);
    out.sjStatus = resp.status;
    if (resp.ok) {
      const sj = await resp.json();
      out.trains = (sj[0].result.data.options || [])
        .filter(o => o.legs.length === 1)
        .map(o => ({ train: o.legs[0].trainNumber, dep: o.departureTime, price: o.totalPrice }));
    }
  } catch (e) { out.error = String(e); }
  window.chrome.webview.postMessage(JSON.stringify(out));
})();
""";

    public static string BuildSegmentScript(string from, string to, string date, string trainNumber) => $$"""
(async () => {
  const out = { __vrseats: true, from: "{{from}}", to: "{{to}}", train: "{{trainNumber}}", matched: false };
  let saleId = null;
  const gql = async (op, vars, hash) => {
    const r = await fetch("/api/v7", { method: "POST", headers: { "content-type": "application/json" },
      body: JSON.stringify({ operationName: op, variables: vars,
        extensions: { persistedQuery: { version: 1, sha256Hash: hash } } }) });
    return { status: r.status, json: await r.json().catch(() => null) };
  };
  try {
    const inp = encodeURIComponent(JSON.stringify({ "0": {
      locale: "fi", arrivalStation: "{{to}}", departureStation: "{{from}}", departureTime: "{{date}}",
      passengers: [{ key: "k1", type: "ADULT", wheelchair: false, vehicles: [] }],
      placeTypes: ["SEAT", "CABIN_SEAT", "CABIN_BED"], filters: [] } }));
    const sjResp = await fetch("/api/trpc/journey.searchJourney?batch=1&input=" + inp);
    out.sjStatus = sjResp.status;
    if (!sjResp.ok) { window.chrome.webview.postMessage(JSON.stringify(out)); return; }
    const sj = await sjResp.json();
    const options = (sj[0].result.data.options || []).filter(o => o.legs.length === 1);
    const opt = options.find(o => o.legs[0].trainNumber === "{{trainNumber}}") || null;
    if (!opt) { window.chrome.webview.postMessage(JSON.stringify(out)); return; }
    out.matched = true; out.optionId = opt.id;
    const cs = await fetch("/api/trpc/sales.createNewSalesSession?batch=1", {
      method: "POST", headers: { "content-type": "application/json" },
      body: JSON.stringify({ "0": { journeyOptionId: opt.id } }) });
    const csj = await cs.json().catch(() => null);
    const data = csj && csj[0] && csj[0].result && csj[0].result.data;
    saleId = (data && (data.data || data.id || data.saleId || data.sessionId)) || (typeof data === "string" ? data : null);
    if (saleId) {
      const ss = await gql("getSalesSession", { sessionId: saleId }, "{{SeatFlow.GetSalesSessionHash}}");
      out.sessionStatus = ss.status;
      const sales = ss && ss.json && ss.json.data && ss.json.data.salesSession;
      let leg = null;
      if (sales && Array.isArray(sales.groupJourneys)) {
        for (const g of sales.groupJourneys) {
          const pjs = (g && Array.isArray(g.passengerJourneys)) ? g.passengerJourneys : [];
          for (const pj of pjs) {
            const legs = (pj && Array.isArray(pj.legs)) ? pj.legs : [];
            for (const l of legs) {
              if (!leg) leg = l;
              if (l && l.departureStation === "{{from}}" && l.arrivalStation === "{{to}}") {
                leg = l;
                break;
              }
            }
          }
        }
      }
      const legKey = (leg && leg.legKey) || (opt.legs && opt.legs[0] && opt.legs[0].legKey) || null;
      out.legId = (leg && leg.id) || null;
      out.legKey = legKey;
      const wm = await gql("getWagonMapData", { saleId: saleId, legKey: legKey }, "{{SeatFlow.GetWagonMapDataHash}}");
      const map = wm && wm.json && wm.json.data && wm.json.data.wagonMapData;
      out.wagonStatus = wm.status;
      if (map && typeof map === "object") out.map = map;
    }
  } catch (e) { out.error = String(e); }
  finally {
    if (saleId) {
      try { const rel = await gql("releaseSale", { saleId: saleId }, "{{SeatFlow.ReleaseSaleHash}}");
            out.released = JSON.stringify(rel.json).includes("releaseSale"); }
      catch (e) { out.released = false; out.releaseError = String(e); }
    }
    window.chrome.webview.postMessage(JSON.stringify(out));
  }
})();
""";
}
