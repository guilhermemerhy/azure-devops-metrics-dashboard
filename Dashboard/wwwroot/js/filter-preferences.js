(() => {
    const page = document.currentScript.dataset.page;
    const key = `add-filters:v1:${page}`;
    const repoKey = `add-repos:v1:${page}`;
    const usesRepositoryBody = page === "dashboard" || page === "technology";
    const names = {
        dashboard: ["Inicio", "Fim", "Agrupamento", "Camada"],
        flags: ["board", "responsavel", "demanda", "ordem-remocao", "ordem-sem-pai"],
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

    function parseRepositories(raw) {
        const parsed = JSON.parse(raw ?? "[]");
        return Array.isArray(parsed) ? parsed.filter(id => typeof id === "string" && id.length > 0) : [];
    }

    function extractRepositories(params) {
        return [...params.entries()]
            .filter(([name]) => name.toLowerCase() === "repositorio")
            .map(([, value]) => value)
            .filter(Boolean);
    }

    function readStorage(storage, storageKey) {
        try {
            return storage.getItem(storageKey);
        } catch {
            return null;
        }
    }

    function getRepositories() {
        if (!usesRepositoryBody) return [];
        const tabRaw = readStorage(sessionStorage, repoKey);
        if (tabRaw !== null) {
            try {
                return parseRepositories(tabRaw);
            } catch {
                // Ignore malformed storage data.
            }
        }
        const sharedRaw = readStorage(localStorage, repoKey);
        if (sharedRaw !== null) {
            try {
                return parseRepositories(sharedRaw);
            } catch {
                // Ignore malformed storage data.
            }
        }
        return fallbackRepositories;
    }

    function setRepositories(ids) {
        if (!usesRepositoryBody) return false;
        const clean = [...new Set((ids ?? []).filter(id => typeof id === "string" && id.length > 0))];
        fallbackRepositories = clean;
        let persisted = false;
        try {
            sessionStorage.setItem(repoKey, JSON.stringify(clean));
            persisted = true;
        } catch {
            // Storage may be unavailable in the browser.
        }
        try {
            if (clean.length) localStorage.setItem(repoKey, JSON.stringify(clean));
            else localStorage.removeItem(repoKey);
            persisted = true;
        } catch {
            // Storage may be unavailable in the browser.
        }
        return persisted;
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
        const queryRepos = extractRepositories(url.searchParams);
        if (queryRepos.length) {
            if (setRepositories(queryRepos)) {
                for (const name of [...url.searchParams.keys()]) {
                    if (name.toLowerCase() === "repositorio") url.searchParams.delete(name);
                }
                history.replaceState(history.state, "", url);
            }
        } else if (readStorage(sessionStorage, repoKey) === null) {
            const sharedRaw = readStorage(localStorage, repoKey);
            let initial = [];
            if (sharedRaw !== null) {
                try {
                    initial = parseRepositories(sharedRaw);
                } catch {
                    initial = [];
                }
            } else {
                const legacyRaw = readStorage(localStorage, key);
                if (legacyRaw) {
                    const legacyParams = new URLSearchParams(legacyRaw);
                    const legacyRepos = extractRepositories(legacyParams);
                    if (legacyRepos.length) {
                        initial = legacyRepos;
                        setRepositories(legacyRepos);
                        const cleaned = filters(legacyParams).toString();
                        try {
                            if (cleaned) localStorage.setItem(key, cleaned);
                            else localStorage.removeItem(key);
                        } catch {
                            // Storage may be unavailable in the browser.
                        }
                    }
                }
            }
            try {
                sessionStorage.setItem(repoKey, JSON.stringify(initial));
            } catch {
                // Storage may be unavailable in the browser.
            }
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
