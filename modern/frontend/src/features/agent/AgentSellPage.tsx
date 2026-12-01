import { useState } from "react";
import { api, type AgentPax, type AgentSeat, type AgentService } from "../../api";
import { err, today, useAsync } from "../../Operations";

/**
 * Agent self-service sales (audit A-11). The server forces channel = agent, the seller = the signed-in agent and payment = agent credit,
 * and applies the agent's route restriction and credit limit; this screen only collects the trip, segment, seats and passengers.
 */
export function AgentSellPage() {
  const [date, setDate] = useState(today());
  const services = useAsync<AgentService[]>(() => api.agentServices(date), [date]);
  const [svc, setSvc] = useState<AgentService>();
  const [bp, setBp] = useState<number>();
  const [dp, setDp] = useState<number>();
  const seats = useAsync<AgentSeat[] | undefined>(() => (svc && bp && dp ? api.agentSeats(svc.tripId, bp, dp) : Promise.resolve(undefined)), [svc?.tripId, bp, dp]);
  const [pax, setPax] = useState<AgentPax[]>([]);
  const [busy, setBusy] = useState(false);
  const [msg, setMsg] = useState<string>();
  const [error, setError] = useState<string>();
  const mine = useAsync(() => api.agentBookings(), []);

  const pick = (s: AgentService | undefined) => { setSvc(s); setBp(s?.pickups[0]?.id); setDp(s?.drops[s.drops.length - 1]?.id); setPax([]); setMsg(undefined); setError(undefined); };
  const toggle = (s: AgentSeat) => {
    if (!s.available) return;
    setPax((p) => p.some((x) => x.seat === s.seat) ? p.filter((x) => x.seat !== s.seat)
      : [...p, { seat: s.seat, name: "", age: 30, gender: s.ladiesOnly ? "F" : "M", mobile: p.length === 0 ? "" : null, email: null, primary: p.length === 0 }]);
  };
  const edit = (i: number, patch: Partial<AgentPax>) => setPax((p) => p.map((x, j) => (j === i ? { ...x, ...patch } : x)));
  const total = pax.reduce((t, p) => t + (seats.data?.find((s) => s.seat === p.seat)?.fare ?? 0), 0);
  const valid = svc && bp && dp && pax.length > 0 && pax.every((p) => p.name.trim().length > 0 && p.age > 0) && /^\d{10}$/.test(pax[0]?.mobile ?? "");

  const book = async () => {
    if (!svc || !bp || !dp) return;
    setBusy(true); setError(undefined); setMsg(undefined);
    try {
      const r = await api.agentBook({ tripId: svc.tripId, boardingPointId: bp, droppingPointId: dp, passengers: pax.map((p, i) => ({ ...p, name: p.name.trim(), primary: i === 0 })) });
      setMsg(`Booked ${r.pnr} · ₹${r.totalFare.toFixed(2)} charged to your agent credit`);
      setPax([]); void seats.reload(); void mine.reload();
    } catch (e) { setError(err(e)); void seats.reload(); } finally { setBusy(false); }
  };

  return (
    <section aria-label="Sell tickets">
      <h2>Sell tickets</h2>
      <div className="row">
        <label>Travel date <input type="date" value={date} min={today()} onChange={(e) => { setDate(e.target.value); pick(undefined); }} /></label>
        <label>Service
          <select aria-label="Service" value={svc?.tripId ?? ""} onChange={(e) => pick(services.data?.find((s) => s.tripId === Number(e.target.value)))}>
            <option value="">{services.data?.length === 0 ? "No services on this date" : "Choose a service"}</option>
            {services.data?.map((s) => <option key={s.tripId} value={s.tripId}>{[s.departure?.slice(0, 5), s.serviceNumber, s.route].filter(Boolean).join(" · ")}</option>)}
          </select>
        </label>
        {svc && <label>Boarding <select aria-label="Boarding point" value={bp} onChange={(e) => { setBp(Number(e.target.value)); setPax([]); }}>
          {svc.pickups.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>}
        {svc && <label>Dropping <select aria-label="Dropping point" value={dp} onChange={(e) => { setDp(Number(e.target.value)); setPax([]); }}>
          {svc.drops.map((s) => <option key={s.id} value={s.id}>{s.name}</option>)}</select></label>}
      </div>
      {services.error && <p className="error" role="alert">{services.error}</p>}
      {seats.error && <p className="error" role="alert">{seats.error}</p>}

      {seats.data && (
        <div className="seat-grid" role="group" aria-label="Seats">
          {seats.data.map((s) => {
            const chosen = pax.some((p) => p.seat === s.seat);
            return (
              <button key={s.seat} type="button" disabled={!s.available} aria-pressed={chosen} onClick={() => toggle(s)}
                title={`${s.seat}${s.ladiesOnly ? " · ladies" : ""}${s.malesOnly ? " · gents" : ""}${s.fare != null ? ` · ₹${s.fare}` : ""}`}>
                {s.seat}{s.fare != null && s.available ? ` ₹${s.fare}` : ""}
              </button>
            );
          })}
        </div>
      )}

      {pax.length > 0 && (
        <table aria-label="Passengers">
          <thead><tr><th>Seat</th><th>Name</th><th>Age</th><th>Gender</th><th>Mobile</th></tr></thead>
          <tbody>{pax.map((p, i) => (
            <tr key={p.seat}>
              <td>{p.seat}</td>
              <td><input aria-label={`Name for ${p.seat}`} value={p.name} onChange={(e) => edit(i, { name: e.target.value })} /></td>
              <td><input aria-label={`Age for ${p.seat}`} type="number" min={1} max={120} value={p.age} onChange={(e) => edit(i, { age: Number(e.target.value) })} /></td>
              <td><select aria-label={`Gender for ${p.seat}`} value={p.gender} onChange={(e) => edit(i, { gender: e.target.value as "M" | "F" })}><option value="M">Male</option><option value="F">Female</option></select></td>
              <td>{i === 0 ? <input aria-label="Contact mobile" inputMode="numeric" value={p.mobile ?? ""} onChange={(e) => edit(i, { mobile: e.target.value.replace(/\D/g, "").slice(0, 10) })} /> : "—"}</td>
            </tr>))}
          </tbody>
        </table>
      )}
      {pax.length > 0 && <div className="row"><strong>Total ₹{total.toFixed(2)}</strong><button type="button" disabled={!valid || busy} onClick={() => void book()}>{busy ? "Booking…" : "Book on agent credit"}</button></div>}
      {msg && <p className="note" role="status">{msg}</p>}
      {error && <p className="error" role="alert">{error}</p>}

      <h3>My bookings</h3>
      {mine.error && <p className="error" role="alert">{mine.error}</p>}
      <table aria-label="My bookings"><thead><tr><th>PNR</th><th>Status</th><th>Fare</th></tr></thead>
        <tbody>{(mine.data ?? []).slice(0, 50).map((b) => <tr key={b.pnr}><td>{b.pnr}</td><td>{b.status}</td><td>₹{b.totalFare.toFixed(2)}</td></tr>)}</tbody>
      </table>
    </section>
  );
}
