(() => {
    const data = JSON.parse(document.getElementById("chart-data").textContent);
    const selector = document.getElementById("trend-metric");
    if (!window.Chart) {
        for (const id of ["trend-region", "ranking-region"]) {
            const region = document.getElementById(id);
            if (region) region.textContent = "Não foi possível carregar o gráfico. Consulte os valores na tabela por repositório.";
        }
        return;
    }

    const format = new Intl.NumberFormat("pt-BR", { maximumFractionDigits: 1 });
    const frequencyFormat = new Intl.NumberFormat("pt-BR", { maximumFractionDigits: 2 });
    const units = {
        averageOpenHours: " h", averageBuildMinutes: " min", averageLinesChanged: " linhas",
        medianLeadTimeHours: " h", averageLeadTimeHours: " h", deploymentsPerDay: " /dia",
        changeFailureRate: "%", recoveryHours: " h", averagePickupHours: " h"
    };
    const color = "#51647f";
    Chart.defaults.font.family = 'Inter, system-ui, "Segoe UI", sans-serif';
    Chart.defaults.font.size = 11;
    Chart.defaults.color = color;

    const trendCanvas = document.getElementById("trend-chart");
    const trend = new Chart(trendCanvas, {
        type: "line",
        data: {
            labels: data.trend.map(row => row.label),
            datasets: [{
                data: [],
                fill: true,
                borderColor: "#335eea",
                backgroundColor: "rgba(51, 94, 234, 0.10)",
                borderWidth: 2,
                tension: 0.25,
                pointRadius: data.trend.length > 30 ? 0 : 3,
                pointBackgroundColor: "#335eea"
            }]
        },
        options: {
            responsive: true,
            maintainAspectRatio: false,
            interaction: { mode: "index", intersect: false },
            scales: {
                x: { grid: { display: false }, ticks: { maxTicksLimit: 8, maxRotation: 0 } },
                y: { beginAtZero: true, grid: { color: "#eaf0f8" }, ticks: { precision: 0 } }
            },
            plugins: {
                legend: { display: false },
                tooltip: { callbacks: { label: item =>
                    (selector.value === "deploymentsPerDay" ? frequencyFormat : format).format(item.parsed.y)
                    + (units[selector.value] ?? "") } }
            }
        }
    });

    const update = () => {
        const key = selector.value;
        trend.data.datasets[0].data = data.trend.map(row => row.values[key]);
        trend.options.scales.y.ticks.precision = units[key] ? undefined : 0;
        trendCanvas.setAttribute("aria-label", "Tendência de " + selector.selectedOptions[0].text);
        trend.update();
    };
    selector.addEventListener("change", update);
    update();

    const rank = document.getElementById("ranking-chart");
    if (rank) {
        new Chart(rank, {
            type: "bar",
            data: {
                labels: data.rank.map(row => row.name),
                datasets: [{
                    data: data.rank.map(row => row.pushes),
                    backgroundColor: "#4b6ee6",
                    borderRadius: 4,
                    maxBarThickness: 15
                }]
            },
            options: {
                indexAxis: "y",
                responsive: true,
                maintainAspectRatio: false,
                scales: {
                    x: { beginAtZero: true, grid: { color: "#eaf0f8" }, ticks: { precision: 0 } },
                    y: { grid: { display: false }, ticks: { callback(value) {
                        const label = this.getLabelForValue(value);
                        return label.length > 21 ? label.slice(0, 20) + "…" : label;
                    } } }
                },
                plugins: {
                    legend: { display: false },
                    tooltip: { callbacks: { label: item => format.format(item.parsed.x) + " pushes" } }
                }
            }
        });
    }
})();
