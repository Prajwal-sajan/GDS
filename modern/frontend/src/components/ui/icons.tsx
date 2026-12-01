// JourneyOS original icon set (shell + settings surfaces). 24px grid, 1.75 stroke, round caps/joins, 1.5px corner radii.
// Drawn for JourneyOS; replaces the inherited header geometry. Component APIs and names are unchanged so call sites
// (and the e2e / inventory hooks around them) are untouched.

/** Header / GDS pill icons (single compound path each). */
export const NAV_PATHS = {
  trips: "M4 9.5v-3A1.5 1.5 0 0 1 5.5 5h13A1.5 1.5 0 0 1 20 6.5v3a2.5 2.5 0 0 0 0 5v3a1.5 1.5 0 0 1-1.5 1.5h-13A1.5 1.5 0 0 1 4 17.5v-3a2.5 2.5 0 0 0 0-5zM14.5 5v2.5M14.5 10.75v2.5M14.5 16.5V19",
  gds: "M12 14.5a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5zM5.5 7.25a1.75 1.75 0 1 0 0-3.5 1.75 1.75 0 0 0 0 3.5zM18.5 7.25a1.75 1.75 0 1 0 0-3.5 1.75 1.75 0 0 0 0 3.5zM12 21.25a1.75 1.75 0 1 0 0-3.5 1.75 1.75 0 0 0 0 3.5zM6.9 6.6l3.3 3.6M17.1 6.6l-3.3 3.6M12 14.5v3.25",
  chats: "M5 5.5h14a1.5 1.5 0 0 1 1.5 1.5v8.5A1.5 1.5 0 0 1 19 17h-8l-4.5 3.5V17H5a1.5 1.5 0 0 1-1.5-1.5V7A1.5 1.5 0 0 1 5 5.5zM8 10h8M8 13h5",
  calls: "M4.5 14.5V12a7.5 7.5 0 0 1 15 0v2.5M4.5 14.5H7v4.5H6a1.5 1.5 0 0 1-1.5-1.5zM19.5 14.5H17v4.5h1a1.5 1.5 0 0 0 1.5-1.5zM17 19c0 1.2-1.8 2-4.5 2",
  schedules: "M5 6h14a1.5 1.5 0 0 1 1.5 1.5v11A1.5 1.5 0 0 1 19 20H5a1.5 1.5 0 0 1-1.5-1.5v-11A1.5 1.5 0 0 1 5 6zM3.5 10.5h17M8 3.5v4M16 3.5v4M7.5 14h2M11 14h2M14.5 14h2M7.5 17h2M11 17h2",
  routes: "M5.5 10.5a2.5 2.5 0 1 1 0-5 2.5 2.5 0 0 1 0 5zM18.5 21a2.5 2.5 0 1 1 0-5 2.5 2.5 0 0 1 0 5zM8 8h6.5a3 3 0 0 1 0 6h-5a3 3 0 0 0 0 6H16",
  crm: "M9 11a3.25 3.25 0 1 0 0-6.5A3.25 3.25 0 0 0 9 11zM3.5 19.5a5.5 5.5 0 0 1 11 0M16 4.75a3.1 3.1 0 0 1 0 6M17.5 14.2a5 5 0 0 1 3 4.8",
  vehicles: "M5 4.5h14A1.5 1.5 0 0 1 20.5 6v10.5h-17V6A1.5 1.5 0 0 1 5 4.5zM3.5 11.5h17M7.5 16.5V19M16.5 16.5V19M7 14h.01M17 14h.01",
  accounts: "M4 6.5A1.5 1.5 0 0 1 5.5 5H16v2.5M4 6.5v11.5a1.5 1.5 0 0 0 1.5 1.5h13a1.5 1.5 0 0 0 1.5-1.5v-9A1.5 1.5 0 0 0 18.5 7.5h-13A1.5 1.5 0 0 1 4 6.5zM20 11.5h-3.5a1.75 1.75 0 0 0 0 3.5H20",
  staff: "M6 3.5h12A1.5 1.5 0 0 1 19.5 5v14a1.5 1.5 0 0 1-1.5 1.5H6A1.5 1.5 0 0 1 4.5 19V5A1.5 1.5 0 0 1 6 3.5zM12 12a2.5 2.5 0 1 0 0-5 2.5 2.5 0 0 0 0 5zM8 17a4 4 0 0 1 8 0",
  dailyops: "M4 20h16M6.5 16.5v-4M10.5 16.5v-8M14.5 16.5v-6M18.5 16.5V5.5",
  sarathi: "M12 3.5l1.8 5.2 5.2 1.8-5.2 1.8-1.8 5.2-1.8-5.2L5 10.5l5.2-1.8zM18.5 16l.7 1.8 1.8.7-1.8.7-.7 1.8-.7-1.8-1.8-.7 1.8-.7z",
  bell: "M6 16.5V11a6 6 0 0 1 12 0v5.5l1.5 1.5h-15zM10 20.5a2.2 2.2 0 0 0 4 0",
  bus: "M6 4.5h12a2 2 0 0 1 2 2v9.5H4V6.5a2 2 0 0 1 2-2zM4 12h16M8 16v2.5M16 16v2.5M7.5 8h9",
} as const;
export type NavIcon = keyof typeof NAV_PATHS;

export function NavSvg({ name }: { name: NavIcon }) {
  return (
    <svg xmlns="http://www.w3.org/2000/svg" fill="none" viewBox="0 0 24 24" stroke="currentColor" strokeWidth={1.75} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
      <path d={NAV_PATHS[name]} />
    </svg>
  );
}

/** Settings-surface icons. */
const UI: Record<string, JSX.Element> = {
  chevronDown: <path d="M6.5 9.5 12 15l5.5-5.5" />,
  check: <path d="M5 12.5 9.5 17 19 7.5" />,
  globe: <><circle cx="12" cy="12" r="9" /><path d="M3.5 9h17M3.5 15h17M12 3c-2.6 2.6-3.5 5.8-3.5 9s.9 6.4 3.5 9c2.6-2.6 3.5-5.8 3.5-9S14.6 5.6 12 3z" /></>,
  settings: <><circle cx="12" cy="12" r="3" /><path d="M12 2.5v3M12 18.5v3M2.5 12h3M18.5 12h3M5.3 5.3l2.1 2.1M16.6 16.6l2.1 2.1M5.3 18.7l2.1-2.1M16.6 7.4l2.1-2.1" /></>,
  users: <path d={NAV_PATHS.crm} />,
  brush: <><path d="M12 3.5a8.5 8.5 0 1 0 0 17c1.2 0 1.8-.8 1.8-1.7 0-1.4-1.3-1.6-1.3-2.8 0-1 .8-1.5 1.8-1.5H16a4.5 4.5 0 0 0 4.5-4.5c0-3.6-3.8-6.5-8.5-6.5z" /><path d="M7.5 12h.01M9.5 8h.01M14.5 8h.01" /></>,
  sliders: <path d="M4 7h10M18 7h2M4 17h4M12 17h8M16 5v4M10 15v4" />,
  chat: <path d={NAV_PATHS.chats} />,
  spark: <path d={NAV_PATHS.sarathi} />,
  switchUser: <><circle cx="9" cy="8" r="3" /><path d="M3.5 19a5.5 5.5 0 0 1 9-4.2M15 14h6m0 0-2-2m2 2-2 2M21 19h-6m0 0 2-2m-2 2 2 2" /></>,
  lock: <><rect x="5" y="10.5" width="14" height="10" rx="2.5" /><path d="M8.5 10.5V8a3.5 3.5 0 0 1 7 0v2.5M12 14.5v2" /></>,
  phoneDevice: <><rect x="7" y="2.5" width="10" height="19" rx="2.5" /><path d="M10.5 18.5h3" /></>,
  info: <><circle cx="12" cy="12" r="9" /><path d="M12 11v5.5M12 7.75h.01" /></>,
  key: <><path d="M14.5 13a4.5 4.5 0 1 0-4.2-2.9L3.5 16.9v3.6h3.6v-2h2v-2h2l1-1a4.5 4.5 0 0 0 2.4.5z" /><path d="M16 8h.01" /></>,
};
export function UiIcon({ name }: { name: string }) {
  return <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={1.75} strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">{UI[name] ?? UI.info}</svg>;
}
