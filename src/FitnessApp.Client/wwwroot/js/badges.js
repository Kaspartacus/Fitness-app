window.fitnessBadges = (() => {
    const presenters = new Map();
    const journalPrefix = 'fitness.badges.presented.';
    let nextId = 0;

    const utcDay = () => Math.floor(Date.now() / 86_400_000);

    function findPresented(displayIds) {
        try {
            const today = utcDay();
            return displayIds.filter(id => Number(localStorage.getItem(journalPrefix + id)) > today);
        } catch {
            return [];
        }
    }

    function rememberPresented(displayIds) {
        try {
            const expires = String(utcDay() + 7);
            for (const id of displayIds)
                localStorage.setItem(journalPrefix + id, expires);
        } catch {
            // Restricted storage still allows recovery in the active app instance.
        }
    }

    function forgetPresented(displayIds) {
        try {
            for (const id of displayIds)
                localStorage.removeItem(journalPrefix + id);
        } catch {
            // The server has already recorded the acknowledgement.
        }
    }

    function removeExpiredEntries() {
        try {
            const today = utcDay();
            for (let index = localStorage.length - 1; index >= 0; index--) {
                const key = localStorage.key(index);
                if (key?.startsWith(journalPrefix) && !(Number(localStorage.getItem(key)) > today))
                    localStorage.removeItem(key);
            }
        } catch {
            // Ignore restricted storage.
        }
    }

    function canPresent() {
        const input = document.activeElement?.closest(
            "textarea, select, [contenteditable]:not([contenteditable='false']), input:not([type='checkbox']):not([type='radio']):not([type='button']):not([type='submit'])");
        const dialog = [...document.querySelectorAll("[role='dialog'], [role='alertdialog'], dialog[open]")]
            .some(element => element.getClientRects().length > 0);
        return document.visibilityState === "visible" && !input && !dialog;
    }

    function start(reference) {
        removeExpiredEntries();
        const id = ++nextId;
        const wake = () => schedule(id, true);
        presenters.set(id, { reference, wake, timer: null, checkHistory: true, settling: false });
        document.addEventListener("visibilitychange", wake);
        window.addEventListener("online", wake);
        schedule(id, true);
        return id;
    }

    function schedule(id, checkHistory, delay = 330, settling) {
        const state = presenters.get(id);
        if (!state) return;
        state.checkHistory ||= checkHistory;
        state.settling = settling ?? state.settling;
        clearTimeout(state.timer);
        state.timer = setTimeout(async () => {
            if (!navigator.onLine || (!state.settling && document.visibilityState !== "visible")) return;

            const refresh = state.checkHistory;
            state.checkHistory = false;
            try {
                await state.reference.invokeMethodAsync("CheckAsync", refresh, canPresent());
            } catch {
                // A logout or page reload can dispose the presenter while this callback is pending.
            }
        }, delay);
    }

    function stop(id) {
        const state = presenters.get(id);
        if (!state) return;
        clearTimeout(state.timer);
        document.removeEventListener("visibilitychange", state.wake);
        window.removeEventListener("online", state.wake);
        presenters.delete(id);
    }

    return { start, stop, schedule, canPresent, findPresented, rememberPresented, forgetPresented };
})();
