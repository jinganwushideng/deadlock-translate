(() => {
    'use strict';

    if (location.pathname !== '/' || new URLSearchParams(location.search).get('inGame') === '1') return;
    const root = document.documentElement;
    root.classList.add('dlt-browser-settings');
    if (location.hash !== '#first-setup') return;
    history.replaceState(history.state, '', location.pathname + location.search);

    const descriptions = {
        full: {
            overview: '查看游戏是否已连接、翻译了多少条消息。这里也能进入常用设置，找到反馈群、更新和作者信息。',
            incoming: '选择要翻译的聊天、目标语言和接收风格。也能开启队友语音翻译，选择本地模型或语音 API。较旧的 Windows 会自动使用兼容采集。',
            outgoing: '把你在游戏中输入的话译给队友看。可选目标语言、双语显示和长消息分条，也能设置自己语音输入的快捷键和麦克风。',
            buildText: '给游戏里的出装名称和说明加上译文。可以选择目标语言、翻译引擎，管理已经存下来的译文。',
            shortcuts: '设置在游戏里按哪个键发送译文。你也可以保存常用短语，给不同的发送语言绑定快捷键。',
            providers: '决定翻译由哪个服务处理。可以选免费通道或配置大模型 API，在这里试译一句，检查服务能否连通。',
            glossary: '统一英雄、装备和游戏术语的译名。可以选择专有名称的显示方式、添加自己的叫法，或预览词库如何匹配。',
            appearance: '调整游戏中的译文显示在哪里、怎么看。可以选原生聊天气泡或独立翻译栏，调字号、位置和透明度，也能改设置页背景。',
            performance: '翻译排队或响应慢时，可以调同时处理的请求数、等待时间和游戏扫描频率，再查看队列和脚本耗时。',
            diagnostics: '连不上游戏或翻译异常时，可以做连接自检、检查 Steam 启动项、导出诊断日志，并查看可用更新。'
        },
        lite: {
            incoming: '把游戏里的聊天译成你看得懂的语言。可以选译文语言、翻译引擎和大模型的翻译风格。译文会跟着游戏里的原消息显示。',
            outgoing: '把你在游戏里输入的话译给队友看。可以选目标语言和翻译引擎、录制发送快捷键，并决定是否同时发送原文。',
            glossary: '让翻译认得英雄、装备和队友常用的简称。可以添加自己的叫法和译名，也能导入或导出词库。',
            author: '查看作者主页、项目地址和反馈群，也能检查精简版更新。翻译或连接异常时，可以在这里导出诊断日志。'
        }
    };

    const categorySelector = 'button[data-page], button[data-lite-page]';
    const desktop = matchMedia('(min-width: 801px)');
    const reduced = matchMedia('(prefers-reduced-motion: reduce)');
    let dispose = () => { delete window.DltFirstSetup; };
    window.addEventListener('pagehide', () => dispose(), {once: true});

    window.DltFirstSetup = (edition, navigate) => {
        delete window.DltFirstSetup;
        const nav = document.querySelector('.shell > aside > nav');
        const content = document.getElementById('contentScroll');
        if (!nav || !content) return;
        const steps = Array.from(nav.querySelectorAll(categorySelector))
            .filter(button => button.getClientRects().length && getComputedStyle(button).visibility === 'visible')
            .map(button => {
                const page = button.dataset.page ?? button.dataset.litePage;
                return {page, button, title: button.textContent.trim(), detail: descriptions[edition][page]};
            });
        if (!steps.length || steps.some(step => !step.detail)) return;

        const layer = document.createElement('div');
        layer.className = 'dlt-tour';
        const marker = document.createElement('div');
        marker.className = 'dlt-tour-marker';
        marker.setAttribute('aria-hidden', 'true');
        marker.hidden = true;
        const leader = marker.cloneNode(false);
        leader.className = 'dlt-tour-leader';
        const panel = document.createElement('section');
        panel.className = 'dlt-tour-card';
        panel.setAttribute('aria-label', '新手引导');
        panel.tabIndex = -1;
        panel.innerHTML = `
            <div class="dlt-tour-top">
                <span class="dlt-tour-kicker">新手引导</span>
                <span class="dlt-tour-count" aria-hidden="true"></span>
                <button type="button" class="dlt-tour-close" aria-label="关闭引导">×</button>
            </div>
            <div class="dlt-tour-progress" aria-hidden="true"></div>
            <div class="dlt-tour-message" aria-live="polite" aria-atomic="true">
                <span class="dlt-tour-sr dlt-tour-step-label"></span>
                <h2 id="dlt-tour-title"></h2>
                <p class="dlt-tour-detail"></p>
            </div>
            <div class="dlt-tour-actions">
                <button type="button" class="dlt-tour-skip">跳过</button>
                <button type="button" class="dlt-tour-back">上一步</button>
                <button type="button" class="dlt-tour-next">下一步</button>
            </div>`;
        layer.append(leader, marker, panel);
        const find = selector => panel.querySelector(selector);
        const back = find('.dlt-tour-back');
        const next = find('.dlt-tour-next');
        const message = find('.dlt-tour-message');
        const count = find('.dlt-tour-count');
        const heading = find('#dlt-tour-title');
        const detail = find('.dlt-tour-detail');
        const stepLabel = find('.dlt-tour-step-label');
        const progress = find('.dlt-tour-progress');
        const total = steps.length;
        for (const step of steps) progress.append(document.createElement('span'));

        let index = -1;
        let transition;
        let markerTransition;
        let closed = false;

        function placeCard(left, anchorY) {
            const gap = 13;
            const height = panel.offsetHeight;
            const width = panel.offsetWidth;
            const lower = Math.max(gap, innerHeight - height - gap);
            const x = Math.min(innerWidth - width - gap, left + 18);
            let y = Math.min(lower, Math.max(gap, anchorY - 30));
            const focus = document.activeElement;
            if (content.contains(focus)) {
                const field = focus.getBoundingClientRect();
                if (field.right > x && field.left < x + width && field.top < y + height && field.bottom > y) {
                    const candidates = [field.top - height - gap, field.bottom + gap].filter(top => top >= gap && top <= lower);
                    candidates.sort((first, second) => Math.abs(first - y) - Math.abs(second - y));
                    y = candidates[0] ?? y;
                }
            }
            layer.style.setProperty('--dlt-tour-card-top', y + 'px');
            layer.style.setProperty('--dlt-tour-card-left', x + 'px');
            const endY = Math.max(y + 12, Math.min(y + height - 12, anchorY));
            const dx = x - left;
            const dy = endY - anchorY;
            leader.style.left = left + 'px';
            leader.style.top = anchorY + 'px';
            leader.style.width = Math.hypot(dx, dy) + 'px';
            leader.style.transform = `rotate(${Math.atan2(dy, dx)}rad)`;
        }

        function placeMarker() {
            const navBounds = nav.getBoundingClientRect();
            const button = steps[index].button.getBoundingClientRect();
            const left = Math.max(navBounds.left, button.left - 2);
            const top = Math.max(navBounds.top, button.top - 2);
            const right = Math.min(navBounds.left + nav.clientWidth, button.right + 2);
            const bottom = Math.min(navBounds.top + nav.clientHeight, button.bottom + 2);
            layer.style.setProperty('--dlt-tour-nav-bottom', navBounds.bottom + 'px');
            marker.hidden = right - left < 12 || bottom - top < 12;
            leader.hidden = marker.hidden || !desktop.matches;
            if (desktop.matches) {
                const anchorY = Math.max(navBounds.top, Math.min(navBounds.bottom, (button.top + button.bottom) / 2));
                placeCard(right, anchorY);
            }
            if (marker.hidden) return;
            marker.style.transform = `translate(${left}px, ${top}px)`;
            marker.style.width = right - left + 'px';
            marker.style.height = bottom - top + 'px';
        }

        function reveal(animate = false) {
            const button = steps[index].button.getBoundingClientRect();
            const frame = nav.getBoundingClientRect();
            const scrollBy = (start, end, frameStart, frameEnd) => {
                if (start < frameStart) return start - frameStart;
                if (end > frameEnd) return end - frameEnd;
                return 0;
            };
            const left = scrollBy(button.left, button.right, frame.left + 2, frame.left + nav.clientWidth - 2);
            const top = scrollBy(button.top, button.bottom, frame.top + 2, frame.top + nav.clientHeight - 2);
            if (left || top) nav.scrollBy({left, top, behavior: animate && !reduced.matches ? 'smooth' : 'instant'});
        }

        function show(stepIndex, animate, changePage) {
            const step = steps[stepIndex];
            if (!step || index === stepIndex) return;
            steps[index]?.button.removeAttribute('data-dlt-tour-target');
            index = stepIndex;
            if (changePage) navigate(step.page);
            step.button.setAttribute('data-dlt-tour-target', '');
            heading.textContent = step.title;
            detail.textContent = step.detail;
            stepLabel.textContent = `第 ${index + 1} 步，共 ${total} 步。`;
            count.textContent = `${index + 1} / ${total}`;
            Array.from(progress.children).forEach((mark, order) => {
                mark.classList.toggle('is-reached', order <= index);
            });
            const backHadFocus = back === document.activeElement;
            back.disabled = index === 0;
            if (backHadFocus && back.disabled) next.focus({preventScroll: true});
            next.textContent = index === total - 1 ? '完成' : '下一步';
            reveal(animate);
            placeMarker();
            transition?.cancel();
            markerTransition?.cancel();
            if (animate && !reduced.matches) {
                transition = message.animate([
                    {opacity: .45, transform: 'translateY(4px)'},
                    {opacity: 1, transform: 'translateY(0)'}
                ], {duration: 200, easing: 'ease-out'});
                markerTransition = marker.animate([{opacity: .35}, {opacity: 1}], {duration: 200, easing: 'ease-out'});
            }
        }

        const selection = new MutationObserver(() => {
            const selected = steps.findIndex(step => step.button.classList.contains('active'));
            if (selected >= 0) show(selected, true, false);
        });
        function updateLayout() {
            reveal();
            placeMarker();
        }
        const layout = new ResizeObserver(entries => {
            if (entries.some(entry => entry.target === nav)) updateLayout();
            else placeMarker();
        });

        function onKey(event) {
            const editor = event.target instanceof Element && event.target.closest('input, textarea, select, [contenteditable]');
            if (event.key === 'Escape' && !event.defaultPrevented && !event.isComposing && !editor) close();
        }

        function close(restoreFocus = true) {
            if (closed) return;
            closed = true;
            const button = steps[index].button;
            const returnFocus = restoreFocus && panel.contains(document.activeElement);
            transition?.cancel();
            markerTransition?.cancel();
            selection.disconnect();
            layout.disconnect();
            button.removeAttribute('data-dlt-tour-target');
            root.classList.remove('dlt-tour-active');
            document.removeEventListener('keydown', onKey);
            document.removeEventListener('focusin', placeMarker);
            nav.removeEventListener('scroll', placeMarker);
            content.removeEventListener('scroll', placeMarker);
            window.removeEventListener('resize', updateLayout);
            layer.remove();
            if (returnFocus) button.focus({preventScroll: true});
        }

        find('.dlt-tour-close').addEventListener('click', () => close());
        find('.dlt-tour-skip').addEventListener('click', () => close());
        back.addEventListener('click', () => show(index - 1, true, true));
        next.addEventListener('click', () => index === total - 1 ? close() : show(index + 1, true, true));
        dispose = () => close(false);
        document.body.append(layer);
        root.classList.add('dlt-tour-active');
        show(0, false, true);
        requestAnimationFrame(() => layer.setAttribute('data-positioned', ''));
        for (const step of steps) selection.observe(step.button, {attributes: true, attributeFilter: ['class']});
        layout.observe(nav);
        layout.observe(panel);
        nav.addEventListener('scroll', placeMarker, {passive: true});
        content.addEventListener('scroll', placeMarker, {passive: true});
        window.addEventListener('resize', updateLayout);
        document.addEventListener('keydown', onKey);
        document.addEventListener('focusin', placeMarker);
        panel.focus({preventScroll: true});
    };
})();
