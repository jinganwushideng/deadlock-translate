using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace DeadlockTranslate;

internal sealed record ExitUpdateChoice(bool Update, bool DisableReminder);

internal interface IExitUpdateDialog
{
    Task<ExitUpdateChoice> Ask(UpdateStatus status, bool manualOnly, Func<bool> gameRunning, CancellationToken ct);
    Task ShowProgress(Task handoff, Action cancel, CancellationToken ct);
    Task ShowFailure(string error, string quark, string baidu, CancellationToken ct);
    Task OpenManual(string page, string alternate, CancellationToken ct);
}

internal static class ExitUpdatePrompt
{
    public static async Task Run(ReleaseUpdates updates, string dataRoot, CancellationToken ct, IExitUpdateDialog? dialog = null,
        Func<bool>? online = null, Func<bool>? gameRunning = null, Action<ProcessStartInfo>? launch = null, bool manualOnly = false)
    {
        if (dialog == null && (!OperatingSystem.IsWindows() || !Environment.UserInteractive)) return;
        if (!(online ?? NetworkInterface.GetIsNetworkAvailable)()) return;
        dialog ??= new WindowsDialog();
        gameRunning ??= ReleaseUpdates.GameRunning;
        try {
            if (gameRunning()) return;
            using var held = updates.TryEnterExitPrompt();
            if (held == null) return;
            var status = await updates.CheckForExitUpdate(ct);
            if (status?.Version == null || gameRunning()) return;
            var choice = await dialog.Ask(status, manualOnly, gameRunning, ct);
            ct.ThrowIfCancellationRequested();
            if (choice.DisableReminder) updates.SetExitReminder(false);
            if (!choice.Update || gameRunning()) return;
            if (manualOnly) {
                var githubFirst = status.ReleaseSource == "github";
                await dialog.OpenManual(githubFirst ? updates.GitHubDownloadPage : updates.CnbDownloadPage,
                    githubFirst ? updates.CnbDownloadPage : updates.GitHubDownloadPage, ct);
                return;
            }

            try {
                if (!updates.QueueUpdate(dataRoot, ct, gameRunning, launch, status.Version)) return;
                var handoff = updates.WaitForQueuedHandoff();
                await dialog.ShowProgress(handoff, updates.CancelDownload, ct);
                await handoff;
                if (updates.Status().Queue is { State: "failed" } failure && !ct.IsCancellationRequested)
                    await dialog.ShowFailure(failure.Error ?? "更新未完成。", updates.QuarkDownloadUrl, updates.BaiduDownloadUrl, ct);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                if (!ct.IsCancellationRequested)
                    await dialog.ShowFailure(e.Message, updates.QuarkDownloadUrl, updates.BaiduDownloadUrl, ct);
            }
        } catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException or EntryPointNotFoundException) { }
    }

    internal static bool OpenManualPage(string url, bool unelevated)
    {
        if (!OperatingSystem.IsWindows() || !ReleaseUpdates.IsPublicUpdatePage(url)) return false;
        try {
            if (unelevated) {
                var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                if (windows.Length == 0) return false;
                var start = new ProcessStartInfo(Path.Combine(windows, "explorer.exe")) { WorkingDirectory = windows };
                start.ArgumentList.Add(url);
                Setup.FirstSetupDesktopLauncher.Start(start);
            } else {
                using var process = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            return true;
        } catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ExternalException) {
            return false;
        }
    }

    private sealed class WindowsDialog : IExitUpdateDialog
    {
        private const int Cancel = 2;
        private const int Update = 100;
        private const int Quark = 101;
        private const int Baidu = 102;
        private const uint AllowCancel = 0x8;
        private const uint Marquee = 0x400;
        private const uint Timer = 0x800;
        private const uint CancelButton = 0x8;
        private const uint Created = 0;
        private const uint TimerTick = 4;
        private const uint ClickButton = 0x400 + 102;
        private const uint AnimateProgress = 0x400 + 107;

        public Task<ExitUpdateChoice> Ask(UpdateStatus status, bool manualOnly, Func<bool> gameRunning, CancellationToken ct) => Task.Run(() => {
            var action = manualOnly ? "请在普通权限的浏览器中打开官方发布页，手动下载并运行安装器。" :
                "更新会自动下载安装包，并在校验通过后打开安装器。";
            var result = Show($"同频翻译 {status.Version} 可更新", $"当前版本 {status.CurrentVersion}。{action}",
                "不再提醒", [(Update, manualOnly ? "打开发布页" : "更新"), (Cancel, "稍后")], ct,
                closeAfter: TimeSpan.FromSeconds(45), shouldClose: gameRunning);
            return new ExitUpdateChoice(result.Button == Update, result.Checked && !result.ClosedAutomatically);
        }, ct);

        public Task ShowProgress(Task handoff, Action cancel, CancellationToken ct) => Task.Run(() => {
            if (handoff.IsCompleted) return;
            try {
                var result = Show("正在下载更新", "正在比较下载源，并校验安装包。", null, [], ct, handoff);
                if (result.Button == Cancel && !result.ClosedAutomatically && !handoff.IsCompleted) cancel();
            } catch (ExternalException) {
                // The download can still be cancelled from the settings page.
            }
        }, ct);

        public Task ShowFailure(string error, string quark, string baidu, CancellationToken ct) => Task.Run(() => {
            var result = Show("更新未完成", error + "\n可以打开本版本的网盘手动下载安装包。", null,
                [(Quark, "打开夸克网盘"), (Baidu, "打开百度网盘")], ct, closeAfter: TimeSpan.FromSeconds(45));
            var url = result.Button == Quark ? quark : result.Button == Baidu ? baidu : null;
            if (url != null && !ct.IsCancellationRequested && !OpenManualPage(url, false))
                ShowAddresses(quark, baidu, ct);
        }, ct);

        public Task OpenManual(string page, string alternate, CancellationToken ct) => Task.Run(() => {
            ct.ThrowIfCancellationRequested();
            if (!OpenManualPage(page, true)) ShowAddresses(page, alternate, ct);
        }, ct);

        private static void ShowAddresses(string page, string alternate, CancellationToken ct) =>
            Show("请手动打开下载地址", $"按 Ctrl+C 复制此窗口内容，在普通权限的浏览器打开下载地址。\n\n{page}\n{alternate}",
                null, [], ct, closeAfter: TimeSpan.FromSeconds(45));

        private static (int Button, bool Checked, bool ClosedAutomatically) Show(string heading, string text, string? verification,
            (int Id, string Text)[] buttons, CancellationToken ct, Task? until = null, TimeSpan? closeAfter = null,
            Func<bool>? shouldClose = null)
        {
            ct.ThrowIfCancellationRequested();
            var closedAutomatically = false;
            DialogCallback callback = (window, notification, elapsed, _, _) => {
                if (notification == Created && until != null) PostMessage(window, AnimateProgress, 1, 35);
                if (notification == TimerTick && (ct.IsCancellationRequested || until?.IsCompleted == true ||
                    closeAfter is { } limit && (ulong)elapsed >= limit.TotalMilliseconds || GameRestarted(shouldClose))) {
                    closedAutomatically = true;
                    PostMessage(window, ClickButton, Cancel, 0);
                }
                return 0;
            };
            var buttonBytes = Marshal.SizeOf<DialogButton>();
            var nativeButtons = buttons.Length == 0 ? 0 : Marshal.AllocHGlobal(buttonBytes * buttons.Length);
            var buttonText = new nint[buttons.Length];
            try {
                for (var index = 0; index < buttons.Length; index++) {
                    buttonText[index] = Marshal.StringToHGlobalUni(buttons[index].Text);
                    Marshal.StructureToPtr(new DialogButton { Id = buttons[index].Id, Text = buttonText[index] }, nativeButtons + index * buttonBytes, false);
                }
                var config = new DialogConfig {
                    Size = Marshal.SizeOf<DialogConfig>(), Flags = AllowCancel | Timer | (until != null ? Marquee : 0),
                    CommonButtons = buttons.Any(button => button.Id == Cancel) ? 0 : CancelButton,
                    Title = "同频翻译", Heading = heading, Content = text, ButtonCount = buttons.Length,
                    Buttons = nativeButtons, DefaultButton = Cancel, Verification = verification,
                    Callback = Marshal.GetFunctionPointerForDelegate(callback)
                };
                var result = TaskDialogIndirect(ref config, out var button, out _, out var selected);
                GC.KeepAlive(callback);
                Marshal.ThrowExceptionForHR(result);
                return (button, selected != 0, closedAutomatically);
            } finally {
                foreach (var value in buttonText) Marshal.FreeHGlobal(value);
                Marshal.FreeHGlobal(nativeButtons);
            }
        }

        private static bool GameRestarted(Func<bool>? gameRunning)
        {
            try { return gameRunning?.Invoke() == true; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException or InvalidOperationException) {
                return true;
            }
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct DialogButton { public int Id; public nint Text; }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        private struct DialogConfig
        {
            public int Size;
            public nint Parent, Instance;
            public uint Flags, CommonButtons;
            [MarshalAs(UnmanagedType.LPWStr)] public string Title;
            public nint Icon;
            [MarshalAs(UnmanagedType.LPWStr)] public string Heading;
            [MarshalAs(UnmanagedType.LPWStr)] public string Content;
            public int ButtonCount;
            public nint Buttons;
            public int DefaultButton, RadioButtonCount;
            public nint RadioButtons;
            public int DefaultRadioButton;
            [MarshalAs(UnmanagedType.LPWStr)] public string? Verification;
            public nint ExpandedInformation, ExpandedControlText, CollapsedControlText, FooterIcon, Footer, Callback, CallbackData;
            public uint Width;
        }

        [UnmanagedFunctionPointer(CallingConvention.Winapi)]
        private delegate int DialogCallback(nint window, uint notification, nuint wParam, nint lParam, nint data);

        [DllImport("comctl32.dll", ExactSpelling = true)]
        private static extern int TaskDialogIndirect(ref DialogConfig config, out int button, out int radioButton, out int checkedVerification);

        [DllImport("user32.dll", EntryPoint = "PostMessageW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
    }
}
