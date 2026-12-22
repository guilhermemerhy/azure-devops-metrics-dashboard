let repositoryDocumentEvents;
function repositoriesRender() {
    repositoryDocumentEvents?.abort();
    repositoryDocumentEvents = new AbortController();
    for (const prefix of ["repo", "tech"]) renderPicker(prefix, repositoryDocumentEvents.signal);
}
function renderPicker(prefix, signal) {
    const element = suffix => document.getElementById(`${prefix}-${suffix}`);
    const picker = element("picker");
    if (!picker) return;
    const search = element("search");
    const summary = element("summary");
    const options = [...picker.querySelectorAll(".repo-option")];
    const empty = element("empty");
    const selectResults = element("select-results");
    const all = element("all");
    const frontend = prefix === "repo" && document.querySelector('input[name="Camada"][value="Frontend"]');
    const backend = prefix === "repo" && document.querySelector('input[name="Camada"][value="Backend"]');
    const normalize = text => text.normalize("NFD").replace(/\p{Diacritic}/gu, "").toLocaleLowerCase("pt-BR");

    function updateSummary() {
        const chosen = options.filter(option => option.querySelector("input").checked);
        all.setAttribute("aria-pressed", options.length > 0 && chosen.length === options.length);
        summary.textContent = chosen.length === 0 ? (picker.dataset.emptyLabel ?? "Todos os repositórios")
            : chosen.length === 1 ? chosen[0].querySelector("span").textContent
                : `${chosen.length} ${picker.dataset.selectedLabel ?? "repositórios selecionados"}`;
        if (options.length && frontend && backend) {
            const available = (chosen.length ? chosen : options)
                .some(option => option.querySelector("input").dataset.frontend === "true");
            frontend.closest("label").hidden = !available;
            frontend.disabled = !available;
            if (!available && !backend.checked) backend.checked = true;
        }
    }

    function filter() {
        const term = normalize(search.value.trim());
        for (const option of options) option.hidden = !normalize(option.textContent).includes(term);
        const matches = options.filter(option => !option.hidden).length;
        empty.hidden = matches !== 0;
        selectResults.hidden = !term || matches === 0;
        selectResults.textContent = matches === 1 ? "Selecionar 1 resultado" : `Selecionar todos os ${matches} resultados`;
    }

    search.addEventListener("input", filter);
    search.addEventListener("keydown", event => {
        if (event.key === "Enter") event.preventDefault();
    });
    selectResults.addEventListener("click", () => {
        for (const option of options)
            if (!option.hidden) option.querySelector("input").checked = true;
        picker.closest("form").dataset.editing = "true";
        updateSummary();
    });
    picker.addEventListener("change", updateSummary);
    picker.addEventListener("toggle", () => {
        if (picker.open) search.focus();
        else {
            search.value = "";
            filter();
        }
    });
    picker.addEventListener("keydown", event => {
        if (event.key === "Escape" && picker.open) {
            picker.open = false;
            picker.querySelector("summary").focus();
        }
    });
    document.addEventListener("click", event => {
        if (!picker.contains(event.target)) picker.open = false;
    }, { signal });
    all.addEventListener("click", () => {
        const checked = all.getAttribute("aria-pressed") !== "true";
        for (const option of options) option.querySelector("input").checked = checked;
        picker.closest("form").dataset.editing = "true";
        updateSummary();
    });
    const form = picker.closest("form");
    if (prefix === "repo" && form) {
        form.addEventListener("submit", () => {
            const chosen = options.filter(option => option.querySelector("input").checked)
                .map(option => option.querySelector("input").value);
            const selected = options.length > 1 && chosen.length === options.length ? [] : chosen;
            if (window.filterPreferences?.usesRepositoryBody) {
                window.filterPreferences.setRepositories(selected);
                for (const input of form.querySelectorAll('input[name="Repositorio"]')) input.disabled = true;
            } else if (options.length > 1 && chosen.length === options.length) {
                for (const option of options) option.querySelector("input").checked = false;
            }
        }, { signal });
        window.addEventListener("pageshow", () => {
            for (const input of form.querySelectorAll('input[name="Repositorio"]')) input.disabled = false;
        }, { signal });
    }
    updateSummary();
    filter();
}
document.addEventListener("snapshot:render", repositoriesRender);
repositoriesRender();
