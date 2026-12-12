using System;
using System.Drawing;
using System.Windows.Forms;

namespace LocalBackup
{
    internal sealed class RulesDialog : Form
    {
        private readonly CheckBox update = Option("Обновлять изменённые файлы");
        private readonly CheckBox remove = Option("Удалять из копии файлы, удалённые в источнике");
        private readonly CheckBox keep = Option("Сохранять предыдущие версии файлов");
        private readonly CheckBox verify = Option("Сравнивать содержимое по SHA-256");
        private readonly NumericUpDown limit = new NumericUpDown { Minimum = 1, Maximum = 100, Width = 62 };
        private readonly Label explanation = new Label { Dock = DockStyle.Fill, ForeColor = Color.FromArgb(79, 104, 100) };

        public RulesDialog(string name, BackupRules options)
        {
            Text = "Правила копирования";
            ClientSize = new Size(552, 357);
            AutoScaleMode = AutoScaleMode.Dpi;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(242, 246, 245);
            ForeColor = Color.FromArgb(24, 43, 42);
            Font = new Font("Segoe UI", 10);

            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(20, 12, 20, 12) };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Add(body, new Label { Text = name, Dock = DockStyle.Fill, AutoEllipsis = true, Font = new Font("Segoe UI", 13, FontStyle.Bold) }, 32);
            Add(body, update, 29);
            Add(body, keep, 29);
            var versions = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = new Padding(22, 0, 0, 0), WrapContents = false };
            versions.Controls.Add(new Label { Text = "Лимит предыдущих версий на файл", AutoSize = true, Margin = new Padding(0, 5, 8, 0) });
            limit.AccessibleName = "Лимит предыдущих версий";
            versions.Controls.Add(limit);
            Add(body, versions, 36);
            Add(body, remove, 31);
            Add(body, verify, 31);
            Add(body, explanation, 76);

            var actions = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, WrapContents = false };
            var apply = new Button { Text = "Применить", DialogResult = DialogResult.OK, Width = 112, Height = 34,
                BackColor = Color.FromArgb(14, 111, 84), ForeColor = Color.White, FlatStyle = FlatStyle.Flat };
            apply.FlatAppearance.BorderSize = 0;
            var cancel = new Button { Text = "Отмена", DialogResult = DialogResult.Cancel, Width = 95, Height = 34, FlatStyle = FlatStyle.Flat };
            actions.Controls.Add(apply);
            actions.Controls.Add(cancel);
            Add(body, actions, 43);
            Controls.Add(body);
            AcceptButton = apply;
            CancelButton = cancel;

            update.Checked = options.UpdateChanged;
            remove.Checked = options.DeleteRemoved;
            keep.Checked = options.KeepVersions;
            verify.Checked = options.VerifyContents;
            limit.Value = Math.Max(1, Math.Min(100, options.VersionLimit));
            keep.CheckedChanged += delegate { UpdateOptions(); };
            remove.CheckedChanged += delegate { UpdateOptions(); };
            verify.CheckedChanged += delegate { UpdateOptions(); };
            UpdateOptions();
        }

        public BackupRules Result
        {
            get
            {
                return new BackupRules
                {
                    UpdateChanged = update.Checked, DeleteRemoved = remove.Checked,
                    KeepVersions = keep.Checked, VerifyContents = verify.Checked, VersionLimit = (int)limit.Value
                };
            }
        }

        private void UpdateOptions()
        {
            limit.Enabled = keep.Checked;
            if (keep.Checked) update.Checked = true;
            update.Enabled = !keep.Checked;
            explanation.Text = remove.Checked
                ? (keep.Checked ? "Удалённые файлы перемещаются в историю версий." : "При выключенной истории удаление из копии необратимо.")
                : keep.Checked ? "История включает предыдущие копии. Текущая копия хранится отдельно." : "Удаление можно включить отдельно для этого задания.";
            if (remove.Checked) explanation.Text += Environment.NewLine + "Удаляются только файлы, сверенные заданием с источником.";
            if (verify.Checked) explanation.Text += Environment.NewLine + "Проверка содержимого может увеличить время синхронизации.";
        }

        private static CheckBox Option(string text)
        {
            return new CheckBox { Text = text, Dock = DockStyle.Fill, Margin = Padding.Empty, AutoSize = true };
        }

        private static void Add(TableLayoutPanel table, Control child, int height)
        {
            int row = table.RowCount++;
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
            table.Controls.Add(child, 0, row);
        }
    }
}
