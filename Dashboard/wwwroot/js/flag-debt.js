function flagdebtRender() {
    if (!document.getElementById("flag-debt-data")) return;
    const rows = JSON.parse(document.getElementById("flag-debt-data").textContent);
    if (!window.Chart) {
        document.getElementById("flag-debt-region").textContent = "Não foi possível carregar o gráfico.";
        return;
    }
    new Chart(document.getElementById("flag-debt-chart"), {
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
document.addEventListener("snapshot:render", flagdebtRender);
flagdebtRender();
