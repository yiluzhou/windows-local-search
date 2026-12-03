import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import "./styles/index.css";

function App() {
  return (
    <main className="grid min-h-dvh place-items-center bg-surface text-fg">
      <div className="flex flex-col items-center gap-4">
        <img src="/logo-256.png" alt="" className="size-16" />
        <h1 className="text-2xl font-semibold">Local Search</h1>
        <p className="text-fg-muted">Rewrite in progress.</p>
      </div>
    </main>
  );
}

createRoot(document.getElementById("root")!).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
