import { useEffect, useMemo, useRef, useState } from "react";
import { api, type Me, type ScheduleDetail, type ScheduleRow, type TripSheet, type TripSheetPassenger } from "../../api";
import { BookingOverlay } from "../crm/BookingOverlay";
import { Modal, confirmDialog, toast, toastError } from "../../components/ui/feedback";
import { can, permissions } from "../../auth/permissions";
import { TicketWorkspaceV38 } from "./TicketWorkspaceV38";
import { ImportPickupChart, type ImportedChart } from "./PickupChartImport";
import { PrintPickupChart } from "./PickupChartPrint";
import { LocationPopup, NotifyMenu, SeatDiagram48, SummaryPopup, TimingsPopup, delay48, fetchPosition, notify48, validGps, type LayoutSeat, type SeatLayout, type SummaryKind } from "./ScheduleManageV48";
import { withJoIcons } from "../../components/ui/joGlyphs";

// Schedule overlay → Block tab. React port of legacy schedules-screenshot-v6.js bookingTab() + blockPanel() + seatsGraphic()
// (same classes). Seats: GET /trips/{id}/seats; block: POST /trips/{id}/blocks; unblock: DELETE /trips/{id}/blocks/{seat};
// Delay: POST /trips/{id}/delay; Notify: POST /trips/{id}/notify. Notifications are recorded (no messaging provider connected).
type Seat = { seatCode: string; deck: string; row: number; col: number; seatType: string; occupied: boolean; state: string; gender: string | null };
type Fares = { fares: { fromSequence: number; toSequence: number; seater: number; sleeperLower: number; sleeperUpper: number }[]; cities: { sequence: number; cityId: number; name: string }[] };

const P: Record<string, string> = withJoIcons({
  layout: "M4 4h7v7H4zM13 4h7v7h-7zM4 13h7v7H4zM13 13h7v7h-7z", copy: "M8 4h12v14H8zM4 8H3v13h13v-2", link: "M10 13a5 5 0 0 0 7 .3l3-3a5 5 0 0 0-7-7l-1.5 1.5M14 11a5 5 0 0 0-7-.3l-3 3a5 5 0 0 0 7 7l1.5-1.5",
  bus: "M4 17V6a2 2 0 0 1 2-2h12a2 2 0 0 1 2 2v11M4 13h16M4 17h16M7 17v3m10-3v3M7 9h2m6 0h2", user: "M20 21a8 8 0 0 0-16 0M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8Z",
  pin: "M20 10c0 5-8 12-8 12S4 15 4 10a8 8 0 1 1 16 0Zm-8 2a2 2 0 1 0 0-4 2 2 0 0 0 0 4Z", clock: "M12 6v6l4 2M22 12a10 10 0 1 1-20 0 10 10 0 0 1 20 0Z",
  bell: "M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9Zm-8 12a2 2 0 0 0 4 0", shield: "M12 22s8-4 8-11V5l-8-3-8 3v6c0 7 8 11 8 11Z",
  rupee: "M7 5h11M7 9h11m-9-4a5 5 0 0 1 0 10l7 5", check: "M20 6 9 17l-5-5", refresh: "M20 11a8 8 0 1 0-2 6M20 4v7h-7", arrowDown: "M12 5v14m-6-6 6 6 6-6",
  map: "M3 6l6-3 6 3 6-3v15l-6 3-6-3-6 3V6Zm6-3v15m6-12v15", arrowUp: "M12 19V5m-6 6 6-6 6 6", credit: "M2 6h20v12H2zM2 10h20", file: "M6 2h8l5 5v15H6zM14 2v6h5",
});
const I = ({ n, s = 16 }: { n: string; s?: number }) => <svg className="sx-svg" width={s} height={s} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={1.9} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d={P[n]} /></svg>;
const Bt = ({ n, label, cls = "", onClick, attrs }: { n: string; label: string; cls?: string; onClick?: () => void; attrs?: Record<string, string> }) =>
  <button type="button" className={`sx-btn ${cls}`} onClick={onClick} {...attrs}><I n={n} /><span>{label}</span></button>;

export function BlockTab({ row, detail, mode = "block", me }: { row: ScheduleRow; detail: ScheduleDetail; mode?: "block" | "bookings"; me?: Me }) {
  const [sheet, setSheet] = useState<TripSheet>();
  const [ticket, setTicket] = useState<string>();
  const [openReq, setOpenReq] = useState<{ pnr: string }>();
  const [seats, setSeats] = useState<Seat[]>();
  const [fares, setFares] = useState<Fares>();
  const [sel, setSel] = useState<Set<string>>(new Set());
  const [reason, setReason] = useState("Operator quota");
  const [gender, setGender] = useState("Any");
  const [hide, setHide] = useState(false);
  const [popup, setPopup] = useState<"" | SummaryKind | "timings" | "location">("");
  const [notifyAnchor, setNotifyAnchor] = useState<HTMLElement | null>(null);
  const [chartPnrs, setChartPnrs] = useState<string[]>([]);
  const [layout, setLayout] = useState<SeatLayout>();
  const [posText, setPosText] = useState("No verified live position");
  const [busy, setBusy] = useState(false);
  const [pair, setPair] = useState<[number, number]>();
  const [sharing, setSharing] = useState(false);
  const [shareMsg, setShareMsg] = useState<string>();
  const load = () => Promise.all([api.admin<Seat[]>(`/trips/${row.id}/seats`), api.admin<Fares>(`/schedules/${row.id}/fares`).catch(() => undefined), api.tripSheet(row.id).catch(() => undefined), permissions()])
    .then(([s, f, t]) => { setSeats(s); setFares(f); setSheet(t); return loadLayout(); }).catch(toastError);
  useEffect(() => { void load(); }, [row.id]); // eslint-disable-line react-hooks/exhaustive-deps

  const cities = fares?.cities ?? [];
  const [from, to] = pair ?? (cities.length > 1 ? [cities[0].sequence, cities[cities.length - 1].sequence] : [0, 0]);
  const loadLayout = () => api.admin<SeatLayout>(`/schedules/${row.id}/seat-layout${pair ? `?from=${pair[0]}&to=${pair[1]}` : ""}`).then(setLayout).catch(() => setLayout(undefined));
  useEffect(() => { if (pair) void loadLayout(); }, [pair?.[0], pair?.[1]]); // eslint-disable-line react-hooks/exhaustive-deps
  useEffect(() => {
    void fetchPosition(sheet?.vehicle?.id).then((p) => { const g = validGps(p); setPosText(g ? (p as { address?: string })?.address || `${g.lat.toFixed(5)}, ${g.lng.toFixed(5)}` : "No verified live position"); });
  }, [sheet?.vehicle?.id]);
  const counts = { blocked: (seats ?? []).filter((s) => s.state === "blocked").length };

  const pick = (s: LayoutSeat) => {
    if (mode === "bookings" && s.pnr) { setOpenReq({ pnr: s.pnr }); return; }
    if (mode === "bookings" && s.status !== "available" && s.status !== "blocked") return;
    if (!["available", "blocked"].includes(s.status)) return toast("Choose an available or blocked seat to modify.", "warn");
    setSel((x) => { const n = new Set(x); if (n.has(s.code)) n.delete(s.code); else n.add(s.code); return n; });
  };
  const apply = async (action: "block" | "unblock" | "follow_route") => {
    if (action === "follow_route") return toast("Routes carry no seat-block template in this backend; trip blocks are managed here only.", "warn");
    const list = [...sel];
    if (!list.length) return toast("Select seats on the layout first", "warn");
    if (!can("bookings.block_seats") && !can("schedules.modify")) return toast("No permission to block seats", "bad");
    if (!(await confirmDialog(`${action} ${list.length} selected seat(s)?`, { ok: "Confirm" }))) return;
    setBusy(true);
    try {
      if (action === "block") {
        const r = reason.trim() || "Operator quota";
        await api.admin(`/trips/${row.id}/blocks`, "POST", { seats: list.filter((c) => seats?.find((s) => s.seatCode === c)?.state === "free"), reason: gender === "Any" ? r : `${r} (${gender} only)` });
      } else {
        for (const c of list.filter((c) => seats?.find((s) => s.seatCode === c)?.state === "blocked")) await api.admin(`/trips/${row.id}/blocks/${encodeURIComponent(c)}`, "DELETE");
      }
      setSel(new Set()); await load(); toast("Seat block update saved", "ok");
    } catch (e) { toastError(e); } finally { setBusy(false); }
  };

  const doShare = async () => {
    if (sharing) return; setSharing(true);
    try {
      const cityId = (seq: number) => cities.find((c) => c.sequence === seq)?.cityId;
      const r = await shareLink(row.id, cityId(from), cityId(to));
      if (r.copied) toast("Booking link copied. Paste into WhatsApp or any chat.", "ok"); else setShareMsg(r.message);
    } catch (e) { toastError(e); } finally { setSharing(false); }
  };
  if (!seats) return <div className="sx-loading">Loading {mode}…</div>;
  const openTicket = (pnr: string) => (mode === "bookings" ? setOpenReq({ pnr }) : me ? setTicket(pnr) : toast("Booking details permission is required", "bad"));
  return (
    <div className={`sx-book-columns${hide ? " sx-hidefares" : ""}`}>
      <section className="sx-book-left">
        <header className="sx-book-head"><strong><I n="layout" /> Seat Layout</strong>
          <div><Bt n="copy" label="Copy" cls="mini" attrs={{ "data-sx-copy": "", title: "Copy seat layout image" }} onClick={() => void copyLayout()} /><Bt n="link" label={sharing ? "Sharing…" : "Share"} cls="mini" attrs={{ "data-sx-share": "", ...(sharing ? { disabled: "", "aria-busy": "true" } : {}) }} onClick={() => void doShare()} /></div></header>
        <div className="sx-book-ident"><I n="bus" s={13} /> {sheet?.vehicle?.registration || "Unassigned vehicle"} <span><I n="user" s={13} /> {sheet?.crew[0]?.name || "Crew pending"}</span><span>{row.serviceNumber}</span></div>
        <div className="sx-book-location"><I n="pin" s={13} /> {posText} <small></small></div>
        <div className="sx-station-tools">{([["stations", "Stations", "map"], ["pickups", "Pickups", "arrowUp"], ["drops", "Drops", "arrowDown"], ["bookedby", "Booked by", "credit"], ["bookings", "Bookings", "file"]] as const).map(([k, l, ic]) =>
          <button key={k} type="button" data-sx-summary={k} onClick={() => setPopup(k)}><I n={ic} s={15} /><small>{l}</small></button>)}</div>
        <div className="sx-journey-select">
          <label><I n="pin" s={12} /> From <select data-sx-fromcity="" value={from} onChange={(e) => { const a = Number(e.target.value); setPair([a, Math.max(to, cities.find((c) => c.sequence > a)?.sequence ?? to)]); }}>{cities.slice(0, -1).map((c) => <option key={c.sequence} value={c.sequence}>{c.name}</option>)}</select></label>
          <span>→</span>
          <label>To <select data-sx-tocity="" value={to} onChange={(e) => setPair([from, Number(e.target.value)])}>{cities.slice(1).map((c) => <option key={c.sequence} value={c.sequence} disabled={c.sequence <= from}>{c.name}</option>)}</select></label>
        </div>
        <div className="sx-seat-scroll">
          <SeatDiagram48 layout={layout} selected={sel} onSeat={pick} />
        </div>
        <div className="sx-legend">{[["available", "Available"], ["male", "Male (Booked)"], ["female", "Female (Booked)"], ["blocked", "Blocked"], ["hold", "Hold"], ["selected", "Selected"]].map(([t, l]) => <span key={t}><i className={`sx-legend-${t}`}></i>{l}</span>)}</div>
        <div className="sx-seat-bottom">
          <Bt n="pin" label="Location" cls="mini" attrs={{ "data-sx-location": "" }} onClick={() => setPopup("location")} />
          <Bt n="clock" label="Timings" cls="mini" attrs={{ "data-sx-timings": "" }} onClick={() => setPopup("timings")} />
          <Bt n="clock" label="Delay" cls="mini" attrs={{ "data-sx-delay": "" }} onClick={() => void delay48(row, load)} />
          <Bt n="bell" label="Notify" cls="mini" attrs={{ "data-sx-notify-pop": "", "aria-haspopup": "menu", "aria-expanded": String(!!notifyAnchor) }}
            onClick={() => setNotifyAnchor((a) => a ? null : document.querySelector<HTMLElement>(".sx-seat-bottom [data-sx-notify-pop]"))} />
          {notifyAnchor && <NotifyMenu anchor={notifyAnchor} onClose={() => setNotifyAnchor(null)} onPick={(t) => void notify48(row, chartPnrs, t)} />}
          <Bt n="shield" label={hide ? "Show fares" : "Hide fares"} cls="mini" attrs={{ "data-sx-hidefares": "", "aria-pressed": String(hide) }} onClick={() => setHide((h) => !h)} />
          <Bt n="rupee" label="Print" cls="mini" attrs={{ "data-sx-print": "" }} onClick={() => window.print()} />
        </div>
      </section>
      {popup === "timings" && <TimingsPopup sheet={sheet} onClose={() => setPopup("")} />}
      {popup === "location" && <LocationPopup sheet={sheet} onClose={() => setPopup("")} reload={() => api.tripSheet(row.id).then(setSheet)} />}
      {popup && popup !== "timings" && popup !== "location" && <SummaryPopup kind={popup} sheet={sheet} detail={detail} onClose={() => setPopup("")} onPnr={openTicket} />}
      {mode === "bookings" ? <section className="sx-book-right sx38-right">
        <PickupChart row={row} sheet={sheet} detail={detail} seats={seats} reload={load} onSelection={setChartPnrs} openRequest={openReq} />
      </section> :
      <section className="sx-book-right">
        <header className="sx-side-top"><I n="shield" /> Block <span className="sx-muted">({counts.blocked} blocked)</span></header>
        <div className="sx-block-hint"><h3>{sel.size ? `Selected seats: ${[...sel].join(", ")}` : "Select seats from the layout below"}</h3><p>Click seats to block or unblock them. Only available or already blocked seats may be changed.</p></div>
        <div className="sx-control-grid">
          <label className="sx-field"><span>Reason</span><input name="reason" type="text" value={reason} onChange={(e) => setReason(e.target.value)} /></label>
          <label className="sx-field"><span>Restriction</span><select name="gender" value={gender} onChange={(e) => setGender(e.target.value)}>{["Any", "Male", "Female"].map((g) => <option key={g} value={g}>{g}</option>)}</select></label>
        </div>
        <Bt n="shield" label="Block selected seats" cls="primary" attrs={{ "data-sx-block": "block", ...(busy ? { disabled: "" } : {}) }} onClick={() => void apply("block")} />
        <Bt n="check" label="Unblock selected seats" attrs={{ "data-sx-block": "unblock" }} onClick={() => void apply("unblock")} />
        <Bt n="refresh" label="Follow route blocks" attrs={{ "data-sx-block": "follow_route" }} onClick={() => void apply("follow_route")} />
        <div className="sx-preview-note"><I n="shield" s={15} /> Seat block changes use the existing authorized schedule API after confirmation.</div>
      </section>}
      {shareMsg && <ShareFallback message={shareMsg} onClose={() => setShareMsg(undefined)} />}
      {ticket && me && <BookingOverlay me={me} pnr={ticket} onClose={() => { setTicket(undefined); void load(); }} />}
    </div>
  );
}

const T = { ticket: "M3 6h18v12H3zM8 6v3m0 6v3M16 6v3m0 6v3", print: "M6 9V3h12v6M6 18H3V9h18v9h-3M6 15h12v7H6z", upload: "M12 16V3m-5 5 5-5 5 5M4 16v4h16v-4",
  trash: "M4 7h16m-12 0-1 14h10L16 7m-6 4v6m4-6v6M9 7V4h6v3", bell: "M18 8a6 6 0 0 0-12 0c0 7-3 7-3 9h18c0-2-3-2-3-9Zm-8 12a2 2 0 0 0 4 0",
  history: "M3 12a9 9 0 1 0 3-6.7M3 3v5h5m4-1v5l3 2", pin: "M20 10c0 5-8 12-8 12S4 15 4 10a8 8 0 0 1 16 0Z", phone: "M22 17v3a2 2 0 0 1-2.2 2A20 20 0 0 1 2 4.2 2 2 0 0 1 4 2h3l2 5-3 2a16 16 0 0 0 9 9l2-3 5 2Z" };
/** legacy schedule-bookings-v38 icon(): sx38-svg */
const I38 = ({ n, s = 19 }: { n: keyof typeof T; s?: number }) => <svg className="sx38-svg" viewBox="0 0 24 24" width={s} height={s} fill="none" stroke="currentColor" strokeWidth={1.9} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true"><path d={T[n]} />{n === "pin" && <circle cx="12" cy="10" r="2" />}</svg>;
const B38 = ({ label, n, cls = "", disabled, onClick }: { label: string; n: keyof typeof T; cls?: string; disabled?: boolean; onClick: () => void }) =>
  <button type="button" className={`sx38-btn ${cls}`} disabled={disabled} onClick={onClick}><I38 n={n} s={18} /> <span>{label}</span></button>;
const t12 = (s?: string | null) => s && /^\d\d:\d\d/.test(s) ? `${Number(s.slice(0, 2)) % 12 || 12}:${s.slice(3, 5)} ${Number(s.slice(0, 2)) >= 12 ? "PM" : "AM"}` : "—";
const GROUPS = ["Pickup", "Drop", "City", "Source", "Booked On", "Fare", "Trips"] as const;
const keyOf = (p: TripSheetPassenger) => `${p.pnr}\u001f${p.seat}`;
const labelOf = (p: TripSheetPassenger, g: string) => g === "Drop" ? p.dropping?.name || "Drop not assigned" : g === "City" ? p.from || "City unavailable" : g === "Source" ? p.source || "Unknown"
  : g === "Booked On" ? (p.bookedAt ? p.bookedAt.slice(0, 10) : "Booking date unavailable") : g === "Fare" ? `₹${Number(p.fare ?? 0).toLocaleString("en-IN")}` : g === "Trips" ? `${p.trips ?? 0} Trips` : p.boarding?.name || "Pickup not assigned";

/** legacy schedule-bookings-v38 chart()/historyChart()/bulkCancel(): Pickup Chart and History panels. */
function PickupChart({ row, sheet, detail, seats, reload, onSelection, openRequest }: { row: ScheduleRow; sheet?: TripSheet; detail: ScheduleDetail; seats: Seat[]; reload: () => Promise<unknown>; onSelection: (pnrs: string[]) => void; openRequest?: { pnr: string } }) {
  const tripId = row.id;
  const [panel, setPanel] = useState<"chart" | "history" | "ticket">("chart");
  const [tk, setTk] = useState<{ pnr: string; seat?: string }>();
  const openTk = (pnr: string, seat?: string) => { setTk({ pnr, seat }); setPanel("ticket"); };
  useEffect(() => { if (openRequest) openTk(openRequest.pnr); }, [openRequest]); // eslint-disable-line react-hooks/exhaustive-deps
  const [group, setGroup] = useState<string>("Pickup");
  const [sel, setSel] = useState<Set<string>>(new Set());
  const [q, setQ] = useState("");
  const [notify, setNotify] = useState(false);
  const [importing, setImporting] = useState(false);
  const [imported, setImported] = useState<ImportedChart | null>(null);
  const [printing, setPrinting] = useState<"" | "current" | "imported">("");
  const loadImported = () => api.admin<{ imported: ImportedChart | null }>(`/schedules/${tripId}/pickup-chart/imported`).then((r) => setImported(r.imported)).catch(() => undefined);
  useEffect(() => { void loadImported(); }, [tripId]); // eslint-disable-line react-hooks/exhaustive-deps
  const people = (sheet?.passengers ?? []).filter((p) => !["cancelled", "released", "expired"].includes(p.status));
  const total = people.length;
  const counts = { available: seats.filter((s) => s.state === "free").length, booked: seats.filter((s) => s.state === "booked" || s.state === "held").length, blocked: seats.filter((s) => s.state === "blocked").length };
  const groups = useMemo(() => {
    const m = new Map<string, TripSheetPassenger[]>();
    for (const p of people) { const l = labelOf(p, group); if (!m.has(l)) m.set(l, []); m.get(l)!.push(p); }
    return [...m.entries()].sort((a, b) => group === "Pickup" || group === "Drop"
      ? ((group === "Pickup" ? a[1][0].boarding?.time : a[1][0].dropping?.time) ?? "").localeCompare((group === "Pickup" ? b[1][0].boarding?.time : b[1][0].dropping?.time) ?? "")
      : a[0].localeCompare(b[0]));
  }, [people, group]);
  const toggle = (list: TripSheetPassenger[], on: boolean) => setSel((x) => { const n = new Set(x); for (const p of list) if (on) n.add(keyOf(p)); else n.delete(keyOf(p)); return n; });
  const chosen = people.filter((p) => sel.has(keyOf(p)));
  const pnrs = [...new Set(chosen.map((p) => p.pnr))];
  const pnrKey = pnrs.join(",");
  useEffect(() => { onSelection(pnrKey ? pnrKey.split(",") : []); }, [pnrKey]); // eslint-disable-line react-hooks/exhaustive-deps

  const cancel = async () => {
    if (!chosen.length || !can("bookings.cancel") && !can("schedules.modify")) return;
    const byPnr = new Map<string, string[]>();
    for (const p of chosen) byPnr.set(p.pnr, [...(byPnr.get(p.pnr) ?? []), p.seat]);
    const operator = await confirmDialog("Who initiated this cancellation? Choose Operator for a full refund override, or Cancel to apply the passenger refund policy.", { ok: "Operator (full refund)" });
    const summary = [...byPnr].map(([pnr, s]) => `PNR ${pnr} · seats ${s.join(", ")}`).join("\n");
    if (!(await confirmDialog(`Cancellation cannot be undone. Review:\n${summary}\nRefunds follow the ${operator ? "operator override (full refund)" : "passenger refund policy"}.`, { ok: "Cancel selected tickets", danger: true }))) return;
    let done = 0; const failed: string[] = [];
    for (const [pnr, s] of byPnr) {
      try { await api.admin(`/bookings/${encodeURIComponent(pnr)}/cancel`, "POST", { seats: s, by: operator ? "operator" : "passenger", reason: "Operator cancellation", notify: true }); done++; }
      catch (e) { failed.push(`${pnr}: ${(e as Error).message}`); }
    }
    setSel(new Set()); await reload();
    toast(`${done} PNR cancellation(s) applied${failed.length ? `; ${failed.length} failed: ${failed.join("; ")}` : ""}`, failed.length ? "warn" : "ok");
  };

  return <>
    <nav className="sx38-right-tabs" aria-label="Bookings right panel">
      <button type="button" data-v38="chart" className={panel === "chart" ? "active" : ""} onClick={() => setPanel("chart")}><I38 n="pin" /> Pickup Chart</button>
      <button type="button" data-v38="chart-history" className={panel === "history" ? "active" : ""} onClick={() => setPanel("history")}><I38 n="history" /> History</button>
      {tk && <button type="button" data-v38="ticket" className={panel === "ticket" ? "active" : ""} onClick={() => setPanel("ticket")}><I38 n="ticket" /> Seat {tk.seat || "—"} — {tk.pnr}</button>}
    </nav>
    <div className="sx38-panel-body">{panel === "ticket" && tk ? (
      <TicketWorkspaceV38 pnr={tk.pnr} seat={tk.seat} tripId={tripId} onClose={() => { setTk(undefined); setPanel("chart"); }} onChanged={() => void reload()} />
    ) : panel === "history" ? (
      <HistoryPanel48 tripId={tripId} travelDate={detail.travelDate} onTicket={openTk} />
    ) : <>
      <div className="sx38-stats"><span className="available"><i></i> Available <b>{counts.available}</b></span><span className="booked"><i></i> Booked <b>{counts.booked}</b></span><span className="blocked"><i></i> Blocked <b>{counts.blocked}</b></span></div>
      <div className="sx38-toolbar">
        <B38 label="Print Pickup Chart" n="print" cls="primary" onClick={() => setPrinting("current")} />
        <B38 label="Import Pickup Chart" n="upload" onClick={() => can("bookings.modify") || can("schedules.modify") ? setImporting(true) : toast("Booking modification permission required", "bad")} />
        {imported && <B38 label={`Imported (${imported.rows.length})`} n="ticket" onClick={() => setPrinting("imported")} />}
        <span className="sx38-toolbar-divider"></span>
        <B38 label={`Cancel (${chosen.length})`} n="trash" cls="danger" disabled={!chosen.length} onClick={() => void cancel()} />
        <div className="sx48-notify-holder"><B38 label={`Notify (${chosen.length}) ▾`} n="bell" disabled={!chosen.length} onClick={() => setNotify((o) => !o)} />
          {notify && pnrs.length > 0 && <NotifyMenu onClose={() => setNotify(false)} onPick={(t) => void notify48(row, pnrs, t)} />}</div>
        <B38 label="History" n="history" onClick={() => setPanel("history")} />
      </div>
      {importing && <ImportPickupChart detail={detail} onClose={() => setImporting(false)} onImported={() => void loadImported()} />}
      {printing && <PrintPickupChart detail={detail} sheet={sheet} imported={imported} initialSource={printing} onClose={() => setPrinting("")} />}
      <div className="sx38-groupcontrols"><span>Group by:</span>{GROUPS.map((g) => <button key={g} type="button" data-v38="group" data-group={g} className={group === g ? "active" : ""} aria-pressed={group === g} onClick={() => setGroup(g)}>{g}{g === "Pickup" ? " ↑" : ""}</button>)}</div>
      <div className="sx38-selection"><label><input type="checkbox" data-v38-all="" checked={total > 0 && chosen.length === total} onChange={(e) => toggle(people, e.target.checked)} /> {chosen.length} of {total} passengers selected</label>
        <button type="button" data-v38="select-all" onClick={() => toggle(people, true)}>Select All</button><button type="button" data-v38="clear" onClick={() => setSel(new Set())}>Clear</button>
        <input data-v38-search="" type="search" placeholder="Search passenger / PNR / seat" value={q} aria-label="Search pickup chart" onChange={(e) => setQ(e.target.value)} /></div>
      <div className="sx38-pick-scroll">{groups.map(([label, ps]) => {
        const m = ps.filter((p) => !q || [p.name, p.pnr, p.seat, p.phone].join(" ").toLowerCase().includes(q.toLowerCase()));
        if (!m.length) return null;
        const f = m[0], tm = group === "Drop" ? f.dropping?.time : f.boarding?.time, day = (group === "Drop" ? f.dropping?.day : f.boarding?.day) || 1;
        return <section key={label} className="sx38-pick-group"><header className="sx38-pick-head">
          <input type="checkbox" aria-label={`Select all at ${label}`} checked={m.every((p) => sel.has(keyOf(p)))} onChange={(e) => toggle(m, e.target.checked)} />
          <span className="sx38-pin"><I38 n="pin" s={22} /></span><b title={label}>{label}</b>
          {tm && <span className="sx38-time">Day {day} - {t12(tm)}</span>}<span className="sx38-seat-count">{m.length} seat(s)</span></header>
          {m.map((p) => <div key={keyOf(p)} className="sx38-pick-person" data-v38-person={p.pnr}>
            <input type="checkbox" aria-label={`Select passenger ${p.name} seat ${p.seat}`} checked={sel.has(keyOf(p))} onChange={(e) => toggle([p], e.target.checked)} />
            <span className="sx38-seat-pill">{p.seat}</span>
            <div className="sx38-person-data"><button type="button" className="sx38-pnr-link" onClick={() => openTk(p.pnr, p.seat)}>{p.name || "Passenger"}</button>
              <div className="sx38-person-metas"><span className="sx38-phone"><I38 n="phone" s={14} /> {p.phone || "—"}</span>
                <button type="button" className="sx38-pnr-number" onClick={() => openTk(p.pnr, p.seat)}>{p.pnr}</button>
                <strong>{p.fare != null ? `₹${Number(p.fare).toLocaleString("en-IN")}` : "—"}</strong><span className="sx38-trip-pill">Trips {p.trips ?? 0}</span></div>
              <div className="sx38-person-sub">→ {p.dropping?.name || "Drop not assigned"}{p.dropping?.time ? ` (Day ${p.dropping.day || 1} - ${t12(p.dropping.time)})` : ""}<span className="sx38-source">{p.source || "GDS"}</span></div></div>
            <span className={`sx38-gender ${String(p.gender ?? "").toUpperCase().startsWith("F") ? "female" : "male"}`}>{String(p.gender ?? "").toUpperCase().startsWith("F") ? "F" : "M"}</span></div>)}
        </section>;
      })}{!groups.length && <div className="sx38-no-data">No passengers match these filters.</div>}</div>
    </>}</div>
  </>;
}

/** legacy schedule-manage-v48 historyPanel(): timestamped bookings / holds / seat blocks, oldest first, with filters. */
type Ev48 = { id: string; kind: string; at: string; status: string; message: string; source: string; pnr: string | null; ticket: string | null; seats: string[]; reason: string; passengers: { seat: string; name: string; age: number | null; gender: string }[] };
type H48 = { counts: Record<string, number>; events: Ev48[] };
function HistoryPanel48({ tripId, travelDate, onTicket }: { tripId: number; travelDate: string; onTicket: (pnr: string, seat?: string) => void }) {
  const [data, setData] = useState<H48>();
  const [err, setErr] = useState("");
  const [filter, setFilter] = useState("all");
  useEffect(() => { api.admin<H48>(`/schedules/${tripId}/manage-bookings/v48`).then(setData).catch((e) => setErr((e as Error).message)); }, [tripId]);
  if (!data) return <div className="sx38-no-data">{err || "Loading history…"}</div>;
  const c = data.counts;
  const opts: [string, string, number][] = [["all", "All", c.all], ["seat_blocks", "Seat blocks", c.seat_blocks], ["bookings", "Bookings", c.bookings], ["released", "Released", c.released], ["confirmed", "Confirmed", c.confirmed], ["expired", "Expired", c.expired], ["blocked", "Blocked (active)", c.blocked_active]];
  const events = data.events.filter((e) => filter === "all" ? true : filter === "seat_blocks" ? e.kind === "blocked" : filter === "bookings" ? !!e.pnr : filter === "blocked" ? e.status === "blocked" : e.status === filter);
  const cls = (s: string) => ["released", "confirmed", "expired", "blocked"].includes(s) ? s : "recorded";
  const dt = (s: string) => new Date(s).toLocaleString("en-IN", { timeZone: "Asia/Kolkata", day: "2-digit", month: "short", year: "numeric", hour: "2-digit", minute: "2-digit", hour12: true });
  return <section className="sx48-history"><p className="sx48-history-intro">{travelDate} · seat blocks and bookings · oldest first · schedule on/off is in the Schedule History tab · times in IST</p>
    <div className="sx48-history-filters">{opts.map(([id, l, n]) => <button key={id} type="button" data-v48-history-filter={id} className={`${filter === id ? "active " : ""}${id}`} onClick={() => setFilter(id)}>{l} {Number(n || 0)}</button>)}</div>
    <p className="sx48-history-provenance">Only timestamped booking and seat-block records are shown. Missing historical transitions are not inferred.</p>
    <div className="sx48-timeline">{events.map((e) => {
      const people = e.passengers.map((p) => `${p.name}, ${p.gender || "—"}, ${p.age ?? "—"} yrs, seat ${p.seat}`).join(" · ");
      return <article key={e.id} className={`sx48-event ${cls(e.status)}`} data-sx48-event-id={e.id}><span className="sx48-event-dot"></span><div className="sx48-event-card">
        <header><div><strong>{e.source || "GDS"}{e.pnr ? `: PNR ${e.pnr}` : " · Seat block"}</strong>{e.ticket ? <> <span className="muted">(ticket {e.ticket})</span></> : null}</div>
          <span className={`sx48-event-status ${cls(e.status)}`}>{e.status || "Recorded"}</span></header>
        {people && <p>{people}</p>}{e.seats.length > 0 && <p>Seats {e.seats.join(", ")}</p>}
        <p className="sx48-event-msg">{e.message || "Event recorded"} at {dt(e.at)}{e.reason ? ` · ${e.reason}` : ""}</p>
        {e.pnr && <button type="button" data-v38="open-ticket" data-pnr={e.pnr} onClick={() => onTicket(e.pnr!, e.passengers[0]?.seat)}>View ticket</button>}
      </div></article>;
    })}<div className="sx48-history-empty" hidden={events.length > 0}>No recorded events match this filter.</div></div></section>;
}

/** legacy seat-layout-copy-v49: copy the rendered seat diagram as a PNG (SVG foreignObject → canvas). */
async function copyLayout() {
  const node = document.querySelector<HTMLElement>(".sx48-deck-holder");
  if (!node) return;
  try {
    const { width, height } = node.getBoundingClientRect();
    const css = [...document.styleSheets].map((s) => { try { return [...s.cssRules].map((r) => r.cssText).join(""); } catch { return ""; } }).join("");
    const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${width}" height="${height}"><foreignObject width="100%" height="100%"><div xmlns="http://www.w3.org/1999/xhtml"><style>${css}</style>${node.outerHTML}</div></foreignObject></svg>`;
    const img = new Image(); img.src = "data:image/svg+xml;charset=utf-8," + encodeURIComponent(svg);
    await img.decode();
    const c = document.createElement("canvas"); c.width = width * 2; c.height = height * 2;
    const g = c.getContext("2d")!; g.scale(2, 2); g.fillStyle = "#fff"; g.fillRect(0, 0, width, height); g.drawImage(img, 0, 0);
    const blob = await new Promise<Blob>((ok, no) => c.toBlob((b) => (b ? ok(b) : no(new Error("Image unavailable"))), "image/png"));
    await navigator.clipboard.write([new ClipboardItem({ "image/png": blob })]);
    toast("Seat layout image copied", "ok");
  } catch (e) { toast(`Could not copy the seat layout image: ${(e as Error).message}`, "bad"); }
}

/** legacy schedule-booking-share-v50: route/date booking-search link for the displayed segment, copied for WhatsApp. */
type ShareResp = { message: string; booking_url: string; link_type: string };
function validShare(r: ShareResp) {
  if (!r || typeof r.message !== "string" || typeof r.booking_url !== "string") throw new Error("Booking-link response is incomplete");
  const u = new URL(r.booking_url);
  if (u.protocol !== "https:" || u.username || u.password || !u.searchParams.get("fromCity") || !u.searchParams.get("toCity")
    || !/^\d{4}-\d{2}-\d{2}$/.test(u.searchParams.get("journeyDate") || "") || !r.message.endsWith(r.booking_url) || r.link_type !== "route_date_search")
    throw new Error("Booking link is not a verified route/date search URL");
  return r;
}
async function shareLink(tripId: number, fromCityId: number | undefined, toCityId: number | undefined): Promise<{ copied: boolean; message: string }> {
  const q = new URLSearchParams(); if (fromCityId) q.set("from_city_id", String(fromCityId)); if (toCityId) q.set("to_city_id", String(toCityId));
  // Start the clipboard write before awaiting so the click's user activation survives the API call.
  const resp = api.admin<ShareResp>(`/schedules/${tripId}/booking-share?${q}`).then(validShare);
  if (typeof ClipboardItem !== "undefined" && navigator.clipboard?.write) {
    try { await navigator.clipboard.write([new ClipboardItem({ "text/plain": resp.then((r) => new Blob([r.message], { type: "text/plain" })) })]); return { copied: true, message: (await resp).message }; }
    catch { /* fall through */ }
  }
  const r = await resp;
  try { await navigator.clipboard.writeText(r.message); return { copied: true, message: r.message }; } catch { return { copied: false, message: r.message }; }
}
function ShareFallback({ message, onClose }: { message: string; onClose: () => void }) {
  const ref = useRef<HTMLTextAreaElement>(null);
  useEffect(() => { ref.current?.focus(); ref.current?.select(); }, []);
  const copy = async () => {
    try { await navigator.clipboard.writeText(message); }
    catch { ref.current?.select(); if (!document.execCommand("copy")) return toast("Select the message and copy it manually", "warn"); }
    toast("Booking message copied", "ok"); onClose();
  };
  return <Modal title="Share booking link" onClose={onClose}>
    <p>Copy this route and travel-date booking message, then paste it into WhatsApp or any chat. Your WhatsApp app may create the website preview automatically.</p>
    <textarea ref={ref} data-sx50-message="" readOnly rows={5} spellCheck={false} aria-label="Passenger booking link message" value={message}
      style={{ width: "100%", minHeight: 110, font: "inherit", resize: "vertical", border: "1px solid #cad4ec", borderRadius: 10, padding: 12 }} />
    <p className="sx-muted">This opens the operator’s booking website search for the selected route and date. It does not preselect a particular bus unless the booking site supports that separately.</p>
    <button type="button" className="btn primary" data-sx50-copy="" onClick={() => void copy()}>Copy booking message</button>
  </Modal>;
}
