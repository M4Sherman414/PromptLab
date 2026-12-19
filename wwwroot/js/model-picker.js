// Aranabilir model seçici: select[data-model-picker] kutularını, içinde arama çubuğu olan bir listeye çevirir.
//
// Gerçek <select> sayfada gizli olarak kalır ve değerin tek kaynağıdır: form onunla gönderilir,
// comparison.js'teki "yerini değiştir", "aynı model seçilmesin" ve "rastgele modda kapan" kuralları
// onun üzerinden çalışmaya devam eder. Seçim yapılınca select'e "change" olayı gönderilir;
// select'in değeri başka bir koddan değişip "change" gönderildiğinde düğmedeki yazı güncellenir.
//
// Liste <body>'ye eklenir ve position: fixed ile düğmenin altında (yer yoksa üstünde) açılır;
// böylece overflow: hidden olan model satırı (.compare-manual-row) listeyi kırpmaz.
// Arama, model adında, fiyat yazısında ve OpenRouter model kimliğinde (data-model-id) yapılır.
(function () {
    "use strict";

    let openPicker = null;
    let uid = 0;

    // Türkçe büyük/küçük harf ve aksan farkı aramayı engellemesin ("gpt" = "GPT", "cagri" = "çağrı").
    function normalize(text) {
        return (text || "")
            .toLocaleLowerCase("tr-TR")
            .normalize("NFD")
            .replace(/[̀-ͯ]/g, "")
            .replace(/ı/g, "i");
    }

    function splitLabel(text) {
        const parts = (text || "").trim().split(" — ");
        return { name: parts[0].trim(), price: parts.slice(1).join(" — ").trim() };
    }

    function createPicker(select) {
        const id = "model-picker-" + (++uid);

        const trigger = document.createElement("button");
        trigger.type = "button";
        trigger.className = select.className + " model-picker-trigger";
        trigger.setAttribute("role", "combobox");
        trigger.setAttribute("aria-haspopup", "listbox");
        trigger.setAttribute("aria-expanded", "false");
        trigger.setAttribute("aria-controls", id + "-list");
        if (select.getAttribute("aria-label")) {
            trigger.setAttribute("aria-label", select.getAttribute("aria-label"));
        }
        const triggerText = document.createElement("span");
        triggerText.className = "model-picker-trigger-text";
        trigger.appendChild(triggerText);

        const panel = document.createElement("div");
        panel.className = "model-picker-panel d-none";
        panel.id = id;

        const searchWrap = document.createElement("div");
        searchWrap.className = "model-picker-search";
        searchWrap.innerHTML = '<i class="bi bi-search" aria-hidden="true"></i>';
        const search = document.createElement("input");
        search.type = "search";
        search.className = "form-control form-control-sm";
        search.placeholder = "Model ara…";
        search.autocomplete = "off";
        search.spellcheck = false;
        search.setAttribute("aria-label", "Model ara");
        search.setAttribute("aria-controls", id + "-list");
        searchWrap.appendChild(search);

        const list = document.createElement("div");
        list.className = "model-picker-list";
        list.id = id + "-list";
        list.setAttribute("role", "listbox");

        const empty = document.createElement("div");
        empty.className = "model-picker-empty d-none";
        empty.textContent = "Eşleşen model yok.";

        panel.append(searchWrap, list, empty);
        document.body.appendChild(panel);

        select.classList.add("model-picker-native");
        select.setAttribute("tabindex", "-1");
        select.setAttribute("aria-hidden", "true");
        select.insertAdjacentElement("afterend", trigger);

        // Seçenekler bir kez okunur; sayfa model listesini sonradan değiştirmez.
        const items = [];
        const groups = [];
        let optionIndex = 0;

        function addOption(option, groupEl) {
            const label = splitLabel(option.textContent);
            const item = document.createElement("div");
            item.className = "model-picker-option";
            item.id = id + "-opt-" + (optionIndex++);
            item.setAttribute("role", "option");
            item.dataset.value = option.value;

            const name = document.createElement("span");
            name.className = "model-picker-option-name";
            name.textContent = label.name;
            item.appendChild(name);
            if (label.price) {
                const price = document.createElement("span");
                price.className = "model-picker-option-price";
                price.textContent = label.price;
                item.appendChild(price);
            }

            list.appendChild(item);
            items.push({
                el: item,
                value: option.value,
                group: groupEl,
                search: normalize(option.textContent + " " + (option.dataset.modelId || ""))
            });
        }

        Array.from(select.children).forEach(function (child) {
            if (child.tagName === "OPTGROUP") {
                const header = document.createElement("div");
                header.className = "model-picker-group";
                header.setAttribute("role", "presentation");
                header.textContent = child.label;
                list.appendChild(header);
                groups.push(header);
                Array.from(child.children).forEach(function (option) { addOption(option, header); });
            } else if (child.tagName === "OPTION") {
                addOption(child, null);
            }
        });

        let activeIndex = -1;

        function visibleItems() {
            return items.filter(function (item) { return !item.el.classList.contains("d-none"); });
        }

        function setActive(item) {
            items.forEach(function (i) { i.el.classList.remove("is-active"); });
            if (!item) {
                activeIndex = -1;
                search.removeAttribute("aria-activedescendant");
                return;
            }
            item.el.classList.add("is-active");
            activeIndex = items.indexOf(item);
            search.setAttribute("aria-activedescendant", item.el.id);
            item.el.scrollIntoView({ block: "nearest" });
        }

        function refresh() {
            const option = select.options[select.selectedIndex];
            const label = splitLabel(option ? option.textContent : "");
            triggerText.textContent = label.name || "Model seçin";
            trigger.title = option ? option.textContent.trim() : "";
            items.forEach(function (item) {
                const selected = item.value === select.value;
                item.el.classList.toggle("is-selected", selected);
                item.el.setAttribute("aria-selected", selected ? "true" : "false");
            });
            trigger.disabled = select.disabled;
        }

        function filter() {
            const terms = normalize(search.value).split(/\s+/).filter(Boolean);
            items.forEach(function (item) {
                const match = terms.every(function (t) { return item.search.includes(t); });
                item.el.classList.toggle("d-none", !match);
            });
            groups.forEach(function (header) {
                const hasVisible = items.some(function (item) {
                    return item.group === header && !item.el.classList.contains("d-none");
                });
                header.classList.toggle("d-none", !hasVisible);
            });

            const visible = visibleItems();
            empty.classList.toggle("d-none", visible.length > 0);
            const selected = visible.find(function (item) { return item.value === select.value; });
            setActive(terms.length ? visible[0] : (selected || visible[0]));
        }

        function position() {
            const rect = trigger.getBoundingClientRect();
            const margin = 8;
            const width = Math.min(Math.max(rect.width, 300), window.innerWidth - margin * 2);
            const left = Math.min(Math.max(rect.left, margin), window.innerWidth - width - margin);

            panel.style.width = width + "px";
            panel.style.left = left + "px";

            const spaceBelow = window.innerHeight - rect.bottom - margin;
            const spaceAbove = rect.top - margin;
            const openUp = spaceBelow < 260 && spaceAbove > spaceBelow;
            const maxHeight = Math.max(160, Math.min(380, (openUp ? spaceAbove : spaceBelow) - 4));
            panel.style.maxHeight = maxHeight + "px";

            if (openUp) {
                panel.style.top = "";
                panel.style.bottom = (window.innerHeight - rect.top + 4) + "px";
            } else {
                panel.style.bottom = "";
                panel.style.top = (rect.bottom + 4) + "px";
            }
        }

        function open() {
            if (select.disabled) return;
            if (openPicker && openPicker !== api) openPicker.close(false);
            openPicker = api;
            refresh();
            search.value = "";
            filter();
            panel.classList.remove("d-none");
            trigger.setAttribute("aria-expanded", "true");
            trigger.classList.add("is-open");
            position();
            search.focus({ preventScroll: true });
            const active = items[activeIndex];
            if (active) active.el.scrollIntoView({ block: "nearest" });
        }

        function close(returnFocus) {
            if (openPicker === api) openPicker = null;
            panel.classList.add("d-none");
            trigger.setAttribute("aria-expanded", "false");
            trigger.classList.remove("is-open");
            if (returnFocus) trigger.focus({ preventScroll: true });
        }

        function choose(item) {
            if (!item) return;
            const changed = select.value !== item.value;
            select.value = item.value;
            close(true);
            refresh();
            if (changed) {
                select.dispatchEvent(new Event("change", { bubbles: true }));
            }
        }

        function move(step) {
            const visible = visibleItems();
            if (!visible.length) return;
            const current = visible.indexOf(items[activeIndex]);
            const next = current === -1
                ? (step > 0 ? 0 : visible.length - 1)
                : Math.min(Math.max(current + step, 0), visible.length - 1);
            setActive(visible[next]);
        }

        trigger.addEventListener("click", function () {
            panel.classList.contains("d-none") ? open() : close(true);
        });

        trigger.addEventListener("keydown", function (e) {
            if (e.key === "ArrowDown" || e.key === "ArrowUp") {
                e.preventDefault();
                open();
            } else if (e.key.length === 1 && !e.ctrlKey && !e.metaKey && !e.altKey && e.key !== " ") {
                // Düğme odaktayken yazmaya başlamak listeyi açar ve aramaya geçer.
                open();
                search.value = e.key;
                filter();
                e.preventDefault();
            }
        });

        search.addEventListener("input", filter);
        search.addEventListener("keydown", function (e) {
            switch (e.key) {
                case "ArrowDown": e.preventDefault(); move(1); break;
                case "ArrowUp": e.preventDefault(); move(-1); break;
                case "PageDown": e.preventDefault(); move(8); break;
                case "PageUp": e.preventDefault(); move(-8); break;
                case "Enter": e.preventDefault(); choose(items[activeIndex]); break;
                case "Escape": e.preventDefault(); e.stopPropagation(); close(true); break;
                case "Tab": close(false); break;
            }
        });

        list.addEventListener("mousedown", function (e) {
            e.preventDefault(); // Arama kutusu odağını kaybetmesin.
        });
        list.addEventListener("click", function (e) {
            const el = e.target.closest(".model-picker-option");
            if (!el) return;
            choose(items.find(function (item) { return item.el === el; }));
        });
        list.addEventListener("mousemove", function (e) {
            const el = e.target.closest(".model-picker-option");
            if (el && !el.classList.contains("is-active")) {
                setActive(items.find(function (item) { return item.el === el; }));
            }
        });

        select.addEventListener("change", refresh);
        // "Rastgele" modda comparison.js select'i devre dışı bırakır; düğme de buna uysun.
        new MutationObserver(refresh).observe(select, { attributes: true, attributeFilter: ["disabled"] });

        const api = { trigger: trigger, panel: panel, close: close, position: position, refresh: refresh };
        refresh();
        return api;
    }

    document.addEventListener("mousedown", function (e) {
        if (!openPicker) return;
        if (openPicker.panel.contains(e.target) || openPicker.trigger.contains(e.target)) return;
        openPicker.close(false);
    });

    window.addEventListener("resize", function () { if (openPicker) openPicker.position(); });
    document.addEventListener("scroll", function (e) {
        if (!openPicker || openPicker.panel.contains(e.target)) return;
        openPicker.position();
    }, true);

    const pickers = [];
    document.querySelectorAll("select[data-model-picker]").forEach(function (select) {
        pickers.push(createPicker(select));
    });

    // Tarayıcı geri gelindiğinde form değerlerini geri yükleyebilir: düğmedeki yazıyı eşitle.
    window.addEventListener("pageshow", function () {
        pickers.forEach(function (p) { p.refresh(); });
    });
})();
