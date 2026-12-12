// Ana sayfadaki Sohbet / Karşılaştırma mod geçişi ve sayfa yenilemeden
// paralel model karşılaştırması.
(function () {
    "use strict";

    // --- Akış sırasında kaydırma (sohbet uygulamalarındaki standart davranış) ---
    // Kullanıcı en alttaysa ekran büyüyen cevabı takip eder; yukarı kaydırdıysa okumasını bölmeyiz.
    // Ana sayfada kayan alan #battle-stage, Result sayfasında sayfanın kendisidir.
    function getScroller() {
        const stage = document.getElementById("battle-stage");
        if (stage && stage.scrollHeight > stage.clientHeight
            && getComputedStyle(stage).overflowY === "auto") {
            return stage;
        }
        return document.scrollingElement || document.documentElement;
    }

    function isPinnedToBottom(scroller) {
        return scroller.scrollHeight - scroller.scrollTop - scroller.clientHeight < 80;
    }

    // İçeriği değiştirir; kullanıcı en alttaysa değişiklikten sonra da en altta kalır.
    function updateFollowing(change) {
        const scroller = getScroller();
        const pinned = isPinnedToBottom(scroller);
        change();
        if (pinned) {
            getScroller().scrollTop = getScroller().scrollHeight;
        }
    }

    function isSlotPending(slot) {
        const container = document.getElementById("slot-container-" + slot);
        return Boolean(container && container.querySelector('[data-pending="true"]'));
    }

    // Bir model bitirip diğeri hâlâ yazarken kartların altında durum satırı gösterir.
    function updateBattleStatus() {
        const voteSection = document.getElementById("vote-section");
        if (!voteSection) return;

        let status = document.getElementById("battle-status");
        if (!status) {
            status = document.createElement("div");
            status.id = "battle-status";
            status.className = "battle-status d-none";
            status.setAttribute("role", "status");
            voteSection.parentNode.insertBefore(status, voteSection);
        }

        const pendingA = isSlotPending("A");
        const pendingB = isSlotPending("B");
        if (pendingA !== pendingB) {
            const waiting = pendingA ? "A" : "B";
            const finished = pendingA ? "B" : "A";
            status.innerHTML =
                '<span class="spinner-grow spinner-grow-sm me-2" aria-hidden="true"></span>' +
                "Model " + finished + " cevabını tamamladı, Model " + waiting + " hâlâ yazıyor… " +
                '<span class="text-muted">Oylama ikisi de bitince açılacak.</span>';
            status.classList.remove("d-none");
        } else {
            status.classList.add("d-none");
            status.innerHTML = "";
        }
    }

    // İki model de bitince oylama belirir; kullanıcı takipteyse oylama yumuşakça görünür alana gelir.
    function finishBattle(comparisonId) {
        const scroller = getScroller();
        const pinned = isPinnedToBottom(scroller);
        updateBattleStatus();
        updateVoteSectionState(comparisonId);
        if (pinned) {
            const target = getScroller();
            target.scrollTo({ top: target.scrollHeight, behavior: "smooth" });
        }
    }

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

                    // Oy sonrası kartları yenile: kör modda gerçek model adları sayfa yenilenmeden açılır.
                    if (data.cards) {
                        Object.keys(data.cards).forEach(function (slot) {
                            const container = document.getElementById("slot-container-" + slot);
                            if (container && data.cards[slot]) {
                                container.innerHTML = data.cards[slot];
                            }
                        });
                    }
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
            finishBattle(comparisonId);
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

    // Yazma kutusunun ortadan alta (ya da geri) inişini yumuşatır (FLIP tekniği):
    // önce eski konum ölçülür, düzen değişir, yeni konum ölçülür; kutu eski yerine kaydırılıp
    // transform ile yeni yerine akıtılır. Sistemde "hareketi azalt" açıksa animasyon yapılmaz.
    const reduceMotion = window.matchMedia
        && window.matchMedia("(prefers-reduced-motion: reduce)").matches;

    function moveComposer(changeLayout) {
        if (!form || reduceMotion) {
            changeLayout();
            return;
        }

        const before = form.getBoundingClientRect().top;
        changeLayout();
        const offset = before - form.getBoundingClientRect().top;
        if (Math.abs(offset) < 1) {
            return;
        }

        form.style.transition = "none";
        form.style.transform = "translateY(" + offset + "px)";
        form.getBoundingClientRect(); // Başlangıç konumunu uygulat.
        form.style.transition = "transform 500ms cubic-bezier(0.22, 1, 0.36, 1)";
        form.style.transform = "";
        form.addEventListener("transitionend", function () {
            form.style.transition = "";
        }, { once: true });
    }

    function getMode() {
        return modeInput ? modeInput.value : "chat";
    }

    // Aktif mod düğmesinin beyaz arka planını tıklanan düğmenin konumuna ve genişliğine kaydırır.
    const modeSwitch = document.querySelector(".mode-switch");
    const modeIndicator = modeSwitch ? modeSwitch.querySelector(".mode-switch-indicator") : null;

    function moveModeIndicator(animate) {
        if (!modeSwitch || !modeIndicator) return;
        const active = modeSwitch.querySelector(".mode-switch-btn.active");
        if (!active) return;

        if (!animate) modeIndicator.style.transition = "none";
        modeIndicator.style.width = active.offsetWidth + "px";
        modeIndicator.style.transform = "translateX(" + active.offsetLeft + "px)";
        if (!animate) {
            modeIndicator.getBoundingClientRect(); // Konumu geçişsiz uygulat.
            modeIndicator.style.transition = "";
        }
        modeSwitch.classList.add("has-indicator");
    }

    // Başlık önce solar, metin değişir, sonra yeniden belirir.
    let headingFadeTimer = null;
    function setHeadingText(text, animate) {
        if (!heading || heading.textContent.trim() === text) return;
        if (!animate || reduceMotion) {
            heading.textContent = text;
            return;
        }
        clearTimeout(headingFadeTimer);
        heading.classList.add("is-fading");
        headingFadeTimer = setTimeout(function () {
            heading.textContent = text;
            heading.classList.remove("is-fading");
        }, 200);
    }

    function setMode(mode, animate) {
        const isCompare = mode === "compare";
        if (modeInput) modeInput.value = isCompare ? "compare" : "chat";

        modeButtons.forEach(function (btn) {
            btn.classList.toggle("active", btn.dataset.mode === (isCompare ? "compare" : "chat"));
        });
        moveModeIndicator(Boolean(animate));

        chatPicker?.classList.toggle("d-none", isCompare);
        comparePickers?.classList.toggle("d-none", !isCompare);
        compareParamsRow?.classList.toggle("d-none", !isCompare);
        compareOptions?.classList.toggle("d-none", !isCompare);

        if (paramsLabel) {
            paramsLabel.textContent = isCompare ? "Parametreler" : "System prompt";
        }
        setHeadingText(isCompare ? "Sana en uygun modeli keşfet" : "Nereden başlayalım?", animate);
        prompt.placeholder = isCompare
            ? "Üzerinde çalıştığın bir şeyi sor… (Enter: gönder, Shift+Enter: yeni satır)"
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
                        (modelName ? '<span class="fw-semibold text-truncate">' + escapeHtml(modelName) + '</span>' : '') +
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
                        (modelName ? '<span class="fw-semibold text-truncate">' + escapeHtml(modelName) + '</span>' : '') +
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
                    updateFollowing(function () {
                        if (!outputEl) {
                            cardBody = container.querySelector(".comparison-card-body");
                            if (cardBody) {
                                cardBody.classList.remove("d-flex", "align-items-center");
                                cardBody.innerHTML = '<div class="comparison-output markdown-body comparison-streaming"></div>';
                                outputEl = cardBody.querySelector(".comparison-output");
                            }
                        }
                        if (outputEl) {
                            // Sunucu o ana kadarki cevabın tamamını, Markdown'dan güvenli şekilde çevrilmiş HTML olarak gönderir.
                            if (typeof data.html === "string") {
                                outputEl.innerHTML = data.html;
                            } else if (data.text) {
                                outputEl.append(data.text);
                            }
                        }
                    });
                } else if (name === "replaced") {
                    // Model hata verdi; sunucu yeni bir rastgele model atadı ve akış baştan başlıyor.
                    cardBody = null;
                    outputEl = null;
                    if (data.html) {
                        container.innerHTML = data.html;
                    }
                    const waitingText = container.querySelector(".chat-typing small");
                    if (waitingText && data.message) {
                        waitingText.textContent = data.message;
                    }
                } else if (name === "done") {
                    finished = true;
                    updateFollowing(function () {
                        container.innerHTML = data.html;
                    });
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
                fallbackModelName || "",
                err.message || "Bağlantı sırasında bir hata oluştu."
            );
        } finally {
            updateBattleStatus();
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
        // Kör modda kartta yalnızca "Model A / Model B" rozeti görünür.
        const modelAName = isBlind
            ? ""
            : (useRandom ? "Rastgele ücretsiz model" : selectedOptionName(modelASelect));
        const modelBName = isBlind
            ? ""
            : (useRandom ? "Rastgele ücretsiz model" : selectedOptionName(modelBSelect));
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
        moveComposer(function () {
            root?.classList.add("is-battle-active");
            battleStage?.classList.remove("d-none");
        });
        if (battleStage) battleStage.scrollTop = 0; // Yeni karşılaştırma en üstten başlasın.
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
            updateBattleStatus();

            await Promise.all([
                runSlot(startData.comparisonId, "A", slotUrl, antiForgery, slotAContainer, modelAName),
                runSlot(startData.comparisonId, "B", slotUrl, antiForgery, slotBContainer, modelBName)
            ]);

            finishBattle(startData.comparisonId);
        } catch (err) {
            moveComposer(function () {
                battleStage?.classList.add("d-none");
                root?.classList.remove("is-battle-active");
            });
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
            setMode(btn.dataset.mode, true);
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

    // Model seçimi: "Rastgele" seçiliyken model kutuları satırı yumuşakça kapanır.
    // Sunucuya giden değer gizli UseRandomModels kutusudur; radyo düğmeleri onu günceller.
    const selectionRandom = document.getElementById("selection-random");
    const selectionManual = document.getElementById("selection-manual");
    const manualPickers = document.getElementById("manual-model-pickers");

    function syncRandomState() {
        const isRandom = Boolean(selectionRandom && selectionRandom.checked && !selectionRandom.disabled);
        if (useRandomCheckbox) useRandomCheckbox.checked = isRandom;
        if (modelASelect) modelASelect.disabled = isRandom;
        if (modelBSelect) modelBSelect.disabled = isRandom;
        manualPickers?.classList.toggle("is-collapsed", isRandom);
    }

    selectionRandom?.addEventListener("change", syncRandomState);
    selectionManual?.addEventListener("change", syncRandomState);
    syncRandomState();

    // İki kutuda aynı model seçilmesin: biri diğerine eşitlenirse diğeri bir önceki değerine geçer.
    function keepModelsDistinct(changed, other) {
        if (!changed || !other) return;
        let previous = changed.value;
        changed.addEventListener("focus", function () { previous = changed.value; });
        changed.addEventListener("change", function () {
            if (changed.value === other.value && previous && previous !== changed.value) {
                other.value = previous;
            }
            previous = changed.value;
        });
    }
    keepModelsDistinct(modelASelect, modelBSelect);
    keepModelsDistinct(modelBSelect, modelASelect);

    document.getElementById("swap-models")?.addEventListener("click", function () {
        if (!modelASelect || !modelBSelect) return;
        const a = modelASelect.value;
        modelASelect.value = modelBSelect.value;
        modelBSelect.value = a;
    });

    const homeTokenInput = form.querySelector('input[name="__RequestVerificationToken"]');
    bindVoteButtons(homeTokenInput ? homeTokenInput.value : "");

    setMode(getMode(), false);

    // Yazı tipi geç yüklenirse ya da pencere boyutu değişirse düğme genişlikleri değişir:
    // kayan arka plan yeniden hizalanır (geçişsiz).
    window.addEventListener("load", function () { moveModeIndicator(false); });
    window.addEventListener("resize", function () { moveModeIndicator(false); });
    if (document.fonts && document.fonts.ready) {
        document.fonts.ready.then(function () { moveModeIndicator(false); });
    }
    prompt.focus();
})();
