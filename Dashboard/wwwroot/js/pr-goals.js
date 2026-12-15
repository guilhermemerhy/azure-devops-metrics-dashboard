function prgoalsRender() {
    const source = document.getElementById("chart-data");
    if (!source) return;

    const { goals } = JSON.parse(source.textContent);
    const format = new Intl.NumberFormat("pt-BR", { maximumFractionDigits: 1 });
    for (const goal of goals) {
        const canvas = document.getElementById("goal-" + goal.key);
        if (!window.Chart) {
            canvas.parentElement.textContent = "Não foi possível carregar o gráfico.";
            continue;
        }
        const count = name => goal.periods.map(period => period[name]);
        const datasets = [
            { label: "Atingiu a meta", data: count("met"), backgroundColor: "#dbe2ef" },
            { label: "Fora da meta", data: count("missed"), backgroundColor: "#f28b12" }
        ];
        if (goal.measured < goal.merged)
            datasets.push({ label: "Sem medição", data: count("unknown"), backgroundColor: "#899ac1" });

        new Chart(canvas, {
            type: "bar",
            data: { labels: goal.periods.map(p => p.label), datasets },
            options: {
                responsive: true,
                maintainAspectRatio: false,
                interaction: { mode: "index", intersect: false },
                scales: {
                    x: { stacked: true, grid: { display: false }, ticks: { maxTicksLimit: 8, maxRotation: 30 } },
                    y: { stacked: true, beginAtZero: true, ticks: { precision: 0 }, grid: { color: "#e4eaf5" },
                        title: { display: true, text: "PRs mesclados" } }
                },
                plugins: {
                    legend: { display: false },
                    tooltip: {
                        displayColors: false,
                        callbacks: {
                            title: items => goal.periods[items[0].dataIndex].period,
                            label: () => null,
                            afterBody: items => {
                                const period = goal.periods[items[0].dataIndex];
                                return [
                                    format.format(period.merged) + " PRs mesclados",
                                    format.format(period.missed) + " fora da meta",
                                    "Média: " + (period.average === null ? "—" : format.format(period.average) + " " + goal.unit),
                                    ...(period.unknown ? [format.format(period.unknown) + " sem medição"] : [])
                                ];
                            }
                        }
                    }
                }
            }
        });
    }
}
document.addEventListener("snapshot:render", prgoalsRender);
prgoalsRender();
