window.inclusiveAuth = {
    async post(url, payload) {
        try {
            const response = await fetch(url, {
                method: "POST",
                credentials: "same-origin",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify(payload)
            });
            if (response.ok) {
                return { ok: true, code: "" };
            }

            let result = {};
            try {
                result = await response.json();
            } catch {
                result = {};
            }
            return { ok: false, code: result.code || (response.status === 401 ? "bad" : "networkError") };
        } catch {
            return { ok: false, code: "networkError" };
        }
    },

    async logout() {
        try {
            const response = await fetch("/account/logout", {
                method: "POST",
                credentials: "same-origin"
            });
            if (response.ok) {
                location.assign("/");
                return true;
            }
            return false;
        } catch {
            return false;
        }
    }
};
