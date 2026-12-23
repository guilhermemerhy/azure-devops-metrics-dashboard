(() => {
    const input = document.getElementById("flag-assignee");
    const demandInput = document.getElementById("flag-demand-search");
    const clearDemand = document.getElementById("flag-demand-clear");
    const normalize = value => value.normalize("NFD").replace(/\p{Diacritic}/gu, "").toLocaleLowerCase("pt-BR");
    const format = new Intl.NumberFormat("pt-BR");

    let selectedBoards = new Set();
    let demandName = "", demandTimer;
    const boardOptions = () => [...document.querySelectorAll(".flag-board-option")];

    function filterLists() {
        const responsible = input.value.trim();
        const search = normalize(responsible);
        const title = normalize(demandName);
        const demandId = /^\d+$/.test(demandName) ? Number(demandName) : null;
        const boards = new Set(boardOptions().map(option => option.firstElementChild.value)
            .filter(id => selectedBoards.has(id)));
        for (const section of document.querySelectorAll(".flag-panel")) {
            const badge = section.querySelector("[data-flag-count]");
            const navBadge = document.querySelector(`[data-flag-nav-count="${section.id}"]`);
            const table = section.querySelector(".table-scroll");
            let count = 0;
            if (table) {
                for (const assignee of table.querySelectorAll("[data-flag-assignee]")) {
                    const row = assignee.closest("tr");
                    const demand = row.cells[0].dataset;
                    const matches = normalize(assignee.textContent).includes(search)
                        && (!title || Number(demand.sortValue) === demandId || normalize(demand.flagTitle).includes(title))
                        && (!boards.size || row.dataset.flagBoards.split(",").some(id => boards.has(id)));
                    row.hidden = !matches;
                    if (matches) count++;
                }
                table.hidden = count === 0;
                section.querySelector("[data-flag-no-match]").hidden = count !== 0;
            }
            navBadge.textContent = format.format(count);
            const label = `${navBadge.textContent} ${badge.dataset.flagNoun}${count === 1 ? "" : "s"}`;
            if (badge.textContent !== label) badge.textContent = label;
        }
        const filters = new URLSearchParams();
        if (responsible) filters.set(input.name, responsible);
        if (demandName) filters.set(demandInput.name, demandName);
        for (const id of boards) filters.append("board", id);
        document.dispatchEvent(new CustomEvent("flag-filters:change", { detail: filters.toString() }));
    }

    function saveSearch(field) {
        const url = new URL(window.location.href);
        const search = field.value.trim();
        if (search) url.searchParams.set(field.name, search);
        else url.searchParams.delete(field.name);
        window.filterPreferences.replace(url);
    }

    input.addEventListener("input", () => {
        saveSearch(input);
        filterLists();
    });

    function applyDemandSearch() {
        clearTimeout(demandTimer);
        demandName = demandInput.value.trim();
        saveSearch(demandInput);
        filterLists();
    }

    demandInput.addEventListener("input", () => {
        clearDemand.hidden = !demandInput.value;
        clearTimeout(demandTimer);
        demandTimer = setTimeout(applyDemandSearch, 180);
    });

    clearDemand.addEventListener("click", () => {
        demandInput.value = "";
        demandInput.focus();
        clearDemand.hidden = true;
        applyDemandSearch();
    });

    function renderBoards() {
        const search = document.getElementById("flag-board-search");
        if (!search) return;
        const term = normalize(search.value.trim());
        const options = boardOptions();
        let visible = 0, selected = 0;
        for (const option of options) {
            option.hidden = !normalize(option.textContent).includes(term);
            if (!option.hidden) visible++;
            const checkbox = option.firstElementChild;
            checkbox.checked = selectedBoards.has(checkbox.value);
            if (checkbox.checked) selected++;
        }
        const results = document.getElementById("flag-board-results");
        results.hidden = !term || visible === 0;
        results.textContent = visible === 1 ? "Selecionar 1 resultado" : `Selecionar todos os ${format.format(visible)} resultados`;
        document.getElementById("flag-board-empty").hidden = visible !== 0;
        document.getElementById("flag-board-all").setAttribute("aria-pressed", selected === options.length);
        document.getElementById("flag-board-count").textContent = selected === 0 ? "Sem filtro de board"
            : `${format.format(selected)} ${selected === 1 ? "board selecionado" : "boards selecionados"}`;
    }

    function updateBoards() {
        const url = new URL(window.location.href);
        url.searchParams.delete("board");
        for (const id of selectedBoards) url.searchParams.append("board", id);
        window.filterPreferences.replace(url);
        renderBoards();
        filterLists();
    }

    document.addEventListener("input", event => {
        if (event.target.id === "flag-board-search") renderBoards();
    });
    document.addEventListener("change", event => {
        if (!event.target.matches(".flag-board-option input")) return;
        if (event.target.checked) selectedBoards.add(event.target.value);
        else selectedBoards.delete(event.target.value);
        updateBoards();
    });
    document.addEventListener("click", event => {
        if (event.target.id === "flag-board-all") {
            const ids = boardOptions().map(option => option.firstElementChild.value);
            selectedBoards = new Set(ids.every(id => selectedBoards.has(id)) ? [] : ids);
        } else if (event.target.id === "flag-board-results")
            for (const option of boardOptions().filter(option => !option.hidden))
                selectedBoards.add(option.firstElementChild.value);
        else return;
        updateBoards();
    });

    function restoreSearch() {
        clearTimeout(demandTimer);
        const query = new URLSearchParams(window.location.search);
        input.value = query.get(input.name) ?? "";
        demandInput.value = query.get(demandInput.name) ?? "";
        demandName = demandInput.value.trim();
        clearDemand.hidden = !demandInput.value;
        selectedBoards = new Set(query.getAll("board"));
        renderBoards();
        filterLists();
    }

    document.addEventListener("snapshot:render", () => {
        renderBoards();
        filterLists();
    });
    window.addEventListener("popstate", restoreSearch);
    restoreSearch();
})();
