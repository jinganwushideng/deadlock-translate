type QueuedUpdateView = {
    queue?: {state: string; version?: string; error?: string};
    download?: string;
    downloadSource?: string;
    downloadKind?: 'delta' | 'full' | 'fallback' | 'cached';
    transferSize?: number;
    downloaded?: number;
    size?: number;
};

function updateSourceText(source?: string): string {
    if (source === 'github') return 'GitHub';
    if (source === 'cnb') return 'CNB';
    if (source === 'both') return 'GitHub / CNB';
    return '';
}

function updateDownloadActive(view: QueuedUpdateView): boolean {
    return view.download === 'checking' || view.download === 'downloading';
}

function updateDownloadText(view: QueuedUpdateView): string {
    if (view.download === 'ready') {
        if (view.downloadKind === 'delta') return '已用增补包还原并校验完整安装器。';
        if (view.downloadKind === 'cached') return '已校验本地安装包。';
        return '安装包已下载并通过校验。';
    }
    if (view.download === 'checking') return '正在检查更新并选择下载源…';
    if (view.download !== 'downloading') return '';
    const source = updateSourceText(view.downloadSource);
    if (view.downloadKind === 'delta' && !source) return '正在核对本地安装器和增补包…';
    if (!source && !view.downloaded) return '正在比较 GitHub 和 CNB 的下载速度…';
    const downloaded = ((view.downloaded || 0) / 1048576).toFixed(1);
    const size = view.transferSize || view.size;
    const total = size ? ' / ' + (size / 1048576).toFixed(1) : '';
    const action = view.downloadKind === 'delta' ? '正在下载增补包并还原安装器' :
        view.downloadKind === 'fallback' ? '已切换到完整安装包' : '正在下载并校验';
    return `${action}${source ? ' · ' + source : ''} · ${downloaded}${total} MB`;
}

function queuedUpdateActive(view: QueuedUpdateView): boolean {
    return !!view.queue && ['checking', 'downloading', 'waiting'].includes(view.queue.state);
}

function queuedUpdateText(view: QueuedUpdateView): string {
    switch (view.queue?.state) {
        case 'checking': return '正在检查 GitHub 和 CNB 的更新…';
        case 'downloading': return updateDownloadText(view) || '正在准备下载安装包…';
        case 'waiting': return '安装包已校验，正常退出游戏后自动安装。';
        case 'launched': return '正在后台安装更新。';
        case 'cancelled': return '已取消自动更新。';
        case 'current': return '当前已是在线渠道的最新版本。';
        case 'failed': return view.queue.error || '自动更新未完成，可以重试。';
        default: return '';
    }
}

function updateProgressText(view: QueuedUpdateView, inGame: boolean): string {
    const queued = queuedUpdateText(view);
    if (queued && (inGame || queuedUpdateActive(view))) return queued;
    return updateDownloadText(view) || queued;
}
