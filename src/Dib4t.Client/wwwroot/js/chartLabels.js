// Hover text for a chart's x-axis labels (the dashboard's invoicing chart: the budget number shows its client and
// descriptive). The texts are read at hover time from the container's data-hints (a JSON array, one per label, in the
// labels' order), so a re-rendered chart needs no new call. One listener per container, a single floating box.
const attached = new WeakSet();
let box;

function hintBox() {
  if (!box) {
    box = document.createElement("div");
    box.className = "chart-label-hint";
    box.setAttribute("role", "tooltip");
    box.hidden = true;
    document.body.appendChild(box);
  }
  return box;
}

function labelOf(container, target) {
  const label = target instanceof Element ? target.closest(".mud-charts-xaxis text") : null;
  return label && container.contains(label) ? label : null;
}

export function attach(container) {
  if (!container || attached.has(container)) {
    return;
  }
  attached.add(container);

  container.addEventListener("mouseover", (event) => {
    const label = labelOf(container, event.target);
    if (!label) {
      return;
    }
    const labels = Array.from(label.parentElement.querySelectorAll("text"));
    let hints = [];
    try {
      hints = JSON.parse(container.dataset.hints || "[]");
    } catch {
      return;
    }
    const lines = hints[labels.indexOf(label)];
    if (!Array.isArray(lines) || lines.length === 0) {
      return;
    }
    const hint = hintBox();
    hint.replaceChildren(...lines.map((line, i) => {
      const row = document.createElement("div");
      row.textContent = line;
      if (i === 0) {
        row.className = "chart-label-hint-title";
      }
      return row;
    }));
    hint.hidden = false;
    const rect = label.getBoundingClientRect();
    const width = hint.offsetWidth;
    const left = Math.min(Math.max(8, rect.left + rect.width / 2 - width / 2), window.innerWidth - width - 8);
    let top = rect.bottom + 8;
    if (top + hint.offsetHeight > window.innerHeight - 8) {
      top = Math.max(8, rect.top - hint.offsetHeight - 8);
    }
    hint.style.left = `${left}px`;
    hint.style.top = `${top}px`;
  });

  container.addEventListener("mouseout", (event) => {
    if (box && labelOf(container, event.target) && !labelOf(container, event.relatedTarget)) {
      box.hidden = true;
    }
  });
}
