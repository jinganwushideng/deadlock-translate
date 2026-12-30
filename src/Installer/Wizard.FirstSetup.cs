using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeadlockTranslate.Setup;

public sealed partial class Wizard
{
    private const int FirstSetupPage = 5;
    private enum GuidePage { Loading, Languages, Sending, Service, Review, Saved }
    private enum GuideOperation { None, Load, Save, Refresh, Trial, OpenTour }
    private GuidePage guidePage;
    private GuideOperation guideOperation;
    private FirstSetupSession? firstSetupSession;
    private IFirstSetupClient? firstSetupClient;
    private FirstSetupProfile? firstSetupProfile;
    private FirstSetupDraft? firstSetupDraft;
    private CancellationTokenSource? firstSetupTrial;
    private bool firstSetupIncluded, firstSetupConflict, firstSetupTourUnavailable;
    private string firstSetupStatus = "";
    private bool firstSetupStatusError;
    private readonly ActionButton firstSetupSkip = new(ButtonKind.Quiet) { Name = "skipFirstSetup", Text = "跳过设置", Visible = false, WizardStyle = true };
    private Label? firstSetupStatusLabel;
    private Button? firstSetupAlternate, firstSetupTrialCancel;
    private Func<IFirstSetupClient>? firstSetupPreviewFactory;

    internal static bool ShouldOfferFirstSetup(JsonElement outcome) =>
        Str(outcome, "mode") == "install" && Flag(outcome, "coreDone") && Flag(outcome, "firstSetup");

    private bool GuideActive => !IsDisposed && !Disposing && !closeAfterWork && step == FirstSetupPage;
    private bool CanEditGuide => GuideActive && !busy && guideOperation == GuideOperation.None;

    private async Task LoadFirstSetup()
    {
        if (!CanEditGuide || guidePage != GuidePage.Loading) return;
        SetGuideOperation(GuideOperation.Load, "正在连接同频并读取设置…");
        FirstSetupSession? attempt = null;
        try
        {
            attempt = new FirstSetupSession();
            firstSetupSession = attempt;
            var client = preview ? (firstSetupPreviewFactory?.Invoke() ?? new FirstSetupPreviewClient()) :
                await FirstSetupClient.ConnectAsync(state, attempt.Id, attempt.Token);
            if (!IsCurrentGuide(attempt))
            {
                client.Dispose();
                return;
            }
            firstSetupClient = client;
            var config = client.GetConfigAsync(attempt.Token);
            var languages = client.GetLanguagesAsync(attempt.Token);
            await Task.WhenAll(config, languages);
            if (!IsCurrentGuide(attempt)) return;
            var profile = FirstSetupProfile.Read(await config);
            firstSetupDraft = new FirstSetupDraft(profile, await languages);
            firstSetupProfile = profile;
            ShowGuidePage(GuidePage.Languages);
        }
        catch (OperationCanceledException) when (!IsCurrentGuide(attempt)) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception
            or JsonException or InvalidOperationException or OperationCanceledException)
        {
            if (attempt is not null && !IsCurrentGuide(attempt)) return;
            ReleaseGuideConnection();
            audit.Record("first-setup-load-failed", new { type = error.GetType().Name });
            SetGuideStatus(error is IOException ? error.Message : "无法读取本机翻译设置。可以重试，或跳过并查看安装结果。", true);
        }
        finally
        {
            if (GuideActive && guideOperation == GuideOperation.Load) SetGuideOperation(GuideOperation.None);
        }
    }

    private bool IsCurrentGuide(FirstSetupSession? session) => GuideActive && ReferenceEquals(firstSetupSession, session);

    private async Task AdvanceFirstSetup()
    {
        if (!CanEditGuide) return;
        if (guidePage == GuidePage.Loading) { await LoadFirstSetup(); return; }
        if (firstSetupDraft is not { } draft || firstSetupProfile is not { } profile) return;
        switch (guidePage)
        {
            case GuidePage.Languages:
                if (CheckGuideInput(draft.LanguageProblem())) ShowGuidePage(GuidePage.Sending);
                break;
            case GuidePage.Sending:
                if (CheckGuideInput(draft.ShortcutProblem(profile))) ShowGuidePage(GuidePage.Service);
                break;
            case GuidePage.Service:
                if (CheckGuideInput(draft.ProviderProblem(profile))) ShowGuidePage(GuidePage.Review);
                break;
            case GuidePage.Review:
                if (!firstSetupConflict && CheckGuideInput(draft.LanguageProblem() ?? draft.ShortcutProblem(profile) ?? draft.ProviderProblem(profile)))
                    await SaveFirstSetup(draft, profile);
                break;
            case GuidePage.Saved:
                await OpenFirstSetupTour();
                break;
        }
    }

    private bool CheckGuideInput(string? problem)
    {
        if (problem is null) return true;
        SetGuideStatus(problem, true);
        return false;
    }

    private void BackFirstSetup()
    {
        if (!CanEditGuide || guidePage is GuidePage.Loading or GuidePage.Languages or GuidePage.Saved) return;
        ShowGuidePage(guidePage - 1);
    }

    private async Task SaveFirstSetup(FirstSetupDraft draft, FirstSetupProfile profile)
    {
        if (firstSetupClient is not { } client || firstSetupSession is not { } session) return;
        SetGuideOperation(GuideOperation.Save, "正在保存翻译设置…");
        JsonObject? settings = null;
        try
        {
            settings = draft.MakeSettings(profile);
            var saved = FirstSetupProfile.Read(await client.SaveAsync(settings, profile.Revision, session.Token));
            if (!IsCurrentGuide(session)) return;
            draft.Key = "";
            firstSetupProfile = saved;
            audit.Record("first-setup-saved", new { });
            ShowGuidePage(GuidePage.Saved);
        }
        catch (FirstSetupConflictException)
        {
            if (!IsCurrentGuide(session)) return;
            firstSetupConflict = true;
            SetGuideStatus("另一个设置窗口已更新配置。请读取最新配置，核对草稿后再保存。", true);
        }
        catch (IOException error)
        {
            if (IsCurrentGuide(session)) SetGuideStatus("保存失败，草稿已保留。 " + error.Message, true);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentGuide(session)) SetGuideStatus("未能确认保存结果。请重试。", true);
        }
        finally
        {
            settings?.Remove("llmKey");
            if (IsCurrentGuide(session)) SetGuideOperation(GuideOperation.None);
        }
    }

    private async Task RefreshFirstSetup()
    {
        if (!CanEditGuide || !firstSetupConflict || firstSetupClient is not { } client || firstSetupSession is not { } session) return;
        SetGuideOperation(GuideOperation.Refresh, "正在读取最新翻译设置…");
        try
        {
            var profile = FirstSetupProfile.Read(await client.GetConfigAsync(session.Token));
            if (!IsCurrentGuide(session)) return;
            firstSetupProfile = profile;
            firstSetupConflict = false;
            var draft = firstSetupDraft!;
            var problem = draft.ShortcutProblem(profile) ?? draft.ProviderProblem(profile);
            SetGuideStatus(problem ?? "已重新读取最新配置。请核对草稿后再保存。", problem != null);
        }
        catch (IOException)
        {
            if (IsCurrentGuide(session)) SetGuideStatus("读取失败，草稿已保留。请重试。", true);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentGuide(session)) SetGuideStatus("读取已停止，草稿已保留。", true);
        }
        finally
        {
            if (IsCurrentGuide(session)) SetGuideOperation(GuideOperation.None);
        }
    }

    private (string Text, string Direction, string Provider) GuideTrialInput()
    {
        var settings = firstSetupProfile!.Settings;
        var direction = FirstSetupProfile.Flag(settings, "outgoingEnabled") ? "outgoing" : "incoming";
        var target = FirstSetupProfile.Text(settings, direction + "TargetLanguage");
        var customCode = FirstSetupProfile.Text(settings, direction + "CustomLanguageCode");
        var chinese = target.StartsWith("zh-", StringComparison.OrdinalIgnoreCase) ||
            target == "custom" && (customCode.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ||
                FirstSetupProfile.Text(settings, direction + "CustomLanguage").Contains("中文"));
        var provider = FirstSetupProfile.Text(settings, direction == "outgoing" ? "outgoingMode" : "mode");
        return (chinese ? "Let's hold this lane first." : "我们先守住这一路。", direction, provider);
    }

    private async Task TrialFirstSetup()
    {
        if (!CanEditGuide || guidePage != GuidePage.Saved || firstSetupProfile is not { } profile ||
            firstSetupClient is not { } client || firstSetupSession is not { } session) return;
        using var trial = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        firstSetupTrial = trial;
        SetGuideOperation(GuideOperation.Trial, "正在试译示例消息…");
        try
        {
            var input = GuideTrialInput();
            var translation = await client.TestAsync(input.Provider, input.Text, input.Direction, profile.Revision, trial.Token);
            if (IsCurrentGuide(session)) SetGuideStatus("试译结果  ·  " + translation);
        }
        catch (OperationCanceledException)
        {
            if (IsCurrentGuide(session)) SetGuideStatus("已停止等待试译结果。");
        }
        catch (FirstSetupConflictException)
        {
            if (IsCurrentGuide(session)) SetGuideStatus("设置已在另一窗口更新。可在浏览器设置页用当前配置试译。", true);
        }
        catch (IOException error)
        {
            if (IsCurrentGuide(session)) SetGuideStatus("试译失败，可以重试。 " + error.Message, true);
        }
        finally
        {
            firstSetupTrial = null;
            if (IsCurrentGuide(session)) SetGuideOperation(GuideOperation.None);
        }
    }

    private async Task OpenFirstSetupTour()
    {
        if (firstSetupClient is not { } client || firstSetupSession is not { } session) return;
        SetGuideOperation(GuideOperation.OpenTour, "正在从本机打开浏览器教学…");
        try
        {
            await client.OpenTourAsync(session.Token);
        }
        catch (OperationCanceledException) when (!IsCurrentGuide(session)) { }
        catch (Exception error) when (error is IOException or OperationCanceledException)
        {
            if (!IsCurrentGuide(session)) return;
            firstSetupTourUnavailable = true;
            audit.Record("first-setup-tour-unavailable", new { type = error.GetType().Name });
        }
        if (IsCurrentGuide(session)) FinishFirstSetup(completed: true);
    }

    private void SkipFirstSetup()
    {
        if (!GuideActive || guidePage == GuidePage.Saved || guideOperation is GuideOperation.Save or GuideOperation.OpenTour) return;
        if (!suppressDialogs && MessageBox.Show(this, "跳过首次设置？当前草稿将丢弃，稍后可在浏览器后台设置中配置。",
            "同频 · 首次设置", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        FinishFirstSetup(completed: false);
    }

    private void ShowGuidePage(GuidePage page)
    {
        guidePage = page;
        firstSetupStatus = "";
        firstSetupStatusError = false;
        Draw();
        next.Focus();
    }

    private void SetGuideStatus(string message, bool error = false)
    {
        firstSetupStatus = message;
        firstSetupStatusError = error;
        if (firstSetupStatusLabel is not { IsDisposed: false } label) return;
        label.Text = message;
        label.ForeColor = error ? FirstSetupColors.Error : FirstSetupColors.Ink;
        label.Visible = message.Length != 0;
        if (label.Visible) content.ScrollControlIntoView(label);
    }

    private void SetGuideOperation(GuideOperation operation, string? message = null)
    {
        guideOperation = operation;
        if (message != null) SetGuideStatus(message);
        SetInteractive(ready && !busy && operation == GuideOperation.None);
        RefreshFirstSetupActions();
    }

    private void RefreshFirstSetupActions()
    {
        var editable = CanEditGuide;
        previous.Visible = guidePage is GuidePage.Sending or GuidePage.Service or GuidePage.Review;
        previous.Enabled = editable;
        firstSetupSkip.Visible = guidePage != GuidePage.Saved;
        firstSetupSkip.Enabled = !busy && guideOperation is not (GuideOperation.Save or GuideOperation.OpenTour);
        next.Enabled = editable && !(guidePage == GuidePage.Review && firstSetupConflict);
        next.Text = guidePage switch
        {
            GuidePage.Loading => guideOperation == GuideOperation.Load ? "正在连接…" : "重新连接",
            GuidePage.Languages => "设置按键",
            GuidePage.Sending => "选择翻译服务",
            GuidePage.Service => "检查设置",
            GuidePage.Review => "确认保存",
            _ => "继续并打开教学"
        };
        if (firstSetupAlternate is { IsDisposed: false } alternate)
        {
            if (guidePage == GuidePage.Review) alternate.Visible = firstSetupConflict;
            alternate.Enabled = editable;
        }
        if (firstSetupTrialCancel is { IsDisposed: false } cancel)
        {
            cancel.Visible = guideOperation == GuideOperation.Trial;
            cancel.Enabled = true;
        }
    }

    private void FinishFirstSetup(bool completed)
    {
        StopFirstSetup();
        audit.Record("first-setup-ended", new { completed });
        step = 4;
        Draw();
        next.Focus();
    }

    private void ReleaseGuideConnection()
    {
        var session = firstSetupSession;
        var client = firstSetupClient;
        firstSetupSession = null;
        firstSetupClient = null;
        session?.Dispose();
        client?.Dispose();
    }

    private void StopFirstSetup()
    {
        if (firstSetupDraft != null) firstSetupDraft.Key = "";
        ReleaseGuideConnection();
        firstSetupDraft = null;
        firstSetupProfile = null;
        firstSetupConflict = false;
        firstSetupStatus = "";
        firstSetupStatusError = false;
        guidePage = GuidePage.Loading;
        guideOperation = GuideOperation.None;
    }
}
