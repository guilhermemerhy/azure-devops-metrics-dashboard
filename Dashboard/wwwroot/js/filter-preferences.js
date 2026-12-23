(() => {
    const page = document.currentScript.dataset.page;
    const key = `add-filters:v1:${page}`;
    const names = {
        dashboard: ["Inicio", "Fim", "Agrupamento", "Repositorio", "Camada"],
        flags: ["board", "responsavel", "demanda", "ordem-remocao", "ordem-sem-pai"],
        technology: ["Repositorio", "Tecnologia", "ordemTecnologia", "ModeloBranch", "TipoPipeline", "Hospedagem", "VersaoDotNet", "VersaoAngular"]
    }[page];
    const nameMap = new Map(names.map(name => [page === "flags" ? name : name.toLowerCase(), name]));

    function filters(params) {
        const query = new URLSearchParams();
        for (const [name, value] of params) {
            const canonical = nameMap.get(page === "flags" ? name : name.toLowerCase());
            if (canonical) query.append(canonical, value);
        }
        return query;
    }

    function save(url) {
        const query = filters(url.searchParams).toString();
        try {
            if (query) localStorage.setItem(key, query);
            else localStorage.removeItem(key);
        } catch {
            // Storage may be unavailable in the browser.
        }
    }

    function restore(url) {
        let saved;
        try {
            saved = filters(new URLSearchParams(localStorage.getItem(key)));
        } catch {
            return false;
        }
        if (!saved.size) return false;
        for (const [name, value] of saved) url.searchParams.append(name, value);
        location.replace(url);
        return true;
    }

    const url = new URL(location.href);
    const explicit = filters(url.searchParams).size > 0;
    if (explicit) save(url);
    window.filterPreferences = {
        restoring: !explicit && restore(url),
        replace(url) {
            history.replaceState(history.state, "", url);
            save(url);
        }
    };

    document.addEventListener("click", event => {
        if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey)
            return;
        const link = event.target.closest("[data-clear-filters]");
        if (link) save(new URL(link.href));
    });
})();
