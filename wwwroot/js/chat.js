// Sohbet sayfası (Views/Chat/Session.cshtml)
//
// - Kullanıcının mesajı hemen ekranda görünür, ilk parça gelene kadar "yazıyor…" gösterilir.
// - Mesaj fetch ile StreamMessage'a POST edilir; sunucu cevabı Server-Sent Events olarak akıtır:
//     delta → metin parçası balona eklenir
//     done  → sunucunun render ettiği _ChatMessage (metriklerle) geçici balonun yerine geçer
//     error → balonlar kaldırılır, mesaj kutuya geri konur, hata gösterilir (sunucu hiçbir şey kaydetmedi)
// - Cevap beklenirken Gönder düğmesi "Durdur"a dönüşür. Durdurulunca fetch iptal edilir; sunucu o ana kadar
//   gelen yarım cevabı "durduruldu" olarak kaydeder (ChatController.StreamMessage), balon ekranda kalır.
//   Henüz hiç metin gelmediyse hiçbir şey kaydedilmez, mesaj kutuya geri konur.
// - Enter gönderir, Shift+Enter yeni satır açar.
// - Sohbet toplamlarını (tokens, latency, cost) ve input token artışını hesaplar.
// JavaScript kapalıysa form normal POST ile çalışmaya devam eder.
(function () {
    "use strict";

    const form = document.getElementById("chat-form");
    if (!form) {
        return;
    }

    const messages = document.getElementById("chat-messages");
    const prompt = document.getElementById("chat-prompt");
    const sendButton = document.getElementById("chat-send");
    const spinner = sendButton.querySelector(".spinner-border");
    const sendIcon = sendButton.querySelector(".bi-send");
    const stopIcon = sendButton.querySelector(".stop-square");
    const sendLabel = document.getElementById("chat-send-label");
    const typing = document.getElementById("chat-typing");
    const empty = document.getElementById("chat-empty");
    const errorBox = document.getElementById("chat-error");
    const title = document.getElementById("chat-title");
    const summary = document.getElementById("chat-summary");

    const streamUrl = form.dataset.streamUrl;
    const numberFormat = new Intl.NumberFormat("tr-TR");
    let busy = false;
    let abortController = null; // Akış sürerken "Durdur" bununla fetch'i iptal eder.
    let stopRequested = false;

    function scrollToBottom() {
        messages.scrollTop = messages.scrollHeight;
        lastScrollTop = messages.scrollTop;
    }

    // Akış sırasında takip, mesafe eşiğine göre değil kullanıcının hareketine göre belirlenir:
    // yukarı doğru en ufak hareket takibi bırakır, kullanıcı kendisi en alta inince takip yeniden başlar.
    let following = true;
    let lastScrollTop = 0;
    let touchStartY = null;

    messages.addEventListener("wheel", function (e) {
        if (e.deltaY < 0) following = false;
    }, { passive: true });
    messages.addEventListener("touchstart", function (e) {
        touchStartY = e.touches[0] ? e.touches[0].clientY : null;
    }, { passive: true });
    messages.addEventListener("touchmove", function (e) {
        if (touchStartY !== null && e.touches[0] && e.touches[0].clientY > touchStartY + 4) following = false;
    }, { passive: true });
    messages.addEventListener("scroll", function () {
        if (messages.scrollTop < lastScrollTop - 2) {
            following = false;
        } else if (isNearBottom()) {
            following = true;
        }
        lastScrollTop = messages.scrollTop;
    }, { passive: true });

    function autoResize() {
        prompt.style.height = "auto";
        prompt.style.height = Math.min(prompt.scrollHeight, 200) + "px";
    }

    // Meşgulken düğme tıklanabilir kalır ve "Durdur" olur; durdurma isteği gidince kısa süre döner.
    function setStopMode(value) {
        sendButton.classList.toggle("btn-primary", !value);
        sendButton.classList.toggle("is-stop", value);
        sendButton.title = value ? "Cevabı durdur" : "";
        sendButton.setAttribute("aria-label", value ? "Cevabı durdur" : "Gönder");
        sendIcon.classList.toggle("d-none", value);
        stopIcon?.classList.toggle("d-none", !value);
        if (sendLabel) sendLabel.textContent = value ? "Durdur" : "Gönder";
    }

    function setBusy(value) {
        busy = value;
        prompt.disabled = value;
        sendButton.disabled = false;
        spinner.classList.add("d-none");
        setStopMode(value);
        typing.classList.toggle("d-none", !value);
        if (value) {
            // "yazıyor…" balonu her zaman listenin en altında dursun.
            messages.appendChild(typing);
            following = true; // Kullanıcı mesaj gönderdi: yeni cevabı takip et.
            scrollToBottom();
        }
    }

    function showError(message) {
        errorBox.textContent = message;
        errorBox.classList.toggle("d-none", !message);
    }

    // Her asistan cevabının altındaki input token sayısına bir önceki cevaba göre
    // artışı yazar (+42 gibi). Geçmiş her istekte yeniden gönderildiği için bu sayı büyür.
    function updateMetrics() {
        const rows = messages.querySelectorAll(".chat-metrics[data-input-tokens]");
        let input = 0, output = 0, latency = 0, cost = 0, previousInput = null;
        let ttftSum = 0, ttftCount = 0;

        rows.forEach(function (row) {
            const inTokens = parseInt(row.dataset.inputTokens, 10) || 0;
            input += inTokens;
            output += parseInt(row.dataset.outputTokens, 10) || 0;
            latency += parseInt(row.dataset.latencyMs, 10) || 0;
            cost += parseFloat(row.dataset.cost) || 0;
            // TTFT yalnızca akışla gelen cevaplarda vardır; eski cevaplar ortalamaya katılmaz.
            if (row.dataset.ttftMs) {
                ttftSum += parseInt(row.dataset.ttftMs, 10) || 0;
                ttftCount++;
            }

            const delta = row.querySelector(".chat-input-delta");
            if (delta) {
                delta.textContent = previousInput !== null && inTokens > previousInput
                    ? "(+" + numberFormat.format(inTokens - previousInput) + ")"
                    : "";
            }
            previousInput = inTokens;
        });

        const set = function (key, value) {
            summary.querySelector('[data-total="' + key + '"]').textContent = value;
        };
        set("turns", numberFormat.format(rows.length));
        set("input", numberFormat.format(input));
        set("output", numberFormat.format(output));
        set("latency", numberFormat.format(rows.length ? Math.round(latency / rows.length) : 0));
        set("ttft", ttftCount ? numberFormat.format(Math.round(ttftSum / ttftCount)) : "–");
        set("cost", "$" + cost.toFixed(6).replace(/\.?0+$/, "") );
    }

    // Sunucudaki _ChatMessage partial'ının kullanıcı balonuyla aynı yapı.
    // textContent kullanıldığı için mesajdaki HTML çalıştırılmaz.
    function createUserRow(text) {
        const row = document.createElement("div");
        row.className = "chat-row chat-row-user";
        const bubble = document.createElement("div");
        bubble.className = "chat-bubble";
        const author = document.createElement("div");
        author.className = "chat-author";
        author.textContent = "Siz";
        const content = document.createElement("div");
        content.className = "chat-content";
        content.textContent = text;
        bubble.append(author, content);
        row.appendChild(bubble);
        return row;
    }

    // Akış sırasında dolan geçici asistan balonu. Akış bitince sunucunun gönderdiği partial yerine geçer.
    function createStreamingRow() {
        const row = document.createElement("div");
        row.className = "chat-row chat-row-assistant chat-streaming";
        const bubble = document.createElement("div");
        bubble.className = "chat-bubble";
        const author = document.createElement("div");
        author.className = "chat-author";
        author.textContent = typing.querySelector(".chat-author").textContent;
        const content = document.createElement("div");
        content.className = "chat-content markdown-body";
        bubble.append(author, content);
        row.appendChild(bubble);
        return { row: row, content: content };
    }

    // Kullanıcı yukarı kaydırıp eski mesajları okuyorsa akış onu aşağı çekmesin.
    function isNearBottom() {
        return messages.scrollHeight - messages.scrollTop - messages.clientHeight < 40;
    }

    // fetch cevabının gövdesini Server-Sent Events olarak okur.
    // Her olay "event: ad\ndata: {json}\n\n" biçimindedir.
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

    function stop() {
        if (!busy || !abortController || stopRequested) {
            return;
        }
        stopRequested = true;
        sendButton.disabled = true;
        abortController.abort();
    }

    // Durdurulan geçici balon kalıcı hâle gelir: imleç kalkar, altına "Durduruldu" rozeti eklenir.
    // Sunucu aynı yarım cevabı IsStopped olarak kaydetti; sayfa yenilenince _ChatMessage aynı görünümü verir.
    function finalizeStoppedRow(streamingRow) {
        streamingRow.row.classList.remove("chat-streaming");
        const metrics = document.createElement("div");
        metrics.className = "chat-metrics";
        metrics.innerHTML =
            '<span class="badge text-bg-secondary chat-stopped-badge" ' +
            'title="Cevap tamamlanmadan durduruldu; token, latency ve cost bilgisi yok.">' +
            '<i class="bi bi-stop-circle me-1"></i>Durduruldu</span>';
        streamingRow.row.querySelector(".chat-bubble").appendChild(metrics);
        if (window.enhanceCodeBlocks) window.enhanceCodeBlocks(streamingRow.row);
    }

    async function send() {
        const text = prompt.value.trim();
        if (busy || !text) {
            return;
        }

        showError("");
        const body = new FormData(form); // anti-forgery token da formun içinde

        // 1) Kullanıcının mesajı hemen ekranda görünür, kutu temizlenir.
        const userRow = createUserRow(text);
        messages.insertBefore(userRow, typing);
        empty.classList.add("d-none");
        prompt.value = "";
        autoResize();

        // 2) İlk parça gelene kadar "yazıyor…" gösterilir.
        setBusy(true);

        let streaming = null;
        let finished = false;
        abortController = new AbortController();
        stopRequested = false;

        try {
            const response = await fetch(streamUrl, {
                method: "POST",
                body: body,
                signal: abortController.signal,
                headers: {
                    "X-Requested-With": "XMLHttpRequest",
                    "Accept": "text/event-stream"
                }
            });

            // Akış başlamadan oluşan hatalar (boş mesaj, anahtar yok...) JSON olarak gelir.
            if (!response.ok) {
                let data = null;
                try { data = await response.json(); } catch (e) { /* JSON değil */ }

                if (data && data.redirectUrl) {
                    // API anahtarı yok: anahtar sayfasına gidip buraya geri dönülür.
                    window.location.href = data.redirectUrl;
                    return;
                }
                throw new Error((data && data.error) || "Mesaj gönderilemedi (" + response.status + ").");
            }

            // 3) Parçalar geldikçe balon dolar.
            await readEventStream(response, function (name, data) {
                if (name === "delta") {
                    if (!streaming) {
                        streaming = createStreamingRow();
                        typing.classList.add("d-none");
                        messages.insertBefore(streaming.row, typing);
                    }
                    const follow = following;
                    // Sunucu o ana kadarki cevabın tamamını, Markdown'dan güvenli şekilde çevrilmiş HTML olarak gönderir.
                    if (typeof data.html === "string") {
                        streaming.content.innerHTML = data.html;
                    } else if (data.text) {
                        streaming.content.append(data.text);
                    }
                    if (follow) {
                        scrollToBottom();
                    }
                } else if (name === "done") {
                    finished = true;
                    // Kaydedilen cevap (metriklerle) geçici balonun yerine geçer.
                    if (streaming) {
                        streaming.row.insertAdjacentHTML("beforebegin", data.html);
                        streaming.row.remove();
                        streaming = null;
                    } else {
                        typing.insertAdjacentHTML("beforebegin", data.html);
                    }

                    if (data.title) {
                        title.textContent = data.title;
                        document.title = data.title + " - Prompt Lab";
                    }
                    updateMetrics();
                } else if (name === "error") {
                    finished = true;
                    if (data.redirectUrl) {
                        window.location.href = data.redirectUrl;
                    }
                    throw new Error(data.message || "Cevap alınamadı.");
                }
            });

            if (!finished) {
                throw new Error("Bağlantı cevap tamamlanmadan kesildi. Lütfen tekrar deneyin.");
            }
        } catch (err) {
            if (stopRequested && !finished && streaming && streaming.content.textContent.trim()) {
                // Kullanıcı durdurdu ve cevabın bir kısmı geldi: sunucu yarım cevabı kaydetti, balon kalır.
                finalizeStoppedRow(streaming);
                streaming = null;
                return;
            }
            if (stopRequested && !finished) {
                // Henüz metin gelmeden durduruldu: sunucu hiçbir şey kaydetmedi, mesaj kutuya geri konur.
                if (streaming) streaming.row.remove();
                userRow.remove();
                if (!messages.querySelector(".chat-row:not(#chat-typing)")) {
                    empty.classList.remove("d-none");
                }
                prompt.value = text;
                autoResize();
                return;
            }

            // Akış tamamlanmadıysa sunucu mesajı kaydetmemiştir: balonlar kaldırılır,
            // metin kutuya geri konur, kullanıcı tekrar deneyebilir.
            if (streaming) {
                streaming.row.remove();
            }
            userRow.remove();
            if (!messages.querySelector(".chat-row:not(#chat-typing)")) {
                empty.classList.remove("d-none");
            }
            prompt.value = text;
            autoResize();
            showError(err.message || "Beklenmeyen bir hata oluştu.");
        } finally {
            abortController = null;
            stopRequested = false;
            setBusy(false);
            prompt.focus({ preventScroll: true });
            if (following) scrollToBottom();
        }
    }

    form.addEventListener("submit", function (e) {
        e.preventDefault();
        if (busy) {
            stop();
        } else {
            send();
        }
    });

    prompt.addEventListener("keydown", function (e) {
        if (e.key === "Enter" && !e.shiftKey && !e.isComposing) {
            e.preventDefault();
            send();
        }
    });

    prompt.addEventListener("input", autoResize);

    // Cevap akarken Esc de durdurur (yazma kutusu o sırada devre dışı olduğu için belge dinlenir).
    document.addEventListener("keydown", function (e) {
        if (e.key === "Escape" && busy) {
            stop();
        }
    });

    updateMetrics();
    scrollToBottom();

    // Ana sayfadan yeni sohbet açıldıysa ilk mesaj kutuda hazır gelir ve hemen gönderilir.
    if (form.dataset.autosend === "true" && prompt.value.trim()) {
        send();
    } else if (!prompt.disabled) {
        prompt.focus();
    }
})();
