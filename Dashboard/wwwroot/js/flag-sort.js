(() => {
    const collator = new Intl.Collator("pt-BR", { sensitivity: "base" });
    const tableSelector = "table[data-sort-param]";

    function applySort(table, button, direction) {
        const header = button.closest("th");
        const column = header.cellIndex;
        const body = table.tBodies[0];
        const rows = [...body.rows].map(row => {
            const cell = row.cells[column];
            const raw = cell.dataset.sortValue ?? cell.textContent.trim();
            const value = !raw ? null : button.dataset.sortType === "number" ? Number(raw)
                : button.dataset.sortType === "date" ? Date.parse(raw) : raw;
            return { row, value: Number.isNaN(value) ? null : value, id: Number(row.cells[0].dataset.sortValue) };
        });

        rows.sort((a, b) => {
            if (a.value === null || b.value === null)
                return Number(a.value === null) - Number(b.value === null) || a.id - b.id;
            const order = typeof a.value === "number" ? a.value - b.value : collator.compare(a.value, b.value);
            return (direction === "desc" ? -order : order) || a.id - b.id;
        });

        for (const { row } of rows) body.append(row);
        table.querySelector("th[aria-sort]")?.removeAttribute("aria-sort");
        header.setAttribute("aria-sort", direction === "desc" ? "descending" : "ascending");
    }

    function restoreSort() {
        const params = new URLSearchParams(location.search);
        for (const table of document.querySelectorAll(tableSelector)) {
            persistFilterSort(table, params);
            const [column, direction] = (params.get(table.dataset.sortParam) ?? "").split(":");
            const chosen = [...table.querySelectorAll("button[data-sort]")].find(button => button.dataset.sort === column);
            if (chosen && (direction === "asc" || direction === "desc")) {
                applySort(table, chosen, direction);
            } else {
                applySort(table, table.querySelector(`button[data-sort="${table.dataset.sortDefault}"]`), "asc");
            }
        }
    }

    function persistFilterSort(table, params) {
        const field = table.closest("main")?.querySelector(".filter-form")?.elements.namedItem(table.dataset.sortParam);
        if (field) field.value = params.get(table.dataset.sortParam) ?? "";
    }

    document.addEventListener("click", event => {
        const button = event.target.closest("button[data-sort]");
        const table = button?.closest(tableSelector);
        if (!table) return;
        const direction = button.closest("th").getAttribute("aria-sort") === "ascending" ? "desc" : "asc";
        applySort(table, button, direction);
        const url = new URL(location.href);
        url.searchParams.set(table.dataset.sortParam, `${button.dataset.sort}:${direction}`);
        history.replaceState(history.state, "", url);
        persistFilterSort(table, url.searchParams);
    });

    document.addEventListener("snapshot:render", restoreSort);
    window.addEventListener("popstate", restoreSort);
    restoreSort();
})();
