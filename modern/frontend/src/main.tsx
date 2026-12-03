import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import App from "./App";
import "@fontsource-variable/inter";
import "@fontsource-variable/jetbrains-mono";
import "./styles/legacy";
import "./styles.css";
import "./styles/journeyos/tokens.css";
import "./styles/journeyos/theme.css";
import "./styles/journeyos/seat-standard.css";
import "./styles/journeyos/schedule-uniform.css";
import { loadBrand } from "./brand/brand";

void loadBrand();

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
