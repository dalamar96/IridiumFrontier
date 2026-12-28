(() => {
  "use strict";
  const root = document.getElementById("game");
  const id = root.dataset.id;
  const token = root.querySelector('input[name="__RequestVerificationToken"]').value;
  const $ = (name) => document.getElementById(name);

  const FACILITIES = ["HydroponicFarm", "GeneratorArray", "OreRefinery", "ExtractionStation"];
  const FACILITY_NAMES = ["Hydroponic Farm", "Generator Array", "Ore Refinery", "Extraction Station"];
  const COMMODITIES = ["Provisions", "Power", "Alloy", "Catalyst"];
  const TERRAIN = {
    Steppe: ["STP", "Steppe"], Delta: ["DLT", "Delta"], Ridge: ["RDG", "Ridge"],
    SaltFlats: ["SLT", "Salt Flats"], GeothermalField: ["GEO", "Geothermal Field"], Hub: ["HUB", "Colony Hub"],
  };
  const ICONS = {
    HydroponicFarm: "M12 3C6 5 4 11 6 17c6 1 12-3 12-14-2 0-4 0-6 0zM7 19c2-6 5-9 8-11",
    GeneratorArray: "M13 2 5 14h6l-1 8 9-13h-6z",
    OreRefinery: "M3 20h18l-2-6H5zM7 13h10l-2-6H9z",
    ExtractionStation: "M12 22 7 10h10zM5 8h14M9 8V3h6v5",
  };

  let state = null;
  let selected = null;
  let plan = [];
  let checks = {};
  let busy = false;
  let timer = null;
  let notice = "";

  /* ---------- helpers ---------- */
  function el(tag, props, ...children) {
    const node = document.createElement(tag);
    Object.entries(props || {}).forEach(([k, v]) => {
      if (k === "class") node.className = v;
      else if (k === "onclick") node.addEventListener("click", v);
      else if (k in node) node[k] = v;
      else node.setAttribute(k, v);
    });
    children.flat(Infinity).forEach((c) => {
      if (c !== null && c !== undefined) node.append(c.nodeType ? c : String(c));
    });
    return node;
  }
  const button = (text, onclick, cls, disabled) =>
    el("button", { type: "button", class: "button " + (cls || ""), onclick, disabled: !!disabled || busy }, text);

  function icon(facility) {
    const NS = "http://www.w3.org/2000/svg";
    const svg = document.createElementNS(NS, "svg");
    svg.setAttribute("viewBox", "0 0 24 24");
    svg.setAttribute("class", "icon");
    svg.setAttribute("aria-hidden", "true");
    const path = document.createElementNS(NS, "path");
    path.setAttribute("d", ICONS[facility]);
    svg.appendChild(path);
    return svg;
  }

  const playerAt = (seat) => state.players[seat];
  const facilityName = (f) => FACILITY_NAMES[FACILITIES.indexOf(f)];
  const spec = (f) => state.rules.facilities[FACILITIES.indexOf(f)];

  async function api(path, body) {
    const options = body === undefined ? {} : {
      method: "POST",
      headers: { "Content-Type": "application/json", RequestVerificationToken: token },
      body: JSON.stringify(body),
    };
    const response = await fetch(`/api/games/${id}/${path}`, options);
    const data = await response.json().catch(() => ({}));
    if (!response.ok) {
      const error = new Error(data.error || data.title || `Request failed (${response.status}).`);
      error.status = response.status;
      throw error;
    }
    return data;
  }

  function showError(message) {
    $("error").textContent = message || "";
    $("error").hidden = !message;
  }

  async function refresh() {
    const next = await api("state");
    if (state && next.revision < state.revision) return;
    if (!state || next.revision !== state.revision) {
      plan = [];
      checks = {};
    }
    state = next;
    render();
  }

  /* ---------- plan bookkeeping ---------- */
  function planned(tileId) {
    const tile = state.tiles[tileId];
    let owned = state.you && tile.owner === state.you.seat;
    let facility = tile.facility;
    plan.filter((c) => c.tileId === tileId).forEach((c) => {
      if (c.kind === "BuyLand") owned = true;
      if (c.kind === "Build") facility = c.facility;
      if (c.kind === "Decommission") facility = null;
    });
    return { owned, facility };
  }

  function projected() {
    let cash = state.you.cash;
    let alloy = state.you.inventory.alloy;
    plan.forEach((c) => {
      if (c.kind === "BuyLand") cash -= state.tiles[c.tileId].landPrice;
      if (c.kind === "Build") { cash -= spec(c.facility).creditCost; alloy -= spec(c.facility).alloyCost; }
    });
    return { cash, alloy };
  }

  function addCommand(command) {
    plan.push(command);
    checks = {};
    render();
  }

  function describe(c) {
    if (c.kind === "PlaceOrder") return `${c.side} ${c.quantity} ${c.commodity} at limit ${c.limitPrice}`;
    if (c.kind === "BuyLand") return `Buy parcel ${c.tileId} (${state.tiles[c.tileId].landPrice} cr)`;
    if (c.kind === "Decommission") return `Decommission parcel ${c.tileId}`;
    const s = spec(c.facility);
    return `Build ${facilityName(c.facility)} on parcel ${c.tileId} (${s.creditCost} cr, ${s.alloyCost} Alloy)`;
  }

  /* ---------- rendering ---------- */
  function render() {
    renderHud();
    renderBanner();
    renderBoard();
    renderInspector();
    renderControls();
    renderPlayers();
    renderEvents();
    renderCharts();
    renderResults();
  }

  function stat(label, value, cls) {
    return el("div", { class: "stat " + (cls || "") }, el("dt", {}, label), el("dd", {}, value));
  }

  function renderHud() {
    const items = [
      stat("Round", `${state.round} / ${state.roundLimit}`),
      stat("Phase", state.phase),
      stat("Health", `${state.health}`, state.health < 40 ? "danger" : state.health < 75 ? "warn" : ""),
    ];
    if (state.you) {
      items.push(stat("Credits", state.you.cash));
      COMMODITIES.forEach((c) => items.push(stat(c, state.you.inventory[c.toLowerCase()])));
      items.push(stat("Net worth", state.you.netWorth), stat("Score", state.you.score));
    }
    $("hud-stats").replaceChildren(...items);
  }

  function renderBanner() {
    let text;
    if (busy) text = "Waiting for the other enterprises…";
    else if (state.status !== "Active") {
      text = state.status === "Collapsed"
        ? "Collective failure: the settlement collapsed."
        : "The match is complete.";
    } else if (state.mode === "spectate") text = `Observing. Round ${state.round}, ${state.phase.toLowerCase()} phase.`;
    else if (state.phase === "Planning") {
      text = `Planning: choose up to ${state.you.developmentActions} development action(s), then submit or pass.`;
    } else text = "Market: place sealed limit orders, then submit or pass. Production has been delivered.";
    const effects = state.effects.filter((e) => e.round === state.round).map((e) => e.text);
    if (effects.length) text += " This round: " + effects.join("; ") + ".";
    if (notice) text += " " + notice;
    $("banner").textContent = text;
  }

  function tileLabel(t) {
    const parts = [`Parcel ${t.id}`, `column ${t.x + 1}, row ${t.y + 1}`, TERRAIN[t.terrain][1]];
    if (t.owner !== null) parts.push(`owned by ${playerAt(t.owner).name}`);
    else if (t.terrain !== "Hub") parts.push("unowned");
    if (t.facility) parts.push(facilityName(t.facility));
    if (t.idle) parts.push("idle this round");
    return parts.join(", ");
  }

  function renderBoard() {
    const board = $("board");
    const focused = board.contains(document.activeElement) ? Number(document.activeElement.dataset.id) : null;
    const rows = [];
    for (let y = 0; y < state.map.height; y++) {
      const cells = state.tiles.slice(y * state.map.width, (y + 1) * state.map.width).map((t) => {
        const pending = plan.filter((c) => c.tileId === t.id);
        const cell = el("button", {
          type: "button",
          class: `tile t-${t.terrain}` + (t.owner !== null ? " owned" : "") + (t.id === selected ? " selected" : "")
            + (pending.length ? " pending" : ""),
          onclick: () => { selected = t.id; render(); },
          "aria-label": tileLabel(t),
          "aria-pressed": String(t.id === selected),
          title: tileLabel(t),
          tabIndex: t.id === (selected ?? 0) ? 0 : -1,
        }, el("span", { class: "code" }, TERRAIN[t.terrain][0]));
        cell.dataset.id = t.id;
        if (t.owner !== null) {
          cell.style.setProperty("--owner", playerAt(t.owner).color);
          cell.append(el("span", { class: "badge", "aria-hidden": "true" }, t.owner + 1));
        }
        const facility = state.you && t.owner === state.you.seat ? planned(t.id).facility
          : pending.find((c) => c.kind === "Build")?.facility ?? t.facility;
        if (facility) cell.append(icon(facility));
        if (t.idle) cell.append(el("span", { class: "idle", "aria-hidden": "true" }, "!"));
        return el("div", { role: "gridcell" }, cell);
      });
      rows.push(el("div", { role: "row", class: "row" }, cells));
    }
    board.replaceChildren(...rows);
    if (focused !== null) board.querySelector(`[data-id="${focused}"]`)?.focus();

    $("board-legend").replaceChildren(...state.players.map((p) => {
      const key = el("span", { class: "seat-chip" }, p.seat + 1);
      key.style.setProperty("--owner", p.color);
      return el("li", {}, key, p.name);
    }));
  }

  $("board").addEventListener("keydown", (event) => {
    const step = { ArrowLeft: -1, ArrowRight: 1, ArrowUp: -10, ArrowDown: 10 }[event.key];
    if (!step || !event.target.dataset.id) return;
    event.preventDefault();
    const next = Number(event.target.dataset.id) + step;
    if (next >= 0 && next < state.tiles.length) {
      selected = next;
      render();
      $("board").querySelector(`[data-id="${next}"]`).focus();
    }
  });

  function renderInspector() {
    const host = $("inspector");
    host.replaceChildren(el("h2", {}, "Parcel inspector"));
    if (selected === null) {
      host.append(el("p", { class: "muted" }, "Select a parcel on the map."));
      return;
    }
    const t = state.tiles[selected];
    host.append(el("h3", {}, `Parcel ${t.id} · ${TERRAIN[t.terrain][1]}`));
    if (t.terrain === "Hub") {
      host.append(el("p", {}, "The neutral colony hub. It trades in the market and cannot be owned."));
      return;
    }
    const owner = t.owner === null ? "Unowned" : `Owned by ${playerAt(t.owner).name}`;
    host.append(el("p", {}, `${owner}. ${t.facility ? facilityName(t.facility) + (t.idle ? " (idle this round)" : "") : "Vacant"}. Land price ${t.landPrice}.`));
    host.append(el("p", { class: "muted" },
      `Survey: fertility ${t.fertility}, energy ${t.energyPotential}, mineral ${t.mineralGrade} (information only).`));

    const rows = state.rules.facilities.map((s, i) => {
      const value = t.outputs[i] * state.prices[COMMODITIES.indexOf(s.output)] - s.powerInput * state.prices[1];
      return el("tr", {},
        el("td", {}, FACILITY_NAMES[i]),
        el("td", {}, `${t.outputs[i]} ${s.output}`),
        el("td", {}, `${s.powerInput} Power`),
        el("td", {}, `${s.creditCost} cr + ${s.alloyCost} Alloy`),
        el("td", {}, value));
    });
    host.append(el("table", { class: "data compact" },
      el("thead", {}, el("tr", {}, ["Facility", "Output", "Uses", "Cost", "Value/round"].map((h) => el("th", {}, h)))),
      el("tbody", {}, rows)));

    if (state.status !== "Active" || state.mode !== "play" || state.phase !== "Planning") return;
    const full = plan.length >= state.you.developmentActions;
    const mine = planned(t.id);
    const money = projected();
    const actions = el("div", { class: "actions" });
    if (t.owner === null && !mine.owned) {
      actions.append(button(`Plan: buy for ${t.landPrice}`,
        () => addCommand({ kind: "BuyLand", tileId: t.id }), "", full || money.cash < t.landPrice));
    }
    if (mine.owned && !mine.facility) {
      FACILITIES.forEach((f, i) => {
        const s = spec(f);
        actions.append(button(`Plan: ${FACILITY_NAMES[i]}`,
          () => addCommand({ kind: "Build", tileId: t.id, facility: f }), "",
          full || money.cash < s.creditCost || money.alloy < s.alloyCost));
      });
    }
    if (mine.owned && mine.facility && t.facility) {
      actions.append(button("Plan: decommission", () => addCommand({ kind: "Decommission", tileId: t.id }), "danger", full));
    }
    host.append(actions);
    if (full) host.append(el("p", { class: "muted" }, "All development actions are planned."));
  }

  function planList() {
    if (!plan.length) return el("p", { class: "muted" }, "Nothing planned. Submitting now is a pass.");
    return el("ol", { class: "plan" }, plan.map((c, i) => {
      const check = checks[`c${i + 1}`];
      const move = (to) => { plan.splice(to, 0, plan.splice(i, 1)[0]); checks = {}; render(); };
      return el("li", {},
        el("span", {}, describe(c)),
        check ? el("span", { class: check.accepted ? "ok" : "bad" }, check.accepted ? "✓ ok" : `✗ ${check.reason}`) : null,
        el("span", { class: "tools" },
          button("↑", () => move(i - 1), "small", i === 0),
          button("↓", () => move(i + 1), "small", i === plan.length - 1),
          button("Remove", () => { plan.splice(i, 1); checks = {}; render(); }, "small")));
    }));
  }

  function renderControls() {
    const host = $("controls");
    host.replaceChildren();
    if (state.status !== "Active") {
      host.append(el("h2", {}, "Match over"), el("p", {}, "See the final results above."),
        el("a", { class: "button", href: "/games/new" }, "Found another colony"));
      return;
    }
    if (state.mode === "spectate") return renderObserver(host);
    if (state.phase === "Planning") {
      const money = projected();
      host.append(el("h2", {}, "Development plan"),
        el("p", { class: "muted" },
          `${plan.length} of ${state.you.developmentActions} actions. After this plan: ${money.cash} cr, ${money.alloy} Alloy.`),
        planList());
    } else renderMarket(host);

    const who = state.initiative.map((s) => playerAt(s).name).join(" → ");
    host.append(el("div", { class: "actions" },
      button("Check plan", check, "", !plan.length),
      button(state.phase === "Planning" ? "Submit plan" : "Submit orders", submit, "primary", !plan.length),
      button("Pass", () => { plan = []; submit(); }, "")),
      el("p", { class: "muted" }, `Order of play this round: ${who}`));
    if (state.orders.length) {
      host.append(el("h3", {}, "Your recent orders"), el("table", { class: "data compact" },
        el("thead", {}, el("tr", {}, ["Round", "Order", "Filled", "Status"].map((h) => el("th", {}, h)))),
        el("tbody", {}, state.orders.slice(0, 8).map((o) => el("tr", { title: o.reason },
          el("td", {}, o.round), el("td", {}, `${o.side} ${o.requested} ${o.commodity} @ ${o.limitPrice}`),
          el("td", {}, o.filled), el("td", {}, o.status === "Rejected" ? `Rejected: ${o.reason}` : o.status === "PartiallyFilled" ? "Partially filled" : o.status))))));
    }
  }

  const draft = { commodity: "Provisions", side: "Buy", quantity: 3, limitPrice: null };

  function renderMarket(host) {
    host.append(el("h2", {}, "Market"));
    host.append(el("table", { class: "data compact" },
      el("thead", {}, el("tr", {}, ["Commodity", "Reference", "Hub sells", "Hub buys", "You hold"].map((h) => el("th", {}, h)))),
      el("tbody", {}, state.quotes.map((q, i) => el("tr", {},
        el("td", {}, q.commodity), el("td", {}, state.prices[i]),
        el("td", {}, q.askQuantity ? `${q.askQuantity} @ ${q.ask}` : "—"),
        el("td", {}, `${q.bidQuantity} @ ${q.bid}`),
        el("td", {}, state.you.inventory[q.commodity.toLowerCase()]))))));

    const quote = () => state.quotes[COMMODITIES.indexOf(draft.commodity)];
    const suggested = () => draft.side === "Buy" ? quote().ask : quote().bid;
    const commodity = el("select", {}, COMMODITIES.map((c) => el("option", { value: c }, c)));
    const side = el("select", {}, ["Buy", "Sell"].map((s) => el("option", { value: s }, s)));
    const quantity = el("input", { type: "number", min: 1, max: state.rules.maxOrderQuantity, value: draft.quantity });
    const limit = el("input", { type: "number", min: state.rules.minPrice, max: state.rules.maxPrice, value: draft.limitPrice ?? suggested() });
    commodity.value = draft.commodity;
    side.value = draft.side;
    const sync = () => {
      draft.commodity = commodity.value;
      draft.side = side.value;
      draft.limitPrice = null;
      limit.value = suggested();
    };
    commodity.addEventListener("change", sync);
    side.addEventListener("change", sync);
    quantity.addEventListener("input", () => (draft.quantity = quantity.value));
    limit.addEventListener("input", () => (draft.limitPrice = limit.value));

    const form = el("form", { class: "order" },
      el("label", {}, "Commodity", commodity), el("label", {}, "Side", side),
      el("label", {}, "Quantity", quantity), el("label", {}, "Limit price", limit),
      el("button", { type: "submit", class: "button", disabled: busy }, "Add order"));
    form.addEventListener("submit", (event) => {
      event.preventDefault();
      const count = plan.filter((c) => c.commodity === draft.commodity).length;
      if (count >= state.rules.ordersPerCommodity) {
        showError(`Only ${state.rules.ordersPerCommodity} orders per commodity each round.`);
        return;
      }
      showError("");
      addCommand({
        kind: "PlaceOrder", commodity: commodity.value, side: side.value,
        quantity: Number(quantity.value), limitPrice: Number(limit.value),
      });
    });

    const reservedCash = plan.filter((c) => c.side === "Buy").reduce((n, c) => n + c.quantity * c.limitPrice, 0);
    const reservedStock = COMMODITIES.map((c) => {
      const units = plan.filter((o) => o.side === "Sell" && o.commodity === c).reduce((n, o) => n + o.quantity, 0);
      return units ? `${units} ${c}` : null;
    }).filter(Boolean);
    host.append(form,
      el("p", { class: "muted" },
        `Reserved: ${reservedCash} of ${state.you.cash} credits` + (reservedStock.length ? `; ${reservedStock.join(", ")}` : "")
        + `. Each round you consume ${state.rules.upkeepProvisions} Provisions.`),
      planList());
  }

  function renderObserver(host) {
    const speed = el("select", { "aria-label": "Speed" },
      [[2000, "Slow"], [1000, "Normal"], [500, "Fast"]].map(([v, t]) => el("option", { value: v }, t)));
    speed.value = host.dataset.speed || 1000;
    speed.addEventListener("change", () => {
      host.dataset.speed = speed.value;
      if (timer) { pause(); run(); }
    });
    host.append(el("h2", {}, "Observer controls"), el("div", { class: "actions" },
      button("Step phase", () => advance("phase"), "", !!timer),
      button("Step round", () => advance("round"), "", !!timer),
      timer ? el("button", { type: "button", class: "button primary", onclick: () => { pause(); render(); } }, "Pause")
        : button("Run", () => { run(); render(); }, "primary"),
      speed),
      el("p", { class: "muted" }, "You are watching: controllers make every decision."));
  }

  function run() {
    const delay = Number($("controls").dataset.speed || 1000);
    timer = setInterval(() => { if (!busy) advance("phase"); }, delay);
  }
  function pause() {
    clearInterval(timer);
    timer = null;
  }

  function renderPlayers() {
    const ranked = [...state.players].sort((a, b) => b.score - a.score || a.seat - b.seat);
    $("players").replaceChildren(el("table", { class: "data compact" },
      el("thead", {}, el("tr", {}, ["Enterprise", "Controller", "Score", "Land", "Facilities", "Shortages"].map((h) => el("th", {}, h)))),
      el("tbody", {}, ranked.map((p) => {
        const chip = el("span", { class: "seat-chip" }, p.seat + 1);
        chip.style.setProperty("--owner", p.color);
        const kind = p.kind === "Deterministic" || p.kind === "Human" ? (p.kind === "Human" ? "Human" : p.strategy) : (p.kind === "Llm" ? "LLM" : p.kind);
        return [
          el("tr", {}, el("td", {}, chip, " " + p.name), el("td", {}, kind + (p.fallback ? " (used fallback)" : "")),
            el("td", {}, p.score), el("td", {}, p.tiles), el("td", {}, p.facilities), el("td", {}, p.shortages)),
          p.activity ? el("tr", { class: "activity" }, el("td", { colSpan: 6 }, p.activity)) : null,
        ];
      }))));
  }

  function renderEvents() {
    $("events").replaceChildren(...state.events.map((e) =>
      el("li", { class: /Rejected|Shortage|Idle|Collapse/.test(e.type) ? "alert" : "" },
        el("span", { class: "muted" }, `R${e.round} `), e.message)));
  }

  async function renderCharts() {
    FrontierCharts.line($("price-chart"), {
      label: "Reference price by round for each commodity",
      labels: state.priceHistory.map((p) => p.round),
      series: COMMODITIES.map((c, i) => ({ name: c, cls: "c" + i, values: state.priceHistory.map((p) => p.prices[i]) })),
    });
    const revision = state.revision;
    const metrics = await api("metrics");
    if (revision !== state.revision) return;
    const rounds = [...new Set(metrics.map((m) => m.round))];
    if (state.you) {
      $("wealth-title").textContent = "Your balance";
      const mine = metrics.filter((m) => m.seat === state.you.seat);
      FrontierCharts.line($("wealth-chart"), {
        label: "Your credits and net worth by round",
        labels: rounds,
        series: [
          { name: "Credits", cls: "w0", values: mine.map((m) => m.cash) },
          { name: "Net worth", cls: "w1", values: mine.map((m) => m.netWorth) },
        ],
      });
    } else {
      $("wealth-title").textContent = "Net worth";
      FrontierCharts.line($("wealth-chart"), {
        label: "Net worth by round for each enterprise",
        labels: rounds,
        series: state.players.map((p) => ({
          name: p.name, cls: "s" + p.seat, values: metrics.filter((m) => m.seat === p.seat).map((m) => m.netWorth),
        })),
      });
    }
  }

  function renderResults() {
    const host = $("results");
    host.hidden = !state.results;
    if (!state.results) return;
    const r = state.results;
    const winners = r.standings.filter((s) => s.rank === 1).map((s) => s.name);
    const headline = r.collapsed
      ? "Collective failure — the settlement collapsed. Rankings are shown for the record."
      : winners.length > 1 ? `Shared victory: ${winners.join(" and ")}.` : `${winners[0]} prospers most.`;
    host.replaceChildren(
      el("h2", {}, "Final results"),
      el("p", { class: r.collapsed ? "bad" : "" }, `${headline} Settlement health ${r.health}.`),
      el("table", { class: "data" },
        el("thead", {}, el("tr", {}, ["Rank", "Enterprise", "Net worth", "Adjusted score", "Shortages"].map((h) => el("th", {}, h)))),
        el("tbody", {}, r.standings.map((s) => el("tr", {}, el("td", {}, s.rank), el("td", {}, s.name),
          el("td", {}, s.netWorth), el("td", {}, s.score), el("td", {}, s.shortages))))),
      el("h3", {}, "Market summary"),
      el("table", { class: "data compact" },
        el("thead", {}, el("tr", {}, ["Commodity", "Opening", "Final", "Units traded", "Trades"].map((h) => el("th", {}, h)))),
        el("tbody", {}, r.market.map((m) => el("tr", {}, el("td", {}, m.commodity), el("td", {}, m.openingPrice),
          el("td", {}, m.finalPrice), el("td", {}, m.units), el("td", {}, m.trades))))));
  }

  /* ---------- actions ---------- */
  async function guard(work) {
    if (busy) return;
    busy = true;
    notice = "";
    showError("");
    render();
    try {
      await work();
    } catch (error) {
      showError(error.message);
      pause();
      if (error.status === 409) state = null;
    } finally {
      busy = false;
      try {
        await refresh();
      } catch (error) {
        showError(error.message);
      }
      if (state) render();
    }
  }

  const body = () => ({ revision: state.revision, phase: state.phase, commands: plan });

  async function check() {
    if (busy) return;
    try {
      const result = await api("preview", body());
      checks = Object.fromEntries(result.outcomes.map((o) => [o.id, o]));
      showError("");
      render();
    } catch (error) {
      showError(error.message);
    }
  }

  function submit() {
    const request = { ...body(), decisionId: crypto.randomUUID() };
    return guard(async () => {
      const result = await api("decisions", request);
      const refused = result.outcomes.filter((o) => !o.accepted);
      if (refused.length) notice = "Refused: " + refused.map((o) => o.reason).join(" ");
    });
  }

  const advance = (unit) => guard(() => api("advance", { revision: state.revision, unit }));

  $("verify-replay").addEventListener("click", async () => {
    $("replay-result").textContent = "Verifying…";
    try {
      const report = await api("replay");
      $("replay-result").textContent = (report.success ? "Replay matches. " : "Replay FAILED. ") + report.message;
    } catch (error) {
      $("replay-result").textContent = error.message;
    }
  });

  /* ---------- live updates ---------- */
  async function connect() {
    if (!window.signalR) return;
    const connection = new signalR.HubConnectionBuilder().withUrl("/hubs/games").withAutomaticReconnect().build();
    connection.on("changed", (message) => {
      if (!busy && state && message.revision > state.revision) refresh().catch((e) => showError(e.message));
    });
    connection.onreconnected(async () => {
      await connection.invoke("Watch", id);
      await refresh();
    });
    try {
      await connection.start();
      await connection.invoke("Watch", id);
    } catch {
      /* The page still works by refetching after each action. */
    }
  }

  refresh().then(connect).catch((error) => showError(error.message));
})();
