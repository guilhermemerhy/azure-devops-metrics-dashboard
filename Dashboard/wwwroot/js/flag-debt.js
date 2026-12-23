function flagdebtRender() {
    if (!document.getElementById("flag-debt-data")) return;
    const rows = JSON.parse(document.getElementById("flag-debt-data").textContent);
    if (!window.Chart) {
        document.getElementById("flag-debt-region").textContent = "Não foi possível carregar o gráfico.";
        return;
    }
    const canvas = document.getElementById("flag-debt-chart");
    if (Chart.getChart(canvas)) return;
    new Chart(canvas, {
        type: "bar",
        data: {
            labels: rows.map(({ start }) => start.slice(8) + "/" + start.slice(5, 7)),
            datasets: [
                { type: "line", label: "Saldo de flags", data: rows.map(row => row.balance), borderColor: "#75549b", backgroundColor: "#75549b", order: 0 },
                { label: "Criadas", data: rows.map(row => row.created), backgroundColor: "#5574df", order: 1 },
                { label: "Removidas", data: rows.map(row => row.removed), backgroundColor: "#15866a", order: 1 }
            ]
        },
        options: { maintainAspectRatio: false, interaction: { mode: "index", intersect: false },
            scales: { y: { beginAtZero: true, ticks: { precision: 0 } } } }
    });
}
let flagDebtTimer, flagDebtRequest;
document.addEventListener("flag-filters:change", ({ detail: filters }) => {
    clearTimeout(flagDebtTimer);
    flagDebtRequest?.abort();
    const area = document.getElementById("flag-debt");
    if (!area) return;
    const status = area.querySelector("#flag-debt-filter-status");
    const applied = new URLSearchParams();
    if (area.dataset.responsible) applied.set("responsavel", area.dataset.responsible);
    if (area.dataset.demandName) applied.set("demanda", area.dataset.demandName);
    for (const id of JSON.parse(area.dataset.boards)) applied.append("board", id);
    if (filters === applied.toString()) {
        status.hidden = true;
        flagdebtRender();
        return;
    }

    status.textContent = "Atualizando dívida de Feature Flags…";
    status.hidden = false;
    flagDebtTimer = setTimeout(async () => {
        const request = new AbortController();
        flagDebtRequest = request;
        try {
            const endpoint = new URL(window.location.pathname, window.location.origin);
            endpoint.search = filters;
            endpoint.searchParams.set("handler", "Debt");
            const response = await fetch(endpoint, { signal: request.signal });
            if (response.status !== 200) throw Error(response.status);
            const { html } = await response.json();
            if (request.signal.aborted || !area.isConnected) return;
            const next = new DOMParser().parseFromString(html, "text/html").getElementById("flag-debt");
            window.Chart?.getChart(area.querySelector("canvas"))?.destroy();
            area.replaceWith(next);
            flagdebtRender();
        } catch {
            if (!request.signal.aborted) status.textContent = "Não foi possível atualizar a dívida para os filtros selecionados.";
        }
    }, 180);
});
