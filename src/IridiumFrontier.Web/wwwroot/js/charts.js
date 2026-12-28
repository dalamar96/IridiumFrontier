/* Small dependency-free SVG line chart with legend, crosshair tooltip and table view. */
window.FrontierCharts = (() => {
  "use strict";
  const NS = "http://www.w3.org/2000/svg";
  const W = 420, H = 200, L = 40, R = 14, T = 10, B = 24;

  function svg(tag, attrs, parent) {
    const node = document.createElementNS(NS, tag);
    Object.entries(attrs || {}).forEach(([k, v]) => node.setAttribute(k, v));
    if (parent) parent.appendChild(node);
    return node;
  }

  function el(tag, text, className) {
    const node = document.createElement(tag);
    if (text !== undefined) node.textContent = text;
    if (className) node.className = className;
    return node;
  }

  function niceMax(value) {
    const step = Math.pow(10, Math.floor(Math.log10(Math.max(1, value))));
    for (const m of [1, 2, 2.5, 5, 10]) if (m * step >= value) return m * step;
    return 10 * step;
  }

  /* series: [{name, cls, values}], labels: x values (rounds) */
  function line(host, { labels, series, label }) {
    host.replaceChildren();
    if (!labels.length) {
      host.appendChild(el("p", "History appears after the first market round.", "muted"));
      return;
    }
    const max = niceMax(Math.max(1, ...series.flatMap((s) => s.values)));
    const x = (i) => L + (labels.length === 1 ? (W - L - R) / 2 : (i * (W - L - R)) / (labels.length - 1));
    const y = (v) => T + (H - T - B) * (1 - v / max);

    const legend = el("ul", undefined, "legend");
    series.forEach((s) => {
      const item = el("li");
      item.appendChild(el("span", "", "key " + s.cls));
      item.appendChild(document.createTextNode(s.name + " " + s.values[s.values.length - 1]));
      legend.appendChild(item);
    });
    host.appendChild(legend);

    const wrap = el("div", undefined, "chart");
    const root = svg("svg", { viewBox: `0 0 ${W} ${H}`, role: "img", "aria-label": label }, wrap);
    for (let i = 0; i <= 4; i++) {
      const value = (max * i) / 4;
      svg("line", { x1: L, x2: W - R, y1: y(value), y2: y(value), class: i ? "grid" : "axis" }, root);
      svg("text", { x: L - 6, y: y(value) + 3, class: "tick", "text-anchor": "end" }, root).textContent = Math.round(value);
    }
    const every = Math.max(1, Math.ceil(labels.length / 8));
    labels.forEach((l, i) => {
      if (i % every === 0 || i === labels.length - 1) {
        svg("text", { x: x(i), y: H - 8, class: "tick", "text-anchor": "middle" }, root).textContent = l;
      }
    });
    series.forEach((s) => {
      svg("polyline", { points: s.values.map((v, i) => `${x(i)},${y(v)}`).join(" "), class: "line " + s.cls }, root);
      const last = s.values.length - 1;
      svg("circle", { cx: x(last), cy: y(s.values[last]), r: 4, class: "dot " + s.cls }, root);
    });

    const cross = svg("line", { y1: T, y2: H - B, class: "cross", visibility: "hidden" }, root);
    const tip = el("div", undefined, "tooltip");
    tip.hidden = true;
    wrap.appendChild(tip);
    root.addEventListener("pointermove", (event) => {
      const box = root.getBoundingClientRect();
      const at = ((event.clientX - box.left) / box.width) * W;
      let best = 0;
      labels.forEach((_, i) => { if (Math.abs(x(i) - at) < Math.abs(x(best) - at)) best = i; });
      cross.setAttribute("x1", x(best));
      cross.setAttribute("x2", x(best));
      cross.setAttribute("visibility", "visible");
      tip.replaceChildren(el("strong", "Round " + labels[best]),
        ...series.map((s) => el("div", `${s.name}: ${s.values[best]}`)));
      tip.hidden = false;
      tip.style.left = (x(best) > W / 2 ? 4 : (box.width - tip.offsetWidth - 4)) + "px";
    });
    root.addEventListener("pointerleave", () => { tip.hidden = true; cross.setAttribute("visibility", "hidden"); });
    host.appendChild(wrap);

    const details = el("details");
    details.appendChild(el("summary", "Table view"));
    const table = el("table", undefined, "data compact");
    const head = table.createTHead().insertRow();
    ["Round", ...series.map((s) => s.name)].forEach((t) => head.appendChild(el("th", t)));
    const body = table.createTBody();
    labels.forEach((l, i) => {
      const row = body.insertRow();
      [l, ...series.map((s) => s.values[i])].forEach((v) => (row.insertCell().textContent = v));
    });
    details.appendChild(table);
    host.appendChild(details);
  }

  return { line };
})();
