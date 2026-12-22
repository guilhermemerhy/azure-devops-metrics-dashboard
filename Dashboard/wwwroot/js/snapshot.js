(() => {
    if (window.filterPreferences?.restoring) return;
    const status = document.getElementById("snapshot-status");
    if (status.dataset.enabled !== "true") {
        status.hidden = true;
        return;
    }
    let version = "";
    const formatter = new Intl.DateTimeFormat("pt-BR", { hour: "2-digit", minute: "2-digit" });
    const endpoint = new URL(window.location.href);
    endpoint.searchParams.set("handler", "Data");
    let timer;

    async function poll() {
        try {
            endpoint.searchParams.set("version", version);
            const useBody = window.filterPreferences?.usesRepositoryBody === true;
            const request = useBody
                ? {
                    method: "POST",
                    headers: { "Content-Type": "application/json" },
                    body: JSON.stringify({ repositories: window.filterPreferences.getRepositories() }),
                    signal: AbortSignal.timeout(15000)
                }
                : { signal: AbortSignal.timeout(15000) };
            const response = await fetch(endpoint, request);
            if (!response.ok) throw Error(response.status);
            const state = response.headers.get("X-Snapshot-State");
            const updated = response.headers.get("X-Snapshot-Updated");
            let label = updated ? "Atualizado às " + formatter.format(new Date(updated)) : "Carregando dados do Azure DevOps…";
            if (state === "refreshing" && updated) label += " · Atualizando métricas";
            if (state === "failed") label += " · Atualização indisponível; tentando novamente.";
            if (status.textContent !== label) status.textContent = label;
            if (response.status === 200) {
                const { html } = await response.json();
                const next = new DOMParser().parseFromString(html, "text/html");
                const oldMain = document.querySelector("main");
                const activeElement = document.activeElement;
                let restoreFocus = false;
                for (const element of oldMain.querySelectorAll("[data-snapshot-preserve][id]")) {
                    const replacement = next.getElementById(element.id);
                    if (!replacement) continue;
                    restoreFocus ||= element === activeElement;
                    replacement.replaceWith(element);
                }
                const oldFilters = oldMain.querySelector(".filter-form");
                const nextFilters = next.querySelector(".filter-form");
                if (oldFilters?.dataset.editing === "true" && nextFilters) {
                    const activeInputs = oldFilters.querySelectorAll('input:not([name="Repositorio"], [name="Tecnologia"]), select');
                    for (const input of activeInputs) {
                        const replacement = [...nextFilters.elements].find(el => el.name === input.name
                            && (input.type !== "radio" || el.value === input.value));
                        if (replacement) {
                            if (input.type === "radio") replacement.checked = input.checked;
                            else replacement.value = input.value;
                        }
                    }
                    for (const name of ["Repositorio", "Tecnologia"]) {
                        const oldOptions = oldFilters.querySelectorAll(`input[name="${name}"]`);
                        if (!oldOptions.length) continue;
                        const chosen = new Set([...oldOptions].filter(input => input.type === "hidden" || input.checked)
                            .map(input => input.value));
                        for (const input of nextFilters.querySelectorAll(`input[type="checkbox"][name="${name}"]`))
                            input.checked = chosen.has(input.value);
                    }
                    nextFilters.dataset.editing = "true";
                }
                const trend = oldMain.querySelector("#trend-metric")?.value;
                const nextTrend = next.querySelector("#trend-metric");
                if (trend && nextTrend && [...nextTrend.options].some(option => option.value === trend && !option.disabled))
                    nextTrend.value = trend;
                for (const canvas of oldMain.querySelectorAll("canvas")) window.Chart?.getChart(canvas)?.destroy();
                document.getElementById("chart-data")?.remove();
                const chartData = next.getElementById("chart-data");
                if (chartData) document.body.append(chartData);
                oldMain.replaceWith(next.querySelector("main"));
                if (restoreFocus) activeElement.focus({ preventScroll: true });
                document.dispatchEvent(new Event("snapshot:render"));
                if (!version && window.location.hash)
                    document.getElementById(window.location.hash.slice(1))?.scrollIntoView();
                version = response.headers.get("X-Snapshot-Version") ?? "";
            }
        } catch {
            status.textContent = "Não foi possível atualizar os dados. Tentando novamente…";
        } finally {
            timer = window.setTimeout(poll, version ? 5000 : 2000);
        }
    }
    document.addEventListener("input", event => {
        const form = event.target.closest(".filter-form");
        if (form) form.dataset.editing = "true";
    });
    window.addEventListener("pagehide", () => clearTimeout(timer));
    window.addEventListener("pageshow", event => { if (event.persisted) poll(); });
    poll();
})();
