(() => {
    const input = document.getElementById("flag-assignee");
    const normalize = value => value.normalize("NFD").replace(/\p{Diacritic}/gu, "").toLocaleLowerCase("pt-BR");
    const format = new Intl.NumberFormat("pt-BR");

    function filterLists() {
        const search = normalize(input.value.trim());
        for (const section of document.querySelectorAll(".flag-panel")) {
            const badge = section.querySelector("[data-flag-count]");
            const navBadge = document.querySelector(`[data-flag-nav-count="${section.id}"]`);
            const table = section.querySelector(".table-scroll");
            let count = 0;
            if (table) {
                for (const assignee of table.querySelectorAll("[data-flag-assignee]")) {
                    const matches = normalize(assignee.textContent).includes(search);
                    assignee.closest("tr").hidden = !matches;
                    if (matches) count++;
                }
                table.hidden = count === 0;
                section.querySelector("[data-flag-no-match]").hidden = count !== 0;
            }
            navBadge.textContent = format.format(count);
            const label = `${navBadge.textContent} ${badge.dataset.flagNoun}${count === 1 ? "" : "s"}`;
            if (badge.textContent !== label) badge.textContent = label;
        }
    }

    input.addEventListener("input", () => {
        const url = new URL(window.location.href);
        const search = input.value.trim();
        if (search) url.searchParams.set(input.name, search);
        else url.searchParams.delete(input.name);
        history.replaceState(history.state, "", url);
        filterLists();
    });

    function restoreSearch() {
        input.value = new URLSearchParams(window.location.search).get(input.name) ?? "";
        filterLists();
    }

    document.addEventListener("snapshot:render", filterLists);
    window.addEventListener("popstate", restoreSearch);
    restoreSearch();
})();
