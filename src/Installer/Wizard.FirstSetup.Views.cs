using System.ComponentModel;
using System.Diagnostics;

namespace DeadlockTranslate.Setup;

public sealed partial class Wizard
{
    private FirstSetupFlow? firstSetupView;
    private int GuidePx(int value) => LogicalToDeviceUnits(value);

    private void DrawFirstSetup()
    {
        firstSetupView = new FirstSetupFlow(FirstSetupColors.Shell, Padding.Empty);
        firstSetupView.Controls.Add(new FirstSetupProgress((int)guidePage - 1, GuidePx(33))
        {
            Font = Font, Name = "firstSetupProgress"
        });
        column!.Controls.Add(firstSetupView);
        var page = GuideSurface(FirstSetupColors.Card, GuidePx(14));
        firstSetupView.Controls.Add(page);
        firstSetupAlternate = null;
        firstSetupTrialCancel = null;
        switch (guidePage)
        {
            case GuidePage.Loading:
                GuideHeading(page, "准备聊天翻译", "读取本机的语言、翻译服务和发送方式。");
                break;
            case GuidePage.Languages:
                DrawGuideLanguages(page, firstSetupDraft!);
                break;
            case GuidePage.Sending:
                DrawGuideSending(page, firstSetupDraft!);
                break;
            case GuidePage.Service:
                DrawGuideProvider(page, firstSetupDraft!, firstSetupProfile!);
                break;
            case GuidePage.Review:
                DrawGuideReview(page, firstSetupDraft!);
                break;
            case GuidePage.Saved:
                DrawGuideSaved(page, firstSetupProfile!);
                break;
        }
        firstSetupStatusLabel = GuideText(page, firstSetupStatus, color: firstSetupStatusError ? FirstSetupColors.Error : FirstSetupColors.Ink);
        firstSetupStatusLabel.Name = "firstSetupStatus";
        firstSetupStatusLabel.Visible = firstSetupStatus.Length != 0;
        if (guidePage == GuidePage.Review)
        {
            firstSetupAlternate = GuideButton("读取最新配置", "refreshFirstSetup", RefreshFirstSetup);
            page.Controls.Add(firstSetupAlternate);
        }
    }

    private void DrawGuideLanguages(FirstSetupFlow page, FirstSetupDraft draft)
    {
        GuideHeading(page, "先选聊天语言", "收到的消息和你发出的消息可以译成不同语言。");
        var incoming = GuideLanguageCard(draft, draft.Incoming, "译文只在你的游戏界面显示。");
        var outgoing = GuideLanguageCard(draft, draft.Outgoing, "译文会发到当前聊天频道。");
        incoming.Margin = new Padding(0, 0, GuidePx(6), 0);
        outgoing.Margin = new Padding(GuidePx(6), 0, 0, 0);
        page.Controls.Add(new FirstSetupGrid(2, 175, incoming, outgoing));
    }

    private FirstSetupFlow GuideLanguageCard(FirstSetupDraft draft, FirstSetupDraft.Direction direction, string description)
    {
        var card = GuideSurface(FirstSetupColors.Inset, GuidePx(13));
        var enabled = new FirstSetupCheck
        {
            Name = direction.Prefix + "Enabled", Text = "开启" + direction.Label + "翻译",
            Checked = direction.Enabled, Font = new Font(Font, FontStyle.Bold),
            Margin = new Padding(0, 0, 0, GuidePx(3))
        };
        enabled.CheckedChanged += (_, _) => direction.Enabled = enabled.Checked;
        card.Controls.Add(enabled);
        GuideText(card, description, color: FirstSetupColors.Soft);
        var languages = GuideCombo(direction.Prefix + "Language", "目标语言", [.. draft.Languages, new("custom", "自定义语言")], direction.Language);
        AddGuideField(card, "目标语言", languages);
        var custom = new FirstSetupFlow(card.BackColor, Padding.Empty);
        var name = GuideInput(direction.Prefix + "CustomLanguage", direction.CustomName, "例如荷兰语", 80);
        var code = GuideInput(direction.Prefix + "CustomLanguageCode", direction.CustomCode, "例如 nl", 32);
        AddGuideField(custom, "自定义语言名称", name);
        AddGuideField(custom, "免费翻译用语言代码", code);
        name.TextChanged += (_, _) => direction.CustomName = name.Text;
        code.TextChanged += (_, _) => direction.CustomCode = code.Text;
        card.Controls.Add(custom);
        void UpdateLanguage()
        {
            direction.Language = SelectedGuideValue(languages);
            custom.Visible = direction.Language == "custom";
        }
        languages.SelectedIndexChanged += (_, _) => UpdateLanguage();
        UpdateLanguage();
        return card;
    }

    private void DrawGuideSending(FirstSetupFlow page, FirstSetupDraft draft)
    {
        GuideHeading(page, "在游戏里发一条译文", "打开队伍或全体聊天，按下方快捷键发译文，按 Enter 发原文。");
        if (!draft.Outgoing.Enabled) GuideText(page, "发送翻译目前关闭。开启后即可使用这里选择的按键和格式。", color: FirstSetupColors.Ink);
        var shortcut = GuideSurface(FirstSetupColors.Inset, GuidePx(9));
        var keyLabel = GuideText(shortcut, "", bold: true);
        keyLabel.Name = "firstSetupHotkeyPreview";
        var parts = draft.Hotkey.Split('+');
        var modifiers = new[] { "Ctrl", "Alt", "Shift" };
        var modifierControls = modifiers.Select(key =>
            GuideCombo("send" + key, key, [new("", "无"), new(key, "任一侧"), new("L" + key, "左侧"), new("R" + key, "右侧")],
                parts[..^1].FirstOrDefault(part => part.EndsWith(key, StringComparison.Ordinal)) ?? "")).ToArray();
        var primary = GuideCombo("sendPrimaryKey", "主键",
            HotkeyChord.Keys.Keys.Select(key => new FirstSetupChoice(key, key == "Space" ? "空格" : key)), parts[^1]);
        var keys = modifierControls.Append(primary).ToArray();
        var columns = keys.Select((control, index) =>
        {
            var field = new FirstSetupFlow(shortcut.BackColor, Padding.Empty)
            {
                Margin = new Padding(0, 0, index < keys.Length - 1 ? GuidePx(9) : 0, 0)
            };
            AddGuideField(field, index < modifiers.Length ? modifiers[index] : "主键", control);
            return field;
        }).ToArray();
        shortcut.Controls.Add(new FirstSetupGrid(4, 95, columns));
        var keysHelp = ConfigureGuideText(new Label(), color: FirstSetupColors.Soft);
        void UpdateShortcut()
        {
            var binding = string.Join('+', keys.Select(SelectedGuideValue).Where(part => part.Length != 0));
            draft.Hotkey = binding;
            var valid = HotkeyChord.TryParse(binding, out var chord);
            keyLabel.Text = "翻译发送键  /  " + (valid ? chord!.Label : "请选择有效组合");
            var problem = draft.ShortcutProblem(firstSetupProfile!);
            keysHelp.Text = problem ?? "可单用 F1–F12";
            keysHelp.ForeColor = problem == null ? FirstSetupColors.Soft : FirstSetupColors.Error;
        }
        foreach (var control in keys) control.SelectedIndexChanged += (_, _) => UpdateShortcut();
        var reset = GuideButton("恢复默认按键", "resetFirstSetupHotkey", () =>
        {
            for (var i = 0; i < modifierControls.Length; i++) SetGuideValue(modifierControls[i], i == 1 ? "LAlt" : "");
            SetGuideValue(primary, "Space");
            return Task.CompletedTask;
        });
        shortcut.Controls.Add(new FirstSetupGrid(2, 155, keysHelp, reset));
        page.Controls.Add(shortcut);
        UpdateShortcut();

        GuideText(page, "发到聊天频道的内容", bold: true);
        var translation = GuideRadio("sendTranslationOnly", "只发译文", draft.Format == "translation");
        var bilingual = GuideRadio("sendBilingual", "译文附原文", draft.Format == "bilingual");
        var explanation = new Label();
        void UpdateFormat() => explanation.Text = draft.Format == "bilingual"
            ? "同一聊天频道的玩家也会看到你输入的文字。" : "聊天频道只显示翻译后的文字。";
        translation.CheckedChanged += (_, _) => { if (translation.Checked) { draft.Format = "translation"; UpdateFormat(); } };
        bilingual.CheckedChanged += (_, _) => { if (bilingual.Checked) { draft.Format = "bilingual"; UpdateFormat(); } };
        page.Controls.Add(new FirstSetupGrid(2, 126, translation, bilingual));
        ConfigureGuideText(explanation, color: FirstSetupColors.Soft);
        page.Controls.Add(explanation);
        UpdateFormat();
    }

    private void DrawGuideProvider(FirstSetupFlow page, FirstSetupDraft draft, FirstSetupProfile profile)
    {
        GuideHeading(page, "选择翻译服务", "收发共用，之后可在设置里分别调整。");
        var free = GuideRadio("freeFirstSetup", "免费翻译 · Bing", !draft.Quality);
        var quality = GuideRadio("qualityFirstSetup", "大模型 API", draft.Quality);
        page.Controls.Add(new FirstSetupGrid(2, 150, free, quality));
        var serviceHint = GuideText(page, "", color: FirstSetupColors.Soft);
        var api = GuideSurface(FirstSetupColors.Inset, GuidePx(9));
        var preset = GuideCombo("firstSetupApiProvider", "API 服务商", [new("deepseek", "DeepSeek 官方"), new("custom", "自定义 OpenAI 兼容 API")],
            draft.CustomApi ? "custom" : "deepseek");
        var connection = new FirstSetupFlow(api.BackColor, Padding.Empty) { Margin = new Padding(0,0,GuidePx(6),0) };
        var provider = new FirstSetupFlow(api.BackColor, Padding.Empty) { Margin = new Padding(GuidePx(6),0,0,0) };
        AddGuideField(connection, "API 服务商", preset);

        var deepSeek = new FirstSetupFlow(api.BackColor, Padding.Empty);
        GuideText(deepSeek, "登录 DeepSeek 创建 Key，并确认余额。", color: FirstSetupColors.Soft);
        var link = new LinkLabel
        {
            Name = "firstSetupDeepSeekLink", Text = "打开 DeepSeek 官方 API Keys ↗",
            AutoSize = true, LinkColor = FirstSetupColors.Brass, ActiveLinkColor = FirstSetupColors.Ink,
            VisitedLinkColor = FirstSetupColors.Brass, Margin = new Padding(0, 0, 0, GuidePx(4))
        };
        link.LinkClicked += (_, _) => OpenDeepSeekKeyPage();
        deepSeek.Controls.Add(link);
        var deepSeekModel = GuideCombo("firstSetupDeepSeekModel", "模型", FirstSetupDraft.DeepSeekModels.Select(model => new FirstSetupChoice(model, model)), draft.DeepSeekModel);
        deepSeekModel.SelectedIndexChanged += (_, _) => draft.DeepSeekModel = SelectedGuideValue(deepSeekModel);
        AddGuideField(deepSeek, "模型", deepSeekModel);
        provider.Controls.Add(deepSeek);

        var custom = new FirstSetupFlow(api.BackColor, Padding.Empty);
        var url = GuideInput("firstSetupApiAddress", draft.CustomAddress, "https://api.example.com/v1", 2048);
        var model = GuideInput("firstSetupApiModel", draft.CustomModel, "服务商提供的模型 ID", 150);
        AddGuideField(custom, "API 地址", url);
        AddGuideField(custom, "模型 ID", model);
        model.TextChanged += (_, _) => draft.CustomModel = model.Text;
        provider.Controls.Add(custom);

        var key = GuideInput("firstSetupApiKey", draft.Key, "", 2048, password: true);
        AddGuideField(connection, "API Key", key);
        api.Controls.Add(new FirstSetupGrid(2, 184, connection, provider));
        var hint = GuideText(api, "", color: FirstSetupColors.Soft);
        page.Controls.Add(api);
        void UpdateProvider()
        {
            api.Visible = draft.Quality;
            deepSeek.Visible = !draft.CustomApi;
            custom.Visible = draft.CustomApi;
            key.Text = draft.Key;
            var canReuse = draft.CanReuseKey(profile);
            key.PlaceholderText = canReuse ? "留空沿用已保存的 Key" : "粘贴服务商提供的 Key";
            hint.Text = canReuse ? "填写新 Key 会替换此地址已加密保存的 Key。" : "Key 加密保存。更改 API 地址会清空此处输入的 Key。";
            serviceHint.Text = !draft.Quality ? "无需注册或填写密钥。" : draft.CustomApi
                ? "用自己的 Key。兼容地址、模型 ID 和费用见服务商文档。"
                : "用自己的账号和 Key，费用由服务商收取。";
        }
        free.CheckedChanged += (_, _) => { if (free.Checked) { draft.SelectQuality(false); UpdateProvider(); } };
        quality.CheckedChanged += (_, _) => { if (quality.Checked) { draft.SelectQuality(true); UpdateProvider(); } };
        preset.SelectedIndexChanged += (_, _) => { draft.SelectApi(SelectedGuideValue(preset) == "custom"); UpdateProvider(); };
        url.TextChanged += (_, _) => { draft.ChangeAddress(url.Text); UpdateProvider(); };
        key.TextChanged += (_, _) => draft.Key = key.Text;
        UpdateProvider();
    }

    private void DrawGuideReview(FirstSetupFlow page, FirstSetupDraft draft)
    {
        GuideHeading(page, "检查并保存设置", "确认后保存到本机。你也可以返回修改。");
        string DirectionValue(FirstSetupDraft.Direction direction) => direction.Enabled ? "已开启 · " + draft.DescribeLanguage(direction) : "已关闭";
        var summary = GuideSurface(FirstSetupColors.Inset, GuidePx(12));
        var entries = new (string Label, string Value)[]
        {
            ("接收翻译", DirectionValue(draft.Incoming)),
            ("发送翻译", DirectionValue(draft.Outgoing)),
            ("翻译发送键", HotkeyChord.TryParse(draft.Hotkey, out var chord) ? chord!.Label : "请检查按键"),
            ("发送内容", draft.FormatLabel),
            ("翻译服务", draft.ServiceLabel)
        };
        foreach (var (label, value) in entries)
        {
            var name = ConfigureGuideText(new Label { Text = label }, color: FirstSetupColors.Soft);
            var selection = ConfigureGuideText(new Label { Text = value }, bold: true);
            summary.Controls.Add(new FirstSetupGrid(2, 0, name, selection));
        }
        page.Controls.Add(summary);
        if (draft.Quality) GuideText(page, "使用大模型 API 可能产生费用。Key 将由本机后台加密保存。", color: FirstSetupColors.Ink);
    }

    private void DrawGuideSaved(FirstSetupFlow page, FirstSetupProfile profile)
    {
        GuideHeading(page, "翻译设置已保存", "继续后会在浏览器打开设置页，并介绍各个设置分类。");
        var incoming = FirstSetupProfile.Flag(profile.Settings, "enabled");
        var outgoing = FirstSetupProfile.Flag(profile.Settings, "outgoingEnabled");
        if (outgoing)
        {
            var guide = GuideSurface(FirstSetupColors.Inset, GuidePx(12));
            GuideText(guide, "在游戏里", bold: true);
            var chord = HotkeyChord.Parse(FirstSetupProfile.Text(profile.Settings, "outgoingHotkey", HotkeyChord.Default));
            GuideText(guide, "打开聊天，输入消息，按 " + chord.Label + " 发出译文。");
            page.Controls.Add(guide);
        }
        if (!incoming && !outgoing)
        {
            GuideText(page, "当前接收与发送翻译均已关闭。需要时可在设置页开启。", color: FirstSetupColors.Soft);
            return;
        }
        var trial = GuideTrialInput();
        GuideText(page, "可选试译", bold: true);
        GuideText(page, "示例  ·  " + trial.Text);
        GuideText(page, trial.Provider == "quality" ? "点击试译会向服务商发出一次 API 请求，可能收费。" : "使用免费服务，结果只显示在这里。", color: FirstSetupColors.Soft);
        firstSetupAlternate = GuideButton(trial.Provider == "quality" ? "调用 API 试译" : "免费试译", "trialFirstSetup", TrialFirstSetup);
        firstSetupTrialCancel = GuideButton("停止等待", "cancelFirstSetupTrial", () =>
        {
            firstSetupTrial?.Cancel();
            return Task.CompletedTask;
        });
        ButtonRow(page, firstSetupAlternate, firstSetupTrialCancel);
    }

    private void GuideHeading(FirstSetupFlow page, string title, string description)
    {
        var label = GuideText(page, title, bold: true);
        label.Font = new Font(Font.FontFamily, 16, FontStyle.Bold);
        label.Name = "firstSetupHeading";
        var note = GuideText(page, description, color: FirstSetupColors.Soft);
        note.Margin = new Padding(0, 0, 0, GuidePx(5));
        page.Controls.Add(new FirstSetupRule(GuidePx(7)) { BackColor = page.BackColor });
    }

    private FirstSetupFlow GuideSurface(Color color, int padding) =>
        new(color, new Padding(padding), surface: true) { Margin = new Padding(0, 0, 0, GuidePx(7)) };

    private Label GuideText(FirstSetupFlow parent, string text, bool bold = false, Color? color = null)
    {
        var label = ConfigureGuideText(new Label { Text = text }, bold, color);
        parent.Controls.Add(label);
        return label;
    }

    private Label ConfigureGuideText(Label label, bool bold = false, Color? color = null)
    {
        label.AutoSize = true;
        label.ForeColor = color ?? FirstSetupColors.Ink;
        label.Font = bold ? new Font(Font.FontFamily, Font.Size, FontStyle.Bold) : Font;
        label.Margin = new Padding(0, 0, 0, GuidePx(4));
        label.BackColor = Color.Transparent;
        return label;
    }

    private void AddGuideField(FirstSetupFlow parent, string label, Control field)
    {
        field.AccessibleName = label;
        GuideText(parent, label, color: FirstSetupColors.Soft);
        parent.Controls.Add(field);
    }

    private ComboBox GuideCombo(string name, string label, IEnumerable<FirstSetupChoice> options, string selected)
    {
        var combo = new NativeComboBox(wizard: true)
        {
            Name = name, AccessibleName = label, DropDownStyle = ComboBoxStyle.DropDownList, DropDownHeight = GuidePx(245),
            ItemHeight = GuidePx(24), Margin = new Padding(0, 0, 0, GuidePx(5))
        };
        combo.Items.AddRange(options.ToArray());
        SetGuideValue(combo, selected);
        return combo;
    }

    private static string SelectedGuideValue(ComboBox combo) => (combo.SelectedItem as FirstSetupChoice)?.Value ?? "";
    private static void SetGuideValue(ComboBox combo, string value) =>
        combo.SelectedItem = combo.Items.OfType<FirstSetupChoice>().FirstOrDefault(item => item.Value == value);

    private TextBox GuideInput(string name, string value, string placeholder, int maxLength, bool password = false) =>
        new()
        {
            Name = name, AutoCompleteMode = AutoCompleteMode.None, UseSystemPasswordChar = password, Text = value,
            BackColor = FirstSetupColors.Field, ForeColor = FirstSetupColors.Ink, BorderStyle = BorderStyle.FixedSingle,
            Margin = new Padding(0, 0, 0, GuidePx(8)), PlaceholderText = placeholder, MaxLength = maxLength,
            ImeMode = password ? ImeMode.Disable : ImeMode.Inherit
        };

    private RadioButton GuideRadio(string name, string text, bool selected) =>
        new FirstSetupRadio(GuidePx(32))
        {
            Name = name, Text = text, Checked = selected, ForeColor = FirstSetupColors.Ink,
            Margin = new Padding(0, 0, GuidePx(6), GuidePx(8))
        };

    private Button GuideButton(string label, string name, Func<Task> action)
    {
        var button = AsyncButton(label, action);
        button.Name = name;
        button.Margin = new Padding(0, GuidePx(3), 0, GuidePx(3));
        return button;
    }

    private void OpenDeepSeekKeyPage()
    {
        if (!CanEditGuide || preview) return;
        try
        {
            using var opened = Process.Start(new ProcessStartInfo("https://platform.deepseek.com/api_keys") { UseShellExecute = true });
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        {
            SetGuideStatus("无法打开网页。请在浏览器访问 platform.deepseek.com/api_keys。", true);
        }
    }
}
