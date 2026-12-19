// Model cevaplarındaki kod bloklarına (.markdown-body pre) "Kopyala" düğmesi ekler.
//
// Cevaplar sayfaya sonradan da girer (sohbet akışı, karşılaştırma kartları, oy sonrası yenilenen kartlar);
// bu yüzden sayfa izlenir ve yeni gelen kod bloklarına da düğme eklenir.
// Akış sürerken (.chat-streaming / .comparison-streaming) düğme eklenmez: içerik her 100 ms'de bir
// yeniden yazıldığı için düğme sürekli kaybolup belirirdi. Akış bitince gelen son hâline eklenir.
// Akış durdurulduğunda chat.js / comparison.js window.enhanceCodeBlocks(root) ile elle çağırır.
(function () {
    "use strict";

    const STREAMING = ".chat-streaming, .comparison-streaming";

    function copyText(text) {
        if (navigator.clipboard && window.isSecureContext) {
            return navigator.clipboard.writeText(text);
        }

        // Güvenli olmayan bağlamda (http, localhost dışı) eski yöntem.
        return new Promise(function (resolve, reject) {
            const area = document.createElement("textarea");
            area.value = text;
            area.setAttribute("readonly", "");
            area.style.position = "fixed";
            area.style.opacity = "0";
            document.body.appendChild(area);
            area.select();
            try {
                document.execCommand("copy") ? resolve() : reject(new Error("copy"));
            } catch (e) {
                reject(e);
            } finally {
                area.remove();
            }
        });
    }

    function setLabel(button, icon, text) {
        button.innerHTML = '<i class="bi ' + icon + '" aria-hidden="true"></i><span>' + text + "</span>";
    }

    function addButton(pre) {
        if (pre.querySelector(":scope > .code-copy-btn") || pre.closest(STREAMING)) {
            return;
        }

        const button = document.createElement("button");
        button.type = "button";
        button.className = "code-copy-btn";
        button.title = "Kodu kopyala";
        button.setAttribute("aria-label", "Kodu kopyala");
        setLabel(button, "bi-clipboard", "Kopyala");
        pre.classList.add("has-copy-btn");
        pre.appendChild(button);
    }

    function enhance(root) {
        const scope = root && root.querySelectorAll ? root : document;
        scope.querySelectorAll(".markdown-body pre").forEach(addButton);
    }

    // Tek bir dinleyici bütün düğmeleri karşılar.
    document.addEventListener("click", function (e) {
        const button = e.target.closest(".code-copy-btn");
        if (!button) return;

        const pre = button.closest("pre");
        const code = pre.querySelector("code");
        // Düğmenin kendi yazısı kopyalanmasın.
        const text = code ? code.textContent : Array.from(pre.childNodes)
            .filter(function (node) { return node !== button; })
            .map(function (node) { return node.textContent; })
            .join("");

        copyText(text.replace(/\n$/, "")).then(function () {
            setLabel(button, "bi-check2", "Kopyalandı");
            button.classList.add("is-copied");
        }, function () {
            setLabel(button, "bi-exclamation-circle", "Kopyalanamadı");
        }).finally(function () {
            clearTimeout(button._resetTimer);
            button._resetTimer = setTimeout(function () {
                setLabel(button, "bi-clipboard", "Kopyala");
                button.classList.remove("is-copied");
            }, 1500);
        });
    });

    let scheduled = false;
    const observer = new MutationObserver(function () {
        if (scheduled) return;
        scheduled = true;
        requestAnimationFrame(function () {
            scheduled = false;
            enhance(document);
        });
    });

    function start() {
        enhance(document);
        observer.observe(document.body, { childList: true, subtree: true });
    }

    window.enhanceCodeBlocks = enhance;

    if (document.readyState === "loading") {
        document.addEventListener("DOMContentLoaded", start);
    } else {
        start();
    }
})();
