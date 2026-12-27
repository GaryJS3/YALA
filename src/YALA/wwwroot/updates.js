window.yalaUpdates = (() => {
    // Keep the original document's build even if Blazor replaces the markup during navigation.
    const loadedBuild = document.currentScript.dataset.build;
    let checking = false;
    let reloading = false;
    let pending = false;
    let lastInteraction = -Infinity;

    function canCheck() {
        return !reloading && document.visibilityState === "visible" && navigator.onLine !== false;
    }

    function safeToReload() {
        if (!canCheck() || performance.now() - lastInteraction < 2000) return false;
        if (document.querySelector("[data-block-update], dialog[open]")) return false;

        // Account pages use server-rendered forms. Never replay a POST or discard field edits.
        for (const field of document.querySelectorAll("form input, form textarea, form select")) {
            if (field.type === "hidden") continue;
            if (field.type === "checkbox" || field.type === "radio") {
                if (field.checked !== field.defaultChecked) return false;
            } else if (field.options) {
                if ([...field.options].some(option => option.selected !== option.defaultSelected)) return false;
            } else if (field.value !== field.defaultValue) return false;
        }

        // Include all households and sent operations still waiting for a saved receipt.
        try {
            for (const key of ["yala.pending-mutations.v2", "yala.pending-mutations"]) {
                const raw = localStorage.getItem(key);
                if (raw === null) continue;
                const queue = JSON.parse(raw);
                if (!Array.isArray(queue) || queue.length) return false;
            }
            return true;
        } catch {
            return false;
        }
    }

    function watch(monitor) {
        if (!/^[0-9a-f]{8}$/i.test(loadedBuild)) return;
        async function check() {
            if (checking || !canCheck() || (pending && !safeToReload())) return;
            checking = true;
            try {
                pending = await monitor.invokeMethodAsync("CheckForUpdate", loadedBuild);
            } catch {
                // A deployment or an unreliable connection can temporarily interrupt the check.
                pending = false;
            } finally {
                checking = false;
            }
        }

        for (const event of ["input", "change", "pointerdown", "keydown", "submit"])
            document.addEventListener(event, () => lastInteraction = performance.now(), true);
        window.addEventListener("focus", check);
        window.addEventListener("online", check);
        window.addEventListener("pageshow", check);
        document.addEventListener("visibilitychange", check);
        window.setInterval(check, 60000);
        window.setInterval(() => { if (pending) return check(); }, 5000);
        check();
    }

    function reloadIfSafe(build) {
        if (!safeToReload()) return;
        // A stale proxy or offline shell must not cause a continuous reload loop.
        const key = "yala.last-update";
        try {
            const last = JSON.parse(sessionStorage.getItem(key));
            if (last?.build === build && Date.now() - last.time < 60000) return;
            sessionStorage.setItem(key, JSON.stringify({ build, time: Date.now() }));
        } catch {
            return;
        }
        reloading = true;
        window.location.reload();
    }

    return { watch, reloadIfSafe };
})();
