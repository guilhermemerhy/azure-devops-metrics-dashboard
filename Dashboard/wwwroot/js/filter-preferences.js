(() => {
    const page = document.currentScript.dataset.page;
    const key = `add-filters:v1:${page}`;
    const repoKey = `add-repos:v1:${page}`;
    const usesRepositoryBody = page === "dashboard" || page === "technology";
    const names = {
        dashboard: ["Inicio", "Fim", "Agrupamento", "Camada"],
        flags: ["board", "responsavel", "ordem-remocao", "ordem-sem-pai"],
        technology: ["Tecnologia", "ordemTecnologia", "ModeloBranch", "TipoPipeline", "Hospedagem", "VersaoDotNet", "VersaoAngular"]
    }[page];
    const nameMap = new Map(names.map(name => [page === "flags" ? name : name.toLowerCase(), name]));
    let fallbackRepositories = [];

    function filters(params) {
        const query = new URLSearchParams();
        for (const [name, value] of params) {
            const canonical = nameMap.get(page === "flags" ? name : name.toLowerCase());
            if (canonical) query.append(canonical, value);
        }
        return query;
    }

    function getRepositories() {
        if (!usesRepositoryBody) return [];
        try {
            const parsed = JSON.parse(localStorage.getItem(repoKey) ?? "[]");
            return Array.isArray(parsed) ? parsed.filter(id => typeof id === "string" && id.length > 0) : [];
        } catch {
            return fallbackRepositories;
        }
    }

    function setRepositories(ids) {
        if (!usesRepositoryBody) return;
        const clean = [...new Set((ids ?? []).filter(id => typeof id === "string" && id.length > 0))];
        fallbackRepositories = clean;
        try {
            if (clean.length) localStorage.setItem(repoKey, JSON.stringify(clean));
            else localStorage.removeItem(repoKey);
        } catch {
            // Storage may be unavailable in the browser.
        }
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
    if (usesRepositoryBody) {
        const queryRepos = [...url.searchParams.entries()]
            .filter(([name]) => name.toLowerCase() === "repositorio")
            .map(([, value]) => value)
            .filter(Boolean);
        if (queryRepos.length) {
            setRepositories(queryRepos);
            for (const name of [...url.searchParams.keys()]) {
                if (name.toLowerCase() === "repositorio") url.searchParams.delete(name);
            }
            history.replaceState(history.state, "", url);
        }
    }
    const explicit = filters(url.searchParams).size > 0;
    if (explicit) save(url);
    window.filterPreferences = {
        usesRepositoryBody,
        getRepositories,
        setRepositories,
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
        if (link) {
            save(new URL(link.href));
            setRepositories([]);
        }
    });
})();
