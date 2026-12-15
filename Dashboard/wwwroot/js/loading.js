(() => {
    const overlay = document.getElementById("page-loading");
    const main = document.querySelector("main");
    const setLoading = loading => {
        overlay.hidden = !loading;
        main?.setAttribute("aria-busy", String(loading));
    };
    document.addEventListener("submit", event => {
        if (!event.defaultPrevented && event.target.matches(".filter-form")) setLoading(true);
    });
    document.querySelector(".topbar")?.addEventListener("click", event => {
        const link = event.target.closest("a[href]");
        if (event.defaultPrevented || !link || event.button !== 0 || event.metaKey || event.ctrlKey
            || event.shiftKey || event.altKey || link.target || link.origin !== location.origin) return;
        setLoading(true);
    });
    window.addEventListener("pageshow", () => setLoading(false));
})();
