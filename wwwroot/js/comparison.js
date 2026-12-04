// Ana sayfadaki Sohbet / Karşılaştırma mod geçişi ve sayfa yenilemeden
// paralel model karşılaştırması.
(function () {
    "use strict";

        function updateVoteSectionState(comparisonId) {
        const voteSection = document.getElementById("vote-section");
        if (!voteSection) return;

        if (comparisonId) {
            voteSection.dataset.comparisonId = comparisonId;
        }

        const slotA = document.getElementById("slot-container-A");
        const slotB = document.getElementById("slot-container-B");
        const pending = (slotA && slotA.querySelector('[data-pending="true"]'))
            || (slotB && slotB.querySelector('[data-pending="true"]'));

        if (pending) {
            voteSection.classList.add("d-none");
            return;
        }

        const hasError = (slotA && slotA.querySelector(".alert-danger"))
            || (slotB && slotB.querySelector(".alert-danger"));

        voteSection.classList.remove("d-none");

        const buttons = voteSection.querySelectorAll(".vote-btn");
        buttons.forEach(function (btn) {
            btn.disabled = Boolean(hasError);
        });

        if (hasError) {
            const panel = document.getElementById("vote-buttons-panel");
            if (panel) {
                panel.innerHTML =
                    '<div class="card-body py-3 text-warning-emphasis">' +
                    '<i class="bi bi-exclamation-circle me-1"></i>' +
                    'Modellerden biri yanıt üretemediği için bu karşılaştırmada oylama yapılamaz.' +
                    '</div>';
            }
        }
    }

    function bindVoteButtons(antiForgery) {
        const voteSection = document.getElementById("vote-section");
        if (!voteSection) return;

        voteSection.addEventListener("click", async function (e) {
            const btn = e.target.closest(".vote-btn");
            if (!btn || btn.disabled) return;

            const comparisonId = voteSection.dataset.comparisonId;
            const voteUrl = voteSection.dataset.voteUrl;
            const choice = btn.dataset.choice;
            const voteError = document.getElementById("vote-error");
            const resultContainer = document.getElementById("vote-result-container");
            const panel = document.getElementById("vote-buttons-panel");

            if (!comparisonId || !voteUrl || !choice) return;

            const allButtons = voteSection.querySelectorAll(".vote-btn");
            allButtons.forEach(function (b) { b.disabled = true; });
            if (voteError) {
                voteError.classList.add("d-none");
                voteError.textContent = "";
            }

            try {
                const body = new URLSearchParams();
                body.set("comparisonId", comparisonId);
                body.set("choice", choice);
                if (antiForgery) body.set("__RequestVerificationToken", antiForgery);

                const res = await fetch(voteUrl, {
                    method: "POST",
                    body: body,
                    headers: { "X-Requested-With": "XMLHttpRequest" }
                });

                if (res.status === 404) {
                    throw new Error("Oy kaydetme servisi (Comparison/Vote) henüz eklenmedi.");
                }

                const contentType = res.headers.get("content-type") || "";
                if (!res.ok) {
                    let msg = "Oy kaydedilemedi (" + res.status + ").";
                    if (contentType.includes("application/json")) {
                        const errData = await res.json();
                        if (errData && errData.error) msg = errData.error;
                    }
                    throw new Error(msg);
                }

                let html = "";
                if (contentType.includes("application/json")) {
                    const data = await res.json();
                    html = data.html || "";
                } else {
                    html = await res.text();
                }

                if (panel) panel.classList.add("d-none");
                if (resultContainer && html) {
                    resultContainer.innerHTML = html;
                } else if (resultContainer) {
                    resultContainer.innerHTML =
                        '<div class="alert alert-success mb-0">Oyunuz kaydedildi.</div>';
                }
            } catch (err) {
                allButtons.forEach(function (b) { b.disabled = false; });
                if (voteError) {
                    voteError.textContent = err.message || "Oy gönderilirken hata oluştu.";
                    voteError.classList.remove("d-none");
                }
            }
        });
    }

    // 1) Result sayfasında yenileme sonrası hâlâ bekleyen slot varsa otomatik tamamla.
    const resultStage = document.getElementById("comparison-result-stage");
    if (resultStage) {
        const comparisonId = resultStage.dataset.comparisonId;
        const slotUrl = resultStage.dataset.slotUrl;
        const tokenInput = resultStage.querySelector('input[name="__RequestVerificationToken"]');
        const antiForgery = tokenInput ? tokenInput.value : "";

        bindVoteButtons(antiForgery);

        const pendingRuns = [];
        ["A", "B"].forEach(function (slot) {
            const container = document.getElementById("slot-container-" + slot);
            const card = container && container.querySelector('[data-pending="true"]');
            if (comparisonId && slotUrl && card) {
                pendingRuns.push(runSlot(comparisonId, slot, slotUrl, antiForgery, container));
            }
        });

        Promise.all(pendingRuns).then(function () {
            updateVoteSectionState(comparisonId);
        });
    }

    // 2) Ana sayfa formu
    const form = document.getElementById("new-chat-form");
    const prompt = document.getElementById("new-chat-prompt");
    const compareOptions = document.getElementById("compare-options");
    const isBlindCheckbox = document.getElementById("IsBlind");
    const useRandomCheckbox = document.getElementById("UseRandomModels");
    if (!form || !prompt) {
        return;
    }

    const root = document.getElementById("new-chat-root");
    const heading = document.getElementById("new-chat-heading");
    const modeInput = document.getElementById("mode-input");
    const modeButtons = document.querySelectorAll(".mode-switch-btn");
    const chatPicker = document.getElementById("chat-model-picker");
    const comparePickers = document.getElementById("compare-model-pickers");
    const compareParamsRow = document.getElementById("compare-params-row");
    const paramsLabel = document.getElementById("params-toggle-label");
    const modelASelect = document.getElementById("ModelAId");
    const modelBSelect = document.getElementById("ModelBId");
    const systemPromptInput = document.getElementById("SystemPrompt");
    const tempInput = document.getElementById("Temperature");
    const maxTokensInput = document.getElementById("MaxTokens");
    const submitBtn = document.getElementById("new-chat-submit");
    const spinner = submitBtn ? submitBtn.querySelector(".spinner-border") : null;
    const sendIcon = submitBtn ? submitBtn.querySelector(".bi-send") : null;
    const errorBox = document.getElementById("home-error");

    const battleStage = document.getElementById("battle-stage");
    const battlePromptText = document.getElementById("battle-prompt-text");
    const battleSystemNote = document.getElementById("battle-system-note");
    const slotAContainer = document.getElementById("slot-container-A");
    const slotBContainer = document.getElementById("slot-container-B");

    let busy = false;

    function getMode() {
        return modeInput ? modeInput.value : "chat";
    }

    function setMode(mode) {
        const isCompare = mode === "compare";
        if (modeInput) modeInput.value = isCompare ? "compare" : "chat";

        modeButtons.forEach(function (btn) {
            btn.classList.toggle("active", btn.dataset.mode === (isCompare ? "compare" : "chat"));
        });

        chatPicker?.classList.toggle("d-none", isCompare);
        comparePickers?.classList.toggle("d-none", !isCompare);
        compareParamsRow?.classList.toggle("d-none", !isCompare);
        compareOptions?.classList.toggle("d-none", !isCompare);

        if (paramsLabel) {
            paramsLabel.textContent = isCompare ? "Parametreler" : "System prompt";
        }
        if (heading) {
            heading.textContent = isCompare ? "İki modeli yarıştır" : "Nereden başlayalım?";
        }
        prompt.placeholder = isCompare
            ? "İki modele de sor… (Enter: gönder, Shift+Enter: yeni satır)"
            : "Bir şey sor… (Enter: gönder, Shift+Enter: yeni satır)";

        showError("");
    }

    function showError(message) {
        if (!errorBox) return;
        errorBox.textContent = message;
        errorBox.classList.toggle("d-none", !message);
    }

    function autoResize() {
        prompt.style.height = "auto";
        prompt.style.height = Math.min(prompt.scrollHeight, 240) + "px";
    }

    function setBusy(value) {
        busy = value;
        if (submitBtn) submitBtn.disabled = value;
        spinner?.classList.toggle("d-none", !value);
        sendIcon?.classList.toggle("d-none", value);
    }

    function escapeHtml(text) {
        const div = document.createElement("div");
        div.textContent = text;
        return div.innerHTML;
    }

    function selectedOptionName(selectEl) {
        if (!selectEl || selectEl.selectedIndex < 0) return "Model";
        const raw = selectEl.options[selectEl.selectedIndex].textContent || "Model";
        return raw.split(" — ")[0].trim();
    }

    function renderLoadingCard(slot, modelName) {
        const badgeClass = slot === "A" ? "text-bg-primary" : "text-bg-dark";
        return (
            '<div class="comparison-card shadow-sm" data-slot="' + slot + '" data-pending="true">' +
                '<div class="comparison-card-header">' +
                    '<div class="d-flex align-items-center gap-2 text-truncate">' +
                        '<span class="badge ' + badgeClass + '">Model ' + slot + '</span>' +
                        '<span class="fw-semibold text-truncate">' + escapeHtml(modelName) + '</span>' +
                    '</div>' +
                    '<span class="spinner-border spinner-border-sm text-secondary" aria-hidden="true"></span>' +
                '</div>' +
                '<div class="comparison-card-body d-flex align-items-center">' +
                    '<div class="chat-typing">' +
                        '<span></span><span></span><span></span>' +
                        '<small class="text-muted ms-2">yanıt bekleniyor…</small>' +
                    '</div>' +
                '</div>' +
                '<div class="comparison-card-footer">' +
                    '<div class="chat-metrics">' +
                        '<span><i class="bi bi-hourglass-split"></i> ölçüm hazırlanıyor</span>' +
                    '</div>' +
                '</div>' +
            '</div>'
        );
    }

    function renderSlotErrorCard(slot, modelName, message) {
        const badgeClass = slot === "A" ? "text-bg-primary" : "text-bg-dark";
        return (
            '<div class="comparison-card shadow-sm" data-slot="' + slot + '">' +
                '<div class="comparison-card-header">' +
                    '<div class="d-flex align-items-center gap-2 text-truncate">' +
                        '<span class="badge ' + badgeClass + '">Model ' + slot + '</span>' +
                        '<span class="fw-semibold text-truncate">' + escapeHtml(modelName) + '</span>' +
                    '</div>' +
                    '<span class="badge text-bg-danger">Hata</span>' +
                '</div>' +
                '<div class="comparison-card-body">' +
                    '<div class="alert alert-danger mb-0">' + escapeHtml(message) + '</div>' +
                '</div>' +
            '</div>'
        );
    }

    // fetch cevabının gövdesini Server-Sent Events olarak okur ("event: ad\ndata: {json}\n\n").
    async function readEventStream(response, onEvent) {
        const reader = response.body.getReader();
        const decoder = new TextDecoder();
        let buffer = "";

        while (true) {
            const { value, done } = await reader.read();
            if (done) {
                break;
            }
            buffer += decoder.decode(value, { stream: true }).replace(/\r/g, "");

            let separator;
            while ((separator = buffer.indexOf("\n\n")) !== -1) {
                const block = buffer.slice(0, separator);
                buffer = buffer.slice(separator + 2);

                let name = "message";
                const dataLines = [];
                block.split("\n").forEach(function (line) {
                    if (line.startsWith("event:")) {
                        name = line.slice(6).trim();
                    } else if (line.startsWith("data:")) {
                        dataLines.push(line.slice(5).trimStart());
                    }
                });

                if (dataLines.length) {
                    onEvent(name, JSON.parse(dataLines.join("\n")));
                }
            }
        }
    }

    async function runSlot(comparisonId, slot, slotUrl, antiForgery, container, fallbackModelName) {
        let cardBody = null;
        let outputEl = null;
        let finished = false;

        try {
            const body = new URLSearchParams();
            body.set("id", comparisonId);
            body.set("slot", slot);
            if (antiForgery) {
                body.set("__RequestVerificationToken", antiForgery);
            }

            const response = await fetch(slotUrl, {
                method: "POST",
                body: body,
                headers: {
                    "X-Requested-With": "XMLHttpRequest",
                    "Accept": "text/event-stream"
                }
            });

            if (!response.ok) {
                let data = null;
                try { data = await response.json(); } catch (e) { /* JSON değil */ }
                if (data && data.redirectUrl) {
                    window.location.href = data.redirectUrl;
                    return;
                }
                throw new Error((data && data.error) || "Model yanıtı alınamadı (" + response.status + ").");
            }

            await readEventStream(response, function (name, data) {
                if (name === "delta") {
                    if (!outputEl) {
                        cardBody = container.querySelector(".comparison-card-body");
                        if (cardBody) {
                            cardBody.classList.remove("d-flex", "align-items-center");
                            cardBody.innerHTML = '<div class="comparison-output comparison-streaming"></div>';
                            outputEl = cardBody.querySelector(".comparison-output");
                        }
                    }
                    if (outputEl && cardBody) {
                        const nearBottom = cardBody.scrollHeight - cardBody.scrollTop - cardBody.clientHeight < 60;
                        outputEl.append(data.text);
                        if (nearBottom) {
                            cardBody.scrollTop = cardBody.scrollHeight;
                        }
                    }
                } else if (name === "done") {
                    finished = true;
                    container.innerHTML = data.html;
                } else if (name === "error") {
                    finished = true;
                    if (data.redirectUrl) {
                        window.location.href = data.redirectUrl;
                        return;
                    }
                    if (data.html) {
                        container.innerHTML = data.html;
                    } else {
                        throw new Error(data.message || "Model yanıtı alınamadı.");
                    }
                }
            });

            if (!finished) {
                throw new Error("Bağlantı cevap tamamlanmadan kesildi. Lütfen tekrar deneyin.");
            }
        } catch (err) {
            container.innerHTML = renderSlotErrorCard(
                slot,
                fallbackModelName || ("Model " + slot),
                err.message || "Bağlantı sırasında bir hata oluştu."
            );
        }
    }

    async function submitComparison() {
        const text = prompt.value.trim();
        if (!text) {
            showError("Karşılaştırma için bir prompt yazın.");
            return;
        }

        const isBlind = Boolean(isBlindCheckbox && isBlindCheckbox.checked);
        const useRandom = Boolean(useRandomCheckbox && useRandomCheckbox.checked);

        const modelAId = modelASelect ? modelASelect.value : "";
        const modelBId = modelBSelect ? modelBSelect.value : "";
        if (!useRandom) {
            if (!modelAId || !modelBId) {
                showError("Lütfen iki model seçin.");
                return;
            }
            if (modelAId === modelBId) {
                showError("Karşılaştırma için iki farklı model seçmelisiniz.");
                return;
            }
        }

        const rawTemp = tempInput ? tempInput.value.trim().replace(",", ".") : "";
        if (rawTemp !== "") {
            const t = Number(rawTemp);
            if (Number.isNaN(t) || t < 0 || t > 2) {
                showError("Temperature değeri 0 ile 2 arasında olmalıdır.");
                return;
            }
        }

        const rawMax = maxTokensInput ? maxTokensInput.value.trim() : "";
        if (rawMax !== "") {
            const m = Number(rawMax);
            if (!Number.isInteger(m) || m < 1 || m > 128000) {
                showError("Maksimum token 1 ile 128.000 arasında bir tam sayı olmalıdır.");
                return;
            }
        }

        const startUrl = form.dataset.compareStart;
        const slotUrl = form.dataset.compareSlot;
        if (!startUrl || !slotUrl) {
            form.action = form.dataset.compareAction;
            form.submit();
            return;
        }

        showError("");
        const hiddenLabel = "Gizli Model (oydan sonra açılır)";
        const modelAName = isBlind
            ? hiddenLabel
            : (useRandom ? "Rastgele Ücretsiz Model" : selectedOptionName(modelASelect));
        const modelBName = isBlind
            ? hiddenLabel
            : (useRandom ? "Rastgele Ücretsiz Model" : selectedOptionName(modelBSelect));
        const systemText = systemPromptInput ? systemPromptInput.value.trim() : "";

        const tokenInput = form.querySelector('input[name="__RequestVerificationToken"]');
        const antiForgery = tokenInput ? tokenInput.value : "";

        const body = new URLSearchParams();
        if (!useRandom) {
            body.set("ModelAId", modelAId);
            body.set("ModelBId", modelBId);
        }
        body.set("IsBlind", String(isBlind));
        body.set("UseRandomModels", String(useRandom));
        body.set("UserPrompt", text);
        if (systemText) body.set("SystemPrompt", systemText);
        if (rawTemp !== "") body.set("Temperature", rawTemp);
        if (rawMax !== "") body.set("MaxTokens", rawMax);
        if (antiForgery) body.set("__RequestVerificationToken", antiForgery);

        // Prompt gönderildiği anda kutular ekranda belirsin, kutu boşalsın.
        root?.classList.add("is-battle-active");
        battleStage?.classList.remove("d-none");
        if (battlePromptText) battlePromptText.textContent = text;
        if (battleSystemNote) {
            battleSystemNote.textContent = systemText ? "System prompt: " + systemText : "";
            battleSystemNote.classList.toggle("d-none", !systemText);
        }
        if (slotAContainer) slotAContainer.innerHTML = renderLoadingCard("A", modelAName);
        if (slotBContainer) slotBContainer.innerHTML = renderLoadingCard("B", modelBName);

        prompt.value = "";
        autoResize();
        setBusy(true);

        try {
            const startRes = await fetch(startUrl, {
                method: "POST",
                body: body,
                headers: { "X-Requested-With": "XMLHttpRequest" }
            });

            if (!startRes.ok) {
                let data = null;
                try { data = await startRes.json(); } catch (e) { /* JSON değil */ }
                if (data && data.redirectUrl) {
                    window.location.href = data.redirectUrl;
                    return;
                }
                throw new Error((data && data.error) || "Karşılaştırma başlatılamadı (" + startRes.status + ").");
            }

            const startData = await startRes.json();
            if (startData.resultUrl && window.history && window.history.replaceState) {
                window.history.replaceState({}, "", startData.resultUrl);
            }

            document.getElementById("vote-section")?.classList.add("d-none");

            await Promise.all([
                runSlot(startData.comparisonId, "A", slotUrl, antiForgery, slotAContainer, modelAName),
                runSlot(startData.comparisonId, "B", slotUrl, antiForgery, slotBContainer, modelBName)
            ]);

            updateVoteSectionState(startData.comparisonId);
        } catch (err) {
            battleStage?.classList.add("d-none");
            root?.classList.remove("is-battle-active");
            prompt.value = text;
            autoResize();
            showError(err.message || "Karşılaştırma başlatılırken bir hata oluştu.");
        } finally {
            setBusy(false);
            prompt.focus();
        }
    }

    modeButtons.forEach(function (btn) {
        btn.addEventListener("click", function () {
            setMode(btn.dataset.mode);
            prompt.focus();
        });
    });

    prompt.addEventListener("keydown", function (e) {
        if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
            e.preventDefault();
            if (prompt.value.trim()) {
                form.requestSubmit();
            }
        }
    });

    prompt.addEventListener("input", autoResize);

    form.addEventListener("submit", function (e) {
        if (busy) {
            e.preventDefault();
            return;
        }

        if (getMode() === "compare") {
            e.preventDefault();
            submitComparison();
            return;
        }

        // Sohbet modu: mevcut form POST akışı (Chat/Create)
        if (form.dataset.chatAction) {
            form.action = form.dataset.chatAction;
        }
        setBusy(true);
    });

    function syncRandomState() {
        const isRandom = Boolean(useRandomCheckbox && useRandomCheckbox.checked);
        if (modelASelect) modelASelect.disabled = isRandom;
        if (modelBSelect) modelBSelect.disabled = isRandom;
    }

    useRandomCheckbox?.addEventListener("change", syncRandomState);
    syncRandomState();

    const homeTokenInput = form.querySelector('input[name="__RequestVerificationToken"]');
    bindVoteButtons(homeTokenInput ? homeTokenInput.value : "");

    setMode(getMode());
    prompt.focus();
})();
