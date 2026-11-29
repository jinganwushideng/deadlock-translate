type QueuedUpdateView = {
    queue?: {state: string; version?: string; error?: string};
    downloaded?: number;
    size?: number;
};

function queuedUpdateActive(view: QueuedUpdateView): boolean {
    return !!view.queue && ['checking', 'downloading', 'waiting'].includes(view.queue.state);
}

function queuedUpdateText(view: QueuedUpdateView): string {
    switch (view.queue?.state) {
        case 'checking': return '正在检查 GitHub 正式版…';
        case 'downloading': return '正在下载并校验 · ' +
            ((view.downloaded || 0) / 1048576).toFixed(1) + ' / ' + ((view.size || 0) / 1048576).toFixed(1) + ' MB';
        case 'waiting': return '安装包已校验，正常退出游戏后自动安装。';
        case 'launched': return '已启动更新安装器。';
        case 'cancelled': return '已取消自动更新。';
        case 'current': return 'GitHub 暂无可用的新版本。';
        case 'failed': return view.queue.error || '自动更新未完成，可以重试。';
        default: return '';
    }
}
