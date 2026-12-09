const host = window.chrome.webview;
const surface = document.getElementById("terminal");
// The host sets this. It grows with the agent cards and can also change on its own.
let baseFontSize = 13;
const term = new Terminal({
  allowProposedApi: true, disableStdin: true, scrollback: 1500, fontSize: baseFontSize,
  fontFamily: "Cascadia Mono, Consolas, monospace",
  theme: { background: "#121823", foreground: "#e5eaf4", cursor: "#c4b5fd" }
});
const fit = new FitAddon.FitAddon();
term.loadAddon(fit);
term.open(surface);
const MIN_COLS = 60;
const MIN_ROWS = 15;
let controlling = false;
let resizePending;
let grid = { cols: 80, rows: 24 };
let fitted = { cols: 0, rows: 0 };
// The host raises this while it moves or resizes the window. Re-fitting on every
// intermediate frame resized the remote PTY continuously and made the console flicker.
let hostResizing = false;

function measure(force) {
  if (hostResizing && !force) return;
  term.options.fontSize = baseFontSize;
  let size = fit.proposeDimensions();
  if (!size || size.cols < 2 || size.rows < 2) return;
  if (size.cols < MIN_COLS || size.rows < MIN_ROWS) {
    const scale = Math.min(size.cols / MIN_COLS, size.rows / MIN_ROWS);
    term.options.fontSize = Math.max(5, Math.min(baseFontSize, Math.floor(baseFontSize * scale)));
    size = fit.proposeDimensions() || size;
  }
  const cols = Math.max(MIN_COLS, size.cols);
  const rows = Math.max(MIN_ROWS, size.rows);
  if (!force && cols === fitted.cols && rows === fitted.rows) return;
  fitted = { cols, rows };
  if (controlling) term.resize(cols, rows);
  host.postMessage({ type: "size", cols, rows });
}

new ResizeObserver(() => {
  clearTimeout(resizePending);
  resizePending = setTimeout(() => measure(false), 150);
}).observe(surface);

term.onData(data => { if (controlling) host.postMessage({ type: "input", data }); });
surface.addEventListener("focusin", () => host.postMessage({ type: "focus", active: true }));
surface.addEventListener("focusout", () => host.postMessage({ type: "focus", active: false }));

host.addEventListener("message", ({ data: message }) => {
  switch (message.type) {
    case "disable":
      controlling = false;
      term.options.disableStdin = true;
      break;
    case "reset":
      controlling = message.control;
      term.options.disableStdin = !controlling;
      term.reset();
      term.options.fontSize = baseFontSize;
      fitted = { cols: 0, rows: 0 };
      if (controlling) { measure(true); term.focus(); }
      break;
    case "font": {
      const size = Number(message.size);
      if (!Number.isFinite(size)) break;
      baseFontSize = Math.max(8, Math.min(32, size));
      term.options.fontSize = baseFontSize;
      fitted = { cols: 0, rows: 0 };
      measure(true);
      break;
    }
    case "host":
      hostResizing = message.resizing === true;
      clearTimeout(resizePending);
      if (!hostResizing) resizePending = setTimeout(() => measure(true), 120);
      break;
    case "grid":
      if (!controlling) {
        grid = { cols: message.cols, rows: message.rows };
        // Fit the remote grid without sending a resize to the active viewer.
        term.options.fontSize = baseFontSize;
        const available = fit.proposeDimensions();
        if (available) {
          const fontSize = Math.max(5, Math.min(baseFontSize,
            Math.floor(baseFontSize * Math.min(available.cols / grid.cols, available.rows / grid.rows))));
          if (fontSize !== term.options.fontSize) term.options.fontSize = fontSize;
        }
        if (term.cols !== grid.cols || term.rows !== grid.rows) term.resize(grid.cols, grid.rows);
      }
      break;
    case "data":
      term.write(Uint8Array.from(atob(message.data), ch => ch.charCodeAt(0)));
      break;
  }
});

host.postMessage({ type: "ready" });
measure(true);
