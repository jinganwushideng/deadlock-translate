type QueuedUpdateView = {
    queue?: {state: string; version?: string; error?: string};
    download?: string;
    downloadSource?: string;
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
    if (view.download === 'ready') return '安装包已下载并通过校验。';
    if (view.download === 'checking') return '正在检查更新并选择下载源…';
    if (view.download !== 'downloading') return '';
    const source = updateSourceText(view.downloadSource);
    if (!source && !view.downloaded) return '正在比较 GitHub 和 CNB 的下载速度…';
    const downloaded = ((view.downloaded || 0) / 1048576).toFixed(1);
    const total = view.size ? ' / ' + (view.size / 1048576).toFixed(1) : '';
    return `正在下载并校验${source ? ' · ' + source : ''} · ${downloaded}${total} MB`;
}

function queuedUpdateActive(view: QueuedUpdateView): boolean {
    return !!view.queue && ['checking', 'downloading', 'waiting'].includes(view.queue.state);
}

function queuedUpdateText(view: QueuedUpdateView): string {
    switch (view.queue?.state) {
        case 'checking': return '正在检查 GitHub 和 CNB 的更新…';
        case 'downloading': return updateDownloadText(view) || '正在准备下载安装包…';
        case 'waiting': return '安装包已校验，正常退出游戏后自动安装。';
        case 'launched': return '已启动更新安装器。';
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
