(() => {
    function preserveSort(event) {
        const link = event.target.closest("a[data-preserve-sort]");
        if (!link) return;
        const sort = document.querySelector(".technology-filter input[name=ordemTecnologia]");
        const url = new URL(link.href);
        url.searchParams.set("ordemTecnologia", sort.value);
        link.href = url;
    }

    document.addEventListener("click", preserveSort);
    document.addEventListener("auxclick", preserveSort);
})();
