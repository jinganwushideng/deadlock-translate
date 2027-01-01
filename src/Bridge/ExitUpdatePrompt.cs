using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace DeadlockTranslate;

internal sealed record ExitUpdateChoice(bool Update, bool DisableReminder);

internal interface IExitUpdateDialog
{
    Task<ExitUpdateChoice> Ask(UpdateStatus status, Func<bool> gameRunning, CancellationToken ct);
    Task<bool> ShowFailure(string error, bool recoveryOpened, Func<bool> gameRunning, CancellationToken ct);
}

internal static class ExitUpdatePrompt
{
    public static async Task Run(ReleaseUpdates updates, string dataRoot, CancellationToken ct, IExitUpdateDialog? dialog = null,
        Func<bool>? online = null, Func<bool>? gameRunning = null, Action<ProcessStartInfo>? launch = null,
        Action<ProcessStartInfo>? recoveryLaunch = null)
    {
        if (dialog == null && (!OperatingSystem.IsWindows() || !Environment.UserInteractive)) return;
        dialog ??= new WindowsDialog();
        gameRunning ??= ReleaseUpdates.GameRunning;
        try {
            ct.ThrowIfCancellationRequested();
            if (gameRunning()) return;
            using var held = updates.TryEnterExitPrompt();
            if (held == null) return;

            // An in-game request can have failed hours before exit. Never show its
            // failure over a match or replace it with another update question.
            var pending = updates.QueuedStatus;
            string? version = pending?.Version;
            string? error = null;
            if (pending != null) {
                if (pending.State != "failed") return;
                error = pending.Error ?? "自动更新未完成。";
            } else {
                if (!(online ?? NetworkInterface.GetIsNetworkAvailable)()) return;
                var status = await updates.CheckForExitUpdate(ct);
                if (status?.Version == null || gameRunning()) return;
                var choice = await dialog.Ask(status, gameRunning, ct);
                ct.ThrowIfCancellationRequested();
                if (choice.DisableReminder) updates.SetExitReminder(false);
                if (!choice.Update || gameRunning()) return;
                version = status.Version;
            }

            // Consent is tied to this version. A successful update does not show a
            // progress window, a browser, a setup wizard or a completion prompt.
            while (!ct.IsCancellationRequested && !gameRunning()) {
                if (error != null) {
                    var opened = await updates.TryOpenRecoveryInstaller(gameRunning,
                        recoveryLaunch ?? Setup.FirstSetupDesktopLauncher.Start, ct);
                    if (gameRunning() || ct.IsCancellationRequested) return;
                    var retry = await dialog.ShowFailure(error, opened, gameRunning, ct);
                    if (opened || !retry || gameRunning() || ct.IsCancellationRequested) return;
                }
                try {
                    if (!updates.QueueUpdate(dataRoot, ct, ReleaseUpdates.StableGameCheck(gameRunning), launch, version)) return;
                    await updates.WaitForQueuedHandoff();
                    if (updates.QueuedStatus is not { State: "failed" } failure) return;
                    version ??= failure.Version;
                    error = failure.Error ?? "自动更新未完成。";
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                    error = e.Message;
                }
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
        private const uint AllowCancel = 0x8;
        private const uint Timer = 0x800;
        private const uint TimerTick = 4;
        private const uint ClickButton = 0x400 + 102;

        public Task<ExitUpdateChoice> Ask(UpdateStatus status, Func<bool> gameRunning, CancellationToken ct) => Task.Run(() => {
            var result = Show($"同频翻译 {status.Version} 可更新",
                $"当前版本 {status.CurrentVersion}。确认后将在后台自动下载、校验并安装。优先使用增补包，必要时改用完整包。\n\n成功后自动退出，更新失败时会提示你处理。",
                "不再提醒", [(Update, "更新"), (Cancel, "稍后")], ct, gameRunning);
            return new ExitUpdateChoice(result.Button == Update && !result.ClosedAutomatically,
                result.Checked && !result.ClosedAutomatically);
        }, ct);

        public Task<bool> ShowFailure(string error, bool recoveryOpened, Func<bool> gameRunning, CancellationToken ct) => Task.Run(() => {
            var action = recoveryOpened ? "已打开当前版本的安装器，请在「检查更新」中重试或选择下载渠道。" :
                "未能打开可验证的本地安装器。可以重试，或稍后在同频设置中检查更新。";
            var result = Show("自动更新未完成", error + "\n\n" + action, null,
                recoveryOpened ? [(Cancel, "知道了")] : [(Update, "重试更新"), (Cancel, "稍后")], ct, gameRunning);
            return !recoveryOpened && !result.ClosedAutomatically && result.Button == Update;
        }, ct);

        private static (int Button, bool Checked, bool ClosedAutomatically) Show(string heading, string text, string? verification,
            (int Id, string Text)[] buttons, CancellationToken ct, Func<bool> shouldClose)
        {
            ct.ThrowIfCancellationRequested();
            if (GameRestarted(shouldClose)) return (Cancel, false, true);
            var closedAutomatically = false;
            DialogCallback callback = (window, notification, elapsed, _, _) => {
                if (notification == TimerTick && (ct.IsCancellationRequested ||
                    (ulong)elapsed >= 45_000 || GameRestarted(shouldClose))) {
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
                    Size = Marshal.SizeOf<DialogConfig>(), Flags = AllowCancel | Timer,
                    CommonButtons = 0,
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
