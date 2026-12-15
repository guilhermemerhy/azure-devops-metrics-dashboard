function dashboardRender() {
    if (!document.getElementById("chart-data")) return;
    const data = JSON.parse(document.getElementById("chart-data").textContent);
    const selector = document.getElementById("trend-metric");
    if (!window.Chart) {
        for (const id of ["trend-region", "ranking-region", "delivery-region", "approver-region"]) {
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
    const layerColors = { Frontend: "#335eea", Backend: "#087c64" };
    Chart.defaults.font.family = 'Inter, system-ui, "Segoe UI", sans-serif';
    Chart.defaults.font.size = 11;
    Chart.defaults.color = color;

    const delivery = document.getElementById("delivery-chart");
    if (delivery) {
        const datasets = [{
            label: "PRs completados", data: data.trend.map(row => row.values.completed), backgroundColor: "#5574df"
        }];
        if (data.productionAvailable) {
            datasets.unshift({
                label: "Deploys em produção", data: data.trend.map(row => row.values.deployments), backgroundColor: "#15866a"
            });
        }
        new Chart(delivery, {
            type: "bar",
            data: { labels: data.trend.map(row => row.label), datasets },
            options: {
                maintainAspectRatio: false,
                scales: {
                    x: { ticks: { maxTicksLimit: 12, maxRotation: 0 } },
                    y: { beginAtZero: true, ticks: { precision: 0 } }
                }
            }
        });
    }

    const approver = document.getElementById("approver-chart");
    if (approver) {
        new Chart(approver, {
            type: "bar",
            data: {
                labels: data.approvers.map(row => row.name),
                datasets: [{ label: "PRs aprovados", data: data.approvers.map(row => row.approvals), backgroundColor: "#5574df", maxBarThickness: 18 }]
            },
            options: {
                indexAxis: "y",
                maintainAspectRatio: false,
                scales: { x: { beginAtZero: true, ticks: { precision: 0 } }, y: { ticks: { autoSkip: false } } },
                plugins: { legend: { display: false } }
            }
        });
    }

    const trendCanvas = document.getElementById("trend-chart");
    const trend = new Chart(trendCanvas, {
        type: "line",
        data: {
            labels: data.trend.map(row => row.label),
            datasets: data.layers.map(layer => ({
                label: layer.name,
                data: [],
                fill: data.layers.length === 1,
                borderColor: layerColors[layer.name],
                backgroundColor: layerColors[layer.name] + "1a",
                borderWidth: 2,
                tension: 0.25,
                pointRadius: data.trend.length > 30 ? 0 : 3,
                pointBackgroundColor: layerColors[layer.name]
            }))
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
                legend: { display: data.layers.length > 1, labels: { usePointStyle: true } },
                tooltip: { callbacks: { label: item =>
                    item.dataset.label + ": " + (selector.value === "deploymentsPerDay" ? frequencyFormat : format).format(item.parsed.y)
                    + (units[selector.value] ?? "") } }
            }
        }
    });

    const update = () => {
        const key = selector.value;
        trend.data.datasets.forEach((dataset, index) => {
            dataset.data = data.layers[index].trend.map(values => values[key]);
        });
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
                    backgroundColor: data.rank.map(row => layerColors[row.layer]),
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
}
document.addEventListener("snapshot:render", dashboardRender);
dashboardRender();
