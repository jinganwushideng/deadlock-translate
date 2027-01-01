using System.Text.Json;

namespace DeadlockTranslate.Setup;

public sealed partial class Wizard
{
    private JsonElement runtimeChoice;
    private bool reviewUpdated;

    private void ShowRuntimeChoice(JsonElement result)
    {
        runtimeChoice = Field(result, "runtimeChoice");
        game.Text = Str(result, "game", game.Text);
        runtime.Text = Str(runtimeChoice, "current", runtime.Text);
        step = 1;
        Log("选择本次程序目录后进入安装预览。");
    }

    private void DrawRuntimeChoice()
    {
        if (runtimeChoice.ValueKind != JsonValueKind.Object) return;
        var current = Str(runtimeChoice, "current");
        var previous = Str(runtimeChoice, "previous");
        var hash = Str(runtimeChoice, "recordHash");
        var section = Section("本次选择与上次程序目录不同");
        Label(section, "当前目录：" + current + "\n上次目录：" + previous);
        if (Flag(runtimeChoice, "canUseCurrent"))
            ButtonRow(section, AsyncButton("使用当前目录", () => PlanInstallation(current, hash)),
                AsyncButton("沿用上次目录", () => PlanInstallation(previous)));
        else
        {
            Note(section, Str(runtimeChoice, "reason"));
            ButtonRow(section, AsyncButton("沿用上次目录", () => PlanInstallation(previous)));
        }
        Note(section, "选择后进入预览。确认执行时才会写入文件。");
    }

    private Task PlanInstallation(string? chosen = null, string? recordHash = null) =>
        Work(() => LoadInstallationPlan(chosen, recordHash));

    private async Task LoadInstallationPlan(string? chosen = null, string? recordHash = null, bool refresh = false)
    {
        runtimeChoice = default;
        reviewUpdated = false;
        if (chosen != null) runtime.Text = chosen;
        var request = Request("plan");
        if (refresh) BindReviewedRuntime(request);
        if (recordHash != null)
        {
            request["runtimeChoice"] = "current";
            request["runtimeChoicePath"] = chosen;
            request["runtimeChoiceRecordHash"] = recordHash;
        }
        var hadExternalChat = Flag(Field(plan, "externalChat"), "enabled");
        plan = await runner!.Run(request);
        operationCancellation?.Token.ThrowIfCancellationRequested();
        var externalChat = Field(plan, "externalChat");
        if (Flag(externalChat, "enabled") && (!refresh || !hadExternalChat)) preferTongpinChat.Checked = true;
        if (Field(plan, "runtimeChoice").ValueKind == JsonValueKind.Object)
        {
            ShowRuntimeChoice(plan);
            return;
        }
        if (Flag(plan, "reinstallSuggested"))
        {
            step = 1;
            errorMessage = "没有可验证的安装记录。请先在本页恢复安装记录，再预览卸载。";
            Log(errorMessage);
            return;
        }
        allowReadOnly.Checked = related.Checked = false;
        repairMissing.Checked = Flag(plan, "needsRepair");
        repairGameVpk.Checked = Flag(plan, "needsGameRepair") && !Flag(Field(plan, "gameVpk"), "blocked");
        game.Text = Str(plan, "game");
        runtime.Text = Str(plan, "runtime");
        launch.Text = Str(plan, "launch");
        if (Flag(plan, "fullRepair") && !Flag(Field(snapshot, "certificate"), "ready"))
        {
            step = 0;
            Log("成套修复需要有效的本机证书，请在第一步准备或重新检测。");
            return;
        }
        conflicts.ClearChoices();
        previousTranslator.ClearChoices();
        var packages = Items(Field(plan, "conflicts")).ToArray();
        var singleOverlap = packages.Count(item => Str(item, "kind") is "exact" or "unreadable") == 1;
        foreach (var item in packages)
        {
            if (singleOverlap && Mode != "uninstall" && Str(item, "kind") == "exact" &&
                Flag(item, "existingTranslator") && Flag(item, "replaceableTranslator"))
            {
                previousTranslator.AddChoice(new PreviousTranslator(Str(item, "file"), Str(item, "hash")), selected: true);
                continue;
            }
            conflicts.AddChoice(
                new Conflict(Str(item, "file"), Str(item, "hash"), Str(item, "kind"),
                    string.Join(", ", Items(Field(item, "resources")).Select(value => value.GetString()))),
                locked: Str(item, "kind") is "related" or "unreadable");
        }
        reviewUpdated = refresh;
        step = 2;
    }

    private void BindReviewedRuntime(Dictionary<string, object?> request)
    {
        var move = Field(plan, "runtimeMove");
        if (Str(move, "kind") != "move") return;
        request["runtimeChoice"] = "current";
        request["runtimeChoicePath"] = Str(move, "runtime");
        request["runtimeChoiceRecordHash"] = Str(plan, "recordHash");
    }
}
