const standalone = matchMedia("(display-mode: standalone)");
let installPrompt;
let installed = false;

function updateInstallButton(message = "") {
    const button = document.getElementById("install-yala");
    if (!button) return;

    button.hidden = installed || standalone.matches || navigator.standalone === true;
    document.getElementById("install-status").textContent = message;
}

window.addEventListener("beforeinstallprompt", event => {
    event.preventDefault();
    installPrompt = event;
    updateInstallButton();
});

window.addEventListener("appinstalled", () => {
    installed = true;
    installPrompt = null;
    updateInstallButton("YALA is installed.");
});

function installInstructions() {
    if (!window.isSecureContext) return "Open YALA over HTTPS to install it.";
    if ("standalone" in navigator) return "In Safari, tap Share, then Add to Home Screen.";
    return "Open your browser menu and choose Install or Add to Home screen. If neither appears, check whether YALA is already installed or try Chrome.";
}

document.addEventListener("click", async event => {
    const button = event.target.closest("#install-yala");
    if (!button) return;
    if (!installPrompt) {
        updateInstallButton(installInstructions());
        return;
    }

    // Each browser prompt can be used only once, directly from a user gesture.
    const prompt = installPrompt;
    installPrompt = null;
    button.disabled = true;
    try {
        const { outcome } = await prompt.prompt();
        if (!installed && outcome === "accepted") updateInstallButton("Installing YALA…");
    } catch {
        updateInstallButton(installInstructions());
    } finally {
        button.disabled = false;
    }
});

updateInstallButton();
standalone.addEventListener("change", () => updateInstallButton());
window.Blazor?.addEventListener("enhancedload", () => updateInstallButton());
