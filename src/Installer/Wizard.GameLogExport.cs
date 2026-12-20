using System.Text.Json;
using DeadlockTranslate;

namespace DeadlockTranslate.Setup;

public sealed partial class Wizard
{
    private bool exportingLogs;

    private async void ExportLog()
    {
        if (preview || suppressDialogs || writing || exportingLogs) return;
        exportingLogs = true;
        try
        {
            var gameDirectory = Clean(game.Text);
            var sessionLog = string.Join(Environment.NewLine, log);
            var sessionEvents = audit.Export();
            var environment = JsonSerializer.Serialize(new { version = audit.Version, buildId = BuildInfo.Id,
                step, certificateReady = Flag(Field(snapshot, "certificate"), "ready") });
            var bundle = await Task.Run(() => UnifiedLogExport.Capture(state, logFile, gameDirectory,
                sessionLog, sessionEvents, environment, DateTime.UtcNow));
            if (IsDisposed || writing) return;
            using var dialog = new Form { Text = "同频 · 完整日志预览", Width = 780, Height = 620,
                StartPosition = FormStartPosition.CenterParent, MinimizeBox = false, ShowInTaskbar = false, Font = Font };
            using var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(14) };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(new Label { AutoSize = true, Text = "请查看归档清单和筛选后的游戏日志，再确认导出。" });
            layout.Controls.Add(new TextBox { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both,
                WordWrap = false, Dock = DockStyle.Fill, Text = bundle.PreviewText });
            using var dumps = new CheckedListBox { Dock = DockStyle.Fill, Height = 84, CheckOnClick = true, Visible = bundle.Dumps.Count > 0 };
            foreach (var item in bundle.Dumps) dumps.Items.Add($"{item.Type} · {item.LastWriteUtc.ToLocalTime():yyyy-MM-dd HH:mm} · {item.Bytes:N0} 字节");
            var dumpPanel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                Visible = bundle.Dumps.Count > 0 };
            dumpPanel.Controls.Add(new Label { AutoSize = true, Text = "原始内存转储默认不附带。转储未经脱敏，可能含聊天、账户和凭据。" });
            dumps.Width = 650;
            dumpPanel.Controls.Add(dumps);
            layout.Controls.Add(dumpPanel);
            var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
            var cancel = new Button { Text = "取消", AutoSize = true, DialogResult = DialogResult.Cancel };
            var confirm = new Button { Text = "确认导出 ZIP…", AutoSize = true, DialogResult = DialogResult.OK };
            buttons.Controls.Add(confirm);
            buttons.Controls.Add(cancel);
            layout.Controls.Add(buttons);
            dialog.CancelButton = cancel;
            dialog.Controls.Add(layout);
            dialog.Shown += (_, _) => cancel.Focus();
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var selected = dumps.CheckedIndices.Cast<int>().Select(index => bundle.Dumps[index].ArchiveName).ToArray();
            using var save = new SaveFileDialog { Filter = "完整日志 ZIP|*.zip",
                FileName = "DeadlockTranslate-logs-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".zip" };
            if (save.ShowDialog(this) != DialogResult.OK) return;
            var output = save.FileName;
            await Task.Run(() => bundle.WriteZip(output, selected));
            if (!IsDisposed) Log("完整日志已导出。");
        }
        catch (Exception e) when (GameLogSnapshot.PathFailure(e) || e is JsonException)
        {
            if (!IsDisposed) MessageBox.Show(this, "无法保存日志包。请检查保存位置，或重新打开日志预览。", "同频 · 导出诊断日志（三合一）",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally { exportingLogs = false; }
    }
}
