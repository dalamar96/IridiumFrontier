(() => {
  "use strict";
  const form = document.getElementById("new-game");
  const count = document.getElementById("player-count");
  const rows = [...form.querySelectorAll("tr[data-seat]")];

  function showSeats() {
    rows.forEach((row) => {
      const hidden = Number(row.dataset.seat) >= Number(count.value);
      row.hidden = hidden;
    });
  }
  count.addEventListener("change", showSeats);
  showSeats();

  const test = document.getElementById("test-model");
  if (test) {
    test.addEventListener("click", async () => {
      const result = document.getElementById("model-result");
      result.textContent = "Testing…";
      try {
        const response = await fetch("/api/inference/status");
        const body = await response.json();
        result.textContent = body.message;
      } catch {
        result.textContent = "Could not reach the server.";
      }
    });
  }
})();
