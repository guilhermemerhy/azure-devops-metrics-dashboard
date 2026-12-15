(() => {
    let trigger, tooltip, pinned, leaveTimer;

    function place() {
        if (!tooltip?.isConnected) return close();
        const anchor = trigger.getBoundingClientRect();
        const { width, height } = tooltip.getBoundingClientRect();
        const viewport = document.documentElement;
        if (anchor.bottom < 0 || anchor.top > viewport.clientHeight || anchor.right < 0 || anchor.left > viewport.clientWidth)
            return close();
        tooltip.style.left = Math.max(8, Math.min(anchor.left, viewport.clientWidth - width - 8)) + "px";
        tooltip.style.top = (anchor.bottom + height + 12 <= viewport.clientHeight
            ? anchor.bottom + 4 : Math.max(8, anchor.top - height - 4)) + "px";
    }

    function close() {
        clearTimeout(leaveTimer);
        if (tooltip?.matches(":popover-open")) tooltip.hidePopover();
        trigger = tooltip = null;
        pinned = false;
    }

    function show(button) {
        clearTimeout(leaveTimer);
        if (trigger === button) return;
        close();
        trigger = button;
        tooltip = document.getElementById(button.getAttribute("aria-describedby"));
        tooltip.showPopover();
        place();
    }

    const helpButton = event => event.target.closest(".metric-help");
    const isInside = node => node && (trigger?.contains(node) || tooltip?.contains(node));

    document.addEventListener("pointerover", event => {
        if (event.pointerType !== "mouse") return;
        const button = helpButton(event);
        if (button && !button.contains(event.relatedTarget) && !pinned) show(button);
        if (isInside(event.target)) clearTimeout(leaveTimer);
    });
    document.addEventListener("pointerout", event => {
        if (event.pointerType === "mouse" && isInside(event.target) && !isInside(event.relatedTarget)
            && !pinned && !trigger.matches(":focus-visible"))
            leaveTimer = setTimeout(close, 150);
    });
    document.addEventListener("focusin", event => {
        const button = helpButton(event);
        if (button?.matches(":focus-visible")) show(button);
    });
    document.addEventListener("focusout", event => {
        if (event.target === trigger && !isInside(event.relatedTarget)) close();
    });
    document.addEventListener("click", event => {
        const button = helpButton(event);
        if (!button) {
            if (!isInside(event.target)) close();
        } else if (button === trigger && pinned) close();
        else {
            show(button);
            pinned = true;
        }
    });
    document.addEventListener("keydown", event => {
        if (event.key === "Escape" && trigger) close();
    });
    document.addEventListener("snapshot:render", () => {
        if (trigger && !trigger.isConnected) close();
    });
    window.addEventListener("resize", () => { if (trigger) place(); });
    window.addEventListener("scroll", () => { if (trigger) place(); }, true);
})();
